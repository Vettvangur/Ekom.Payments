namespace Ekom.Payments.Straumur;

/// <summary>Order hints survive a database outage. They are diagnostic only until HMAC verification.</summary>
internal static class StraumurMerchantReference
{
    const string Marker = "ekom:v1";
    // https://docs.straumur.is/hosted-checkout/basic-checkout-request
    const int MaxLength = 200;

    internal static string Create(string? orderNumber, Guid orderId, Guid paymentId)
    {
        var number = Uri.EscapeDataString(orderNumber ?? string.Empty);
        var suffix = $";{orderId:D};{paymentId:D}";
        // Never truncate an identifier. If a number is unusually long, retain the full order ID.
        if (Marker.Length + 1 + number.Length + suffix.Length > MaxLength) number = string.Empty;
        return $"{Marker};{number}{suffix}";
    }

    internal static (string? OrderNumber, Guid? OrderId) ReadOrderHint(string? reference)
    {
        if (reference == null) return default;
        var parts = reference.Split(';');
        if (parts.Length < 4 || parts[^4] != Marker
            || !Guid.TryParseExact(parts[^2], "D", out var orderId)
            || !Guid.TryParseExact(parts[^1], "D", out _)) return default;
        var number = Uri.UnescapeDataString(parts[^3]);
        // Hints enter log messages and email subjects before the signature can be checked.
        if (number.Length > MaxLength || number.Any(char.IsControl)) return default;
        return (string.IsNullOrWhiteSpace(number) ? null : number, orderId == Guid.Empty ? null : orderId);
    }
}
