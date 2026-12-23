using System.Text.Json;
using Rio.Contracts;
using Rio.Transport.NamedPipes;

const string usage = """
RIO developer diagnostic client
  rio health
  rio submit <text> [--submission-id <id>]
  rio get <task-id>
  rio cancel <task-id>
""";

if (args.Length == 0)
{
    Console.Error.WriteLine(usage);
    return 2;
}

try
{
    var operation = args[0] switch
    {
        "health" => (Protocol.Health, new { }),
        "submit" => BuildSubmit(args),
        "get" when args.Length == 2 => (Protocol.GetTask, (object)new GetTaskRequest(args[1])),
        "cancel" when args.Length == 2 => (Protocol.CancelTask, (object)new CancelTaskRequest(args[1])),
        _ => throw new ArgumentException("Operation arguments are invalid.")
    };

    var request = new IpcRequestEnvelope(
        Protocol.Version,
        Guid.NewGuid().ToString("N"),
        operation.Item1,
        JsonSerializer.SerializeToElement(operation.Item2, ContractJson.Options),
        DateTimeOffset.UtcNow.AddSeconds(5));

    var response = await new NamedPipeClient().SendAsync(request, CancellationToken.None);
    if (response.Status != "ok")
    {
        Console.Error.WriteLine($"{response.Error?.Code ?? "internal_error"}: {response.Error?.Message ?? "Runtime request failed."}");
        return 1;
    }

    if (args[0] == "submit")
    {
        var submit = response.Result!.Value.Deserialize<SubmitTextResult>(ContractJson.Options)!;
        Console.WriteLine($"taskId: {submit.TaskId}");
        Console.WriteLine($"state: {submit.TaskState}");
        Console.WriteLine($"submissionId: {((SubmitTextRequest)operation.Item2).ClientSubmissionId}");
    }
    else
    {
        Console.WriteLine(response.Result?.ToString());
    }

    return 0;
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine($"invalid_request: {exception.Message}");
    Console.Error.WriteLine(usage);
    return 2;
}
catch (InvalidDataException exception)
{
    Console.Error.WriteLine($"protocol_error: {exception.Message}");
    return 4;
}
catch (IOException exception)
{
    Console.Error.WriteLine($"runtime_unavailable: {exception.Message}");
    return 3;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"request_failed: {exception.GetType().Name}");
    return 1;
}

static (string, object) BuildSubmit(string[] args)
{
    if (args.Length < 2)
    {
        throw new ArgumentException("Submit requires text.");
    }

    string? submissionId = null;
    var textEnd = args.Length;
    if (args.Length >= 4 && args[^2] == "--submission-id")
    {
        submissionId = args[^1];
        textEnd -= 2;
    }

    var text = string.Join(' ', args.Skip(1).Take(textEnd - 1));
    if (string.IsNullOrWhiteSpace(text))
    {
        throw new ArgumentException("Submit text must not be empty.");
    }

    submissionId ??= Guid.NewGuid().ToString("N");
    return (Protocol.SubmitText, (object)new SubmitTextRequest(submissionId, text));
}
