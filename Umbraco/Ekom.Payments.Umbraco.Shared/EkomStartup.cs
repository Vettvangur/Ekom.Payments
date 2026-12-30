using Ekom.Payments.AspNetCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace Ekom.Payments.Umb;

/// <summary>
/// Registers the standalone payment services for Umbraco.
/// </summary>
// Public allows consumers to target type with ComposeAfter / ComposeBefore
public class EkomPaymentsComposer : IComposer
{
    /// <summary>
    /// Umbraco lifecycle method
    /// </summary>
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.TryAddTransient<IUmbracoService, UmbracoService>();
        builder.Services.TryAddSingleton<IPaymentExecutionContext, UmbracoPaymentExecutionContext>();
        builder.Services.AddStandalonePayments(builder.Config);
    }
}
