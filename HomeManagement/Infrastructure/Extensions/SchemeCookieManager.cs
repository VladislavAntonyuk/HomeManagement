using Microsoft.AspNetCore.Authentication.Cookies;

namespace HomeManagement.Infrastructure.Extensions;

/// <summary>
/// Keeps separate sign-in cookies for HTTP and HTTPS.
/// </summary>
/// <remarks>
/// The cookie of HTTPS is Secure. A browser neither sends a Secure cookie over HTTP nor lets HTTP replace it,
/// so with one name, after signing in over HTTPS, the same browser could no longer sign in over HTTP.
/// </remarks>
public sealed class SchemeCookieManager : ICookieManager
{
    private readonly ChunkingCookieManager _inner = new();

    public string? GetRequestCookie(HttpContext context, string key) => _inner.GetRequestCookie(context, GetName(context, key));

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
        => _inner.AppendResponseCookie(context, GetName(context, key), value, options);

    public void DeleteCookie(HttpContext context, string key, CookieOptions options)
        => _inner.DeleteCookie(context, GetName(context, key), options);

    private static string GetName(HttpContext context, string key) => context.Request.IsHttps ? $"{key}.Secure" : key;
}
