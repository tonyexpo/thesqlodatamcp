using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

namespace TheSqlODataMcp.Web.Hosting.Pages;

/// <summary>
/// Minimal server-rendered pages for the approval screen and the backoffice (no script, one inline stylesheet).
/// Every dynamic value goes through <see cref="Html"/>, which HTML-encodes, so pages never concatenate raw input.
/// Responses carry a strict content security policy and cannot be framed or cached.
/// </summary>
public static class HtmlPage
{
    private const string Stylesheet =
        "body{font:16px/1.5 system-ui,sans-serif;max-width:46rem;margin:2rem auto;padding:0 1rem;color:#1b1f2a;background:#f6f7fb}"
        + "main{background:#fff;border:1px solid #d9dce8;border-radius:12px;padding:1.5rem 1.75rem}"
        + "h1{font-size:1.4rem;margin-top:0}h2{font-size:1.1rem}code{background:#eef0f7;padding:.1rem .35rem;border-radius:4px}"
        + "label{display:block;margin:.75rem 0 .25rem;font-weight:600}input[type=text],input[type=password],input[type=file],textarea,select{width:100%;padding:.55rem;border:1px solid #b9bfd3;border-radius:6px;box-sizing:border-box;font:inherit}"
        + "button{padding:.55rem 1rem;border-radius:6px;border:1px solid #3b4bd8;background:#3b4bd8;color:#fff;font:inherit;cursor:pointer}"
        + "button.secondary{background:#fff;color:#3b4bd8}button.danger{background:#b3261e;border-color:#b3261e}"
        + "table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.4rem .5rem;border-bottom:1px solid #e3e6f0;vertical-align:top}"
        + ".error{color:#b3261e;font-weight:600}.notice{background:#eef6ee;border:1px solid #bcd9bc;padding:.6rem .8rem;border-radius:6px}"
        + ".secret{font-family:ui-monospace,monospace;word-break:break-all;background:#fff8e1;border:1px solid #f0d58a;padding:.6rem;border-radius:6px}"
        + "nav a{margin-right:1rem}form.inline{display:inline}.muted{color:#5a6178}";

    private static readonly string StyleHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Stylesheet)));

    private static readonly string PolicyWithoutFormAction =
        $"default-src 'none'; style-src 'sha256-{StyleHash}'; base-uri 'none'; frame-ancestors 'none'";

    /// <summary>The content security policy for every page: no script, no external resource, no framing, forms post only to this origin.</summary>
    public static string ContentSecurityPolicy { get; } = PolicyWithoutFormAction + "; form-action 'self'";

    /// <summary>
    /// The consent page posts to this origin, which answers with a redirect to the client's own redirect address. Browsers
    /// that check redirects against <c>form-action</c> need that one origin as well, and nothing else.
    /// </summary>
    public static string ContentSecurityPolicyForRedirect(string? redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0
            && AsciiAuthority(uri) is { } authority
            ? PolicyWithoutFormAction + "; form-action 'self' " + authority
            : ContentSecurityPolicy;

    /// <summary>
    /// Kestrel refuses non-ASCII response-header values. The authority is rendered from the IDN (punycode) host and
    /// accepted only when ASCII and header-safe; otherwise the conservative policy without a redirect origin is used.
    /// </summary>
    private static string? AsciiAuthority(Uri uri)
    {
        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost + "]" : uri.IdnHost;
        var authority = uri.Scheme + "://" + host
            + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return authority.All(static character => character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')
                or ':' or '/' or '.' or '-' or '[' or ']' or '_' or '~' or '%')
            ? authority
            : null;
    }

    /// <summary>HTML-encodes any value, including null.</summary>
    public static string Html(object? value) =>
        HtmlEncoder.Default.Encode(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);

    public static string Render(string title, string bodyHtml) =>
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">"
        + "<meta name=\"robots\" content=\"noindex,nofollow\"><title>" + Html(title) + "</title><style>" + Stylesheet + "</style></head><body><main>"
        + bodyHtml + "</main></body></html>";

    public static IResult Page(string title, string bodyHtml, int statusCode = StatusCodes.Status200OK, string? contentSecurityPolicy = null) =>
        new HtmlResult(Render(title, bodyHtml), statusCode, contentSecurityPolicy);

    /// <summary>Applies the security headers every sensitive response carries.</summary>
    public static void ApplySecurityHeaders(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.CacheControl = "no-store";
        response.Headers.Pragma = "no-cache";
        response.Headers["Content-Security-Policy"] = ContentSecurityPolicy;
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private sealed class HtmlResult(string html, int statusCode, string? contentSecurityPolicy) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            ApplySecurityHeaders(httpContext.Response);
            if (contentSecurityPolicy is not null)
            {
                httpContext.Response.Headers["Content-Security-Policy"] = contentSecurityPolicy;
            }

            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            await httpContext.Response.WriteAsync(html, httpContext.RequestAborted).ConfigureAwait(false);
        }
    }
}
