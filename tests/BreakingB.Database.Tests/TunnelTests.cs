using System.Net;
using System.Net.Sockets;
using Dapper;
using Npgsql;
using Xunit;

namespace BreakingB.Database.Tests;

/// <summary>db-connect.sh's relay (DB-09): loopback only, bytes unchanged, many connections, stops cleanly.</summary>
[Trait("Req", "DB-09")]
public sealed class TunnelTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_client_reaches_PostgreSQL_through_the_relay_and_the_relay_stops_when_asked()
    {
        await using var database = await TestDatabase.CreateAsync();
        var target = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var bound = new TaskCompletionSource<IPEndPoint>();
        var relay = Tunnel.RunAsync(new IPEndPoint(IPAddress.Loopback, 0), target.Host!, target.Port, at => bound.SetResult(at), stop.Token);
        var at = await bound.Task.WaitAsync(Cancel);

        Assert.True(IPAddress.IsLoopback(at.Address));
        var through = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Host = at.Address.ToString(), Port = at.Port, Pooling = false };
        for (var i = 0; i < 3; i++)
        {
            await using var connection = new NpgsqlConnection(through.ConnectionString);
            await connection.OpenAsync(Cancel);
            Assert.Equal(41, await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT 41", cancellationToken: Cancel)));
        }

        await stop.CancelAsync();
        await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        using var refused = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => refused.ConnectAsync(at, Cancel).AsTask());
    }

    [Fact]
    public async Task A_server_that_refuses_ends_only_that_connection()
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var deadPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var bound = new TaskCompletionSource<IPEndPoint>();
        var relay = Tunnel.RunAsync(new IPEndPoint(IPAddress.Loopback, 0), "127.0.0.1", deadPort, at => bound.SetResult(at), stop.Token);
        var at = await bound.Task.WaitAsync(Cancel);

        for (var i = 0; i < 2; i++)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(at, Cancel);
            var read = await client.GetStream().ReadAsync(new byte[1], Cancel);
            Assert.Equal(0, read);
        }

        Assert.False(relay.IsCompleted);
        await stop.CancelAsync();
        await relay.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
    }
}
