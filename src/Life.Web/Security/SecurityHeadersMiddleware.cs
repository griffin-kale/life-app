using System.Security.Cryptography;

namespace Life.Web.Security;

/// <summary>One nonce per request. Pages read it for the few script files the browser requires.</summary>
public sealed class CspNonce
{
    // Base64url, so the value needs no escaping in HTML attributes.
    public string Value { get; } = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(18));
}

/// <summary>
/// Security headers on every response. Pages get a CSP with a nonce and no unsafe-inline,
/// everything else gets default-src 'none'. Nothing loads from other servers.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context, CspNonce nonce)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nonce);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            var isPage = context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true;
            headers.ContentSecurityPolicy = isPage
                ? $"default-src 'none'; style-src 'self'; img-src 'self'; media-src 'self'; font-src 'self'; script-src 'nonce-{nonce.Value}'; connect-src 'self'; manifest-src 'self'; worker-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'"
                : "default-src 'none'; frame-ancestors 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            // The camera only on the food page, for the barcode. Everywhere else it stays off.
            var camera = isPage && string.Equals(context.Request.Path.Value, "/food", StringComparison.OrdinalIgnoreCase) ? "(self)" : "()";
            headers["Permissions-Policy"] = $"camera={camera}, microphone=(), geolocation=(), payment=(), usb=(), publickey-credentials-get=(self), publickey-credentials-create=(self)";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers.StrictTransportSecurity = "max-age=63072000; includeSubDomains";
            headers.XFrameOptions = "DENY";
            if (isPage)
            {
                headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}
