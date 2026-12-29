using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkillCenter;

internal sealed record PackageSkill(string Kind, string Package, string PackageVersion, string Agent,
    string State, string Path, string Name, string Description, string Version, string[] Servers);

internal sealed record ProviderResult(List<PackageSkill> Items, List<string> Warnings, string? Home = null)
{
    internal HashSet<string> ManagedCopies { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal static class ProviderScan
{
    const string Installed = "已安装 · 启用未核实", Cached = "缓存 · 启用未核实";
    static readonly UTF8Encoding Utf8 = new(true, true);

    internal static ProviderResult Find(string home, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new ProviderResult([], []);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var budget = 8192;
        Try("用户目录", () =>
        {
            if (!Path.IsPathFullyQualified(home) || Path.GetFullPath(home).StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(home)!).DriveType == DriveType.Network) throw new IOException();
            home = Path.GetFullPath(home);
            if (!Exists(home)) return;
            result = result with { Home = home };
            Try("Codex", Codex);
            Try("Claude Code", Claude);
            foreach (var dir in Dirs(Path.Combine(home, ".gemini/config/plugins")))
                Try("Antigravity", () => Gemini(dir, "Antigravity", false));
            foreach (var (client, agent) in new[] { ("antigravity", "Antigravity"), ("antigravity-cli", "AG CLI") })
            {
                var root = Path.Combine(home, ".gemini", client, "builtin");
                Skills(Path.Combine(root, "skills"), "builtin", "Antigravity", "", agent, "内置", []);
                foreach (var dir in Dirs(Path.Combine(root, "plugins")))
                    Try(agent, () => Gemini(dir, agent, true));
            }
        });
        return result;

        void Try(string source, Action read)
        {
            token.ThrowIfCancellationRequested();
            try { read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or JsonException or InvalidOperationException or FormatException or OverflowException)
            {
                // Parser errors can contain private config values. Never forward their messages.
                string warning = $"{source} · 部分外部技能或配置无法核实，已跳过异常项";
                if (!result.Warnings.Contains(warning)) result.Warnings.Add(warning);
            }
        }

        List<string> Dirs(string root, bool versions = false)
        {
            var children = new List<string>();
            Try("提供方目录", () =>
            {
                if (!Exists(root)) return;
                foreach (var child in Directory.EnumerateDirectories(root))
                {
                    token.ThrowIfCancellationRequested();
                    if (--budget < 0 || children.Count >= 1024) throw new IOException();
                    var name = Path.GetFileName(child);
                    if (!Allowed(name)) continue;
                    Try("提供方目录", () =>
                    {
                        // Codex creates a "latest" junction in addition to the actual version.
                        if (versions && name == "latest" && File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                            return;
                        if (Exists(child)) children.Add(child);
                    });
                }
            });
            return children;
        }

        void Codex()
        {
            Skills(Path.Combine(home, ".codex/skills/.system"), "builtin", "Codex", "", "Codex", "内置", []);
            Dictionary<string, bool> flags = [];
            Try("Codex 配置", () => flags = CodexFlags(Path.Combine(home, ".codex/config.toml")));
            foreach (var market in Dirs(Path.Combine(home, ".codex/plugins/cache")))
            foreach (var package in Dirs(market))
            {
                var versions = Dirs(package, versions: true);
                var name = Path.GetFileName(package);
                string state = State(flags, name + "@" + Path.GetFileName(market), Cached, versions.Count > 1);
                foreach (var dir in versions) Try("Codex 插件", () =>
                {
                    var manifest = Json(Path.Combine(dir, ".codex-plugin/plugin.json"));
                    if (manifest.ValueKind == JsonValueKind.Undefined) return;
                    if (Text(manifest, "name") != name) throw new JsonException();
                    if (!manifest.TryGetProperty("skills", out var skills)) return;
                    var version = Version(manifest, Path.GetFileName(dir));
                    var servers = Servers(dir, manifest, null);
                    if (skills.ValueKind == JsonValueKind.Array)
                        foreach (var item in skills.EnumerateArray()) Try("Codex 技能", () => Declared(item));
                    else Declared(skills);

                    void Declared(JsonElement entry)
                    {
                        var relative = Relative(entry.GetString());
                        if (relative == "skills")
                            Skills(Path.Combine(dir, "skills"), "plugin", name, version, "Codex", state, servers);
                        else if (relative.StartsWith("skills/", StringComparison.Ordinal) && Allowed(relative[7..]))
                            Skill(Path.Combine(dir, relative), "plugin", name, version, "Codex", state, servers);
                        else throw new JsonException();
                    }
                });
            }
        }

        void Claude()
        {
            var root = Path.Combine(home, ".claude");
            var installed = Json(Path.Combine(root, "plugins/installed_plugins.json"));
            if (installed.ValueKind == JsonValueKind.Undefined) return;
            var flags = new Dictionary<string, bool>();
            Try("Claude Code 配置", () =>
            {
                var settings = Json(Path.Combine(root, "settings.json"));
                if (settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("enabledPlugins", out var enabled))
                    flags = enabled.EnumerateObject().Where(p => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        .ToDictionary(p => p.Name, p => p.Value.GetBoolean(), StringComparer.Ordinal);
            });
            if (!installed.TryGetProperty("plugins", out var plugins)) throw new JsonException();
            foreach (var plugin in plugins.EnumerateObject()) Try("Claude Code 插件", () =>
            {
                var id = plugin.Name.Split('@');
                if (id.Length != 2 || !Allowed(id[0]) || !Allowed(id[1])) throw new JsonException();
                var users = plugin.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object &&
                    x.TryGetProperty("scope", out var s) && s.ValueEquals("user")).ToList();
                foreach (var user in users) Try("Claude Code 安装项", () =>
                {
                    var path = Text(user, "installPath").Replace('/', '\\').TrimEnd('\\');
                    var folder = Path.GetFileName(path);
                    if (!Allowed(folder)) throw new IOException();
                    var dir = Path.Combine(root, "plugins", "cache", id[1], id[0], folder);
                    if (!path.Equals(dir, StringComparison.OrdinalIgnoreCase) || !Exists(dir)) throw new IOException();
                    var manifest = Json(Path.Combine(dir, ".claude-plugin/plugin.json"));
                    if (manifest.ValueKind != JsonValueKind.Undefined && Text(manifest, "name") != id[0])
                        throw new JsonException();
                    Skills(Path.Combine(dir, "skills"), "plugin", id[0], Version(manifest, Version(user, folder)),
                        "Claude Code", State(flags, plugin.Name, Installed, users.Count > 1), Servers(dir, manifest, ".mcp.json"));
                });
            });
        }

        void Gemini(string dir, string agent, bool builtin)
        {
            var manifest = Json(Path.Combine(dir, "plugin.json"));
            if (manifest.ValueKind == JsonValueKind.Undefined) return;
            var name = Text(manifest, "name");
            if (!Allowed(name) || name != Path.GetFileName(dir)) throw new JsonException();
            Skills(Path.Combine(dir, "skills"), builtin ? "builtin" : "plugin", builtin ? "Antigravity" : name,
                Version(manifest, ""), agent, builtin ? "内置" : Installed, Servers(dir, manifest, "mcp_config.json"));
            if (!builtin && name == "migrated-settings")
                Try("Antigravity 分发记录", () =>
                {
                    var folder = Path.GetFullPath(Path.Combine(dir, "skills"));
                    var state = Json(Path.Combine(folder, ".skillshare-manifest.json"));
                    if (state.ValueKind == JsonValueKind.Undefined) return;
                    if (!state.TryGetProperty("managed", out var managed) || managed.ValueKind != JsonValueKind.Object)
                        throw new JsonException();
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in managed.EnumerateObject())
                    {
                        if (!Allowed(entry.Name) || entry.Value.GetString() is not { Length: 64 } hash ||
                            !hash.All(char.IsAsciiHexDigit) || !names.Add(entry.Name)) throw new JsonException();
                    }
                    foreach (var key in names) result.ManagedCopies.Add(Path.Combine(folder, key));
                });
        }

        string[] Servers(string dir, JsonElement manifest, string? fallback)
        {
            string[] names = [];
            Try("插件 MCP", () =>
            {
                JsonElement servers;
                if (manifest.ValueKind == JsonValueKind.Object && manifest.TryGetProperty("mcpServers", out servers))
                {
                    if (servers.ValueKind == JsonValueKind.String)
                    {
                        var file = Relative(servers.GetString());
                        if (file is not (".mcp.json" or "mcp_config.json" or "mcp.json")) throw new JsonException();
                        servers = Json(Path.Combine(dir, file));
                        if (!servers.TryGetProperty("mcpServers", out servers)) throw new JsonException();
                    }
                }
                else
                {
                    if (fallback == null) return;
                    servers = Json(Path.Combine(dir, fallback));
                    if (servers.ValueKind == JsonValueKind.Undefined) return;
                    if (!servers.TryGetProperty("mcpServers", out servers)) throw new JsonException();
                }
                names = servers.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object && Allowed(p.Name))
                    .Select(p => p.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            });
            return names;
        }

        void Skills(string root, string kind, string package, string version, string agent, string state, string[] servers)
        {
            foreach (var dir in Dirs(root)) Skill(dir, kind, package, version, agent, state, servers);
        }

        void Skill(string dir, string kind, string package, string version, string agent, string state, string[] servers)
        {
            Try(agent + " 技能", () =>
            {
                dir = Path.GetFullPath(dir);
                string file = Path.Combine(dir, "SKILL.md");
                if (paths.Contains(dir) || !Exists(file)) return;
                using var reader = Open(file);
                var header = new StringBuilder();
                while (reader.ReadLine() is { } line)
                {
                    if (header.Length + line.Length > 65536) throw new IOException();
                    bool delimiter = line.TrimEnd() == "---";
                    bool first = header.Length == 0;
                    if (first && !delimiter) throw new IOException();
                    header.Append(line).Append('\n');
                    if (!first && delimiter) break;
                }
                List<string> issues = [];
                var (name, description, skillVersion) = InventoryScanner.Fields(header.ToString(), issues);
                if (issues.Count > 0 || name.Length == 0) throw new IOException();
                paths.Add(dir);
                result.Items.Add(new(kind, package, version, agent, state, dir, name, description, skillVersion, servers));
            });
        }
    }

    static string State(Dictionary<string, bool> flags, string key, string unknown, bool ambiguous) =>
        !flags.TryGetValue(key, out bool enabled) ? unknown :
        !enabled ? "配置已禁用" : ambiguous ? unknown : "配置已启用";

    static string Relative(string? value)
    {
        string path = (value ?? "").Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path.TrimEnd('/');
    }

    static bool Allowed(string name) =>
        name.Length is > 0 and <= 200 && name[0] != '.' && name[^1] != '.' &&
        name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '+' or '.') &&
        !Regex.IsMatch(name, @"^(node_modules|backup|backups|samples|examples)$|[._-](bak|backup|old)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool Exists(string path)
    {
        // Inspect ancestors before accessing children, including the user directory itself.
        if (Path.GetDirectoryName(path) is { } parent && !Exists(parent)) return false;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    static StreamReader Open(string file)
    {
        var stream = File.OpenRead(file);
        if (stream.Length <= 2 * 1024 * 1024) return new(stream, Utf8, false);
        stream.Dispose();
        throw new IOException();
    }

    static JsonElement Json(string file)
    {
        if (!Exists(file)) return default;
        using var reader = Open(file);
        using var doc = JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions { MaxDepth = 32 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in doc.RootElement.EnumerateObject())
            if (!keys.Add(field.Name)) throw new JsonException();
        return doc.RootElement.Clone();
    }

    static string Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } text ? text : throw new JsonException();

    static string Version(JsonElement item, string fallback)
    {
        if (item.ValueKind == JsonValueKind.Undefined || !item.TryGetProperty("version", out _)) return fallback;
        var version = Text(item, "version");
        return Allowed(version) ? version : throw new JsonException();
    }

    static Dictionary<string, bool> CodexFlags(string file)
    {
        var flags = new Dictionary<string, bool>();
        if (!Exists(file)) return flags;
        using var reader = Open(file);
        string? key = null;
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.StartsWith('#')) continue;
            // Only explicit tables are evidence. Do not match examples inside multi-line strings.
            if (line.Contains("\"\"\"") || line.Contains("'''")) throw new FormatException();
            if (line.StartsWith('['))
            {
                var section = Regex.Match(line, "^\\[plugins\\.\"([^\"\\\\]+)\"\\]\\s*(?:#.*)?$");
                key = section.Success ? section.Groups[1].Value : null;
            }
            else if (key != null && Regex.Match(line, @"^enabled\s*=\s*(true|false)\s*(?:#.*)?$") is { Success: true } flag)
                flags.Add(key, flag.Groups[1].Value == "true");
        }
        return flags;
    }
}
