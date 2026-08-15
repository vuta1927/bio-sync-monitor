using System.Text;

namespace BioQueueMonitor.Web.Auth;

/// <summary>
/// Parses an `Authorization: Basic &lt;base64(user:pass)&gt;` header value. Malformed headers
/// (missing scheme, invalid base64, missing separator) are treated as "no credentials supplied"
/// rather than throwing, so the caller can fall back to a generic 401 challenge.
/// </summary>
internal static class BasicAuthHeaderParser
{
    private const string SchemePrefix = "Basic ";

    public static bool TryParse(string? headerValue, out string username, out string password)
    {
        username = string.Empty;
        password = string.Empty;

        if (string.IsNullOrEmpty(headerValue) ||
            !headerValue.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var encoded = headerValue[SchemePrefix.Length..].Trim();
        byte[] decodedBytes;
        try
        {
            decodedBytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(decodedBytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        var separatorIndex = decoded.IndexOf(':');
        if (separatorIndex < 0)
        {
            return false;
        }

        username = decoded[..separatorIndex];
        password = decoded[(separatorIndex + 1)..];
        return true;
    }
}
