using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using YALA.Client.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthenticationStateDeserialization();
builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});
builder.Services.AddScoped<ApiClient>();
builder.Services.AddScoped<ClientState>();
builder.Services.AddScoped<OfflineQueue>();
builder.Services.AddScoped<OfflineSyncService>();
builder.Services.AddScoped<OfflineSnapshotCache>();
builder.Services.AddScoped<UpdateMonitor>();

var host = builder.Build();
using var monitor = DotNetObjectReference.Create(host.Services.GetRequiredService<UpdateMonitor>());
try
{
    await host.Services.GetRequiredService<IJSRuntime>().InvokeVoidAsync("yalaUpdates.watch", monitor);
}
catch (JSException)
{
    // An offline shell may not have cached the update script. Keep the list usable.
}
await host.RunAsync();
