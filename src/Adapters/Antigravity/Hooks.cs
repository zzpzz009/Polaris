using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal sealed partial class AntigravityClient
{
    internal override string HookPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@".gemini\config\hooks.json");
    internal override string HookHelp=>"""
        Antigravity App 或 IDE（antigravity.example.json）
        将顶层 AIWorkspace 项并入 ~/.gemini/config/hooks.json，重名时先换用未占用名称。
        若只对可信工作区启用，可改用项目的 .agents/hooks.json。受限模式可能阻止项目 Hook。
        只订阅 Stop。正常结束且完全空闲才报完成，错误或超限报错，取消不提示。没有通用授权提醒。
        使用 cmd.exe 的 call。保留含空格路径两端的双引号。
        https://antigravity.google/docs/hooks/
        """;

    internal override JsonObject HookTemplate(string exe){
        var command=new { type="command", command=$"call \"{exe}\" --notify {Id}", timeout=5 };
        return JsonSerializer.SerializeToNode(new { AIWorkspace=new { Stop=new[] { command } } })!.AsObject();
    }

    internal override (string Id,string Kind,string? Cwd)? ParseHook(JsonElement root){
        if(Field(root,"hookEventName")!="Stop" || Field(root,"conversationId") is not string id ||
           !root.TryGetProperty("fullyIdle",out var idle) || idle.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return null;
        // Older clients omit the root ID. A different root identifies a subagent.
        if(Field(root,"rootConversationId") is { Length:>0 } owner && !id.Equals(owner,StringComparison.OrdinalIgnoreCase))return null;
        var kind=Field(root,"terminationReason") switch{
            "USER_CANCELED"=>null,
            "ERROR" or "MAX_INVOCATIONS" or "MAX_FORCED_INVOCATIONS" or "MAX_TOKEN_BUDGET_EXCEEDED"=>"error",
            string when !string.IsNullOrWhiteSpace(Field(root,"error"))=>"error",
            "NO_TOOL_CALL" or "TERMINAL_STEP_TYPE" when idle.GetBoolean()=>"done",
            _=>null
        };
        if(kind==null)return null;
        var cwd=Field(root,"cwd");
        if(root.TryGetProperty("workspacePaths",out var paths) && paths.ValueKind==JsonValueKind.Array &&
           paths.GetArrayLength()>0 && paths[0].ValueKind==JsonValueKind.String)cwd=paths[0].GetString();
        return (id,kind,cwd);
    }
}
