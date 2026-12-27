using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal sealed partial class CodexClient
{
    internal override string HookPath=>Path.Combine(ConfigDir("CODEX_HOME",".codex"),"hooks.json");
    internal override string ReviewHint=>"如未收到，请在 /hooks 审阅命令";
    internal override string HookHelp=>"""
        Codex 本地会话（codex.example.json）
        合并到 %CODEX_HOME%\hooks.json，未设置 CODEX_HOME 时使用 %USERPROFILE%\.codex\hooks.json。
        将 hooks 下各事件数组中的项追加到对应数组。Stop 提示一轮结束，PermissionRequest 提示审批请求。
        新增或更改后需在支持的版本中审阅并信任具体命令，可用 Codex CLI 的 /hooks 核对。
        简单路径可在 PowerShell 和 cmd.exe 中直接运行。含空格等字符的路径按 cmd.exe 规则加双引号。
        若使用 PowerShell 且路径带引号，改为 & '程序绝对路径' --notify codex，路径内单引号写两次。
        https://developers.openai.com/codex/hooks/
        """;

    internal override JsonObject HookTemplate(string exe){
        // A quoted path alone is a string expression in PowerShell, not a command.
        var path=exe.All(c=>char.IsAsciiLetterOrDigit(c) || c is ':' or '\\' or '/' or '.' or '-' or '_')
            ? exe : $"\"{exe}\"";
        var command=new { type="command", command=$"{path} --notify {Id}", timeout=5, @async=true };
        var group=new[] { new { hooks=new[] { command } } };
        return JsonSerializer.SerializeToNode(new { hooks=new { Stop=group, PermissionRequest=group } })!.AsObject();
    }

    internal override (string Id,string Kind,string? Cwd)? ParseHook(JsonElement root){
        var kind=Field(root,"hook_event_name") switch{
            "Stop"=>"done",
            "PermissionRequest"=>"permission",
            _=>null
        };
        if(kind==null || Field(root,"session_id") is not string id)return null;
        // CLI sessions may not have a desktop row. Suppress only identified background work.
        if(kind=="done" && Guid.TryParseExact(id,"D",out var guid)){
            bool hidden=false;
            string db=Path.Combine(Path.GetDirectoryName(HookPath)!,"state_5.sqlite");
            bool read=ConversationTitles.ReadPairs(db,
                $"SELECT id,archived FROM threads WHERE id='{guid:D}' AND "+
                "(archived=1 OR agent_path IS NOT NULL OR thread_source IN ('subagent','guardian_review'))",
                (_,_)=>hidden=true);
            if(hidden || (!read && File.Exists(db)))return null;
        }
        return (id,kind,Field(root,"cwd"));
    }
}
