using System.Security.Cryptography;

namespace Ekom.Payments.Teya.Hosted.Checkout;

static class TeyaWebhookVerifier
{
    internal static RSA ReadKey(string pem)
    {
        if (!PemEncoding.TryFind(pem, out var fields) ||
            pem[fields.Label] is not ("PUBLIC KEY" or "RSA PUBLIC KEY"))
            throw new ArgumentException("Expected an RSA public key in PEM format.", nameof(pem));

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    internal static bool Verify(string? pem, byte[] body, string signature)
    {
        if (string.IsNullOrWhiteSpace(pem) || string.IsNullOrWhiteSpace(signature)) return false;
        try
        {
            using var key = ReadKey(pem);
            return key.VerifyData(body, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }
}
