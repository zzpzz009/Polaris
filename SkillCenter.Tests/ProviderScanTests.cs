using System.Text.Json;

namespace SkillCenter;

internal static class ProviderScanTests
{
    public static void Run(string temp)
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("提供方扫描 · " + detail);
        }

        void Write(string relative, string data)
        {
            var file = Path.Combine(temp, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, data);
        }

        const string skill = "---\nname: common\ndescription: 说明\nmetadata:\n  version: 3.2\n---\nSECRET-BODY";
        const string cache = ".codex/plugins/cache/market/";
        const string claude = ".claude/plugins/cache/market/cc/5";
        const string ag = ".gemini/config/plugins/addon";
        void Plugin(string name, string folder, string manifest)
        {
            string root = cache + name + "/" + folder;
            Write(root + "/.codex-plugin/plugin.json", manifest);
            Write(root + "/skills/common/SKILL.md", skill);
        }

        Check(ProviderScan.Find(temp) is { Items.Count: 0, Warnings.Count: 0 }, "空用户目录");
        Write(".codex/config.toml", """
            [plugins."box@market"]
            enabled = true # explicitly set
            [plugins."disabled@market"]
            enabled = false
            [plugins."double@market"]
            enabled = true
            [plugins."other@elsewhere"]
            enabled = true
            """);
        Write(".codex/skills/.system/common/SKILL.md", skill);
        Plugin("box", "1.0", """{"name":"box","version":"1.0.5","skills":"./skills/","mcpServers":"./.mcp.json"}""");
        Write(cache + "box/1.0/.mcp.json", """
            {"mcpServers":{"box-tools":{"command":"SECRET-CMD","env":{"SECRET":"SECRET-TOKEN"}}}}
            """);
        Write(cache + "box/1.0/skills/common/node_modules/dependency/SKILL.md", skill);
        Write(cache + "box/1.0/skills/node_modules/SKILL.md", skill);
        Write(cache + "box/1.0/skills/common.bak/SKILL.md", skill);
        Write(cache + "box/1.0/skills/malformed/SKILL.md", "---\nname: [SECRET-YAML]\n---");
        Write(cache + "box/1.0/skills/nameless/SKILL.md", "---\ndescription: SECRET-INVALID\n---");
        Plugin("disabled", "2", """{"name":"disabled","skills":["./skills/common","./skills/common"]}""");
        foreach (var version in new[] { "6", "7" })
            Plugin("double", version, """{"name":"double","skills":"./skills"}""");
        Plugin("other", "1", """{"name":"other","skills":"skills","mcpServers":{"inline":{"command":"SECRET-CMD"}}}""");
        Plugin("broken", "1", "{SECRET-JSON");
        Plugin("duplicate", "1", """{"name":"bad","name":"duplicate","skills":"skills"}""");
        Plugin("undeclared", "1", """{"name":"undeclared"}""");
        Plugin("wrong", "1", """{"name":"box","skills":"skills"}""");
        Plugin("escape", "1", """{"name":"escape","skills":"./skills/../skills"}""");
        Plugin("excessive", "1", new string(' ', 2100000) + """{"name":"excessive","skills":"skills"}""");

        Write(claude + "/skills/common/SKILL.md", skill);
        Write(claude + "/.claude-plugin/plugin.json", """{"name":"cc"}""");
        Write(".claude/settings.json", """{"enabledPlugins":{"cc@market":false},"private":"SECRET-OTHER"}""");
        var records = new Dictionary<string, object>();
        foreach (var name in new[] { "cc", "project", "external" })
        {
            var dir = name == "external" ? "outside" : ".claude/plugins/cache/market/" + name + "/5";
            Write(dir + "/skills/common/SKILL.md", skill);
            records[name + "@market"] = new[] { new {
                scope = name == "project" ? "project" : "user", installPath = Path.GetFullPath(Path.Combine(temp, dir))
            } };
        }
        Write(".claude/plugins/installed_plugins.json", JsonSerializer.Serialize(new { plugins = records }));
        Write(ag + "/plugin.json", """{"name":"addon","version":"4"}""");
        Write(ag + "/skills/common/SKILL.md", skill);
        Write(ag + "/mcp_config.json", """{"mcpServers":{"ag":{"url":"SECRET-URL"}}}""");
        Write(".gemini/antigravity/builtin/skills/common/SKILL.md", skill);
        Write(".gemini/antigravity-cli/builtin/plugins/assistant/plugin.json", """{"name":"assistant"}""");
        Write(".gemini/antigravity-cli/builtin/plugins/assistant/skills/common/SKILL.md", skill);

        var linked = Path.GetFullPath(Path.Combine(temp, cache, "box/1.0/skills"));
        Write("outside/SKILL.md", skill);
        ScanTests.Junction(linked, "link", @"..\..\..\..\..\..\..\outside");
        try
        {
            Check(File.Exists(Path.Combine(linked, "link/SKILL.md")), "联接逃逸样本须可读");
            var result = ProviderScan.Find(temp);
            var rows = result.Items;
            Check(rows.Count == 10 && rows.Select(x => x.Path).Distinct().Count() == 10 &&
                rows.All(x => x is { Name: "common", Description: "说明", Version: "3.2" } && Path.IsPathFullyQualified(x.Path)),
                "实际技能总数、唯一来源目录和技能版本");
            Check(rows.Single(x => x.Package == "box") is { Kind: "plugin", PackageVersion: "1.0.5",
                State: "配置已启用", Servers: ["box-tools"] }, "插件与技能版本分开，MCP 仅读键名");
            Check(rows.Single(x => x.Package == "disabled") is { State: "配置已禁用", PackageVersion: "2" }, "禁用与目录版本");
            Check(rows.Count(x => x.Package == "double" && x.State == "缓存 · 启用未核实") == 2, "多版本不猜启用");
            Check(rows.Single(x => x.Package == "other") is { State: "缓存 · 启用未核实", Servers: ["inline"] },
                "不同市场与内联声明");
            Check(rows.Single(x => x.Agent == "Claude Code") is { Package: "cc", State: "配置已禁用" }, "仅用户安装目录");
            Check(rows.Single(x => x.Package == "addon") is { State: "已安装 · 启用未核实", Servers: ["ag"] }, "AG 安装清单");
            Check(rows.Count(x => x.Kind == "builtin" && x.State == "内置") == 3 &&
                rows.Single(x => x.Agent == "AG CLI").Package == "Antigravity", "直接内置和内置插件");
            Check(result.Warnings.Count > 0 && !JsonSerializer.Serialize(result).Contains("SECRET"), "异常隔离与凭据保护");
            Check(ProviderScan.Find(Path.Combine(linked, "link")) is { Items.Count: 0, Warnings.Count: > 0 }, "拒绝联接起点");
        }
        finally { Directory.Delete(Path.Combine(linked, "link")); }

        Write(".claude/plugins/installed_plugins.json", "{");
        Write(ag + "/mcp_config.json", "SECRET-JSON");
        Write(".codex/config.toml", "example = '''\n[plugins.\"box@market\"]\nenabled = true\n'''");
        Write(cache + "box/1.0/.codex-plugin/plugin.json",
            """{"name":"box","skills":"skills","mcpServers":"../.mcp.json"}""");
        Write(cache + "box/.mcp.json", """{"mcpServers":{"SECRET-OUTSIDE":{}}}""");
        var partial = ProviderScan.Find(temp);
        Check(partial.Items.Count == 9 && partial.Items.Single(x => x.Package == "addon").Servers.Length == 0 &&
            partial.Items.Single(x => x.Package == "box") is { State: "缓存 · 启用未核实", Servers.Length: 0 } &&
            !JsonSerializer.Serialize(partial).Contains("SECRET"), "异常清单不拖垮其他来源");
        try { ProviderScan.Find(temp, new CancellationToken(true)); throw new InvalidOperationException("应支持取消"); }
        catch (OperationCanceledException) { }
    }
}
