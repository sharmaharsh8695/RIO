using Rio.Contracts;
using Rio.Core;
using Xunit;

namespace Rio.Core.Tests;

public sealed class ReasoningServiceTests
{
    [Fact]
    public async Task InvalidOutputGetsOnlyOneRepairAttempt()
    {
        var fake = new FakeProvider(
            ModelGeneration.Success("{}"),
            ModelGeneration.Success("{}"),
            ModelGeneration.Success("""{"schemaVersion":1,"kind":"clarification","summary":"Need detail","questions":["Which one?"]}"""));
        var service = new ReasoningService(fake, "test-model");
        var result = await service.ProposeAsync("Please plan this.", "request", DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None);
        Assert.Null(result.Response);
        Assert.Equal("model_output_invalid", result.Error?.Code);
        Assert.Equal(2, fake.CallCount);
    }

    [Fact]
    public async Task ProviderUnavailableIsNotRetried()
    {
        var fake = new FakeProvider(ModelGeneration.Failure("provider_unavailable", "Unavailable.", true));
        var service = new ReasoningService(fake, "test-model");
        var result = await service.ProposeAsync("Please plan this.", "request", DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None);
        Assert.Equal("provider_unavailable", result.Error?.Code);
        Assert.Equal(1, fake.CallCount);
    }

    [Fact]
    public async Task SerializedRequestExpansionIsBoundedBeforeProviderCall()
    {
        var fake = new FakeProvider(ModelGeneration.Success("{}"));
        var service = new ReasoningService(fake, "test-model");
        var result = await service.ProposeAsync(new string('"', 6_000), "request",
            DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None);
        Assert.Equal("request_too_large", result.Error?.Code);
        Assert.Equal(0, fake.CallCount);
    }

    [Fact]
    public async Task CancellationDoesNotTriggerFormatRepairRetry()
    {
        var fake = new FakeProvider(ModelGeneration.Success("{}"));
        var service = new ReasoningService(fake, "test-model");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ProposeAsync(
            "Please plan this.", "request", DateTimeOffset.UtcNow.AddMinutes(1), cancellation.Token));
        Assert.Equal(0, fake.CallCount);
    }

    private sealed class FakeProvider(params ModelGeneration[] responses) : IModelProvider
    {
        public int CallCount { get; private set; }
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Unavailable));

        public Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responses[Math.Min(CallCount++, responses.Length - 1)]);
        }
    }
}
