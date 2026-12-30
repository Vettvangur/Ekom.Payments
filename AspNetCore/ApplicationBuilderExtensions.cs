using Ekom.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ekom.Payments.AspNetCore;

static class ApplicationBuilderExtensions
{
    internal static void AddStandalonePayments(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddHttpClient();
        services.TryAddSingleton(configuration.GetSection("Ekom:Payments").Get<PaymentsConfiguration>() ?? new());
        services.TryAddTransient<EkomPayments>();
        services.TryAddSingleton<IOrderPayments, StandaloneOrderPayments>();
        services.AddEkomPaymentModules(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, StandalonePaymentsStartupFilter>());
    }
}
