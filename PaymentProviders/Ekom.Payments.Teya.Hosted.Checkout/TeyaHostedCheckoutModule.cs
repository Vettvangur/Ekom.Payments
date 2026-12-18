using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Registers the hosted checkout API, verification and recovery services.</summary>
public sealed class TeyaHostedCheckoutModule : IPaymentModule
{
    /// <inheritdoc/>
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddHttpClient(Payment._ppNodeName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .RedactLoggedHeaders(["Authorization"])
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<TeyaTokenService>();
        services.AddSingleton<TeyaApiClient>();
        services.AddTransient<TeyaPaymentService>();
        services.AddHostedService<TeyaReconciliationService>();
    }
}
