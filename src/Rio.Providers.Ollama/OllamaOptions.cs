using System.Net;

namespace Rio.Providers.Ollama;

public sealed class OllamaOptions
{
    public bool Enabled { get; init; }
    public Uri Endpoint { get; init; } = new("http://127.0.0.1:11434/");
    public string ModelReference { get; init; } = "qwen3.5:4b";
    public int MaxContextTokens { get; init; } = 4_096;
    public int HealthTimeoutSeconds { get; init; } = 2;

    public void Validate()
    {
        var loopbackHost = StringComparer.OrdinalIgnoreCase.Equals(Endpoint.Host, "localhost") ||
            IPAddress.TryParse(Endpoint.Host, out var address) && IPAddress.IsLoopback(address);
        if (!Endpoint.IsAbsoluteUri || Endpoint.Scheme != Uri.UriSchemeHttp || !loopbackHost ||
            !string.IsNullOrEmpty(Endpoint.UserInfo) || !string.IsNullOrEmpty(Endpoint.Query) ||
            !string.IsNullOrEmpty(Endpoint.Fragment))
        {
            throw new InvalidOperationException("Ollama endpoint must be a loopback HTTP URL.");
        }

        if (string.IsNullOrWhiteSpace(ModelReference) || ModelReference.Length > 128)
        {
            throw new InvalidOperationException("Ollama model reference is invalid.");
        }

        if (MaxContextTokens is < 512 or > 8_192)
        {
            throw new InvalidOperationException("Ollama context tokens must be between 512 and 8192.");
        }

        if (HealthTimeoutSeconds is < 1 or > 5)
        {
            throw new InvalidOperationException("Ollama health timeout must be between one and five seconds.");
        }
    }
}
