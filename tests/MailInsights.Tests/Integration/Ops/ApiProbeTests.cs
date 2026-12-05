using FluentAssertions;
using MailInsights.Ops;
using MailInsights.Tests.Support;

namespace MailInsights.Tests.Integration.Ops;

[Trait("Category", "Integration")]
public sealed class ApiProbeTests
{
    [Fact]
    public async Task Nothing_listening_means_stopped()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        (await ApiProbe.IsRunningAsync($"http://127.0.0.1:{port}", CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task An_api_that_does_not_answer_in_time_counts_as_running()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        // Accepts the connection but never answers: a busy or hung API must not be mistaken for a stopped one.
        (await ApiProbe.IsRunningAsync($"http://127.0.0.1:{port}", CancellationToken.None, TimeSpan.FromMilliseconds(300))).Should().BeTrue();
    }

    [Fact]
    public async Task A_running_api_is_detected()
    {
        using var factory = new ApiFactory();
        factory.UseKestrel(0);
        factory.StartServer();
        var address = factory.ClientOptions.BaseAddress;

        (await ApiProbe.IsRunningAsync(address.ToString(), CancellationToken.None)).Should().BeTrue();
    }
}
