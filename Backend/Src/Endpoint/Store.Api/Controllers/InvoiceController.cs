using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Store.Api.Authorization;
using Store.Domain.Invoices.Models.Input;
using Store.Service.EntityService;
using Store.Service.ProviderService;

namespace Store.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class InvoiceController(
    InvoiceService invoiceService,
    IOptions<MellatPaymentOptions> mellatOptions,
    IOptions<TorobPayOptions> torobPayOptions) : ControllerBase
{
    [HasAccess]
    [HttpGet]
    public async Task<IActionResult> InvoiceGet(CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.ListAsync(userId, cancellation);
        return Ok(result);
    }

    [HasAccess]
    [HttpGet("Cart")]
    public async Task<IActionResult> CartGet(CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.CartListAsync(userId, cancellation);
        return Ok(result);
    }

    [HasAccess]
    [HttpPost("Cart")]
    public async Task<IActionResult> CartPost(CartCreateInput input, CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.CartCreateAsync(userId, input, cancellation);
        return Ok(result);
    }

    [HasAccess]
    [HttpPut("Cart/{id}")]
    public async Task<IActionResult> CartPut(int id, CartUpdateInput input, CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.CartUpdateAsync(id, userId, input, cancellation);
        return Ok(result);
    }

    [HasAccess]
    [HttpDelete("Cart/{id}")]
    public async Task<IActionResult> CartDelete(int id, CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.CartDeleteAsync(id, userId, cancellation);
        return Ok(result);
    }

    [Authorize]
    [HttpPost("Discount/Validate")]
    public async Task<IActionResult> DiscountCodeValidate(DiscountCodeValidateInput input,
        CancellationToken cancellation = default)
    {
        var result = await invoiceService.DiscountCodeValidateAsync(input, cancellation);
        return Ok(result);
    }

    [Authorize]
    [HttpPost("Checkout")]
    public async Task<IActionResult> Checkout(CheckoutInput input, CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.CheckoutAsync(userId, input, cancellation);
        return Ok(result);
    }

    [Authorize]
    [HttpGet("Payment/TorobPay/Eligibility")]
    public async Task<IActionResult> TorobPayEligibility([FromQuery] string? discountCode,
        CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.TorobPayEligibilityAsync(userId, discountCode, cancellation);
        return Ok(result);
    }

    [Authorize]
    [HttpPost("{id}/Payment")]
    public async Task<IActionResult> PaymentRetry(int id, CancellationToken cancellation = default)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value!);
        var result = await invoiceService.PaymentRetryAsync(id, userId, cancellation);
        return Ok(result);
    }

    [AllowAnonymous]
    [Consumes("application/x-www-form-urlencoded")]
    [HttpPost("Payment/Mellat/Callback")]
    public async Task<IActionResult> MellatCallback([FromForm] MellatCallbackInput input)
    {
        var result = await invoiceService.MellatCallbackAsync(input, CancellationToken.None);
        var resultUrl = mellatOptions.Value.ResultUrl;
        if (string.IsNullOrWhiteSpace(resultUrl) || !Uri.TryCreate(resultUrl, UriKind.Absolute, out _))
            return Ok(result);

        return PaymentResultRedirect(resultUrl, result.IsSuccessful, result.IsPending, result.InvoiceId);
    }

    [AllowAnonymous]
    [Consumes("application/x-www-form-urlencoded")]
    [HttpPost("Payment/TorobPay/Callback")]
    public async Task<IActionResult> TorobPayCallback([FromForm] TorobPayCallbackInput input)
    {
        var result = await invoiceService.TorobPayCallbackAsync(input, CancellationToken.None);
        var resultUrl = torobPayOptions.Value.ResultUrl;
        if (string.IsNullOrWhiteSpace(resultUrl) || !Uri.TryCreate(resultUrl, UriKind.Absolute, out _))
            return Ok(result);

        return PaymentResultRedirect(resultUrl, result.IsSuccessful, result.IsPending, result.InvoiceId);
    }

    private IActionResult PaymentResultRedirect(string resultUrl, bool isSuccessful, bool isPending, int? invoiceId)
    {
        var status = isSuccessful ? "success" : isPending ? "pending" : "failed";
        var separator = resultUrl.Contains('?') ? '&' : '?';
        var invoice = invoiceId.HasValue ? $"&invoiceId={invoiceId.Value}" : string.Empty;
        return Redirect($"{resultUrl}{separator}status={status}{invoice}");
    }
}
