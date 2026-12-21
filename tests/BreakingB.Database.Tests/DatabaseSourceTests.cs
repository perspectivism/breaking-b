using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dapper;
using Xunit;

namespace BreakingB.Database.Tests;

/// <summary>How each unit signs in to the database (IAM-08, LOC-03, SEC-14).</summary>
[Trait("Req", "LOC-03")]
public sealed class DatabaseSourceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bb-db-source-").FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_password_file_is_refused_in_production()
    {
        var file = Path.Combine(_directory, "password");
        File.WriteAllText(file, "local");
        var e = Assert.Throws<InvalidOperationException>(() => DatabaseSource.Create("Host=127.0.0.1;Username=app", Settings(DatabaseSource.PasswordFile, file), production: true));
        Assert.Contains("Production", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "", true)]
    [InlineData("Production", null, true)]
    [InlineData("Development", null, false)]
    [InlineData(null, "Development", false)]
    [InlineData("Production", "Development", true)]
    [InlineData("Development", "Production", false)]
    public void Production_is_read_as_the_web_host_reads_it(string? web, string? dotnet, bool production) =>
        Assert.Equal(production, DatabaseSource.IsProduction(name => name switch
        {
            "ASPNETCORE_ENVIRONMENT" => web,
            "DOTNET_ENVIRONMENT" => dotnet,
            _ => null,
        }));

    [Theory]
    [InlineData("PasswordFile", "Host=127.0.0.1;Username=app", null, "Database:PasswordFile")]
    [InlineData("PasswordFile", "Host=127.0.0.1;Username=app;Password=inline", "file", "holds a password")]
    [InlineData("Entra", "Host=127.0.0.1;Username=api;SSL Mode=Require", null, "VerifyFull")]
    [InlineData("Keys", "Host=127.0.0.1;Username=app", null, "Database:Authentication")]
    [Trait("Req", "SEC-14")]
    public void A_setting_that_cannot_work_stops_the_unit(string mode, string connectionString, string? file, string expected)
    {
        var e = Assert.Throws<InvalidOperationException>(() =>
            DatabaseSource.Create(connectionString, Settings(mode, file is null ? null : Path.Combine(_directory, file)), production: false));
        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "IAM-08")]
    public void Entra_sign_in_needs_a_workload_identity()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is { Length: > 0 }, "A workload identity is present.");
        var e = Assert.Throws<InvalidOperationException>(() =>
            DatabaseSource.Create("Host=example.postgres.database.azure.com;Username=api;SSL Mode=VerifyFull", Settings(DatabaseSource.Entra, null), production: true));
        Assert.Contains("AZURE_FEDERATED_TOKEN_FILE", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_password_comes_from_the_file_and_is_read_again_after_a_reset()
    {
        var file = Path.Combine(_directory, "password");
        await File.WriteAllTextAsync(file, "first-generated\n", Cancel);
        using var server = new PasswordServer();
        await using var source = DatabaseSource.Create(
            $"Host=127.0.0.1;Port={server.Port};Username=app;Database=breakingb;SSL Mode=Disable;Pooling=false;Timeout=5",
            Settings(DatabaseSource.PasswordFile, file),
            production: false);

        await Assert.ThrowsAnyAsync<Exception>(async () => await source.OpenConnectionAsync(Cancel));
        await File.WriteAllTextAsync(file, "second-generated", Cancel);
        await Assert.ThrowsAnyAsync<Exception>(async () => await source.OpenConnectionAsync(Cancel));

        // Npgsql may try a refused connection more than once; each try sends the file's current password.
        Assert.Equal(["first-generated", "second-generated"], server.Passwords.Distinct());
    }

    [Fact]
    [Trait("Req", "DB-05")]
    [Trait("Req", "SCL-12")]
    public async Task Migrations_run_through_a_data_source_of_the_charts_pool_size()
    {
        // The migration Job's pool in the Helm chart: the lock holds one connection while the scripts run on another.
        var values = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "deploy", "helm", "breaking-b", "values.yaml"), Cancel);
        var pool = int.Parse(System.Text.RegularExpressions.Regex.Match(values, @"^    migrate: (\d+)$", System.Text.RegularExpressions.RegexOptions.Multiline).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        await using var database = await TestDatabase.CreateAsync();
        await using var source = DatabaseSource.Create(
            $"{database.ConnectionString};Maximum Pool Size={pool};Timeout=5", Settings(null, null), production: true);
        await Migrator.MigrateAsync(source, TimeSpan.FromMinutes(1), Cancel);
        await using var connection = await source.OpenConnectionAsync(Cancel);
        Assert.Equal(Migrator.EmbeddedScripts.Count, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM schemaversions"));
    }

    [Theory]
    [InlineData(null, "Host=127.0.0.1;Username=app")]
    [InlineData(null, "Host=127.0.0.1;Username=app;GSS Encryption Mode=Prefer")]
    [InlineData("PasswordFile", "Host=127.0.0.1;Username=app")]
    public void No_unit_tries_Kerberos_encryption(string? mode, string connectionString)
    {
        // Neither database signs in with Kerberos; trying it only prints an error about a library the image leaves out.
        var file = Path.Combine(_directory, "password");
        File.WriteAllText(file, "local");
        using var source = DatabaseSource.Create(connectionString, Settings(mode, file), production: false);
        Assert.Equal(Npgsql.GssEncryptionMode.Disable, new Npgsql.NpgsqlConnectionStringBuilder(source.ConnectionString).GssEncryptionMode);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static Func<string, string?> Settings(string? mode, string? file) => key => key switch
    {
        "Database:Authentication" => mode,
        "Database:PasswordFile" => file,
        _ => null,
    };

    /// <summary>
    /// A listener that speaks just enough of the PostgreSQL protocol to ask for a clear-text password, records it and
    /// hangs up (postgresql.org/docs/current/protocol-flow.html), so a test sees exactly what the client sent.
    /// </summary>
    private sealed class PasswordServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _passwords = [];
        private readonly Task _loop;

        public PasswordServer()
        {
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public IReadOnlyList<string> Passwords
        {
            get
            {
                lock (_passwords)
                {
                    return [.. _passwords];
                }
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The listener was stopped under the accept.
            }
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    var stream = client.GetStream();

                    // The startup message: a length, then the rest. No SSL request comes with SSL Mode=Disable.
                    var length = BinaryPrimitives.ReadInt32BigEndian(await ReadAsync(stream, 4));
                    await ReadAsync(stream, length - 4);

                    // AuthenticationCleartextPassword: 'R', length 8, code 3.
                    await stream.WriteAsync(new byte[] { (byte)'R', 0, 0, 0, 8, 0, 0, 0, 3 });

                    // PasswordMessage: 'p', length, the password ending in a zero byte.
                    await ReadAsync(stream, 1);
                    var size = BinaryPrimitives.ReadInt32BigEndian(await ReadAsync(stream, 4));
                    var password = await ReadAsync(stream, size - 4);
                    lock (_passwords)
                    {
                        _passwords.Add(Encoding.UTF8.GetString(password, 0, password.Length - 1));
                    }
                }
            }
        }

        private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            await stream.ReadExactlyAsync(buffer);
            return buffer;
        }
    }
}
