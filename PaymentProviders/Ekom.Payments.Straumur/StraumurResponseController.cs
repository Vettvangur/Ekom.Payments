using Ekom.Payments.Providers;
using LinqToDB;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Net;

namespace Ekom.Payments.Straumur;

/// <summary>
/// Receives a callback from Straumur when customer completes payment.
/// Changes order status and optionally runs a custom callback provided by the application consuming this library.
/// </summary>
[Route("ekom/payments/[controller]")]
[ApiController]
public class StraumurResponseController : ControllerBase
{
    readonly ILogger _logger;
    readonly PaymentsConfiguration _settings;
    readonly IOrderService _orderService;
    readonly IDatabaseFactory _dbFac;
    readonly IMailService _mailSvc;
    readonly IConfiguration? _configuration;

    /// <summary>
    /// ctor
    /// </summary>
    public StraumurResponseController(
        ILogger<StraumurResponseController> logger,
        PaymentsConfiguration settings,
        IOrderService orderService,
        IDatabaseFactory dbFac,
        IMailService mailSvc,
        IConfiguration? configuration = null)
    {
        _logger = logger;
        _settings = settings;
        _orderService = orderService;
        _dbFac = dbFac;
        _mailSvc = mailSvc;
        _configuration = configuration;
    }

    /// <summary>
    /// Receives a callback from Straumur when customer completes payment.
    /// Changes order status and optionally runs a custom callback provided by the application consuming this library.
    /// </summary>
    /// <param name="straumurResp">Straumur querystring parameters</param>
    [ApiExplorerSettings(IgnoreApi = true)]
    [HttpGet, HttpPost]
    [Route("")]
    public async Task<IActionResult> Post([FromBody]Response straumurResp)
    {
        _logger.LogInformation("Straumur Payment Response - Start");

        if (straumurResp != null && ModelState.IsValid)
        {
            OrderStatus? order = null;
            try
            {
                _logger.LogDebug("Straumur Payment Response - ModelState.IsValid");

                if (!Guid.TryParse(straumurResp.MerchantReference, out var orderId))
                {
                    if (straumurResp.MerchantReference == null)
                    {
                        _logger.LogWarning("Straumur Payment Response - MerchantReference is null");
                        return BadRequest();
                    }

                    var merchantRefParts = straumurResp.MerchantReference.Split(';');
                    var rawGuid = merchantRefParts.LastOrDefault();

                    if (!Guid.TryParse(rawGuid, out Guid newOrderId))
                    {
                        return BadRequest();
                    }

                    orderId = newOrderId;
                }

                if (!string.Equals(straumurResp.Success, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return Ok("Payment not Valid");
                }

                _logger.LogInformation("Straumur Payment Response - OrderID: " + orderId);

                order = await _orderService.GetAsync(orderId);
                if (order == null)
                {
                    _logger.LogWarning("Straumur Payment Response - Unable to find order {OrderId}", orderId);

                    return NotFound();
                }

                if (order.UniqueId != orderId
                || !PaymentRowGuard.BelongsTo(order, Payment._ppNodeName))
                {
                    _logger.LogWarning("Straumur Payment Response - Order {OrderId} is not a Straumur payment", orderId);

                    return NotFound();
                }

                var paymentSettings = JsonConvert.DeserializeObject<PaymentSettings>(order.EkomPaymentSettingsData);
                var straumurSettings = JsonConvert.DeserializeObject<StraumurSettings>(order.EkomPaymentProviderData);

                if (paymentSettings == null
                || straumurSettings == null
                || string.IsNullOrWhiteSpace(straumurSettings.HmacKey))
                {
                    _logger.LogError(
                        "Straumur Payment Response - Order {OrderId} has no Straumur HMAC key, unable to verify",
                        orderId);

                    await Events.OnErrorAsync(this, new ErrorEventArgs
                    {
                        OrderStatus = order,
                    });

                    return StatusCode(500);
                }

                bool isRecurringPayment = straumurSettings.RecurringProcessingModel == RecurringProccessingModel.Subscription || straumurSettings.RecurringProcessingModel == RecurringProccessingModel.CardOnFile;

                if (isRecurringPayment && straumurResp.AdditionalData.EventType == PaymentEvent.Authorization)
                {
                    _logger.LogInformation("Straumur Payment Response - Payment Authorizated");
                    return Ok("Payment Authorizated");
                }

                if (HasValidSignature(order, paymentSettings, straumurSettings, straumurResp))
                {
                    _logger.LogInformation("Straumur Payment Response - DigitalSignatureResponse Verified");

                    if (straumurResp.AdditionalData.EventType == PaymentEvent.Refund)
                        return await RecordRefundAsync(order, paymentSettings.Currency, straumurResp).ConfigureAwait(false);

                    if (straumurResp.AdditionalData.EventType is not (PaymentEvent.Authorization or PaymentEvent.Capture or PaymentEvent.Tokenization))
                        return Ok();

                    Payments.Events.EnsureCheckoutCompletionHandler();

                    // Claim payment acceptance atomically across concurrent callback requests.
                    // Paid remains the one-time notification marker, not a completion receipt.
                    bool firstDelivery;
                    using (var db = _dbFac.GetDatabase())
                    {
                        await using var transaction = await db.BeginTransactionAsync().ConfigureAwait(false);
                        firstDelivery = await db.OrderStatus.Where(x => x.UniqueId == order.UniqueId && !x.Paid)
                            .Set(x => x.Paid, true).UpdateAsync().ConfigureAwait(false) == 1;
                        if (firstDelivery)
                        {
                            await db.InsertOrReplaceAsync(new PaymentData
                            {
                                Id = order.UniqueId,
                                Date = DateTime.Now,
                                CardNumber = straumurResp.AdditionalData.CardNumber,
                                CustomData = JsonConvert.SerializeObject(straumurResp),
                                Amount = order.Amount.ToString(),
                            }).ConfigureAwait(false);
                        }
                        await transaction.CommitAsync().ConfigureAwait(false);
                    }
                    order.Paid = true;

                    var success = new SuccessEventArgs { OrderStatus = order, CompletionHandledSeparately = true };
                    try
                    {
                        if (firstDelivery)
                            await Events.OnSuccessAsync(this, success).ConfigureAwait(false);
                    }
                    catch (Exception notificationFailure)
                    {
                        // Notification delivery must not prevent completion of an accepted payment.
                        try
                        {
                            await Payments.Events.OnCheckoutCompletionAsync(this, success).ConfigureAwait(false);
                        }
                        catch (Exception completionFailure)
                        {
                            throw new AggregateException("Payment notification and checkout completion both failed.", notificationFailure, completionFailure);
                        }
                        throw;
                    }
                    // Repeated deliveries invoke only this guarded completion path.
                    await Payments.Events.OnCheckoutCompletionAsync(this, success).ConfigureAwait(false);

                    _logger.LogInformation("Straumur Payment Response - SUCCESS - Order ID: {OrderId}", order.UniqueId);

                    return Ok();
                }
                else
                {
                    _logger.LogInformation($"Straumur Payment Response - Verification Error - Order ID: {order.UniqueId}");

                    await Events.OnErrorAsync(this, new ErrorEventArgs
                    {
                        OrderStatus = order,
                    });

                    return StatusCode(500);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Straumur Payment Response - Failed. " + straumurResp.MerchantReference);
                await Events.OnErrorAsync(this, new ErrorEventArgs
                {
                    Exception = ex,
                    OrderStatus = order,
                });

                if (_settings.SendEmailAlerts)
                {
                    await _mailSvc.SendAsync(new System.Net.Mail.MailMessage
                    {
                        Subject = "Straumur Payment Response - Failed. " + straumurResp.MerchantReference,
                        Body = $"<p>Straumur Payment Response - Failed</p><pre>{WebUtility.HtmlEncode(HttpContext.Request.GetDisplayUrl() + "\n" + ex)}</pre>",
                        IsBodyHtml = true,
                    });
                }

                throw;
            }
        }

        _logger.LogDebug(JsonConvert.SerializeObject(ModelState));

        return BadRequest();
    }

    async Task<IActionResult> RecordRefundAsync(OrderStatus order, string currency, Response response)
    {
        if (!order.Paid || StraumurRefund.TryCreate(response, currency) is not { } refund)
        {
            _logger.LogWarning("Straumur Payment Response - Ignored refund for unpaid order or invalid refund details. Order ID: {OrderId}", order.UniqueId);
            return Ok();
        }

        if (await refund.TryRecordAsync(_dbFac, order.UniqueId).ConfigureAwait(false))
            return Ok();

        _logger.LogError("Straumur Payment Response - Missing payment details for refund. Order ID: {OrderId}", order.UniqueId);
        return StatusCode(500);
    }

    bool HasValidSignature(OrderStatus order, PaymentSettings settings, StraumurSettings stored, Response response)
    {
        if (MatchesSignature(response, stored.HmacKey))
            return true;

        // BelongsTo also admits unstamped 0.2 rows. Only stamped Straumur payments may use a rotated key.
        if (_configuration == null || !PaymentRowGuard.TryGetProvider(order, out var provider)
            || !string.Equals(provider, Payment._ppNodeName, StringComparison.OrdinalIgnoreCase))
            return false;

        var alias = string.IsNullOrEmpty(settings.ConfigurationKey) ? Payment._ppNodeName : settings.ConfigurationKey;
        var section = _configuration.GetSection($"Ekom:Payments:{alias}");
        var terminal = section["terminalIdentifier"] ?? section["terminalIdenitifer"];
        if (!string.IsNullOrEmpty(terminal) && !string.Equals(terminal, stored.TerminalIdentifier, StringComparison.Ordinal))
            return false;

        var key = section["hmacKey"];
        return !string.Equals(key, stored.HmacKey, StringComparison.OrdinalIgnoreCase) && MatchesSignature(response, key);
    }

    static bool MatchesSignature(Response response, string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length % 2 != 0 || !key.All(Uri.IsHexDigit))
            return false;

        var expected = StraumurResponseHelper.GetHmacSignature(key, response);
        return PaymentRowGuard.SignatureEquals(response.HmacSignature, expected, ignoreCase: false);
    }
}
