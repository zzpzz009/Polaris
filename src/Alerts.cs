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
            if (args is not ["--notify", var id] || !Console.IsInputRedirected ||
                !Client.All.Any(c => c.Id == id && c.HasHooks))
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
        var client = Client.All.FirstOrDefault(c => c.Id == app && c.HasHooks);
        if (client == null || string.IsNullOrEmpty(json) || json.Length > MaxChars)
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var fields = new HashSet<string>();
            foreach (var field in root.EnumerateObject())
                if (!fields.Add(field.Name)) return null;

            if (client.ParseHook(root) is not { } parsed) return null;
            var (id, kind, cwd) = parsed;
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl)) return null;
            var project = Path.GetFileName(cwd?.TrimEnd('/', '\\')) ?? "";
            if (project.Length > 80 || project is "." or ".." || project.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                project.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                project = "";
            return (app, kind, ConversationTitles.Key(app,id), project);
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
        return app.HookTemplate(exe);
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
        var sources = Client.All.Where(c => c.HasHooks).ToArray();
        foreach (var app in sources)
            Write(app.Id + ".example.json", Template(app, exe).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var help = string.Join("\n\n", sources.Select(c => c.HookHelp));
        Write("说明.txt", $"""
            Windows 本机通知示例
            导出不会自动启用通知。请先固定本程序位置，备份目标文件，检查每条命令。仅使用可信的本机程序，
            Hook 以当前用户权限运行，可能收到完整输入。程序只在本机保存应用、类别、工作目录末级名称和会话短摘要，
            从本机会话索引和元数据匹配标题，在通知列表和弹窗中显示。工作台不向通知历史写入标题或消息正文，
            不联网、不作授权决定。超过 1048576 个 UTF-16 代码单元的事件会忽略。
            只选需要的客户端，按下列方式手工合并，保留已有设置和其他处理器，避免在多个层级重复注册。
            以下 ~ 表示当前用户主目录。重启客户端或新建本地会话后检查。全局设置也可能影响同机 CLI。

            {help}

            Windows 命令与回退
            Bash 请换用兼容路径并用单引号包裹。写入 JSON 时反斜线和双引号必须转义。
            只在支持对应事件和命令格式的版本中使用。组织策略、远程执行和旧版本可能限制通知，请勿绕过策略。
            要停用，删除本次追加的处理器或 AIWorkspace 项，保留其他修改，再重启。无其他修改时也可恢复备份。
            移动程序前先停用旧命令，再重新导出合并。
            """);
    }
}
