using System.Security.Cryptography;
using System.Text.Json;

namespace SkillCenter;

internal sealed record SkillOwner(string Kind, string Label, string Package, string Version,
    string State, string[] Servers, string[] Dependencies, string Origin = "")
{
    public string Family { get; init; } = "";
    public string[] OptionalServers { get; init; } = [];

    internal static readonly SkillOwner Central = new("central", "中央管理", "", "", "", [], []);
    internal static readonly SkillOwner Upstream = new("upstream", "上游维护", "", "", "", [], []);
    internal static readonly SkillOwner Local = new("local", "待纳管", "", "", "", [], []);

    internal static SkillOwner Bundle(string name, string version, string[] servers) =>
        new("plugin", name + " · 插件", name, version, "由 Skillshare 插件包维护", servers, [], "Skillshare");

    internal static Dictionary<string, SkillOwner> Bundles(string? json, List<string> warnings)
    {
        Dictionary<string, SkillOwner> result = [];
        if (json == null) return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var item in doc.RootElement.GetProperty("bundles").EnumerateArray())
            {
                string name = item.GetProperty("bundle").GetProperty("name").GetString()!;
                string version = item.TryGetProperty("state", out var state) &&
                    state.TryGetProperty("version", out var value) ? value.GetString() ?? "" : "";
                string[] servers = item.TryGetProperty("installedMcps", out var mcps) && mcps.ValueKind == JsonValueKind.Array
                    ? mcps.EnumerateArray().Select(s => s.GetString() ?? "").Where(s => s.Length > 0).ToArray() : [];
                result.Add(name, Bundle(name, version, servers));
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            result.Clear();
            warnings.Add("未能核实插件包版本和 MCP 清单，仍按插件包管理。");
        }
        return result;
    }
}

// A package declaration or a verified directory identifies its owner. A matching
// skill name, shared MCP dependency or identical file contents cannot do so.
internal sealed class ProviderCatalog
{
    readonly List<CatalogAgent> agents;
    readonly string? home;
    readonly Dictionary<string, PackageSkill> byPath = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<CatalogCopy>> links = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> linkedSources = new(StringComparer.OrdinalIgnoreCase);

    internal ProviderCatalog(ProviderResult? providers, List<CatalogAgent> agents)
    {
        this.agents = agents;
        home = providers?.Home;
        if (providers != null)
            foreach (var item in providers.Items) byPath.TryAdd(item.Path, item);
    }

    // A broken manifest cannot turn a junction inside a plugin cache into a collectable skill.
    bool Protected(Skill item, out PackageSkill owner)
    {
        if (byPath.TryGetValue(item.Physical, out owner!)) return true;
        bool Under(string path) => home != null && item.Physical.StartsWith(
            Path.GetFullPath(Path.Combine(home, path)) + "\\", StringComparison.OrdinalIgnoreCase);
        string? client = Under(".codex/plugins/cache") || Under(".codex/skills/.system") ? "Codex"
            : Under(".claude/plugins/cache") ? "Claude Code"
            : Under(".gemini/antigravity-cli/builtin") ? "AG CLI"
            : Under(".gemini/antigravity/builtin") || Under(".gemini/config/plugins") ? "Antigravity"
            : item.Root.Owner == "系统/插件只读" ? item.Root.Agent : null;
        if (client == null) return false;
        bool system = item.Root.Owner == "系统/插件只读" || Under(".gemini/antigravity-cli/builtin")
            || Under(".gemini/antigravity/builtin") || Under(".codex/skills/.system");
        owner = new(system ? "builtin" : "plugin", system ? client : "", "", client, "归属未核实 · 只读",
            item.Physical, item.Name.Length > 0 ? item.Name : item.Folder, item.Description, item.Version, []);
        byPath.Add(item.Physical, owner);
        return true;
    }

    internal bool IsProtected(Skill item) => Protected(item, out _);

    internal bool Reserve(Skill item, CatalogAgent agent)
    {
        if (!Protected(item, out var owner)) return false;
        if (!string.Equals(item.Path, owner.Path, StringComparison.OrdinalIgnoreCase)) Link(owner, item, agent);
        return true;
    }

    internal bool Attached(Skill source, List<Skill> copies, Func<Skill, CatalogAgent> agent)
    {
        if (!Protected(source, out var provider)) return false;
        linkedSources.Add(provider.Path);
        foreach (var copy in copies) Link(provider, copy, agent(copy));
        return true;
    }

    void Link(PackageSkill owner, Skill copy, CatalogAgent agent)
    {
        if (!links.TryGetValue(owner.Path, out var list)) links.Add(owner.Path, list = []);
        bool same = string.Equals(copy.Physical, owner.Path, StringComparison.OrdinalIgnoreCase);
        list.Add(new(agent.Id, copy.Path, copy.Version, same ? "共用目录" : "同名副本",
            same ? "指向提供方目录，跟随原包维护。" : "仅供比对，无法确认是否跟随原包更新。",
            !same, copy.Files.Count, copy.Physical, Servers: same ? owner.Servers : []));
    }

    CatalogAgent Client(string name)
    {
        var existing = agents.Find(a => a.Name == name && !a.Shared);
        if (existing != null) return existing;
        var agent = new CatalogAgent($"a{agents.Count + 1}", name, "", "", "", false, false);
        agents.Add(agent);
        return agent;
    }

    static string Origin(PackageSkill skill)
    {
        if (skill.Kind == "builtin") return skill.Package;
        // The same plugin can be installed from two unrelated marketplaces.
        const string prefix = @"\plugins\cache\";
        int pos = skill.Path.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        return pos < 0 ? skill.Agent : skill.Path[(pos + prefix.Length)..].Split('\\')[0];
    }

    static string Common(IEnumerable<string> fields, string fallback) =>
        fields.Distinct().Take(2).ToArray() is [var single] ? single : fallback;

    internal IEnumerable<CatalogRow> Rows()
    {
        foreach (var group in byPath.Values.GroupBy(p => new
            { p.Kind, p.Package, Market = Origin(p), p.Name, Folder = p.Package == "" ? p.Path : Path.GetFileName(p.Path) }))
        {
            var first = group.First();
            bool builtin = first.Kind == "builtin";
            var label = first.Package.Length == 0 ? "插件目录 · 待核实" : first.Package + (builtin ? " 内置" : " · 插件");
            var owner = new SkillOwner(first.Kind, label, first.Package,
                Common(group.Select(p => p.PackageVersion), "多个版本"),
                Common(group.Select(p => p.State), "各端配置不同"),
                group.SelectMany(p => p.Servers).Distinct().Order().ToArray(), [], group.Key.Market);
            var entries = new List<CatalogCopy>();
            foreach (var part in group)
            {
                var client = Client(part.Agent);
                var version = part.PackageVersion.Length > 0 ? " · 包版本 " + part.PackageVersion : "";
                entries.Add(new(client.Id, part.Path, part.Version, part.State,
                    label + version + (builtin ? "，随客户端维护。" : "，请在原插件中维护。"),
                    false, -1, part.Path, Servers: part.Servers));
                if (links.TryGetValue(part.Path, out var copies)) entries.AddRange(copies);
            }
            string id = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(group.Key)));
            string warning = group.Any(p => linkedSources.Contains(p.Path))
                ? "中央库引用了提供方目录。原包更新会影响此技能。" : "";
            yield return new CatalogRow(id, false, "", first.Name, first.Description,
                Common(group.Select(p => p.Version), ""), label, warning, entries, [], []) { Owner = owner };
        }
    }
}
