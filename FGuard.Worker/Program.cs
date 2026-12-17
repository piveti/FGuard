using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

bool enforce = args.Contains("--enforce", StringComparer.OrdinalIgnoreCase);
var builder = Host.CreateApplicationBuilder(args.Where(a => !a.Equals("--enforce", StringComparison.OrdinalIgnoreCase)).ToArray());
#if !OFFLINE_BUILD
builder.Services.AddWindowsService(options => options.ServiceName = "FGuard");
#endif
builder.Services.AddSingleton(new WorkerOptions(enforce));
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<RulePipeWorker>();
await builder.Build().RunAsync();

public sealed record WorkerOptions(bool Enforce);
