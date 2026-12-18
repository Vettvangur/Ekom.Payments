namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Configure Hosted Checkout for an individual payment.</summary>
public static class PaymentSettingsExtensions
{
    /// <summary>Set overrides before values are populated from Umbraco and configuration.</summary>
    public static void SetTeyaHostedCheckoutSettings(this PaymentSettings settings, TeyaHostedCheckoutSettings options)
        => settings.CustomSettings[typeof(TeyaHostedCheckoutSettings)] = options;
}
