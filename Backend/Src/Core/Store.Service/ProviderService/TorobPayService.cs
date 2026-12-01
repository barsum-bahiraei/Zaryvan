using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Store.Service.ProviderService;

public class TorobPayOptions
{
    public const string SectionName = "TorobPay";

    public string BaseUrl { get; set; } = "https://cpg.torobpay.com/";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string ReturnUrl { get; set; } = string.Empty;
    public string ResultUrl { get; set; } = string.Empty;
}

public sealed record TorobPayCartItem(string Id, string Name, int Count, long Amount, string Category,
    int CommissionType = 0);

public sealed record TorobPayCart(string CartId, long TotalAmount, IReadOnlyCollection<TorobPayCartItem> CartItems,
    bool IsShipmentIncluded = false, bool IsTaxIncluded = false, long ShippingAmount = 0, long TaxAmount = 0);

public sealed record TorobPayCreatePaymentRequest(
    long Amount,
    long DiscountAmount,
    string Mobile,
    [property: JsonPropertyName("paymentMethodTypeDto")] string PaymentMethodType,
    [property: JsonPropertyName("returnURL")] string ReturnUrl,
    string TransactionId,
    IReadOnlyCollection<TorobPayCart> CartList,
    string Address,
    string PostalCode,
    [property: JsonPropertyName("customer_full_name")] string CustomerFullName,
    string City,
    string Province,
    [property: JsonPropertyName("registration_phone_number")] string RegistrationPhoneNumber);

public sealed record TorobPayEligibility(bool Eligible,
    [property: JsonPropertyName("title_message")] string? Title,
    string? Description);

public sealed record TorobPayPaymentToken(string PaymentToken, string PaymentPageUrl);
public sealed record TorobPayTransaction(string TransactionId);
public sealed record TorobPayStatus(string Status, long Amount, string TransactionId);
public sealed record TorobPayResult<T>(bool Successful, T? Response, int? ErrorCode = null, string? ErrorMessage = null);

public class TorobPayService(HttpClient httpClient, IOptions<TorobPayOptions> options, IMemoryCache cache)
{
    private const string AccessTokenCacheKey = "torob-pay-access-token";
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public TorobPayOptions Settings => ValidateSettings();

    public Task<TorobPayResult<TorobPayEligibility>> GetEligibilityAsync(long amount,
        CancellationToken cancellation) =>
        SendAuthenticatedAsync<TorobPayEligibility>(
            () => new HttpRequestMessage(HttpMethod.Get,
                $"api/online/offer/v1/eligible?amount={amount}"), cancellation);

    public Task<TorobPayResult<TorobPayPaymentToken>> CreatePaymentAsync(TorobPayCreatePaymentRequest input,
        CancellationToken cancellation) =>
        SendAuthenticatedAsync<TorobPayPaymentToken>(() => CreateJsonRequest(
            HttpMethod.Post, "api/online/payment/v1/token", input), cancellation);

    public Task<TorobPayResult<TorobPayTransaction>> VerifyAsync(string paymentToken,
        CancellationToken cancellation) =>
        SendPaymentCommandAsync("verify", paymentToken, cancellation);

    public Task<TorobPayResult<TorobPayTransaction>> SettleAsync(string paymentToken,
        CancellationToken cancellation) =>
        SendPaymentCommandAsync("settle", paymentToken, cancellation);

    public Task<TorobPayResult<TorobPayTransaction>> RevertAsync(string paymentToken,
        CancellationToken cancellation) =>
        SendPaymentCommandAsync("revert", paymentToken, cancellation);

    public Task<TorobPayResult<TorobPayStatus>> GetStatusAsync(string paymentToken,
        CancellationToken cancellation) =>
        SendAuthenticatedAsync<TorobPayStatus>(() => new HttpRequestMessage(HttpMethod.Get,
            $"api/online/payment/v1/status?paymentToken={Uri.EscapeDataString(paymentToken)}"), cancellation);

    private Task<TorobPayResult<TorobPayTransaction>> SendPaymentCommandAsync(string command, string paymentToken,
        CancellationToken cancellation) =>
        SendAuthenticatedAsync<TorobPayTransaction>(() => CreateJsonRequest(HttpMethod.Post,
            $"api/online/payment/v1/{command}", new { paymentToken }), cancellation);

    private async Task<TorobPayResult<T>> SendAuthenticatedAsync<T>(Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellation)
    {
        ValidateSettings();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetAccessTokenAsync(attempt > 0, cancellation);
            using var request = requestFactory();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellation);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                cache.Remove(AccessTokenCacheKey);
                continue;
            }

            var envelope = await response.Content.ReadFromJsonAsync<TorobPayEnvelope<T>>(JsonOptions, cancellation);
            if (envelope == null)
                throw new InvalidOperationException("TorobPay returned an invalid response");

            return envelope.Successful && response.IsSuccessStatusCode
                ? new TorobPayResult<T>(true, envelope.Response)
                : new TorobPayResult<T>(false, default, envelope.Error?.Code,
                    envelope.Error?.UserMessage ?? envelope.Error?.Message);
        }

        throw new InvalidOperationException("TorobPay authentication failed");
    }

    private async Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellation)
    {
        if (!forceRefresh && cache.TryGetValue<string>(AccessTokenCacheKey, out var cachedToken) &&
            !string.IsNullOrWhiteSpace(cachedToken))
            return cachedToken;

        await TokenLock.WaitAsync(cancellation);
        try
        {
            if (cache.TryGetValue<string>(AccessTokenCacheKey, out cachedToken) &&
                !string.IsNullOrWhiteSpace(cachedToken))
                return cachedToken;

            var settings = ValidateSettings();
            using var request = CreateJsonRequest(HttpMethod.Post, "api/online/v1/oauth/token",
                new { username = settings.UserName, password = settings.Password });
            var basicCredentials = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{settings.ClientId}:{settings.ClientSecret}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicCredentials);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellation);
            var tokenResponse = await response.Content.ReadFromJsonAsync<TorobPayTokenResponse>(JsonOptions,
                cancellation);
            if (!response.IsSuccessStatusCode || string.IsNullOrWhiteSpace(tokenResponse?.AccessToken))
                throw new InvalidOperationException("TorobPay access token request failed");

            cache.Set(AccessTokenCacheKey, tokenResponse.AccessToken, TimeSpan.FromMinutes(55));
            return tokenResponse.AccessToken;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    private static HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string url, T input) => new(method, url)
    {
        Content = JsonContent.Create(input, options: JsonOptions)
    };

    private TorobPayOptions ValidateSettings()
    {
        var settings = options.Value;
        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out _) ||
            string.IsNullOrWhiteSpace(settings.ClientId) ||
            string.IsNullOrWhiteSpace(settings.ClientSecret) ||
            string.IsNullOrWhiteSpace(settings.UserName) ||
            string.IsNullOrWhiteSpace(settings.Password) ||
            !Uri.TryCreate(settings.ReturnUrl, UriKind.Absolute, out _) ||
            !Uri.TryCreate(settings.ResultUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException("TorobPay configuration is missing or invalid");

        return settings;
    }

    private sealed record TorobPayTokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken);

    private sealed record TorobPayEnvelope<T>(bool Successful, T? Response, TorobPayError? Error);

    private sealed record TorobPayError(int? Code, string? Message,
        [property: JsonPropertyName("user_message")] string? UserMessage);
}
