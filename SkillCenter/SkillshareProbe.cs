using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkillCenter;

public static class SkillshareProbe
{
    public static async Task<string> CheckAsync(string exe, CancellationToken token = default)
    {
        string path = "未选择", version = "未取得", status = "未验证", plan = "未验证";
        string result, step = "程序检查";
        DirectoryInfo? lab = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe) ||
                !char.IsAsciiLetter(exe[0]) || exe[1] != ':' || exe.AsSpan(2).Contains(':') ||
                exe.Any(char.IsControl) || !Path.GetFileName(exe).Equals("skillshare.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择本机官方 skillshare.exe 的绝对路径，不接受脚本或附加参数。");

            path = Path.GetFullPath(exe);
            LocalStorage.Check(Path.GetDirectoryName(path)!);
            var attrs = LocalStorage.Attributes(path);
            if (attrs == null) throw new InvalidDataException("找不到指定程序。");
            if (attrs.Value.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("程序路径包含链接，需直接选择本机程序。");

            step = "临时目录";
            string temp = Path.GetTempPath();
            LocalStorage.Check(temp);
            lab = Directory.CreateTempSubdirectory("skillshare-probe-");
            step = "程序检查";
            string root = lab.FullName;
            await CopyProgram(path, root, budget.Token).ConfigureAwait(false);
            Prepare(root);

            step = "version";
            var output = await Run(root, ["version"], budget.Token).ConfigureAwait(false);
            var match = Regex.Match(output.Trim(), @"\Askillshare v([0-9][0-9a-zA-Z.+_-]{0,79})\z");
            if (!match.Success) throw new InvalidDataException("版本输出异常。");
            version = match.Groups[1].Value;

            step = "status --json";
            output = await Run(root, ["status", "--json"], budget.Token).ConfigureAwait(false);
            if (!Matches(output, root, version))
                throw new InvalidDataException("状态字段与隔离样本不匹配或含警告。");
            status = "通过，隔离源 1 项，copy 目标 1 个，已同步 0 项";

            step = "sync --dry-run --json";
            output = await Run(root, ["sync", "--dry-run", "--json"], budget.Token).ConfigureAwait(false);
            if (!Matches(output, root, null))
                throw new InvalidDataException("未确认无警告的单项 copy 预演计划。");
            plan = "通过，计划复制 1 项，目标仍为空";
            result = "兼容（仅限隔离样本）";
        }
        catch (OperationCanceledException)
        {
            result = $"停用，{step} {(token.IsCancellationRequested ? "已取消" : "超时")}。";
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                InvalidDataException => ex.Message,
                JsonException => "JSON 格式异常。",
                BadImageFormatException => "无效的 Windows 可执行程序。",
                _ => $"检查失败（{ex.GetType().Name}）。"
            };
            result = $"停用，{step} {reason}";
        }
        finally
        {
            if (lab != null)
            {
                try { lab.Delete(true); }
                catch (Exception) { result = $"停用，临时目录未清理，请检查 {lab.FullName}"; }
            }
        }
        return $"程序路径：{path}\n实测版本：{version}\n状态：{status}\n分发预演：{plan}\n结论：{result}\n" +
               "升级请沿用官方安装渠道，升级后需重新检测。";
    }

    // 排除脚本及误选的其他程序。模块标记不能证明发行者身份，仍需用户选择可信的官方程序。
    static async Task CopyProgram(string path, string root, CancellationToken token)
    {
        using var source = File.OpenRead(path);
        using var pe = new PEReader(source);
        var data = pe.GetSectionData(".data");
        var header = data.GetContent(0, Math.Min(data.Length, 512));
        if (pe.PEHeaders.IsDll || header.Length < 16 || header[0] != 255 || !header.AsSpan()[1..].StartsWith(" Go buildinf:"u8) ||
            header.AsSpan().IndexOf("path\tskillshare/cmd/skillshare\nmod\tskillshare\t"u8) < 0)
            throw new InvalidDataException("无法识别 Skillshare 程序模块。");
        source.Position = 0;
        using var copy = File.Open(Path.Combine(root, "skillshare.exe"), FileMode.CreateNew);
        await source.CopyToAsync(copy, token).ConfigureAwait(false);
    }

    internal static void Prepare(string root)
    {
        string src = Path.Combine(root, "src"), dest = Path.Combine(root, "dest");
        var sample = Directory.CreateDirectory(Path.Combine(src, "sandbox-probe"));
        Directory.CreateDirectory(dest);
        Directory.CreateDirectory(Path.Combine(root, "home"));
        File.WriteAllText(Path.Combine(sample.FullName, "SKILL.md"),
            "---\nname: sandbox-probe\ndescription: Isolated test only.\n---\nProbe\n");
        static string Quote(string value) => "'" + value.Replace('\\', '/').Replace("'", "''") + "'";
        File.WriteAllText(Path.Combine(root, "config.yaml"),
            $"source: {Quote(src)}\nmode: copy\ntargets:\n  codex:\n    path: {Quote(dest)}\n    mode: copy\n");
    }

    internal static ProcessStartInfo StartInfo(string root)
    {
        var info = new ProcessStartInfo(Path.Combine(root, "skillshare.exe"))
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        var env = info.Environment;
        env.Clear();
        string home = Path.Combine(root, "home");
        env["SystemRoot"] = env["WINDIR"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["TEMP"] = env["TMP"] = root;
        env["HOME"] = env["USERPROFILE"] = home;
        env["APPDATA"] = Path.Combine(home, "roaming");
        env["LOCALAPPDATA"] = Path.Combine(home, "local");
        foreach (var key in new[] { "CONFIG", "DATA", "CACHE", "STATE" })
            env[$"XDG_{key}_HOME"] = Path.Combine(home, key);
        env["SKILLSHARE_CONFIG"] = Path.Combine(root, "config.yaml");
        env["SKILLSHARE_AUTO_UPDATE_CHECK"] = "false";
        env["NO_COLOR"] = env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["GIT_CONFIG_GLOBAL"] = Path.Combine(home, ".gitconfig");
        env["GIT_TERMINAL_PROMPT"] = "0";
        env["HTTP_PROXY"] = env["HTTPS_PROXY"] = "http://127.0.0.1:1";
        return info;
    }

    static async Task<string> Run(string root, string[] args, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var info = StartInfo(root);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        limit.Token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidDataException("无法启动程序。");
        try
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException($"退出码 {process.ExitCode}。");
            if (!string.IsNullOrWhiteSpace(await stderr.ConfigureAwait(false)))
                throw new InvalidDataException("程序返回了警告或错误。");
            var output = await stdout.ConfigureAwait(false);
            if (!EmptyTarget(root))
                throw new InvalidDataException("预演目标发生变化。");
            return output;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(1000);
            }
        }
    }

    internal static bool EmptyTarget(string root)
    {
        string dest = Path.Combine(root, "dest");
        return !File.GetAttributes(dest).HasFlag(FileAttributes.ReparsePoint) &&
               !Directory.EnumerateFileSystemEntries(dest).Any();
    }

    // status 报告须匹配本次 version。预演中的 linked 是 copy 模式的计划数量。
    internal static bool Matches(string json, string root, string? version)
    {
        using var document = JsonDocument.Parse(json);
        var doc = document.RootElement;
        if (doc.ValueKind != JsonValueKind.Object || !Clean(doc)) return false;
        static JsonElement Get(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
        static bool Text(JsonElement obj, string key, string expected) =>
            Get(obj, key) is { ValueKind: JsonValueKind.String } value && value.GetString() == expected;
        static bool Number(JsonElement obj, string key, int expected) =>
            Get(obj, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int n) && n == expected;
        static bool Empty(JsonElement obj, string key) =>
            Get(obj, key) is { ValueKind: JsonValueKind.Array } value && value.GetArrayLength() == 0;
        static bool Known(JsonElement obj, params string[] keys) =>
            obj.ValueKind == JsonValueKind.Object && obj.EnumerateObject().All(p => keys.Contains(p.Name));
        static bool SingleCopy(JsonElement obj) =>
            Number(obj, "linked", 1) && Number(obj, "local", 0) && Number(obj, "updated", 0) && Number(obj, "pruned", 0);

        var rows = Get(doc, version == null ? "details" : "targets");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1) return false;
        var row = rows[0];
        if (!Text(row, "name", "codex") || !Text(row, "mode", "copy")) return false;
        if (version == null)
            return Known(doc, "targets", "linked", "local", "updated", "pruned", "ignored_count",
                         "ignored_skills", "dry_run", "duration", "details", "context_cost") &&
                   Known(row, "name", "mode", "linked", "local", "updated", "pruned") &&
                   Get(doc, "dry_run").ValueKind == JsonValueKind.True && Number(doc, "targets", 1) &&
                   SingleCopy(doc) && SingleCopy(row) && Number(doc, "ignored_count", 0) && Empty(doc, "ignored_skills");
        var source = Get(doc, "source");
        return Known(doc, "source", "skill_count", "variant_count", "duplicate_count", "tracked_repos",
                     "targets", "agents", "audit", "version") &&
               Known(row, "name", "path", "mode", "status", "synced_count", "include", "exclude", "skills_enabled") &&
               Known(source, "path", "exists", "skillignore") && Empty(doc, "tracked_repos") &&
               Empty(row, "include") && Empty(row, "exclude") && Text(doc, "version", version) && Number(doc, "skill_count", 1) &&
               Number(doc, "variant_count", 1) && Number(doc, "duplicate_count", 0) &&
               Get(source, "exists").ValueKind == JsonValueKind.True &&
               Text(source, "path", Path.Combine(root, "src").Replace('\\', '/')) &&
               Text(row, "path", Path.Combine(root, "dest").Replace('\\', '/')) &&
               Get(row, "skills_enabled").ValueKind == JsonValueKind.True &&
               Text(row, "status", "has files") && Number(row, "synced_count", 0);
    }

    static bool Clean(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().All(Clean);
        if (value.ValueKind != JsonValueKind.Object) return true;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in value.EnumerateObject())
            if (!keys.Add(prop.Name) || prop.Name.Contains("warn", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.Contains("fail", StringComparison.OrdinalIgnoreCase) || !Clean(prop.Value)) return false;
        return true;
    }
}
