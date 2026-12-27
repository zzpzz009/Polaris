using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal sealed partial class ClaudeClient
{
    internal override string HookPath=>Path.Combine(ConfigDir("CLAUDE_CONFIG_DIR",".claude"),"settings.json");
    internal override string HookHelp=>"""
        Claude Code 本地会话（claude.example.json）
        合并到 ~/.claude/settings.json 的 hooks，追加数组项。Stop 和 StopFailure 分别提示结束和错误，
        PermissionRequest 提示授权，Notification 提示等待输入。仅适用于支持 args 直接执行及异步 Hook 的版本。
        args 形式无需额外引号。不覆盖普通聊天或云端会话。检查 /hooks 中的生效情况。
        https://code.claude.com/docs/en/hooks
        """;

    internal override JsonObject HookTemplate(string exe){
        var command=new { type="command", command=exe, args=new[] { "--notify",Id }, timeout=5, @async=true };
        var group=new[] { new { hooks=new[] { command } } };
        var hooks=new {
            Stop=group, StopFailure=group, PermissionRequest=group,
            Notification=new[] { new { matcher="^(elicitation_dialog|elicitation_url_dialog|agent_needs_input)$", hooks=new[] { command } } }
        };
        return JsonSerializer.SerializeToNode(new { hooks })!.AsObject();
    }

    internal override (string Id,string Kind,string? Cwd)? ParseHook(JsonElement root){
        var kind=Field(root,"hook_event_name") switch{
            "Stop" when string.IsNullOrEmpty(Field(root,"agent_id"))=>"done",
            "PermissionRequest"=>"permission",
            "StopFailure" when string.IsNullOrEmpty(Field(root,"agent_id"))=>"error",
            "Notification"=>Field(root,"notification_type") switch{
                "permission_prompt"=>"permission",
                "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input"=>"input",
                _=>null
            },
            _=>null
        };
        if(kind==null || Field(root,"session_id") is not string id)return null;
        return (id,kind,Field(root,"cwd"));
    }
}
