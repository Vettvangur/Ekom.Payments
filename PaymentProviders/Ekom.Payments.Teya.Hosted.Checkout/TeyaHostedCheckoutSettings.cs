using Newtonsoft.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Per-store options for a Teya Hosted Checkout sale.</summary>
public sealed class TeyaHostedCheckoutSettings : PaymentSettingsBase<TeyaHostedCheckoutSettings>
{
    /// <summary>Store UUID in the Business Portal.</summary>
    public string? StoreId { get; set; }

    /// <summary>Ecommerce OAuth client ID.</summary>
    [JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? ClientId { get; set; }

    /// <summary>Ecommerce OAuth client secret.</summary>
    [JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? ClientSecret { get; set; }

    /// <summary>PEM public key for the webhook registered for this store and environment.</summary>
    public string? WebhookPublicKey { get; set; }

    /// <summary>True for staging. Must be explicitly configured.</summary>
    public bool? TestMode { get; set; }

    /// <summary>Request a direct return to the shop after payment. Defaults to true.</summary>
    public bool? SkipReceiptPage { get; set; }

    /// <summary>Send the item breakdown when its totals reconcile. Defaults to true.</summary>
    public bool? SendLineItems { get; set; }

    internal TeyaHostedCheckoutSettings Copy() => (TeyaHostedCheckoutSettings)MemberwiseClone();

    internal string Domain => TestMode switch
    {
        true => "teya.xyz",
        false => "teya.com",
        null => throw new InvalidOperationException("Configure TestMode for Teya Hosted Checkout.")
    };

    internal void Validate()
    {
        if (!Guid.TryParse(StoreId, out var id) || id == Guid.Empty)
            throw new ArgumentException("A Teya store UUID is required.", nameof(StoreId));
        StoreId = id.ToString();
        ArgumentNullException.ThrowIfNull(TestMode);
        ArgumentException.ThrowIfNullOrWhiteSpace(ClientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ClientSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(WebhookPublicKey);
        using var key = TeyaWebhookVerifier.ReadKey(WebhookPublicKey);
    }
}
