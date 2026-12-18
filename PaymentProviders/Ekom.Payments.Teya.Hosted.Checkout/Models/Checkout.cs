using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ekom.Payments.Teya.Hosted.Checkout;

static class TeyaJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

sealed record AccessTokenResponse(string AccessToken, int ExpiresIn);
sealed record CreatedSession(Guid SessionId, string SessionUrl, string? SessionStatus);
sealed record Customer(string? Name, string? Email, string? PhoneNumber);
sealed record LineItem(string Description, int Quantity, long UnitPrice);
sealed record CheckoutSessionRequest(
    string StoreId, Guid MerchantReference, Amount Amount, string SuccessUrl, string CancelUrl, string FailureUrl,
    string PostSuccessPayment, string? Language, Customer? Customer, LineItem[]? LineItems,
    Dictionary<string, string>? Metadata, string Type = "SALE");

sealed record PaymentMethod(string? Type, string? Brand, string? Last4);
sealed record WebhookNotification(string Event, PaymentResponse? Data);

// The webhook and authenticated session lookup share the payment identifiers and amount.
// Only the lookup has a session state. A webhook reports its result in "status".
sealed record PaymentResponse(Guid SessionId, string? MerchantReference, Amount? Amount, string? TransactionId,
    string? Status, string? SessionStatus, string? PaymentStatus, string? Type, string? StoreId,
    string? AuthorisationCode, PaymentMethod? PaymentMethod);

sealed record Amount(string Currency, long Value)
{
    internal static int Scale(string currency) => currency switch
    {
        "BIF" or "CLP" or "DJF" or "GNF" or "ISK" or "JPY" or "KMF" or "KRW" or "PYG" or
        "RWF" or "UGX" or "UYI" or "VND" or "VUV" or "XAF" or "XOF" or "XPF" => 1,
        "BHD" or "IQD" or "JOD" or "KWD" or "LYD" or "OMR" or "TND" => 1000,
        "CLF" or "UYW" => 10000,
        _ => 100
    };

    internal static long MinorUnits(decimal value, int scale)
        => checked((long)decimal.Round(value * scale, 0, MidpointRounding.AwayFromZero));
}
