using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using ZXSpectrum48K.Web;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
await builder.Build().RunAsync();
