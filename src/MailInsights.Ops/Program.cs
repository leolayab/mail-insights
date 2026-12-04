using MailInsights.Ops;

var options = OpsOptions.FromEnvironment(Environment.GetEnvironmentVariable);
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

var commands = new OpsCommands(
    options,
    Console.Out,
    Console.Error,
    ct => options.ApiUrl is { } url ? ApiProbe.IsRunningAsync(url, ct) : Task.FromResult(false),
    TimeProvider.System);
return await commands.RunAsync(args, cancel.Token);
