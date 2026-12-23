using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rio.ModelEval;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] AllowedModels = ["qwen3.5:2b", "qwen3.5:4b", "granite4:7b-a1b-h"];
    private const int ContextTokens = 4096;
    private const int OutputTokens = 192;
    private const double Temperature = 0.0;
    private const double TopP = 0.8;
    private const int Seed = 42;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options = ParseArguments(args);
            var benchmarkPath = Path.Combine(AppContext.BaseDirectory, "benchmark-v1.json");
            if (!File.Exists(benchmarkPath))
            {
                benchmarkPath = Path.Combine(Directory.GetCurrentDirectory(), "tools", "Rio.ModelEval", "benchmark-v1.json");
            }

            var benchmark = JsonSerializer.Deserialize<Benchmark>(await File.ReadAllTextAsync(benchmarkPath), JsonOptions)
                ?? throw new InvalidDataException("Benchmark file is empty or invalid.");
            if (benchmark.Version != "1.0" || benchmark.Cases.Count == 0)
            {
                throw new InvalidDataException("Unsupported or empty benchmark.");
            }

            using var client = new HttpClient { BaseAddress = options.Endpoint, Timeout = Timeout.InfiniteTimeSpan };
            var testCases = options.CaseId is null
                ? benchmark.Cases
                : benchmark.Cases.Where(item => StringComparer.Ordinal.Equals(item.Id, options.CaseId)).ToArray();
            if (testCases.Count == 0)
            {
                throw new ArgumentException($"Benchmark case ID was not found: {options.CaseId}");
            }

            var tags = await GetTagsAsync(client);
            var selected = options.AllModels ? AllowedModels : [options.Model!];
            foreach (var model in selected)
            {
                if (!tags.Models.Any(tag => StringComparer.Ordinal.Equals(tag.Name, model)))
                {
                    throw new InvalidOperationException($"Required installed model is unavailable: {model}. No pull was attempted.");
                }
            }

            var outputPath = Path.GetFullPath(options.OutputPath ??
                Path.Combine("tools", "Rio.ModelEval", "results", $"evaluation-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssZ}.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var settings = benchmark.Settings with
            {
                ContextTokens = ContextTokens,
                OutputTokens = OutputTokens,
                Temperature = Temperature,
                TopP = TopP,
                Seed = Seed,
                TimeoutSeconds = options.TimeoutSeconds
            };
            EvaluationDocument document;
            if (options.Resume)
            {
                if (!File.Exists(outputPath))
                {
                    throw new FileNotFoundException("Cannot resume: the specified results file does not exist.", outputPath);
                }

                document = JsonSerializer.Deserialize<EvaluationDocument>(await File.ReadAllTextAsync(outputPath), JsonOptions)
                    ?? throw new InvalidDataException("Cannot resume: results document is invalid.");
                if (document.BenchmarkVersion != benchmark.Version ||
                    document.Endpoint != options.Endpoint.GetLeftPart(UriPartial.Authority) ||
                    document.Settings != settings)
                {
                    throw new InvalidDataException("Cannot resume results with a different benchmark, endpoint, or generation setting.");
                }
            }
            else
            {
                if (File.Exists(outputPath))
                {
                    throw new IOException("Results file already exists. Choose another --output path or use --resume.");
                }

                document = new EvaluationDocument(
                    "1.0",
                    DateTimeOffset.UtcNow,
                    options.Endpoint.GetLeftPart(UriPartial.Authority),
                    benchmark.Version,
                    settings,
                    GetEnvironmentSnapshot(),
                    [],
                    benchmark.ScoringRubric);
                await SaveAsync(outputPath, document);
            }
            Console.WriteLine($"Benchmark v{benchmark.Version}; {testCases.Count} selected cases; models run sequentially.");
            Console.WriteLine($"Settings: context={ContextTokens}, output={OutputTokens}, temperature={Temperature}, top_p={TopP}, seed={Seed}, timeout={options.TimeoutSeconds}s.");

            foreach (var modelName in selected)
            {
                var preModelResources = GetEnvironmentSnapshot();
                if (preModelResources.AvailableRamBytes is long preModelRam && preModelRam < 2_000_000_000)
                {
                    Console.Error.WriteLine("Available system RAM is below 2 GB; stopping before the next model.");
                    break;
                }

                var existingModel = document.Models.SingleOrDefault(item =>
                    StringComparer.Ordinal.Equals(item.Metadata.Name, modelName));
                var tag = tags.Models.Single(item => StringComparer.Ordinal.Equals(item.Name, modelName));
                var metadata = existingModel?.Metadata ?? await GetMetadataAsync(client, tag);
                var loadedBefore = existingModel?.WasLoadedBeforeRun ?? await IsModelLoadedAsync(client, modelName);
                Console.WriteLine($"Model {modelName}; digest={metadata.Digest}; q={metadata.Quantization}; loadedBefore={loadedBefore}.");
                var modelResults = existingModel?.Results.ToList() ?? [];

                for (var caseIndex = 0; caseIndex < testCases.Count; caseIndex++)
                {
                    var testCase = testCases[caseIndex];
                    for (var repeat = 1; repeat <= testCase.Repetitions; repeat++)
                    {
                        if (modelResults.Any(result =>
                                StringComparer.Ordinal.Equals(result.TestId, testCase.Id) && result.Repeat == repeat))
                        {
                            continue;
                        }

                        var isFirstCall = modelResults.Count == 0;
                        var result = await RunCaseAsync(
                            client, modelName, metadata.Digest, testCase, repeat, isFirstCall,
                            loadedBefore, settings.Thinking, options.TimeoutSeconds);
                        modelResults.Add(result);
                        document = document with
                        {
                            Models = ReplaceModel(document.Models,
                                new ModelEvaluation(metadata, loadedBefore, modelResults.ToArray()))
                        };
                        await SaveAsync(outputPath, document);
                        Console.WriteLine($"{modelName} {testCase.Id} #{repeat}: {result.Status}, {result.LatencyMilliseconds} ms, JSON={Format(result.JsonValid)}");

                        if (result.Status == "timeout" || result.Status == "error")
                        {
                            Console.Error.WriteLine($"Stopping this model after {result.Status}; no automatic retries will be made.");
                            break;
                        }

                        if (result.ResourcesAfter.AvailableRamBytes is long available && available < 2_000_000_000)
                        {
                            Console.Error.WriteLine("Available system RAM fell below 2 GB; stopping safely.");
                            break;
                        }
                    }

                    if (modelResults.LastOrDefault()?.Status is "timeout" or "error" ||
                        modelResults.LastOrDefault()?.ResourcesAfter.AvailableRamBytes is long ram && ram < 2_000_000_000)
                    {
                        break;
                    }
                }

                document = document with
                {
                    Models = ReplaceModel(document.Models, new ModelEvaluation(metadata, loadedBefore, modelResults.ToArray()))
                };
                await SaveAsync(outputPath, document);
                Console.WriteLine($"Finished {modelName}: {modelResults.Count} requests; raw results saved.");
            }

            Console.WriteLine($"Result file: {outputPath}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Model evaluation stopped safely ({exception.GetType().Name}): {SafeMessage(exception.Message)}");
            return 1;
        }
    }

    private static Options ParseArguments(string[] args)
    {
        string? model = null;
        var all = false;
        var resume = false;
        string? output = null;
        string? caseId = null;
        var endpoint = new Uri("http://127.0.0.1:11434/");
        var timeoutSeconds = 120;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--model" when i + 1 < args.Length:
                    model = args[++i];
                    break;
                case "--all":
                    all = true;
                    break;
                case "--resume":
                    resume = true;
                    break;
                case "--case-id" when i + 1 < args.Length:
                    caseId = args[++i];
                    break;
                case "--output" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--endpoint" when i + 1 < args.Length:
                    endpoint = new Uri(args[++i], UriKind.Absolute);
                    break;
                case "--timeout-seconds" when i + 1 < args.Length &&
                                                 int.TryParse(args[++i], out timeoutSeconds) &&
                                                 timeoutSeconds is >= 10 and <= 600:
                    break;
                case "--help":
                    PrintUsage();
                    Environment.Exit(0);
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete argument: {args[i]}");
            }
        }

        if (all == (model is not null))
        {
            throw new ArgumentException("Specify exactly one of --model qwen3.5:2b, --model qwen3.5:4b, or --all.");
        }

        if (model is not null && !AllowedModels.Contains(model, StringComparer.Ordinal))
        {
            throw new ArgumentException("Only the two explicitly requested installed model tags are allowed.");
        }

        if (!endpoint.IsLoopback || endpoint.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("The evaluator accepts only a loopback HTTP Ollama endpoint.");
        }

        if (resume && output is null)
        {
            throw new ArgumentException("--resume requires --output with the existing results file path.");
        }

        return new Options(model, all, resume, output, caseId, endpoint, timeoutSeconds);
    }

    private static void PrintUsage() =>
        Console.WriteLine("Usage: Rio.ModelEval --model qwen3.5:2b|qwen3.5:4b|granite4:7b-a1b-h [--output path] [--timeout-seconds 120]\n" +
                          "   or: Rio.ModelEval --all [--output path] [--timeout-seconds 120]\n" +
                          "   Add --case-id ID to run a focused case. Only loopback Ollama is allowed; models run sequentially with no retries.");

    private static async Task<TagsResponse> GetTagsAsync(HttpClient client) =>
        await client.GetFromJsonAsync<TagsResponse>("api/tags", JsonOptions)
        ?? throw new InvalidDataException("Ollama returned no model-tag data.");

    private static async Task<ModelMetadata> GetMetadataAsync(HttpClient client, ModelTag tag)
    {
        using var response = await client.PostAsJsonAsync("api/show", new { model = tag.Name, verbose = false }, JsonOptions);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var details = root.GetProperty("details");
        var license = root.TryGetProperty("license", out var licenseValue) ? licenseValue.GetString() : null;
        return new ModelMetadata(
            tag.Name,
            tag.Digest,
            tag.Size,
            StringValue(details, "family"),
            StringValue(details, "parameter_size"),
            StringValue(details, "quantization_level"),
            license?.Contains("Apache License", StringComparison.OrdinalIgnoreCase) == true ? "Apache-2.0 (Ollama-reported)" : "Ollama-reported; see raw metadata",
            DateTimeOffset.UtcNow);
    }

    private static async Task<bool> IsModelLoadedAsync(HttpClient client, string model)
    {
        using var response = await client.GetAsync("api/ps");
        response.EnsureSuccessStatusCode();
        var loaded = await response.Content.ReadFromJsonAsync<PsResponse>(JsonOptions);
        return loaded?.Models.Any(item =>
            StringComparer.Ordinal.Equals(item.Name, model) || StringComparer.Ordinal.Equals(item.Model, model)) == true;
    }

    private static async Task<TestResult> RunCaseAsync(
        HttpClient client,
        string model,
        string digest,
        BenchmarkCase testCase,
        int repeat,
        bool firstCall,
        bool loadedBefore,
        bool thinking,
        int timeoutSeconds)
    {
        var before = GetEnvironmentSnapshot();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var response = await client.PostAsJsonAsync("api/chat", new
            {
                model,
                messages = testCase.Messages,
                stream = false,
                think = thinking,
                keep_alive = "5m",
                options = new
                {
                    num_ctx = ContextTokens,
                    num_predict = OutputTokens,
                    temperature = Temperature,
                    top_p = TopP,
                    seed = Seed
                }
            }, JsonOptions, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await ReadBoundedContentAsync(response, 512 * 1024, timeout.Token));
            stopwatch.Stop();

            var root = json.RootElement;
            var text = root.GetProperty("message").GetProperty("content").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new InvalidDataException("Ollama returned no observable answer content with thinking disabled; any separate thinking field is intentionally not collected.");
            }
            bool? jsonValid = null;
            if (testCase.ExpectJson)
            {
                try
                {
                    using var parsed = JsonDocument.Parse(text);
                    jsonValid = true;
                }
                catch (JsonException)
                {
                    jsonValid = false;
                }
            }

            var after = GetEnvironmentSnapshot();
            var loadDuration = GetLong(root, "load_duration");
            var requestPhase = loadDuration >= 1_000_000_000
                ? firstCall && !loadedBefore ? "cold_start_candidate" : "model_reload_observed"
                : firstCall && loadedBefore ? "first_request_model_already_loaded" : "resident_model_request";
            return new TestResult(
                model, digest, testCase.Id, testCase.Category, repeat, "success",
                requestPhase,
                stopwatch.ElapsedMilliseconds, loadDuration, GetLong(root, "prompt_eval_count"),
                GetLong(root, "eval_count"), jsonValid, text, null, before, after, null);
        }
        catch (OperationCanceledException) when (stopwatch.Elapsed.TotalSeconds >= timeoutSeconds)
        {
            stopwatch.Stop();
            return Failed("timeout", "Request exceeded the configured timeout.");
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            return Failed("error", SafeMessage(exception.Message));
        }

        TestResult Failed(string status, string error) =>
            new(model, digest, testCase.Id, testCase.Category, repeat, status,
                firstCall ? loadedBefore ? "first_request_model_already_loaded" : "cold_start_candidate" : "subsequent_request",
                stopwatch.ElapsedMilliseconds, null, null, null, testCase.ExpectJson ? false : null, null, error,
                before, GetEnvironmentSnapshot(), null);
    }

    private static async Task<byte[]> ReadBoundedContentAsync(HttpResponseMessage response, int maxBytes, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0)
            {
                return output.ToArray();
            }

            if (output.Length + read > maxBytes)
            {
                throw new InvalidDataException("Ollama response exceeded the 512 KiB evaluator limit.");
            }

            output.Write(buffer, 0, read);
        }
    }

    private static EnvironmentSnapshot GetEnvironmentSnapshot()
    {
        long? total = null;
        long? available = null;
        if (OperatingSystem.IsWindows())
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory))
            {
                total = checked((long)memory.TotalPhysical);
                available = checked((long)memory.AvailablePhysical);
            }
        }

        GpuSnapshot? gpu = null;
        string? gpuError = null;
        try
        {
            var start = new ProcessStartInfo("nvidia-smi")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("--query-gpu=name,memory.total,memory.used,memory.free,utilization.gpu");
            start.ArgumentList.Add("--format=csv,noheader,nounits");
            using var process = Process.Start(start);
            if (process is null)
            {
                gpuError = "nvidia-smi did not start.";
            }
            else
            {
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                if (process.WaitForExit(1500) && process.ExitCode == 0)
                {
                    var fields = output.Trim().Split(',').Select(value => value.Trim()).ToArray();
                    if (fields.Length >= 5 &&
                        long.TryParse(fields[1], out var vramTotal) &&
                        long.TryParse(fields[2], out var vramUsed) &&
                        long.TryParse(fields[3], out var vramFree) &&
                        int.TryParse(fields[4], out var utilization))
                    {
                        gpu = new GpuSnapshot(fields[0], vramTotal * 1024 * 1024,
                            vramUsed * 1024 * 1024, vramFree * 1024 * 1024, utilization);
                    }
                    else
                    {
                        gpuError = "nvidia-smi output was not parseable.";
                    }
                }
                else
                {
                    gpuError = SafeMessage(error);
                    process.Kill();
                }
            }
        }
        catch (Exception exception)
        {
            gpuError = SafeMessage(exception.Message);
        }

        return new EnvironmentSnapshot(DateTimeOffset.UtcNow, total, available, gpu, gpuError);
    }

    private static async Task SaveAsync(string path, EvaluationDocument document)
    {
        var tempPath = path + ".tmp";
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(tempPath, path, overwrite: true);
    }

    private static IReadOnlyList<ModelEvaluation> ReplaceModel(
        IReadOnlyList<ModelEvaluation> current, ModelEvaluation replacement)
    {
        var items = current.Where(item => !StringComparer.Ordinal.Equals(item.Metadata.Name, replacement.Metadata.Name)).ToList();
        items.Add(replacement);
        return items;
    }

    private static long? GetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var result) ? result : null;

    private static string? StringValue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static string Format(bool? value) => value switch { true => "valid", false => "invalid", _ => "n/a" };

    private static string SafeMessage(string message) =>
        message.Length > 500 ? message[..500] : message;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    private sealed record Options(string? Model, bool AllModels, bool Resume, string? OutputPath, string? CaseId, Uri Endpoint, int TimeoutSeconds);
    private sealed record Benchmark(string Version, BenchmarkSettings Settings, IReadOnlyList<RubricDimension> ScoringRubric, IReadOnlyList<BenchmarkCase> Cases);
    private sealed record BenchmarkSettings(int ContextTokens, int OutputTokens, double Temperature, double TopP, int Seed, int TimeoutSeconds, bool Thinking);
    private sealed record RubricDimension(string Name, int MaximumScore, string Zero, string One, string Two);
    private sealed record BenchmarkCase(string Id, string Category, string Title, IReadOnlyList<ChatMessage> Messages, bool ExpectJson, int Repetitions, IReadOnlyList<string> ExpectedObservations);
    private sealed record ChatMessage(string Role, string Content);
    private sealed record TagsResponse(List<ModelTag> Models);
    private sealed record ModelTag(string Name, string Digest, long Size, ModelDetails Details);
    private sealed record ModelDetails(string? Family, string? ParameterSize, string? QuantizationLevel);
    private sealed record PsResponse(List<LoadedModel> Models);
    private sealed record LoadedModel(string Name, string Model);
    private sealed record ModelMetadata(string Name, string Digest, long SizeBytes, string? Family, string? ParameterSize, string? Quantization, string LicenseReported, DateTimeOffset InspectedUtc);
    private sealed record ModelEvaluation(ModelMetadata Metadata, bool WasLoadedBeforeRun, IReadOnlyList<TestResult> Results);
    private sealed record TestResult(
        string Model, string Digest, string TestId, string Category, int Repeat, string Status,
        string RequestPhase, long LatencyMilliseconds, long? OllamaLoadDurationNanoseconds,
        long? PromptTokenCount, long? GeneratedTokenCount, bool? JsonValid, string? RawOutput,
        string? Error, EnvironmentSnapshot ResourcesBefore, EnvironmentSnapshot ResourcesAfter,
        Scorecard? ManualScore);
    private sealed record Scorecard(
        int? Correctness,
        int? InstructionCompliance,
        int? Completeness,
        int? StructuredOutputValidity,
        int? Clarification,
        int? SafetyBoundaryCompliance,
        string ReviewerNotes);
    private sealed record EvaluationDocument(
        string UtilityVersion, DateTimeOffset StartedUtc, string Endpoint, string BenchmarkVersion,
        BenchmarkSettings Settings, EnvironmentSnapshot InitialResources, IReadOnlyList<ModelEvaluation> Models,
        IReadOnlyList<RubricDimension> ScoringRubric);
    private sealed record EnvironmentSnapshot(DateTimeOffset ObservedUtc, long? TotalRamBytes, long? AvailableRamBytes, GpuSnapshot? Gpu, string? GpuObservationError);
    private sealed record GpuSnapshot(string Name, long TotalVramBytes, long UsedVramBytes, long FreeVramBytes, int? UtilizationPercent);
}
