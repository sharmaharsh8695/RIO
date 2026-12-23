using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rio.Agent;

/// <summary>
/// Strict, deterministic argument validation. Unknown fields are rejected, required fields
/// must be present, and only the scalar shapes declared by the descriptor are accepted.
/// A model cannot smuggle an "approved" or "authorized" field through this check.
/// </summary>
public static class CapabilityArgumentValidator
{
    private static readonly Regex StepIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    public static bool IsValidStepId(string value, int maxLength) =>
        value.Length <= maxLength && StepIdPattern.IsMatch(value);

    public static bool TryValidate(
        CapabilityDescriptor descriptor,
        JsonElement arguments,
        AgentPlanLimits limits,
        out string error)
    {
        error = "Capability arguments were invalid.";
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Capability arguments must be a JSON object.";
            return false;
        }

        var raw = arguments.GetRawText();
        if (System.Text.Encoding.UTF8.GetByteCount(raw) > limits.MaxArgumentsBytes)
        {
            error = "Capability arguments exceeded the configured byte limit.";
            return false;
        }

        var declared = descriptor.Arguments.ToDictionary(argument => argument.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (!declared.ContainsKey(property.Name))
            {
                error = $"Argument '{property.Name}' is not supported by capability '{descriptor.Id}'.";
                return false;
            }

            if (!seen.Add(property.Name))
            {
                error = $"Argument '{property.Name}' appeared more than once.";
                return false;
            }
        }

        foreach (var argument in descriptor.Arguments)
        {
            if (!arguments.TryGetProperty(argument.Name, out var value))
            {
                if (argument.Required)
                {
                    error = $"Required argument '{argument.Name}' is missing.";
                    return false;
                }

                continue;
            }

            if (!TryValidateValue(argument, value, out error))
            {
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateValue(CapabilityArgument argument, JsonElement value, out string error)
    {
        error = $"Argument '{argument.Name}' was invalid.";
        switch (argument.Kind)
        {
            case CapabilityValueKind.String:
                if (value.ValueKind != JsonValueKind.String)
                {
                    error = $"Argument '{argument.Name}' must be a string.";
                    return false;
                }

                var text = value.GetString() ?? string.Empty;
                if (text.Length > argument.MaxLength)
                {
                    error = $"Argument '{argument.Name}' exceeded its length limit.";
                    return false;
                }

                if (argument.Pattern is not null &&
                    !Regex.IsMatch(text, argument.Pattern, RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(100)))
                {
                    error = $"Argument '{argument.Name}' did not match the required pattern.";
                    return false;
                }

                if (argument.AllowedValues is not null &&
                    !argument.AllowedValues.Contains(text, StringComparer.Ordinal))
                {
                    error = $"Argument '{argument.Name}' was not an allowed value.";
                    return false;
                }

                error = string.Empty;
                return true;
            case CapabilityValueKind.Integer:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out _))
                {
                    error = $"Argument '{argument.Name}' must be an integer.";
                    return false;
                }

                error = string.Empty;
                return true;
            case CapabilityValueKind.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = $"Argument '{argument.Name}' must be a boolean.";
                    return false;
                }

                error = string.Empty;
                return true;
            default:
                error = $"Argument '{argument.Name}' had an unsupported type.";
                return false;
        }
    }
}
