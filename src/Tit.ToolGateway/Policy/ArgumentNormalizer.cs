using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.ToolContracts;

namespace Tit.ToolGateway.Policy;

/// <summary>
/// Forgives harmless slips in a read-only call before the schema check: an empty or null filter
/// means "no filter" (the model asking "какие есть контрагенты" often sends <c>{"name": ""}</c>),
/// and a limit above the maximum is lowered to it. Write tools are never touched: what is
/// validated there is exactly what the model proposed.
/// </summary>
public static class ArgumentNormalizer
{
    public static JsonElement Normalize(ToolDescriptor descriptor, JsonElement args)
    {
        if (descriptor.Policy.SideEffect != SideEffect.Read || args.ValueKind != JsonValueKind.Object)
            return args;

        var properties = descriptor.InputSchema["properties"] as JsonObject;
        var result = new JsonObject();
        var changed = false;

        foreach (var property in args.EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind == JsonValueKind.Null
                || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()))
            {
                changed = true;
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
                && properties?[property.Name] is JsonObject schema
                && schema["type"]?.GetValue<string>() == "integer"
                && property.Name == "limit")
            {
                var max = schema["maximum"]?.GetValue<long>();
                var min = schema["minimum"]?.GetValue<long>();
                var clamped = Math.Clamp(number, min ?? long.MinValue, max ?? long.MaxValue);
                if (clamped != number)
                {
                    result[property.Name] = clamped;
                    changed = true;
                    continue;
                }
            }

            result[property.Name] = JsonNode.Parse(value.GetRawText());
        }

        return changed ? JsonSerializer.SerializeToElement(result) : args;
    }
}
