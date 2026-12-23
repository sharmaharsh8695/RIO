using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rio.Agent;

/// <summary>
/// Produces stable hashes for plans and steps. Hashes are used for durable plan identity
/// and for binding approvals to exact capability arguments. Raw argument values are not
/// written to the audit trail.
/// </summary>
public static class AgentPlanHashing
{
    public static string HashPlan(AgentPlan plan) =>
        HashString(string.Join("\n", plan.Steps.Select(step => HashStep(step.CapabilityId, step.Arguments))));

    public static string HashStep(string capabilityId, JsonElement arguments) =>
        HashString(capabilityId + "\n" + Canonicalize(arguments));

    public static string HashString(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string Canonicalize(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject()
                             .OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new ArgumentException("Unsupported JSON value.", nameof(element));
        }
    }
}
