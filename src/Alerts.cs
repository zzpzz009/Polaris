using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal static class Alerts
{
    const int MaxChars = 1024 * 1024;

    public static int Receive(string[] args, string inbox)
    {
        try
        {
            if (args is not ["--notify", "codex" or "claude" or "antigravity"] || !Console.IsInputRedirected)
                return 0;

            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), false);
            var buffer = new char[MaxChars + 1];
            int length = reader.ReadBlock(buffer, 0, buffer.Length);
            if (length > MaxChars || Parse(args[1], new string(buffer, 0, length)) is not { } evt)
                return 0;

            Directory.CreateDirectory(inbox);
            var path = Path.Combine(inbox, Guid.NewGuid().ToString("N"));
            var temp = path + ".tmp";
            try
            {
                var project = Convert.ToBase64String(Encoding.UTF8.GetBytes(evt.Project));
                File.WriteAllText(temp, $"{evt.App}|{evt.Kind}|{evt.Key}|{project}");
                File.Move(temp, path + ".evt");
            }
            finally { File.Delete(temp); }
        }
        catch (Exception) { /* A missing pipe or unwritable inbox must not affect host decisions. */ }
        return 0;
    }

    public static (string App, string Kind, string Key, string Project)? Parse(string app, string json)
    {
        if (app is not ("codex" or "claude" or "antigravity") || string.IsNullOrEmpty(json) || json.Length > MaxChars)
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var fields = new HashSet<string>();
            foreach (var field in root.EnumerateObject())
                if (!fields.Add(field.Name)) return null;

            string? Get(string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;

            bool google = app == "antigravity";
            var id = Get(google ? "conversationId" : "session_id");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl)) return null;
            var name = Get(google ? "hookEventName" : "hook_event_name");
            var kind = (app, name) switch
            {
                ("codex" or "claude", "Stop") => "done",
                ("codex" or "claude", "PermissionRequest") => "permission",
                ("claude", "StopFailure") => "error",
                ("claude", "Notification") => Get("notification_type") switch
                {
                    "permission_prompt" => "permission",
                    "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input" => "input",
                    "agent_completed" => "done",
                    _ => null
                },
                ("antigravity", "Stop") when root.TryGetProperty("fullyIdle", out var idle)
                    && idle.ValueKind is JsonValueKind.True or JsonValueKind.False => Get("terminationReason") switch
                {
                    "ERROR" or "MAX_INVOCATIONS" or "MAX_FORCED_INVOCATIONS" or "MAX_TOKEN_BUDGET_EXCEEDED" => "error",
                    "NO_TOOL_CALL" or "TERMINAL_STEP_TYPE" when idle.GetBoolean() => "done",
                    _ => null
                },
                _ => null
            };
            if (kind is null) return null;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(app + "|" + id));
            var cwd = Get("cwd");
            if (google && root.TryGetProperty("workspacePaths", out var paths) &&
                paths.ValueKind == JsonValueKind.Array && paths.GetArrayLength() > 0 &&
                paths[0].ValueKind == JsonValueKind.String) cwd = paths[0].GetString();
            var project = Path.GetFileName(cwd?.TrimEnd('/', '\\')) ?? "";
            if (project.Length > 80 || project is "." or ".." || project.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                project.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                project = "";
            return (app, kind, Convert.ToHexStringLower(hash.AsSpan(0, 8)), project);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    internal static JsonObject Template(Client app, string exe)
    {
        if (!Path.IsPathFullyQualified(exe) || exe.IndexOfAny(['"', '%', '!', '\r', '\n', '$', '\x60']) >= 0)
            throw new ArgumentException("请使用不含引号、换行或 shell 展开字符的程序绝对路径。");
        // A quoted path alone is a string expression in PowerShell, not a command.
        var codexExe = exe.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '\\' or '/' or '.' or '-' or '_')
            ? exe : $"\"{exe}\"";
        var codex = new { type = "command", command = $"{codexExe} --notify codex", timeout = 5, @async = true };
        var claude = new { type = "command", command = exe, args = new[] { "--notify", "claude" }, timeout = 5, @async = true };
        var google = new { type = "command", command = $"call \"{exe}\" --notify antigravity", timeout = 5 };
        var codexGroup = new[] { new { hooks = new[] { codex } } };
        var claudeGroup = new[] { new { hooks = new[] { claude } } };
        object settings = app.Id switch
        {
            "codex" => new { hooks = new { Stop = codexGroup, PermissionRequest = codexGroup } },
            "claude" => new { hooks = new { Stop = claudeGroup, StopFailure = claudeGroup, PermissionRequest = claudeGroup,
                Notification = new[] { new { matcher = "^(elicitation_dialog|elicitation_url_dialog|agent_needs_input)$", hooks = new[] { claude } } }
            } },
            "antigravity" => new { AIWorkspace = new { Stop = new[] { google } } },
            _ => throw new ArgumentException("未知通知来源")
        };
        return JsonSerializer.SerializeToNode(settings)!.AsObject();
    }

    public static void Examples(string folder, string exe)
    {
        if (!Path.IsPathFullyQualified(exe) || exe.IndexOfAny(['"', '%', '!', '\r', '\n', '$', '\x60']) >= 0)
            throw new ArgumentException("请使用不含引号、换行或 shell 展开字符的程序绝对路径。");
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请为通知示例指定空目录。");

        void Write(string file, string text)
        {
            using var output = new StreamWriter(new FileStream(Path.Combine(folder, file), FileMode.CreateNew));
            output.Write(text);
        }
        foreach (var app in Client.All)
            Write(app.Id + ".example.json", Template(app, exe).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        Write("说明.txt", """
            Windows 本机通知示例
            导出不会自动启用通知。请先固定本程序位置，备份目标文件，检查每条命令。仅使用可信的本机程序，
            Hook 以当前用户权限运行，可能收到完整输入。程序只在本机保存应用、类别、工作目录末级名称和会话短摘要，
            不保存消息原文、不读取会话文件、不联网、不作授权决定。超过 1048576 个 UTF-16 代码单元的事件会忽略。
            只选需要的客户端，按下列方式手工合并，保留已有设置和其他处理器，避免在多个层级重复注册。
            以下 ~ 表示当前用户主目录。重启客户端或新建本地会话后检查。全局设置也可能影响同机 CLI。

            Codex 本地会话（codex.example.json）
            合并到 %CODEX_HOME%\hooks.json，未设置 CODEX_HOME 时使用 %USERPROFILE%\.codex\hooks.json。
            将 hooks 下各事件数组中的项追加到对应数组。Stop 提示一轮结束，PermissionRequest 提示审批请求。
            新增或更改后需在支持的版本中审阅并信任具体命令，可用 Codex CLI 的 /hooks 核对。
            https://developers.openai.com/codex/hooks/

            Claude Code 本地会话（claude.example.json）
            合并到 ~/.claude/settings.json 的 hooks，同样追加数组项。Stop 和 StopFailure 分别提示结束和错误，
            PermissionRequest 提示授权，Notification 提示等待输入。仅适用于支持 args 直接执行及异步 Hook 的版本。
            不覆盖普通聊天或云端会话。检查 /hooks 中的生效情况。
            https://code.claude.com/docs/en/hooks

            Antigravity App 或 IDE（antigravity.example.json）
            将顶层 AIWorkspace 项并入 ~/.gemini/config/hooks.json，重名时先换用未占用名称。
            若只对可信工作区启用，可改用项目的 .agents/hooks.json。受限模式可能阻止项目 Hook。
            只订阅 Stop。正常结束且完全空闲才报完成，错误或超限报错，取消不提示。没有通用授权提醒。
            https://antigravity.google/docs/hooks/

            Windows 命令与回退
            Codex 的简单路径可在 PowerShell 和 cmd.exe 中直接运行。含空格等字符的路径按 cmd.exe 规则加双引号。
            若 Codex 使用 PowerShell 且路径带引号，改为 & '程序绝对路径' --notify codex，路径内单引号写两次。
            Antigravity 使用 cmd.exe 的 call。保留含空格路径两端的双引号。
            Bash 请换用兼容路径并用单引号包裹。写入 JSON 时反斜线和双引号必须转义，Claude 的 args 形式无需额外引号。
            只在支持对应事件和命令格式的版本中使用。组织策略、远程执行和旧版本可能限制通知，请勿绕过策略。
            要停用，删除本次追加的处理器或 AIWorkspace 项，保留其他修改，再重启。无其他修改时也可恢复备份。
            移动程序前先停用旧命令，再重新导出合并。
            """);
    }
}
