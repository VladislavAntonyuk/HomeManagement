using HomeManagement.Infrastructure.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Yarp.ReverseProxy.Model;

namespace HomeManagement.Infrastructure.Extensions;

public static class AuthExtensions
{
    public static void AddAuth(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<AuthOptions>()
            .Bind(builder.Configuration.GetSection("Auth"))
            .Validate(x => !string.IsNullOrEmpty(x.Key) && !string.IsNullOrEmpty(x.McpKey), "Auth:Key and Auth:McpKey are required.")
            .ValidateOnStart();
        var auth = builder.Configuration.GetSection("Auth");

        // Cookie authentication for Blazor UI + API key authentication for MCP
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.LoginPath = "/Account/Login";
                o.LogoutPath = "/Account/Logout";
                o.AccessDeniedPath = "/Account/Login";
                o.SlidingExpiration = true;
                o.ExpireTimeSpan = TimeSpan.FromDays(30);

                // Host-only, so it works on any address of the hub; browsers send it to every port of that host, Frigate's included.
                // Renamed from HomeManagement_Auth, which was set for .home-management.local and would outlive a sign-out here.
                o.Cookie.Name = "HomeManagement.Auth";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.CookieManager = new SchemeCookieManager();

                o.Events.OnRedirectToLogin = context =>
                {
                    // If it is an API request, return 401 Unauthorized instead of redirecting
                    if (context.Request.Path.StartsWithSegments("/api") ||
                        context.Request.Headers.Accept.ToString().Contains("application/json"))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    }

                    // Frigate on its own port of the hub (e.g. http://192.168.50.151:8080): every path there is proxied,
                    // so sign in on the same host without the port and come back. The host-only cookie is sent to every port.
                    if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<RouteModel>() is not null)
                    {
                        var request = context.Request;
                        var returnUrl = $"{request.Scheme}://{request.Host}{request.PathBase}{request.Path}{request.QueryString}";
                        context.Response.Redirect($"{request.Scheme}://{request.Host.Host}/Account/Login?ReturnUrl={Uri.EscapeDataString(returnUrl)}");
                        return Task.CompletedTask;
                    }

                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };
            })
            .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
                ApiAuthenticationDefaults.McpAuthenticationScheme,
                o => (o.Key, o.ClientName) = (auth["McpKey"] ?? string.Empty, "mcp-client"))
            .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
                ApiAuthenticationDefaults.AuthenticationScheme,
                o => o.Key = auth["Key"] ?? string.Empty);

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(ApiAuthenticationDefaults.PolicyName, policy =>
            {
                policy.AuthenticationSchemes.Add(ApiAuthenticationDefaults.AuthenticationScheme);
                policy.AuthenticationSchemes.Add(CookieAuthenticationDefaults.AuthenticationScheme);
                policy.RequireAuthenticatedUser();
            });

            options.AddPolicy(ApiAuthenticationDefaults.McpPolicyName, policy =>
            {
                policy.AuthenticationSchemes.Add(ApiAuthenticationDefaults.McpAuthenticationScheme);
                policy.RequireAuthenticatedUser();
            });
        });

        builder.Services.AddCascadingAuthenticationState();
    }
}