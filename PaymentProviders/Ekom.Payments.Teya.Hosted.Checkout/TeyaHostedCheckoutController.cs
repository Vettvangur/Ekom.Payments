using Ekom.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Authenticated server notification and browser return for Hosted Checkout.</summary>
[Route("ekom/payments/teyahostedcheckout")]
[ApiController, AllowAnonymous, ApiExplorerSettings(IgnoreApi = true)]
public sealed class TeyaHostedCheckoutController(IOrderPayments payments, TeyaPaymentService service,
    ILogger<TeyaHostedCheckoutController> logger) : ControllerBase
{
    /// <summary>Verify the original request bytes with the key for the payment's store.</summary>
    [HttpPost("webhook"), IgnoreAntiforgeryToken, RequestSizeLimit(65536)]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        if (!Request.Headers.TryGetValue("x-teya-signature", out var signature) || signature.Count != 1)
            return Reject(null);

        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, ct);
        var body = stream.ToArray();
        Guid id;
        // The same route serves several stores. Use only the untrusted reference to select the
        // pinned public key. No payment fields are acted on until the exact body verifies.
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("merchant_reference", out var reference)
                || reference.ValueKind != JsonValueKind.String || !reference.TryGetGuid(out id))
                return Reject(null);
        }
        catch (JsonException) { return Reject(null); }

        var payment = await payments.GetAsync(id, ct);
        if (payment == null || !TeyaPaymentService.IsHostedCheckout(payment)) return Reject(id);
        using var scope = PaymentLog.BeginScope(logger, payment);
        var options = payment.GetProviderData<TeyaHostedCheckoutSettings>();
        if (!TeyaWebhookVerifier.Verify(options?.WebhookPublicKey, body, signature.ToString())) return Reject(id);

        WebhookNotification? notification;
        try { notification = JsonSerializer.Deserialize<WebhookNotification>(body, TeyaJson.Options); }
        catch (JsonException) { return Reject(id); }
        if (notification == null) return Reject(id);

        // Let storage errors propagate so Teya retries the delivery.
        return await service.WebhookAsync(payment, notification, ct) == CheckoutResult.Paid ? Ok() : BadRequest();
    }

    IActionResult Reject(Guid? id)
    {
        logger.LogWarning(PaymentLog.Template + " Rejected unverifiable Teya webhook.", null, null, id);
        return BadRequest();
    }

    /// <summary>Only an authenticated lookup can confirm a browser return.</summary>
    [HttpGet("return"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Return([FromQuery] Guid reference, CancellationToken ct)
    {
        var payment = await payments.GetAsync(reference, ct);
        if (payment == null || !TeyaPaymentService.IsHostedCheckout(payment)) return NotFound();
        using var scope = PaymentLog.BeginScope(logger, payment);
        var settings = payment.GetPaymentSettings() ?? throw new InvalidDataException("Missing payment settings.");
        CheckoutResult result;
        try
        {
            result = await service.LookupAsync(payment, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
        {
            logger.LogWarning(PaymentLog.Template + " Teya confirmation unavailable. {Error}",
                payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId, ex.GetType().Name);
            result = CheckoutResult.Pending;
        }

        switch (result)
        {
            case CheckoutResult.Paid:
                return Redirect(QueryHelpers.AddQueryString(settings.SuccessUrl.AbsoluteUri, "reference", reference.ToString()));
            case CheckoutResult.Expired:
                return Redirect(QueryHelpers.AddQueryString(settings.CancelUrl.AbsoluteUri, "paymentError", "expiredPayment"));
            case CheckoutResult.Failed:
                return Redirect(QueryHelpers.AddQueryString(settings.ErrorUrl.AbsoluteUri, "paymentError", "errorPayment"));
            default:
                return Content("Your payment is awaiting confirmation. Refresh this page to check again.", "text/plain");
        }
    }
}
