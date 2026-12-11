using System.Security.Claims;
using HomeManagement.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace HomeManagement.Infrastructure.Api;

public static class LoginEndpoints
{
    public static void MapLogin(this IEndpointRouteBuilder app)
    {
        app.MapPost("api/account/login", async (
            HttpContext context,
            IOptions<AuthOptions> authOptions,
            [FromForm] string username,
            [FromForm] string key,
            [FromForm] bool remember,
            [FromForm] string? returnUrl) =>
        {
            if (ApiKeyAuthenticationHandler.IsKey(key, authOptions.Value.Key))
            {
                var claims = new List<Claim>
                {
                    new(ClaimTypes.Name, username)
                };
                var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
                var principal = new ClaimsPrincipal(identity);
                var props = new AuthenticationProperties
                {
                    IsPersistent = remember
                };
                await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, props);

                return Results.Redirect(NormalizeReturnUrl(returnUrl, context.Request.Host.Host));
            }

            var redirect = $"/Account/Login?error=1&username={Uri.EscapeDataString(username)}"
                           + (string.IsNullOrWhiteSpace(returnUrl) ? "" : $"&returnUrl={Uri.EscapeDataString(returnUrl)}");
            return Results.Redirect(redirect);
        });

        app.MapPost("api/account/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync();
            return Results.Redirect("/");
        });
    }

    private static string NormalizeReturnUrl(string? returnUrl, string requestHost)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return "/";
        }

        // Local path only: "//host" and "/\host" are treated by browsers as another site
        if (returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\"))
        {
            return returnUrl;
        }

        if (Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            // The same host on another port, e.g. Frigate at http://192.168.50.151:8080 after signing in at http://192.168.50.151.
            && uri.Host.Equals(requestHost, StringComparison.OrdinalIgnoreCase))
        {
            return uri.ToString();
        }

        return "/";
    }
}
