using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using RssToInstapaper.Client;
using RssToInstapaper.Client.Auth;
using RssToInstapaper.Client.Http;
using RssToInstapaper.Client.Provisioning;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);

// API client pipeline: anti-forgery header → 401 detection → browser fetch.
builder.Services.AddSingleton<AuthSession>();
builder.Services.AddScoped(sp => new HttpClient(
    new AntiforgeryHandler(sp.GetRequiredService<IJSRuntime>(), baseAddress)
    {
        InnerHandler = new SessionExpiryHandler(sp.GetRequiredService<AuthSession>())
        {
            InnerHandler = new HttpClientHandler(),
        },
    })
{
    BaseAddress = baseAddress,
});

builder.Services.AddMudServices();
builder.Services.AddScoped<ProvisioningState>();
builder.Services.AddScoped<RssToInstapaper.Client.Feeds.ToastService>();
builder.Services.AddSingleton(_ => new RssToInstapaper.Client.Feeds.RelativeTimeClock());
builder.Services.AddHostedService(sp => sp.GetRequiredService<RssToInstapaper.Client.Feeds.RelativeTimeClock>());

builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<ApiAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<ApiAuthenticationStateProvider>());

await builder.Build().RunAsync();
