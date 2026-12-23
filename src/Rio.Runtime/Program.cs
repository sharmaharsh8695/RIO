using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rio.Contracts;
using Rio.Core;
using Rio.Experience;
using Rio.Memory;
using Rio.Persistence;
using Rio.Providers.Ollama;
using Rio.Runtime;
using Rio.Transport.NamedPipes;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("RIO Phase 1 runtime is supported on Windows only.");
    return 2;
}

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    builder.Logging.ClearProviders();
    builder.Logging.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    });

    var ollamaOptions = new OllamaOptions
    {
        Enabled = builder.Configuration.GetValue<bool>("Ollama:Enabled"),
        Endpoint = new Uri(builder.Configuration["Ollama:Endpoint"] ?? "http://127.0.0.1:11434/"),
        ModelReference = builder.Configuration["Ollama:ModelReference"] ?? "qwen3.5:4b",
        MaxContextTokens = builder.Configuration.GetValue("Ollama:MaxContextTokens", 4096),
        HealthTimeoutSeconds = builder.Configuration.GetValue("Ollama:HealthTimeoutSeconds", 2)
    };
    ollamaOptions.Validate();
    var databasePath = builder.Configuration["RIO_DATABASE_PATH"] ?? AppDataDatabasePath.GetDefault();
    var backupDirectory = builder.Configuration["Backup:Directory"];
    if (!string.IsNullOrWhiteSpace(backupDirectory))
    {
        backupDirectory = Environment.ExpandEnvironmentVariables(backupDirectory);
    }

    var database = new SqliteDatabase(new SqliteDatabaseOptions
    {
        DatabasePath = databasePath,
        AutoApplyMigrations = builder.Configuration.GetValue<bool>("Migration:AutoApply"),
        BackupDirectory = backupDirectory
    });

    var memoryExportRoot = builder.Configuration["Memory:ExportRoot"];
    if (!string.IsNullOrWhiteSpace(memoryExportRoot))
    {
        memoryExportRoot = Environment.ExpandEnvironmentVariables(memoryExportRoot);
    }
    else
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        memoryExportRoot = string.IsNullOrWhiteSpace(localAppData)
            ? null
            : Path.Combine(localAppData, "RIO", "exports");
    }

    var memoryOptions = new MemoryOptions
    {
        Enabled = builder.Configuration.GetValue<bool>("Memory:Enabled"),
        ExportRoot = memoryExportRoot,
        MaxExportItems = builder.Configuration.GetValue("Memory:MaxExportItems", 500)
    };
    builder.Services.AddSingleton(ollamaOptions);
    builder.Services.AddSingleton(database);
    builder.Services.AddSingleton(memoryOptions);
    builder.Services.AddSingleton<IClock>(SystemClock.Instance);
    builder.Services.AddSingleton<IIdGenerator>(GuidIdGenerator.Instance);
    builder.Services.AddSingleton<IMemoryStore, SqliteMemoryStore>();
    builder.Services.AddSingleton<ITaskRepository, SqliteTaskRepository>();
    builder.Services.AddRioExperience(builder.Configuration);
    builder.Services.AddSingleton<HttpClient>(services =>
    {
        var options = services.GetRequiredService<OllamaOptions>();
        var client = new HttpClient();
        client.BaseAddress = options.Endpoint;
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    });
    builder.Services.AddSingleton<IModelProvider>(services =>
        new OllamaModelProvider(services.GetRequiredService<HttpClient>(),
            services.GetRequiredService<OllamaOptions>()));

    var agent = builder.Services.AddRioAgent(builder.Configuration, ollamaOptions);

    builder.Services.AddSingleton<IRioRequestHandler, RuntimeRequestHandler>();
    builder.Services.AddHostedService<SingleInstanceService>();
    builder.Services.AddHostedService<RuntimeInitializationService>();
    if (agent.IsEnabled)
    {
        builder.Services.AddHostedService<AgentTaskWorker>();
    }
    else
    {
        builder.Services.AddHostedService<TaskWorker>();
    }

    builder.Services.AddHostedService<NamedPipeServer>();

    using var host = builder.Build();
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        lifetime.StopApplication();
    };
    await host.RunAsync();
    return 0;
}
catch (MigrationRequiredException)
{
    Console.Error.WriteLine("RIO runtime could not start safely (migration_required).");
    return 3;
}
catch (UnsupportedDatabaseVersionException)
{
    Console.Error.WriteLine("RIO runtime could not start safely (database_version_unsupported).");
    return 3;
}
catch (UnversionedDatabaseException)
{
    Console.Error.WriteLine("RIO runtime could not start safely (database_unversioned).");
    return 3;
}
catch (DatabaseMigrationFailedException)
{
    Console.Error.WriteLine("RIO runtime could not start safely (migration_failed).");
    return 3;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"RIO runtime could not start safely ({exception.GetType().Name}).");
    return 1;
}
