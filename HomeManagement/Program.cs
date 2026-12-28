using HomeManagement.Components;
using HomeManagement.Cameras;
using HomeManagement.Application.Workflows;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Extensions.Apps;
using MudBlazor.Services;
using HomeManagement.Infrastructure;
using HomeManagement.Infrastructure.Api;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Extensions;
using HomeManagement.Infrastructure.Mcp;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddDatabase();

builder.AddLocalizationSupport();
builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.AddAuth();
builder.AddServiceBus();
builder.AddSenders();

builder.AddDevices();
builder.AddInternetWatchdog();
builder.AddLiveCamera();
builder.AddWorkflow();
builder.AddTerminal();

builder.Services.AddHttpClient();

builder.Services.AddMcpServer(options => options.ServerInstructions = McpServerInstructions.Text)
    .WithHttpTransport()
    .AddAuthorizationFilters()
    .WithTools<HomeManagementMcpTools>()
    .WithTools<DeviceHistoryMcpTools>()
    .WithResources<HomeManagementMcpResources>()
    .WithMcpApps();

var app = builder.Build();

app.MapDefaultEndpoints();

await using (var dbContext = await app.Services.GetRequiredService<IDbContextFactory<HomeManagementDbContext>>().CreateDbContextAsync())
{
    await dbContext.Database.MigrateAsync();
}

await app.Services.GetRequiredService<WorkflowRunHistoryService>().MarkInterruptedAsync();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// No redirect to HTTPS and no HSTS: the hub's certificate comes from the home's own authority,
// so the app, MCP clients and browsers that do not trust it keep using HTTP.
app.UseRequestLocalization();

app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery();
app.UseWebSockets();

app.UseCameras();
app.MapStaticAssets();
app.MapLogin();
app.MapCertificateAuthority();
app.MapCultureEndpoint();
app.MapHomeApi();
app.MapTerminal();

app.MapMcp("/mcp")
    .RequireAuthorization(ApiAuthenticationDefaults.McpPolicyName)
    .WithMetadata(new SkipStatusCodePagesAttribute());
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .WithBrowserOptions(options => options.AddAutoPause())
    .RequireHost(AppHosts.GetUiHosts(builder.Configuration));

app.MapReverseProxy();

await app.RunAsync();