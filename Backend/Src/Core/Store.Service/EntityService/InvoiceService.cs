using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Store.Domain.Accounts;
using Store.Domain.Invoices;
using Store.Domain.Invoices.Models.Input;
using Store.Domain.Invoices.Models.Output;
using Store.Domain.Products;
using Store.Service.ProviderService;

namespace Store.Service.EntityService;

public class InvoiceService(
    IInvoiceRepository invoiceRepository,
    IAccountRepository accountRepository,
    IProductRepository productRepository,
    FileService fileService,
    MellatPaymentService mellatPaymentService,
    TorobPayService torobPayService,
    IConfiguration configuration,
    ILogger<InvoiceService> logger)
{
    private readonly CartService cartService = new(invoiceRepository, productRepository, fileService);

    public async Task<Result<List<CartListOutput>>> CartListAsync(int userId, CancellationToken cancellation) =>
        await cartService.CartListAsync(userId, cancellation);

    public async Task<Result<CartCreateOutput>> CartCreateAsync(int userId, CartCreateInput input,
        CancellationToken cancellation) => await cartService.CartCreateAsync(userId, input, cancellation);

    public async Task<Result<CartUpdateOutput>> CartUpdateAsync(int id, int userId, CartUpdateInput input,
        CancellationToken cancellation) => await cartService.CartUpdateAsync(id, userId, input, cancellation);

    public async Task<Result<bool>> CartDeleteAsync(int id, int userId, CancellationToken cancellation) =>
        await cartService.CartDeleteAsync(id, userId, cancellation);

    public async Task<Result<List<InvoiceListOutput>>> ListAsync(int userId, CancellationToken cancellation)
    {
        var entities = await invoiceRepository.ListAsync(userId, cancellation);
        var now = DateTime.UtcNow;
        var result = entities.Select(x =>
        {
            var subtotal = x.InvoiceItems.Sum(item => item.ProductPrice * item.ProductCount);
            var totalPrice = x.Payments.OrderBy(payment => payment.Id).FirstOrDefault()?.Amount ?? subtotal;
            return new InvoiceListOutput
            {
                Id = x.Id,
                TotalPrice = totalPrice,
                DiscountAmount = x.DiscountCodeId.HasValue ? Math.Max(0, subtotal - totalPrice) : 0,
                DiscountCode = x.DiscountCode?.Code,
                TotalCount = x.InvoiceItems.Sum(item => item.ProductCount),
                CreatedAt = x.CreatedAt,
                ExpiresAt = x.ExpiresAt,
                Address = x.User.Address!,
                PaymentMethod = x.PaymentMethod,
                DeliveryMethod = x.DeliveryMethod,
                PaymentStatus = x.PaymentStatus,
                CanRetryPayment = x.PaymentStatus is PaymentStatusEnum.Failed or PaymentStatusEnum.Cancelled &&
                                   x.ExpiresAt.HasValue && x.ExpiresAt.Value > now,
            };
        }).ToList();
        return Result<List<InvoiceListOutput>>.Success(result);
    }

    public async Task<Result<DiscountCodeValidateOutput>> DiscountCodeValidateAsync(DiscountCodeValidateInput input,
        CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(input.DiscountCode))
            return Result<DiscountCodeValidateOutput>.Failure("کد تخفیف نامعتبر است");

        var discountCode = await invoiceRepository.DiscountCodeGetAsync(input.DiscountCode.Trim(), cancellation);
        if (discountCode == null)
            return Result<DiscountCodeValidateOutput>.Failure("کد تخفیف معتبر نیست");

        if (!discountCode.IsActive ||
            discountCode.ExpireAt.HasValue && discountCode.ExpireAt.Value < DateTime.UtcNow ||
            !HasValidDiscount(discountCode) || discountCode.MinimumPurchaseAmount < 0)
            return Result<DiscountCodeValidateOutput>.Failure("کد تخفیف معتبر نیست");

        return Result<DiscountCodeValidateOutput>.Success(new DiscountCodeValidateOutput
        {
            Code = discountCode.Code,
            DiscountAmount = discountCode.MaxDiscountAmount ?? 0,
            DiscountPercentage = discountCode.DiscountPercentage,
            MinimumPurchaseAmount = discountCode.MinimumPurchaseAmount,
            PaymentMethod = discountCode.PaymentMethod,
            ExpireAt = discountCode.ExpireAt
        });
    }

    public async Task<Result<TorobPayEligibilityOutput>> TorobPayEligibilityAsync(int userId, string? discountCode,
        CancellationToken cancellation)
    {
        var pricingResult = await CalculatePricingAsync(userId, PaymentMethodEnum.TorobPay, discountCode, cancellation);
        if (!pricingResult.IsSuccess)
            return Result<TorobPayEligibilityOutput>.Failure(pricingResult.ErrorMessage!);

        try
        {
            var response = await torobPayService.GetEligibilityAsync(
                decimal.ToInt64(pricingResult.Data!.Amount * 10m), cancellation);
            return Result<TorobPayEligibilityOutput>.Success(new TorobPayEligibilityOutput
            {
                Eligible = response.Successful && response.Response?.Eligible == true,
                Title = response.Response?.Title ?? "پرداخت اقساطی با ترب‌پی",
                Description = response.Response?.Description ?? string.Empty
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TorobPay eligibility request failed for user {UserId}", userId);
            return Result<TorobPayEligibilityOutput>.Success(new TorobPayEligibilityOutput());
        }
    }

    public async Task<Result<CheckoutOutput>> CheckoutAsync(int userId, CheckoutInput input,
        CancellationToken cancellation)
    {
        var paymentMethodError = ValidatePaymentMethod(input.PaymentMethod);
        if (paymentMethodError != null)
            return Result<CheckoutOutput>.Failure(paymentMethodError);

        if (!Enum.IsDefined(input.DeliveryMethod))
            return Result<CheckoutOutput>.Failure("روش تحویل نامعتبر است");

        var user = await accountRepository.UserGetAsync(userId, cancellation);
        if (user == null)
            return Result<CheckoutOutput>.Failure("کاربر یافت نشد");

        if (string.IsNullOrWhiteSpace(user.PostalCode))
            return Result<CheckoutOutput>.Failure("کد پستی باید تکمیل شود");

        if (!user.ProvinceId.HasValue || !user.CityId.HasValue || user.Province == null || user.City == null ||
            user.City.ProvinceId != user.ProvinceId.Value)
            return Result<CheckoutOutput>.Failure("استان و شهر باید در پروفایل تکمیل شوند");

        if (input.DeliveryMethod != DeliveryMethodEnum.Pickup || input.PaymentMethod == PaymentMethodEnum.TorobPay)
        {
            if (string.IsNullOrWhiteSpace(user.Address))
                return Result<CheckoutOutput>.Failure("نشانی تحویل باید تکمیل شود");
        }

        var pricingResult = await CalculatePricingAsync(userId, input.PaymentMethod, input.DiscountCode, cancellation);
        if (!pricingResult.IsSuccess)
            return Result<CheckoutOutput>.Failure(pricingResult.ErrorMessage!);

        var pricing = pricingResult.Data!;
        var amountInRials = pricing.Amount * 10m;

        if (input.PaymentMethod == PaymentMethodEnum.Online)
        {
            try
            {
                _ = mellatPaymentService.Settings;
            }
            catch (InvalidOperationException exception)
            {
                logger.LogError(exception, "Mellat payment configuration is invalid");
                return Result<CheckoutOutput>.Failure("پرداخت آنلاین در دسترس نیست");
            }
        }

        if (input.PaymentMethod == PaymentMethodEnum.TorobPay)
        {
            if (string.IsNullOrWhiteSpace(user.FirstName) || string.IsNullOrWhiteSpace(user.LastName))
                return Result<CheckoutOutput>.Failure("نام و نام خانوادگی باید در پروفایل تکمیل شوند");

            try
            {
                _ = torobPayService.Settings;
                var eligibility = await torobPayService.GetEligibilityAsync(decimal.ToInt64(amountInRials), cancellation);
                if (!eligibility.Successful || eligibility.Response?.Eligible != true)
                    return Result<CheckoutOutput>.Failure("پرداخت با ترب‌پی برای مبلغ این سفارش در دسترس نیست");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "TorobPay eligibility request failed during checkout");
                return Result<CheckoutOutput>.Failure("درگاه ترب‌پی در دسترس نیست");
            }
        }

        var invoice = new InvoiceEntity
        {
            UserId = userId,
            PaymentMethod = input.PaymentMethod,
            DeliveryMethod = input.DeliveryMethod,
            PaymentStatus = PaymentStatusEnum.New,
            ExpiresAt = DateTime.UtcNow.AddHours(
                Math.Max(1, configuration.GetValue("Invoice:PaymentRetryHours", 12))),
            DiscountCodeId = pricing.DiscountCodeId,
            InvoiceItems = pricing.Carts.Select(x => new InvoiceItemEntity
            {
                ProductId = x.ProductId,
                ProductVariantId = x.ProductVariantId,
                ProductCount = x.ProductCount,
                ProductPrice = GetUnitPrice(x.ProductVariant, x.Product)
            }).ToList()
        };
        var payment = new PaymentEntity
        {
            Amount = pricing.Amount,
            PaymentMethod = input.PaymentMethod,
            PaymentStatus = PaymentStatusEnum.New,
            Invoice = invoice
        };

        var created = await invoiceRepository.CheckoutCreateAsync(invoice, payment, pricing.Carts, cancellation);
        created.Payment.OrderId = created.Payment.Id;
        await invoiceRepository.SavePaymentAsync(created.Payment, cancellation);

        return input.PaymentMethod == PaymentMethodEnum.TorobPay
            ? await InitiateTorobPayAsync(created.Payment, user,
                pricing.Carts.Select(x => new TorobPayCartItem(
                    x.ProductVariantId.ToString(), x.Product.Name, x.ProductCount,
                    decimal.ToInt64(GetUnitPrice(x.ProductVariant, x.Product) * 10m),
                    x.Product.CategoryId.ToString())), pricing.Subtotal, pricing.DiscountAmount, cancellation)
            : await InitiateMellatAsync(created.Payment, pricing.Subtotal, pricing.DiscountAmount, cancellation);
    }

    public async Task<Result<CheckoutOutput>> PaymentRetryAsync(int invoiceId, int userId,
        CancellationToken cancellation)
    {
        var invoice = await invoiceRepository.GetAsync(invoiceId, userId, cancellation);
        if (invoice == null)
            return Result<CheckoutOutput>.Failure("فاکتور یافت نشد");

        if (invoice.PaymentStatus is not (PaymentStatusEnum.Failed or PaymentStatusEnum.Cancelled))
            return Result<CheckoutOutput>.Failure("امکان پرداخت مجدد این فاکتور وجود ندارد");

        if (!invoice.ExpiresAt.HasValue || invoice.ExpiresAt.Value <= DateTime.UtcNow)
            return Result<CheckoutOutput>.Failure("مهلت پرداخت فاکتور به پایان رسیده است");

        if (invoice.PaymentMethod is not (PaymentMethodEnum.Online or PaymentMethodEnum.TorobPay))
            return Result<CheckoutOutput>.Failure("در حال حاضر فقط پرداخت آنلاین در دسترس است");

        var amount = invoice.Payments.OrderBy(x => x.Id).FirstOrDefault()?.Amount;
        if (!amount.HasValue)
            return Result<CheckoutOutput>.Failure("مبلغ پرداخت نامعتبر است");

        var amountInRials = amount.Value * 10m;
        if (amount.Value <= 0 || amountInRials != decimal.Truncate(amountInRials) ||
            amountInRials > long.MaxValue)
            return Result<CheckoutOutput>.Failure("مبلغ پرداخت نامعتبر است");

        UserEntity? torobPayUser = null;
        List<InvoiceItemEntity>? torobPayItems = null;
        if (invoice.PaymentMethod == PaymentMethodEnum.TorobPay)
        {
            torobPayUser = await accountRepository.UserGetAsync(userId, cancellation);
            if (torobPayUser == null || string.IsNullOrWhiteSpace(torobPayUser.FirstName) ||
                string.IsNullOrWhiteSpace(torobPayUser.LastName) || string.IsNullOrWhiteSpace(torobPayUser.Address) ||
                string.IsNullOrWhiteSpace(torobPayUser.PostalCode) || torobPayUser.Province == null ||
                torobPayUser.City == null)
                return Result<CheckoutOutput>.Failure("اطلاعات پروفایل برای پرداخت با ترب‌پی کامل نیست");

            torobPayItems = await invoiceRepository.TorobPayItemListAsync(invoice.Id, cancellation);
            if (torobPayItems.Count == 0)
                return Result<CheckoutOutput>.Failure("اقلام فاکتور یافت نشد");
        }

        var payment = await invoiceRepository.PaymentCreateAsync(new PaymentEntity
        {
            Amount = amount.Value,
            PaymentMethod = invoice.PaymentMethod,
            PaymentStatus = PaymentStatusEnum.New,
            InvoiceId = invoice.Id,
            Invoice = invoice
        }, cancellation);
        payment.OrderId = payment.Id;
        await invoiceRepository.SavePaymentAsync(payment, cancellation);

        return invoice.PaymentMethod == PaymentMethodEnum.TorobPay
            ? await InitiateTorobPayAsync(payment, torobPayUser!,
                torobPayItems!.Select(x => new TorobPayCartItem(
                    x.ProductVariantId.ToString(), x.Product.Name, x.ProductCount,
                    decimal.ToInt64(x.ProductPrice * 10m), x.Product.CategoryId.ToString())),
                torobPayItems!.Sum(x => x.ProductPrice * x.ProductCount),
                Math.Max(0, torobPayItems!.Sum(x => x.ProductPrice * x.ProductCount) - amount.Value),
                cancellation)
            : await InitiateMellatAsync(payment, amount.Value, 0, cancellation);
    }

    private async Task<Result<CheckoutOutput>> InitiateMellatAsync(PaymentEntity payment, decimal subtotal,
        decimal discountAmount, CancellationToken cancellation)
    {
        MellatPaymentOptions settings;
        try
        {
            settings = mellatPaymentService.Settings;
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "Mellat payment configuration is invalid");
            await FailPaymentAsync(payment, cancellation);
            return Result<CheckoutOutput>.Failure("پرداخت آنلاین در دسترس نیست");
        }

        MellatPayResponse response;
        try
        {
            response = await mellatPaymentService.PayAsync(payment.OrderId!.Value,
                decimal.ToInt64(payment.Amount * 10m), cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Mellat Pay request failed for payment {PaymentId}", payment.Id);
            await FailPaymentAsync(payment, cancellation);
            return Result<CheckoutOutput>.Failure("درگاه پرداخت پاسخ نداد");
        }

        if (response.ResponseCode != "0" || string.IsNullOrWhiteSpace(response.RefId))
        {
            payment.PayResponseCode = response.ResponseCode;
            await FailPaymentAsync(payment, cancellation);
            return Result<CheckoutOutput>.Failure($"درگاه پرداخت درخواست را رد کرد (کد: {response.ResponseCode})");
        }

        payment.PayResponseCode = response.ResponseCode;
        payment.RefId = response.RefId;
        await MarkPaymentAsProcessingAsync(payment, cancellation);
        return CheckoutSuccess(payment, subtotal, discountAmount, settings.GatewayUrl);
    }

    private async Task<Result<CheckoutOutput>> InitiateTorobPayAsync(PaymentEntity payment, UserEntity user,
        IEnumerable<TorobPayCartItem> cartItems, decimal subtotal, decimal discountAmount,
        CancellationToken cancellation)
    {
        TorobPayOptions settings;
        try
        {
            settings = torobPayService.Settings;
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "TorobPay configuration is invalid");
            await FailPaymentAsync(payment, cancellation);
            return Result<CheckoutOutput>.Failure("درگاه ترب‌پی در دسترس نیست");
        }

        payment.TransactionId = $"zaryvan-{payment.Id}";
        await invoiceRepository.SavePaymentAsync(payment, cancellation);
        var amountInRials = decimal.ToInt64(payment.Amount * 10m);
        var items = cartItems.ToList();

        try
        {
            var eligibility = await torobPayService.GetEligibilityAsync(amountInRials, cancellation);
            if (!eligibility.Successful || eligibility.Response?.Eligible != true)
            {
                payment.PayResponseCode = eligibility.ErrorCode?.ToString();
                await FailPaymentAsync(payment, cancellation);
                return Result<CheckoutOutput>.Failure("پرداخت با ترب‌پی برای مبلغ این سفارش در دسترس نیست");
            }

            var request = new TorobPayCreatePaymentRequest(
                amountInRials,
                decimal.ToInt64(discountAmount * 10m),
                user.PhoneNumber,
                "ONLINE_CREDIT",
                settings.ReturnUrl,
                payment.TransactionId,
                [new TorobPayCart(payment.InvoiceId.ToString(), decimal.ToInt64(subtotal * 10m), items)],
                user.Address!.Trim(),
                user.PostalCode!.Trim(),
                $"{user.FirstName.Trim()} {user.LastName.Trim()}",
                user.City!.Name,
                user.Province!.Name,
                user.PhoneNumber);
            var response = await torobPayService.CreatePaymentAsync(request, cancellation);
            if (!response.Successful || string.IsNullOrWhiteSpace(response.Response?.PaymentToken) ||
                !Uri.TryCreate(response.Response.PaymentPageUrl, UriKind.Absolute, out _))
            {
                payment.PayResponseCode = response.ErrorCode?.ToString();
                await FailPaymentAsync(payment, cancellation);
                return Result<CheckoutOutput>.Failure(response.ErrorMessage ?? "ترب‌پی درخواست پرداخت را رد کرد");
            }

            payment.PayResponseCode = "0";
            payment.PaymentToken = response.Response.PaymentToken;
            await MarkPaymentAsProcessingAsync(payment, cancellation);
            return CheckoutSuccess(payment, subtotal, discountAmount, response.Response.PaymentPageUrl);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "TorobPay token request failed for payment {PaymentId}", payment.Id);
            await FailPaymentAsync(payment, cancellation);
            return Result<CheckoutOutput>.Failure("درگاه ترب‌پی پاسخ نداد");
        }
    }

    private async Task MarkPaymentAsProcessingAsync(PaymentEntity payment, CancellationToken cancellation)
    {
        payment.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        payment.Invoice.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        await invoiceRepository.SavePaymentAsync(payment, cancellation);
    }

    private static Result<CheckoutOutput> CheckoutSuccess(PaymentEntity payment, decimal subtotal,
        decimal discountAmount, string gatewayUrl) =>
        Result<CheckoutOutput>.Success(new CheckoutOutput
        {
            InvoiceId = payment.InvoiceId,
            PaymentId = payment.Id,
            Subtotal = subtotal,
            DiscountAmount = discountAmount,
            Amount = payment.Amount,
            PaymentStatus = payment.PaymentStatus,
            RefId = payment.RefId ?? string.Empty,
            GatewayUrl = gatewayUrl
        });

    public async Task<MellatCallbackOutput> MellatCallbackAsync(MellatCallbackInput input,
        CancellationToken cancellation)
    {
        if (!input.SaleOrderId.HasValue || input.SaleOrderId <= 0 || string.IsNullOrWhiteSpace(input.RefId))
            return FailedCallback();

        var payment = await invoiceRepository.PaymentGetByOrderIdAsync(input.SaleOrderId.Value, cancellation);
        if (payment == null ||
            payment.PaymentMethod != PaymentMethodEnum.Online ||
            !string.Equals(payment.RefId, input.RefId, StringComparison.Ordinal))
            return FailedCallback(payment?.InvoiceId);

        if (payment.SaleReferenceId.HasValue && payment.VerifiedAt.HasValue &&
            payment.SaleReferenceId != input.SaleReferenceId)
            return FailedCallback(payment.InvoiceId);

        if (payment.PaymentStatus == PaymentStatusEnum.PaymentCompleted)
            return SuccessfulCallback(payment.InvoiceId);

        if (IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            return SuccessfulCallback(payment.InvoiceId);

        payment.CallbackResponseCode = input.ResCode;
        payment.CardHolderPan = input.CardHolderPan;
        payment.SaleReferenceId = input.SaleReferenceId;

        if (!input.SaleReferenceId.HasValue || input.SaleReferenceId <= 0)
        {
            await FailPaymentAsync(payment, cancellation);
            return FailedCallback(payment.InvoiceId);
        }

        if (input.FinalAmount is > 0)
        {
            if (input.FinalAmount.Value % 10 != 0 || input.FinalAmount.Value / 10m != payment.Amount)
            {
                logger.LogWarning("Mellat callback amount mismatch for payment {PaymentId}", payment.Id);
                await FailPaymentAsync(payment, cancellation);
                return FailedCallback(payment.InvoiceId);
            }

            payment.PaidAmount = input.FinalAmount.Value / 10m;
        }

        payment.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        if (!IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            payment.Invoice.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        await invoiceRepository.SavePaymentAsync(payment, cancellation);

        string verifyCode;
        try
        {
            verifyCode = await mellatPaymentService.VerifyAsync(payment.OrderId!.Value,
                input.SaleReferenceId.Value, cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Mellat Verify response was not received for payment {PaymentId}", payment.Id);
            return await ResolveUnknownVerifyAsync(payment, input.SaleReferenceId.Value, cancellation);
        }

        payment.VerifyResponseCode = verifyCode;
        if (verifyCode == "45")
            return await CompletePaymentAsync(payment, cancellation);

        if (verifyCode is not ("0" or "43"))
        {
            if (IsPendingBankCode(verifyCode))
            {
                await invoiceRepository.SavePaymentAsync(payment, cancellation);
                return PendingCallback(payment.InvoiceId);
            }

            await FailPaymentAsync(payment, cancellation);
            return FailedCallback(payment.InvoiceId);
        }

        payment.VerifiedAt = DateTime.UtcNow;
        return await SettleAsync(payment, input.SaleReferenceId.Value, cancellation);
    }

    public async Task<MellatCallbackOutput> TorobPayCallbackAsync(TorobPayCallbackInput input,
        CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(input.TransactionId) || string.IsNullOrWhiteSpace(input.State) ||
            !input.Amount.HasValue || input.Amount <= 0)
            return FailedCallback();

        var payment = await invoiceRepository.PaymentGetByTransactionIdAsync(input.TransactionId, cancellation);
        if (payment == null || payment.PaymentMethod != PaymentMethodEnum.TorobPay ||
            string.IsNullOrWhiteSpace(payment.PaymentToken) ||
            !string.Equals(payment.TransactionId, input.TransactionId, StringComparison.Ordinal))
            return FailedCallback(payment?.InvoiceId);

        if (payment.PaymentStatus == PaymentStatusEnum.PaymentCompleted ||
            IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            return SuccessfulCallback(payment.InvoiceId);

        if (payment.VerifiedAt.HasValue)
            return await SettleTorobPayAsync(payment, cancellation);

        payment.CallbackResponseCode = input.State;
        var expectedAmount = decimal.ToInt64(payment.Amount * 10m);
        if (input.Amount.Value != expectedAmount)
        {
            logger.LogWarning("TorobPay callback amount mismatch for payment {PaymentId}", payment.Id);
            if (string.Equals(input.State, "OK", StringComparison.OrdinalIgnoreCase) &&
                await TryRevertTorobPayAsync(payment, cancellation))
            {
                await FailPaymentAsync(payment, cancellation);
                return FailedCallback(payment.InvoiceId);
            }

            return await ResolveTorobPayStatusAsync(payment, false, cancellation);
        }

        if (!string.Equals(input.State, "OK", StringComparison.OrdinalIgnoreCase))
        {
            if (await TryRevertTorobPayAsync(payment, cancellation))
            {
                await FailPaymentAsync(payment, cancellation);
                return FailedCallback(payment.InvoiceId);
            }

            return await ResolveTorobPayStatusAsync(payment, false, cancellation);
        }

        payment.PaidAmount = payment.Amount;
        payment.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        if (!IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            payment.Invoice.PaymentStatus = PaymentStatusEnum.ProcessingPayment;
        await invoiceRepository.SavePaymentAsync(payment, cancellation);

        return await VerifyTorobPayAsync(payment, cancellation);
    }

    private async Task<MellatCallbackOutput> VerifyTorobPayAsync(PaymentEntity payment,
        CancellationToken cancellation)
    {
        try
        {
            var verify = await torobPayService.VerifyAsync(payment.PaymentToken!, cancellation);
            payment.VerifyResponseCode = verify.Successful ? "0" : verify.ErrorCode?.ToString();
            if (!verify.Successful || !string.Equals(verify.Response?.TransactionId, payment.TransactionId,
                    StringComparison.Ordinal))
                return await ResolveTorobPayStatusAsync(payment, true, cancellation);

            payment.VerifiedAt = DateTime.UtcNow;
            return await SettleTorobPayAsync(payment, cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TorobPay verify response was not received for payment {PaymentId}",
                payment.Id);
            return await ResolveTorobPayStatusAsync(payment, true, cancellation);
        }
    }

    private async Task<MellatCallbackOutput> SettleTorobPayAsync(PaymentEntity payment,
        CancellationToken cancellation)
    {
        try
        {
            var settle = await torobPayService.SettleAsync(payment.PaymentToken!, cancellation);
            payment.SettleResponseCode = settle.Successful ? "0" : settle.ErrorCode?.ToString();
            if (settle.Successful && string.Equals(settle.Response?.TransactionId, payment.TransactionId,
                    StringComparison.Ordinal))
                return await CompletePaymentAsync(payment, cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TorobPay settle response was not received for payment {PaymentId}",
                payment.Id);
        }

        return await ResolveTorobPayStatusAsync(payment, false, cancellation);
    }

    private async Task<MellatCallbackOutput> ResolveTorobPayStatusAsync(PaymentEntity payment,
        bool settleIfVerified, CancellationToken cancellation)
    {
        try
        {
            var status = await torobPayService.GetStatusAsync(payment.PaymentToken!, cancellation);
            if (!status.Successful || status.Response == null ||
                !string.Equals(status.Response.TransactionId, payment.TransactionId, StringComparison.Ordinal) ||
                status.Response.Amount != decimal.ToInt64(payment.Amount * 10m))
            {
                await invoiceRepository.SavePaymentAsync(payment, cancellation);
                return PendingCallback(payment.InvoiceId);
            }

            switch (status.Response.Status.ToUpperInvariant())
            {
                case "SETTLE":
                    return await CompletePaymentAsync(payment, cancellation);
                case "VERIFY" when settleIfVerified:
                    payment.VerifiedAt ??= DateTime.UtcNow;
                    return await SettleTorobPayAsync(payment, cancellation);
                case "REVERT":
                    await FailPaymentAsync(payment, cancellation);
                    return FailedCallback(payment.InvoiceId);
                default:
                    await invoiceRepository.SavePaymentAsync(payment, cancellation);
                    return PendingCallback(payment.InvoiceId);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TorobPay status request failed for payment {PaymentId}", payment.Id);
            await invoiceRepository.SavePaymentAsync(payment, cancellation);
            return PendingCallback(payment.InvoiceId);
        }
    }

    private async Task<bool> TryRevertTorobPayAsync(PaymentEntity payment, CancellationToken cancellation)
    {
        try
        {
            var response = await torobPayService.RevertAsync(payment.PaymentToken!, cancellation);
            payment.SettleResponseCode = response.Successful ? "REVERT" : response.ErrorCode?.ToString();
            return response.Successful;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TorobPay revert failed for payment {PaymentId}", payment.Id);
            return false;
        }
    }

    private async Task<MellatCallbackOutput> ResolveUnknownVerifyAsync(PaymentEntity payment,
        long saleReferenceId, CancellationToken cancellation)
    {
        try
        {
            var inquiryCode = await mellatPaymentService.InquiryAsync(payment.OrderId!.Value,
                saleReferenceId, cancellation);
            payment.VerifyResponseCode = inquiryCode;
            if (inquiryCode == "45")
                return await CompletePaymentAsync(payment, cancellation);

            if (inquiryCode is "0" or "43")
            {
                payment.VerifiedAt = DateTime.UtcNow;
                return await SettleAsync(payment, saleReferenceId, cancellation);
            }

            if (inquiryCode == "48")
            {
                await FailPaymentAsync(payment, cancellation);
                return FailedCallback(payment.InvoiceId);
            }

            if (!IsPendingBankCode(inquiryCode))
            {
                await FailPaymentAsync(payment, cancellation);
                return FailedCallback(payment.InvoiceId);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Mellat Inquiry failed for payment {PaymentId}", payment.Id);
        }

        await invoiceRepository.SavePaymentAsync(payment, cancellation);
        return PendingCallback(payment.InvoiceId);
    }

    private async Task<MellatCallbackOutput> SettleAsync(PaymentEntity payment, long saleReferenceId,
        CancellationToken cancellation)
    {
        try
        {
            payment.SettleResponseCode = await mellatPaymentService.SettleAsync(payment.OrderId!.Value,
                saleReferenceId, cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Mellat Settle response was not received for payment {PaymentId}", payment.Id);
            await invoiceRepository.SavePaymentAsync(payment, cancellation);
            return PendingCallback(payment.InvoiceId);
        }

        if (payment.SettleResponseCode is "0" or "45")
            return await CompletePaymentAsync(payment, cancellation);

        if (payment.SettleResponseCode == "48")
        {
            await FailPaymentAsync(payment, cancellation);
            return FailedCallback(payment.InvoiceId);
        }

        await invoiceRepository.SavePaymentAsync(payment, cancellation);
        return PendingCallback(payment.InvoiceId);
    }

    private async Task<MellatCallbackOutput> CompletePaymentAsync(PaymentEntity payment,
        CancellationToken cancellation)
    {
        if (payment.PaymentStatus == PaymentStatusEnum.PaymentCompleted)
            return SuccessfulCallback(payment.InvoiceId);

        payment.PaidAmount ??= payment.Amount;
        payment.VerifiedAt ??= DateTime.UtcNow;
        payment.SettledAt = DateTime.UtcNow;
        payment.PaymentStatus = PaymentStatusEnum.PaymentCompleted;
        if (!IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            payment.Invoice.PaymentStatus = PaymentStatusEnum.PaymentCompleted;

        var invoiceItems = await invoiceRepository.StockItemListAsync(payment.InvoiceId, cancellation);
        foreach (var item in invoiceItems)
            item.ProductVariant.Stock = Math.Max(0, item.ProductVariant.Stock - item.ProductCount);

        await invoiceRepository.CompletePaymentAsync(payment, cancellation);
        return SuccessfulCallback(payment.InvoiceId);
    }

    private async Task FailPaymentAsync(PaymentEntity payment, CancellationToken cancellation)
    {
        payment.PaymentStatus = PaymentStatusEnum.Failed;
        if (!IsPaidInvoiceStatus(payment.Invoice.PaymentStatus))
            payment.Invoice.PaymentStatus = PaymentStatusEnum.Failed;
        await invoiceRepository.SavePaymentAsync(payment, cancellation);
    }

    private static bool IsPaidInvoiceStatus(PaymentStatusEnum status) =>
        status is PaymentStatusEnum.PaymentCompleted
            or PaymentStatusEnum.Preparing
            or PaymentStatusEnum.ReadyForShipment
            or PaymentStatusEnum.Shipping
            or PaymentStatusEnum.Delivered;

    private static bool IsPendingBankCode(string code) =>
        code is "28" or "30" or "34" or "36" or "37" or "38" or "39" or "112" or "113" or "116" or "117" or
            "211" or "997";

    private static MellatCallbackOutput SuccessfulCallback(int invoiceId) => new()
    {
        IsSuccessful = true,
        InvoiceId = invoiceId
    };

    private static MellatCallbackOutput PendingCallback(int invoiceId) => new()
    {
        IsPending = true,
        InvoiceId = invoiceId
    };

    private static MellatCallbackOutput FailedCallback(int? invoiceId = null) => new()
    {
        InvoiceId = invoiceId
    };

    private async Task<Result<CheckoutPricing>> CalculatePricingAsync(int userId, PaymentMethodEnum paymentMethod,
        string? discountCodeValue, CancellationToken cancellation)
    {
        var carts = await invoiceRepository.CartListAsync(userId, cancellation);
        if (carts.Count == 0)
            return Result<CheckoutPricing>.Failure("سبد خرید خالی است");

        if (carts.Any(x => x.ProductCount <= 0))
            return Result<CheckoutPricing>.Failure("تعداد یکی از محصولات سبد خرید نامعتبر است");

        if (carts.Any(x => x.ProductVariant.Price < 0))
            return Result<CheckoutPricing>.Failure("قیمت یکی از محصولات سبد خرید نامعتبر است");

        if (carts.Any(x => x.ProductVariant.ProductId != x.ProductId))
            return Result<CheckoutPricing>.Failure("یکی از تنوع‌های محصول در سبد خرید نامعتبر است");

        if (carts.Any(x => x.ProductVariant.Stock < x.ProductCount))
            return Result<CheckoutPricing>.Failure("موجودی یکی از تنوع‌های محصول در سبد خرید کافی نیست");

        var subtotal = carts.Sum(x => GetUnitPrice(x.ProductVariant, x.Product) * x.ProductCount);
        decimal discountAmount = 0;
        int? discountCodeId = null;

        if (discountCodeValue != null)
        {
            var code = discountCodeValue.Trim();
            if (code.Length == 0)
                return Result<CheckoutPricing>.Failure("کد تخفیف نامعتبر است");

            var discountCode = await invoiceRepository.DiscountCodeGetAsync(code, cancellation);
            if (discountCode == null)
                return Result<CheckoutPricing>.Failure("کد تخفیف معتبر نیست");

            var now = DateTime.UtcNow;
            if (!discountCode.IsActive ||
                discountCode.ExpireAt.HasValue && discountCode.ExpireAt.Value < now ||
                discountCode.PaymentMethod.HasValue && discountCode.PaymentMethod.Value != paymentMethod ||
                !HasValidDiscount(discountCode) ||
                discountCode.MinimumPurchaseAmount < 0 ||
                subtotal < discountCode.MinimumPurchaseAmount)
                return Result<CheckoutPricing>.Failure("کد تخفیف معتبر نیست");

            discountAmount = discountCode.MaxDiscountAmount ??
                             decimal.Round(subtotal * discountCode.DiscountPercentage!.Value / 100m, 0,
                                 MidpointRounding.AwayFromZero);
            discountCodeId = discountCode.Id;
        }

        var amount = subtotal - discountAmount;
        var amountInRials = amount * 10m;
        if (amount <= 0 || amountInRials != decimal.Truncate(amountInRials) || amountInRials > long.MaxValue)
            return Result<CheckoutPricing>.Failure("مبلغ پرداخت نامعتبر است");

        return Result<CheckoutPricing>.Success(new CheckoutPricing(
            carts,
            subtotal,
            discountAmount,
            amount,
            discountCodeId));
    }

    private static string? ValidatePaymentMethod(PaymentMethodEnum paymentMethod)
    {
        if (!Enum.IsDefined(paymentMethod))
            return "روش پرداخت نامعتبر است";

        return paymentMethod is not (PaymentMethodEnum.Online or PaymentMethodEnum.TorobPay)
            ? "در حال حاضر فقط پرداخت آنلاین در دسترس است"
            : null;
    }

    private static decimal GetUnitPrice(ProductVariantEntity variant, ProductEntity product) =>
        Math.Max(0, variant.Price - product.Discount);

    private static bool HasValidDiscount(DiscountCodeEntity discountCode)
    {
        var hasAmount = discountCode.MaxDiscountAmount.HasValue;
        var hasPercentage = discountCode.DiscountPercentage.HasValue;
        return hasAmount != hasPercentage &&
               (discountCode.MaxDiscountAmount > 0 || discountCode.DiscountPercentage is > 0 and <= 100);
    }

    private sealed record CheckoutPricing(
        List<CartEntity> Carts,
        decimal Subtotal,
        decimal DiscountAmount,
        decimal Amount,
        int? DiscountCodeId);

}
