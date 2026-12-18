using Ekom.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ekom.Payments.Teya.Hosted.Checkout;

sealed class TeyaReconciliationService(IServiceScopeFactory scopes, ILogger<TeyaReconciliationService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(PaymentLog.Template + " Teya recovery failed. {Error}", null, null, null, ex.GetType().Name);
            }
        }
    }

    internal async Task ReconcileAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var payments = services.GetRequiredService<IOrderPayments>();
        var now = DateTime.UtcNow;
        var open = await payments.GetOpenPaymentsAsync(Payment._ppNodeName, now.AddDays(-1), ct);
        foreach (var payment in open)
        {
            ct.ThrowIfCancellationRequested();
            if (!TeyaPaymentService.IsHostedCheckout(payment) || payment.CreatedUtc > now.AddMinutes(-2)) continue;
            try
            {
                using var context = services.GetRequiredService<IPaymentExecutionContext>().EnsureContext();
                await services.GetRequiredService<TeyaPaymentService>().LookupAsync(payment, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(PaymentLog.Template + " Could not reconcile Teya session. {Error}",
                    payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId, ex.GetType().Name);
            }
        }
    }
}
