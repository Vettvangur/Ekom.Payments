using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Communicates with the Teya checkout API.</summary>
public sealed class TeyaApiClient(IHttpClientFactory clients, TeyaTokenService tokens)
{
    internal Task<CreatedSession> CreateAsync(TeyaHostedCheckoutSettings settings, CheckoutSessionRequest request, CancellationToken ct)
        => SendAsync<CreatedSession>(settings, request, null, ct);

    internal Task<PaymentResponse> LookupAsync(TeyaHostedCheckoutSettings settings, Guid sessionId, CancellationToken ct)
        => SendAsync<PaymentResponse>(settings, null, sessionId, ct);

    async Task<T> SendAsync<T>(TeyaHostedCheckoutSettings settings, CheckoutSessionRequest? sale, Guid? sessionId,
        CancellationToken ct) where T : class
    {
        using var client = clients.CreateClient(Payment._ppNodeName);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Ekom-Teya-Hosted-Checkout/1.1");
        var token = await tokens.GetAsync(client, settings, null, ct);
        var url = new Uri($"https://api.{settings.Domain}/v2/checkout/sessions" + (sale == null ? $"/{sessionId}" : ""));
        var body = sale == null ? null : JsonSerializer.SerializeToUtf8Bytes(sale, TeyaJson.Options);
        var refreshed = false;
        var retried = false;
        while (true)
        {
            using var request = new HttpRequestMessage(sale == null ? HttpMethod.Get : HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (sale != null)
            {
                request.Headers.Add("Idempotency-Key", sale.MerchantReference.ToString());
                request.Content = new ByteArrayContent(body!);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, ct);
            }
            catch (Exception ex) when (!retried && !ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
            {
                retried = true;
                continue;
            }

            using (response)
            {
                if (!refreshed && response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    refreshed = true;
                    token = await tokens.GetAsync(client, settings, token, ct);
                    continue;
                }
                if (!retried && (int)response.StatusCode >= 500)
                {
                    retried = true;
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(TeyaJson.Options, ct)
                    ?? throw new InvalidDataException("Empty Teya response.");
            }
        }
    }
}
