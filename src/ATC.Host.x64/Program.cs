using System.Runtime.Versioning;
using ATC.Host.Common;
using ATC.Host.Common.Adapters;
using ATC.Sdk.Adapters;

[assembly: SupportedOSPlatform("windows10.0.19041.0")]

var factory = AtcPluginRegistry.CreateDynamicFactory(typeof(Program).Assembly, _ => new SimulatedDemoAdapter());

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var runner = new HostWorkerRunner(factory);
return await runner.RunAsync(args, cts.Token);

internal partial class Program { }
