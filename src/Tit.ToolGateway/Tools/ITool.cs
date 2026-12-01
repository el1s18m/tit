using System.Text.Json;
using Tit.ToolContracts;

namespace Tit.ToolGateway.Tools;

public interface ITool
{
    ToolDescriptor Descriptor { get; }

    Task<ToolResult> InvokeAsync(ToolContext ctx, JsonElement args, CancellationToken ct);
}
