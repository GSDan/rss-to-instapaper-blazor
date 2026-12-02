using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using RssToInstapaper.Client;
using RssToInstapaper.Client.Http;
using RssToInstapaper.Client.Provisioning;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);
builder.Services.AddScoped(sp => new HttpClient(
    new AntiforgeryHandler(sp.GetRequiredService<IJSRuntime>(), baseAddress) { InnerHandler = new HttpClientHandler() })
{
    BaseAddress = baseAddress,
});
builder.Services.AddScoped<ProvisioningState>();

await builder.Build().RunAsync();
