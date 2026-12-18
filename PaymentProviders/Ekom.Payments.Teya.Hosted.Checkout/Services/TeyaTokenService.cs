using Microsoft.Extensions.Caching.Memory;
using System.Net.Http.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

/// <summary>Shares short-lived OAuth tokens across requests for the same store.</summary>
public sealed class TeyaTokenService(IMemoryCache cache) : IDisposable
{
    readonly SemaphoreSlim _refresh = new(1, 1);

    internal async Task<string> GetAsync(HttpClient client, TeyaHostedCheckoutSettings settings,
        string? rejectedToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ClientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ClientSecret);
        var key = (typeof(TeyaTokenService), settings.Domain, settings.StoreId, settings.ClientId);
        if (cache.TryGetValue(key, out string? token) && token != null && token != rejectedToken) return token;

        await _refresh.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(key, out token) && token != null && token != rejectedToken) return token;
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
                ["scope"] = "checkout/sessions/create checkout/sessions/id/get"
            });
            using var response = await client.PostAsync(new Uri($"https://id.{settings.Domain}/oauth/v2/oauth-token"), form, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<AccessTokenResponse>(TeyaJson.Options, ct);
            if (result == null || string.IsNullOrWhiteSpace(result.AccessToken) || result.ExpiresIn <= 0)
                throw new InvalidDataException("Invalid Teya token response.");

            var lifetime = result.ExpiresIn - Math.Min(30, result.ExpiresIn / 10);
            return cache.Set(key, result.AccessToken, TimeSpan.FromSeconds(lifetime));
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Dispose() => _refresh.Dispose();
}
