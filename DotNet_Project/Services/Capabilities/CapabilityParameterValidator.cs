using System.Text.Json;
using DotNet_Project.DTOs;

namespace DotNet_Project.Services.Capabilities;

public interface ICapabilityParameterValidator
{
    CapabilityValidationResult Validate(CapabilityDefinition capability, JsonElement parameters);
}

public class CapabilityParameterValidator : ICapabilityParameterValidator
{
    public CapabilityValidationResult Validate(CapabilityDefinition capability, JsonElement parameters)
    {
        var errors = new List<string>();
        var hasObject = parameters.ValueKind == JsonValueKind.Object;

        if (!hasObject && parameters.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return CapabilityValidationResult.Failure("Parameters must be a JSON object.");
        }

        var definedByName = capability.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        if (hasObject)
        {
            foreach (var prop in parameters.EnumerateObject())
            {
                if (!definedByName.ContainsKey(prop.Name))
                {
                    errors.Add($"Unexpected parameter '{prop.Name}'.");
                }
            }
        }

        foreach (var param in capability.Parameters)
        {
            JsonElement value = default;
            var present = hasObject && TryGetPropertyCaseInsensitive(parameters, param.Name, out value)
                          && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

            if (!present)
            {
                if (param.Required)
                {
                    errors.Add($"Missing required parameter '{param.Name}'.");
                }
                continue;
            }

            ValidateValue(param, value, errors);
        }

        return errors.Count == 0
            ? CapabilityValidationResult.Success()
            : CapabilityValidationResult.Failure(errors);
    }

    private static void ValidateValue(CapabilityParameterDefinition param, JsonElement value, List<string> errors)
    {
        switch (param.Type)
        {
            case CapabilityParameterType.String:
            case CapabilityParameterType.Enum:
                if (value.ValueKind != JsonValueKind.String)
                {
                    errors.Add($"Parameter '{param.Name}' must be a string.");
                    return;
                }
                var str = value.GetString() ?? string.Empty;
                if (param.Required && string.IsNullOrWhiteSpace(str))
                {
                    errors.Add($"Parameter '{param.Name}' cannot be empty.");
                }
                if (param.MaxLength.HasValue && str.Length > param.MaxLength.Value)
                {
                    errors.Add($"Parameter '{param.Name}' exceeds max length {param.MaxLength.Value}.");
                }
                if (param.Type == CapabilityParameterType.Enum &&
                    param.AllowedValues.Count > 0 &&
                    !param.AllowedValues.Contains(str, StringComparer.OrdinalIgnoreCase))
                {
                    errors.Add($"Parameter '{param.Name}' must be one of: {string.Join(", ", param.AllowedValues)}.");
                }
                break;

            case CapabilityParameterType.Integer:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var num))
                {
                    errors.Add($"Parameter '{param.Name}' must be an integer.");
                    return;
                }
                if (param.MinValue.HasValue && num < param.MinValue.Value)
                {
                    errors.Add($"Parameter '{param.Name}' must be >= {param.MinValue.Value}.");
                }
                if (param.MaxValue.HasValue && num > param.MaxValue.Value)
                {
                    errors.Add($"Parameter '{param.Name}' must be <= {param.MaxValue.Value}.");
                }
                break;

            case CapabilityParameterType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    errors.Add($"Parameter '{param.Name}' must be a boolean.");
                }
                break;
        }
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
