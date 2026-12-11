using System.Net;
using System.Net.Sockets;

namespace BreakingB.Database;

/// <summary>
/// The relay db-connect.sh starts in the cluster (DB-09): it listens on the pod's own loopback address, which only
/// kubectl port-forward reaches, and passes each connection's bytes to PostgreSQL unchanged. TLS runs end to end
/// between the person's client and the server (SEC-14); the relay holds no credentials and reads nothing.
/// </summary>
public static class Tunnel
{
    /// <summary>Relays every connection to <paramref name="listen"/> to the server until stopped.</summary>
    public static async Task RunAsync(IPEndPoint listen, string host, int port, Action<IPEndPoint>? listening, CancellationToken stop)
    {
        using var listener = new TcpListener(listen);
        listener.Start();
        listening?.Invoke((IPEndPoint)listener.LocalEndpoint);
        var relays = new List<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop);
                relays.Add(RelayAsync(client, host, port, stop));
                relays.RemoveAll(t => t.IsCompleted);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }

        await Task.WhenAll(relays);
    }

    private static async Task RelayAsync(TcpClient client, string host, int port, CancellationToken stop)
    {
        using (client)
        using (var server = new TcpClient())
        {
            try
            {
                await server.ConnectAsync(host, port, stop);
                using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var inbound = client.GetStream();
                var outbound = server.GetStream();
                // Whichever side closes first ends both directions.
                await Task.WhenAny(inbound.CopyToAsync(outbound, done.Token), outbound.CopyToAsync(inbound, done.Token));
                await done.CancelAsync();
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            {
                // A refused or dropped connection ends this relay only; the person's client reports it.
            }
        }
    }
}
