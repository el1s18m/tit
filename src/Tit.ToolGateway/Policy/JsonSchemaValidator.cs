using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tit.ToolGateway.Policy;

/// <summary>
/// A deliberately small JSON-Schema evaluator: object properties, primitive types,
/// enum, numeric bounds, required and <c>additionalProperties:false</c>.
/// It is the single gate for model-supplied tool arguments (L2).
/// </summary>
public static class JsonSchemaValidator
{
    public static IReadOnlyList<string> Validate(JsonNode? schema, JsonElement args)
    {
        var errors = new List<string>();
        ValidateNode(schema, args, "$", errors);
        return errors;
    }

    private static void ValidateNode(JsonNode? schema, JsonElement value, string path, List<string> errors)
    {
        if (schema is not JsonObject obj)
            return;

        if (obj["type"]?.GetValue<string>() is { } type && !MatchesType(type, value))
        {
            errors.Add($"{path}: expected {type}");
            return;
        }

        if (obj["enum"] is JsonArray allowed)
        {
            var raw = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            if (!allowed.Any(a => string.Equals(a?.ToString(), raw?.Trim('"'), StringComparison.Ordinal)))
                errors.Add($"{path}: value is not one of the allowed enum values");
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            var number = value.GetDecimal();
            if (obj["minimum"]?.GetValue<decimal>() is { } min && number < min)
                errors.Add($"{path}: below minimum {min}");
            if (obj["maximum"]?.GetValue<decimal>() is { } max && number > max)
                errors.Add($"{path}: above maximum {max}");
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";
            if (obj["minLength"]?.GetValue<int>() is { } minLen && text.Length < minLen)
                errors.Add($"{path}: shorter than {minLen}");
            if (obj["maxLength"]?.GetValue<int>() is { } maxLen && text.Length > maxLen)
                errors.Add($"{path}: longer than {maxLen}");
        }

        if (value.ValueKind == JsonValueKind.Object && obj["properties"] is JsonObject properties)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (properties[property.Name] is { } propertySchema)
                {
                    ValidateNode(propertySchema, property.Value, $"{path}.{property.Name}", errors);
                    continue;
                }

                var additional = obj["additionalProperties"];
                if (additional is null || (additional is JsonValue v && v.TryGetValue<bool>(out var allowAdditional) && !allowAdditional))
                    errors.Add($"{path}.{property.Name}: unknown property");
            }

            if (obj["required"] is JsonArray required)
            {
                foreach (var name in required.Select(r => r?.GetValue<string>()).Where(n => n is not null))
                {
                    if (!value.TryGetProperty(name!, out _))
                        errors.Add($"{path}.{name}: required");
                }
            }
        }
    }

    private static bool MatchesType(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true
    };
}
