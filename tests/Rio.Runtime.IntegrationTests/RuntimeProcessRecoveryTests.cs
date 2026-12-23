using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Persistence;
using Rio.Transport.NamedPipes;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class RuntimeProcessRecoveryTests
{
    [Fact]
    public async Task HostStartsAndReportsDegradedHealthWhenOllamaIsUnavailable()
    {
        Assert.True(OperatingSystem.IsWindows(), "This process test exercises the Windows runtime and named pipe.");
        var runtimeDll = FindRuntimeAssembly();
        var testDirectory = Path.Combine(Path.GetTempPath(), $"rio-unavailable-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(testDirectory, "state.db");
        Uri endpoint;
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        {
            reservation.Start();
            endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)reservation.LocalEndpoint).Port}/");
        }

        using var host = StartHost(runtimeDll, databasePath, endpoint);
        try
        {
            await WaitForHealthAsync();
            var health = await SendAsync(Protocol.Health, new { });
            Assert.Equal("degraded", health.Result?.GetProperty("state").GetString());
            Assert.Equal("unavailable", health.Result?.GetProperty("modelProvider").GetString());
            Assert.False(host.HasExited);
        }
        finally
        {
            await KillHostAsync(host);
            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ProcessRestartClassifiesInFlightTaskAndDoesNotResumeIt()
    {
        Assert.True(OperatingSystem.IsWindows(), "This process test exercises the Windows runtime and named pipe.");
        var runtimeDll = FindRuntimeAssembly();

        var testDirectory = Path.Combine(Path.GetTempPath(), $"rio-process-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(testDirectory, "state.db");
        await using var fakeOllama = new BlockingFakeOllama();
        await fakeOllama.StartAsync();
        Process? host = null;

        try
        {
            host = StartHost(runtimeDll, databasePath, fakeOllama.Endpoint);
            await WaitForHealthAsync();
            var submitted = await SendAsync(Protocol.SubmitText,
                new SubmitTextRequest(Guid.NewGuid().ToString("N"), "Process restart recovery test."));
            Assert.Equal("ok", submitted.Status);
            var taskId = submitted.Result!.Value.GetProperty("taskId").GetString()!;

            await fakeOllama.GenerationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var inFlight = await SendAsync(Protocol.GetTask, new GetTaskRequest(taskId));
            Assert.Equal("running", inFlight.Result?.GetProperty("taskState").GetString());

            await KillHostAsync(host);
            host.Dispose();
            host = null;

            host = StartHost(runtimeDll, databasePath, fakeOllama.Endpoint);
            await WaitForHealthAsync();
            var recovered = await SendAsync(Protocol.GetTask, new GetTaskRequest(taskId));
            Assert.Equal("interrupted", recovered.Result?.GetProperty("taskState").GetString());

            await Task.Delay(750);
            Assert.Equal(1, fakeOllama.GenerationRequestCount);
            var stillInterrupted = await SendAsync(Protocol.GetTask, new GetTaskRequest(taskId));
            Assert.Equal("interrupted", stillInterrupted.Result?.GetProperty("taskState").GetString());
        }
        finally
        {
            if (host is not null)
            {
                await KillHostAsync(host);
                host.Dispose();
            }

            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task HostRefusesAVersionOneDatabaseWhenAutoApplyIsDisabled()
    {
        Assert.True(OperatingSystem.IsWindows(), "This process test exercises the Windows runtime.");
        var runtimeDll = FindRuntimeAssembly();
        var testDirectory = Path.Combine(Path.GetTempPath(), $"rio-migration-refusal-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(testDirectory, "state.db");

        try
        {
            Directory.CreateDirectory(testDirectory);
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = SchemaV1.CreateSql + " PRAGMA user_version=1;";
                await command.ExecuteNonQueryAsync();
            }

            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(runtimeDll);
            start.Environment["RIO_DATABASE_PATH"] = databasePath;
            start.Environment["Ollama__Enabled"] = "false";

            using var host = Process.Start(start) ?? throw new InvalidOperationException("Could not start RIO test process.");
            var stdout = host.StandardOutput.ReadToEndAsync();
            var stderr = host.StandardError.ReadToEndAsync();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            _ = await stdout;
            var error = await stderr;

            Assert.Equal(3, host.ExitCode);
            Assert.Contains("migration_required", error, StringComparison.Ordinal);
            Assert.DoesNotContain(databasePath, error, StringComparison.OrdinalIgnoreCase);

            await using var verify = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            await verify.OpenAsync();
            await using var version = verify.CreateCommand();
            version.CommandText = "PRAGMA user_version;";
            Assert.Equal(1L, Convert.ToInt64(await version.ExecuteScalarAsync()));
        }
        finally
        {
            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, recursive: true);
            }
        }
    }

    private static Process StartHost(string runtimeDll, string databasePath, Uri fakeEndpoint)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(runtimeDll);
        start.Environment["RIO_DATABASE_PATH"] = databasePath;
        start.Environment["Ollama__Enabled"] = "true";
        start.Environment["Ollama__Endpoint"] = fakeEndpoint.ToString();
        start.Environment["Ollama__ModelReference"] = "qwen3.5:4b";
        start.Environment["Ollama__MaxContextTokens"] = "512";
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start RIO test process.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static string FindRuntimeAssembly()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runtimeDll = Path.Combine(root, "src", "Rio.Runtime", "bin", configuration, "net10.0", "Rio.Runtime.dll");
        Assert.True(File.Exists(runtimeDll), $"Runtime assembly was not built at {runtimeDll}.");
        return runtimeDll;
    }

    private static async Task WaitForHealthAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        Exception? lastError = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var response = await SendAsync(Protocol.Health, new { });
                if (response.Status == "ok")
                {
                    Assert.Equal("ready", response.Result?.GetProperty("storage").GetString());
                    return;
                }
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("RIO host did not become healthy.", lastError);
    }

    private static Task<IpcResponseEnvelope> SendAsync<T>(string operation, T payload)
    {
        var request = new IpcRequestEnvelope(
            Protocol.Version,
            Guid.NewGuid().ToString("N"),
            operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options),
            DateTimeOffset.UtcNow.AddSeconds(5));
        return new NamedPipeClient().SendAsync(request, CancellationToken.None);
    }

    private static async Task KillHostAsync(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class BlockingFakeOllama : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private Task? _acceptLoop;
        private int _generationRequestCount;

        public Uri Endpoint { get; private set; } = null!;
        public TaskCompletionSource GenerationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int GenerationRequestCount => Volatile.Read(ref _generationRequestCount);

        public Task StartAsync()
        {
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Endpoint = new Uri($"http://127.0.0.1:{endpoint.Port}/");
            _acceptLoop = AcceptLoopAsync(_stop.Token);
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            foreach (var client in _clients)
            {
                client.Dispose();
            }

            if (_acceptLoop is not null)
            {
                try
                {
                    await _acceptLoop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (SocketException)
                {
                }
            }

            _stop.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                _clients.Add(client);
                _ = HandleClientAsync(client, cancellationToken);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            await using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1_024, leaveOpen: true))
            {
                var requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (requestLine is null)
                {
                    return;
                }

                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)))
                {
                }

                if (requestLine.StartsWith("GET /api/tags ", StringComparison.Ordinal))
                {
                    var body = Encoding.UTF8.GetBytes("{\"models\":[]}");
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (requestLine.StartsWith("POST /api/generate ", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _generationRequestCount);
                    GenerationStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
