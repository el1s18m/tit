using System.Text.Json.Nodes;
using Tit.ToolContracts;

namespace Tit.Agent.Guard;

/// <summary>L5 result shaping: caps rows and strips runaway payloads before the model sees them.</summary>
public static class ResultShaper
{
    public static ToolResult Shape(ToolResult raw, int maxRows)
    {
        if (raw.Data is null || maxRows <= 0)
            return raw;

        var truncated = raw.Meta.Truncated;
        var root = raw.Data.DeepClone();

        if (root is JsonObject obj)
        {
            foreach (var property in obj.ToArray())
            {
                if (property.Value is JsonArray array)
                {
                    if (array.Count > maxRows)
                    {
                        var trimmed = new JsonArray();
                        foreach (var item in array.Take(maxRows))
                            trimmed.Add(item?.DeepClone());

                        obj[property.Key] = trimmed;
                        truncated = true;
                    }
                }
            }
        }
        else if (root is JsonArray topArray && topArray.Count > maxRows)
        {
            var trimmed = new JsonArray();
            foreach (var item in topArray.Take(maxRows))
                trimmed.Add(item?.DeepClone());
            root = trimmed;
            truncated = true;
        }

        return raw with { Data = root, Meta = raw.Meta with { Truncated = truncated } };
    }
}
