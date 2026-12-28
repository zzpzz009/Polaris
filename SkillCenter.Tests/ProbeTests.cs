using System.Text.Json;

namespace SkillCenter;

public static class ProbeTests
{
    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    public static void Run(string temp)
    {
        string exe = Path.Combine(temp, "skillshare.exe");
        static string Report(string path, CancellationToken token = default) =>
            SkillshareProbe.CheckAsync(path, token).GetAwaiter().GetResult();
        string absent = Report(exe);
        Check(absent.Contains(exe) && absent.Contains("找不到") && absent.Contains("停用"), "未报告缺程序");
        foreach (var invalid in new[] { "skillshare.exe", exe + " --help", exe + ".cmd", exe + ".ps1", exe + ":stream" })
            Check(Report(invalid).Contains("绝对路径"), "附加参数或脚本未拦截");
        Check(Report(exe, new CancellationToken(true)).Contains("已取消"), "预取消未生效");
        File.WriteAllText(exe, "This is not a PE file.");
        Check(Report(exe).Contains("停用"), "伪装成 exe 的文件未拒绝");

        string root = Path.Combine(temp, "临时样本 'a'");
        SkillshareProbe.Prepare(root);
        var start = SkillshareProbe.StartInfo(root);
        var env = start.Environment;
        Check(!start.UseShellExecute && start.WorkingDirectory == root &&
              start.FileName == Path.Combine(root, "skillshare.exe") && start.RedirectStandardInput,
              "未隔离工作目录和启动参数");
        foreach (var key in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP",
                     "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME",
                     "SKILLSHARE_CONFIG", "GIT_CONFIG_GLOBAL" })
            Check(env[key] == root || env[key]!.StartsWith(root + Path.DirectorySeparatorChar), $"未隔离 {key}");
        Check(!env.ContainsKey("PATH") && !env.ContainsKey("USERNAME") &&
              env["SKILLSHARE_AUTO_UPDATE_CHECK"] == "false" && env["HTTP_PROXY"] == "http://127.0.0.1:1" &&
              env["HTTPS_PROXY"] == env["HTTP_PROXY"], "继承了用户环境或未禁用更新检查");
        string cfg = File.ReadAllText(env["SKILLSHARE_CONFIG"]!);
        string prefix = root.Replace('\\', '/').Replace("'", "''");
        Check(cfg.Contains($"source: '{prefix}/src'") && cfg.Contains($"path: '{prefix}/dest'") &&
              cfg.Contains("mode: copy") && File.Exists(Path.Combine(root, "src", "sandbox-probe", "SKILL.md")),
              "未指定本次临时源和独立 copy 目标");
        Check(SkillshareProbe.EmptyTarget(root), "样本目标非空");
        File.WriteAllText(Path.Combine(root, "dest", "unexpected.txt"), "unexpected");
        Check(!SkillshareProbe.EmptyTarget(root), "未识别预演后的意外写入");

        const string version = "100.0.0";
        string status = JsonSerializer.Serialize(new
        {
            version, skill_count = 1, variant_count = 1, duplicate_count = 0, tracked_repos = Array.Empty<string>(),
            source = new { path = root.Replace('\\', '/') + "/src", exists = true },
            targets = new[] { new { name = "codex", mode = "copy", path = root.Replace('\\', '/') + "/dest",
                status = "has files", synced_count = 0, skills_enabled = true,
                include = Array.Empty<string>(), exclude = Array.Empty<string>() } }
        });
        const string plan = """
            {"targets":1,"linked":1,"local":0,"updated":0,"pruned":0,"ignored_count":0,
             "ignored_skills":[],"dry_run":true,
             "details":[{"name":"codex","mode":"copy","linked":1,"local":0,"updated":0,"pruned":0}]}
            """;
        bool Matches(string json, string? expectedVersion)
        {
            try { return SkillshareProbe.Matches(json, root, expectedVersion); }
            catch (JsonException) { return false; }
        }
        Check(Matches(status, version) && Matches(plan, null), "符合契约的新版本应按能力通过");
        Check(!Matches(status, "100.0.1"), "未识别版本不一致");
        foreach (string bad in new[] { "", "{", "null", "[]", "{}", "{\"targets\":[]}", "warning\n" + plan })
            Check(!Matches(bad, null) && !Matches(bad, version), "非预期 JSON 被接受");
        foreach (string bad in new[] { status.Replace("/src", "/other"), status.Replace("/dest", "/other"),
                     status.Replace("has files", ""), status.Replace("copy", "merge"),
                     status.Replace("\"skill_count\":1", "\"skill_count\":0") })
            Check(!Matches(bad, version), "未拒绝异常状态");
        foreach (string bad in new[] { plan.Replace("true", "false"), plan.Replace("copy", "link"),
                     plan.Replace("codex", "other"), plan.Replace("\"linked\":1", "\"linked\":0"),
                     plan.Replace("\"details\"", "\"unexpected\""), plan.Replace("\"targets\"", "\"targets\":1,\"targets\""),
                     plan.Replace("\"name\"", "\"warning\":\"partial\",\"name\""),
                     plan.Replace("\"details\"", "\"context_cost\":{\"warnings\":[\"partial\"]},\"details\"") })
            Check(!Matches(bad, null), "未拒绝空计划、错误目标、警告或未知结构");
    }
}
