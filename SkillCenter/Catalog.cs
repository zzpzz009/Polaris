using System.Security.Cryptography;
using System.Text.Json;

namespace SkillCenter;

internal sealed record CatalogData(string Version, List<CatalogAgent> Agents, List<CatalogRow> Rows, List<string> Warnings);
internal sealed record CatalogAgent(string Id, string Name, string Target, string Path, string Mode, bool Enabled, bool Shared);
internal sealed record Adoption(string Kind, string Reason, int Following, int Distinct, string SourceId, string[] Uncovered);
internal sealed record CatalogRow(string Id, bool Managed, string Key, string Name, string Description, string Version,
    string Source, string Warning, List<CatalogCopy> Copies, List<string> Pending, List<string> Differences, string Hold = "")
{
    public SkillOwner Owner { get; init; } = Managed ? SkillOwner.Central : SkillOwner.Local;
    public Adoption? Adoption { get; init; }
    internal Skill? CentralSkill { get; init; }
    public string VersionNote { get; init; } = "";
    public Introduction? Intro { get; init; }
    public bool SelfMaintained { get; init; }
    public bool AutoUpdate { get; init; }
    public bool CanSelfVersion { get; init; }
    internal bool Intake => !Managed && Owner.Kind == "local";
}
internal sealed record CatalogCopy(string AgentId, string Path, string Version, string Label, string Detail,
    bool Attention, int Files, string Group, string[]? Dependencies = null, string[]? OptionalServers = null,
    string[]? Servers = null, bool PluginDistribution = false);

internal static class Catalog
{
    private const string Central = "中央技能库";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private sealed record Resource(string Key, string Name, string Version,
        string Description, string Source, bool Disabled, Skill? Local, string Bundle, bool Upstream);

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("技能目录与官方清单不一致，请刷新或在高级管理中核实。");
    }

    private static string Field(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

    private static string DirectoryPath(string input)
    {
        var path = SyncSnapshot.LocalPath(input);
        if (path == null || path.Length <= 3) throw new InvalidDataException("仅支持本机技能目录。");
        var parts = path[3..].Split('\\');
        if (parts.Length < 2 || Names.Equals(parts[0], "Windows") ||
            Names.Equals(parts[0], "Users") && parts.Length <= 2 ||
            parts.Any(s => string.IsNullOrWhiteSpace(s) || s.Any(char.IsControl) ||
                System.Text.RegularExpressions.Regex.IsMatch(s, @"(?i)^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)")))
            throw new InvalidDataException("技能目录范围过大或路径异常，请核实官方配置。");
        return path;
    }

    internal static List<Root> Roots(string overview, string targets, List<Root> defaults)
    {
        using var summary = JsonDocument.Parse(overview);
        using var config = JsonDocument.Parse(targets);
        var info = summary.RootElement;
        var list = config.RootElement.GetProperty("targets");
        Require(!info.GetProperty("isProjectMode").GetBoolean() &&
            info.GetProperty("targetCount").GetInt32() == list.GetArrayLength());
        var source = DirectoryPath(Field(info, "source"));
        var result = new Dictionary<string, Root>(Names);
        foreach (var root in defaults) Add(root);
        foreach (var target in list.EnumerateArray())
            Add(new(Field(target, "name"), Field(target, "path")));
        result.Add(source, new(Central, source));
        return [.. result.Values];

        void Add(Root root)
        {
            var path = DirectoryPath(root.Directory);
            Require(!string.IsNullOrWhiteSpace(root.Agent) && !Names.Equals(source, path) &&
                !path.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase) &&
                !source.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));
            result.TryAdd(path, root with { Directory = path });
        }
    }

    internal static CatalogData Build(string overview, string targets, string diff, string resources, Inventory inventory,
        List<Root>? scannedRoots = null, ProviderResult? providers = null, string? bundles = null)
    {
        try
        {
            var sync = SyncSnapshot.Parse(overview, targets, diff);
            using var summary = JsonDocument.Parse(overview);
            using var config = JsonDocument.Parse(targets);
            using var data = JsonDocument.Parse(resources);
            var info = summary.RootElement;
            var list = config.RootElement;
            var warnings = new List<string>(inventory.Warnings);
            if (providers != null) warnings.AddRange(providers.Warnings);
            if (inventory.Incomplete) warnings.Add("本机扫描不完整，请核对未读到的入口和链接。");
            var observedRoots = scannedRoots ?? inventory.Items.Select(s => s.Root).Distinct().ToList();
            var roots = Roots(overview, targets, observedRoots
                .Where(r => !Names.Equals(DirectoryPath(r.Directory), sync.Source)).ToList());
            var agents = new List<CatalogAgent>();
            var byPath = new Dictionary<string, CatalogAgent>(Names);
            var nonFlat = list.GetProperty("targets").EnumerateArray()
                .Where(t => Field(t, "targetNaming") is not ("" or "flat"))
                .Select(t => Field(t, "name")).ToHashSet();
            foreach (var target in sync.Targets)
            {
                var root = roots.First(r => Names.Equals(r.Directory, target.Path));
                AddAgent(root, target);
                if (target.Uncertain || nonFlat.Contains(target.Name))
                    warnings.Add($"{target.Name} 的命名或同步范围需在官方预览中核实。");
            }
            foreach (var root in roots)
                if (!Names.Equals(root.Directory, sync.Source) && !byPath.ContainsKey(root.Directory) &&
                    inventory.Observed.TryGetValue(root.Directory, out var observed) && observed.Physical.Length > 0)
                    AddAgent(root, null);

            void AddAgent(Root root, SyncSnapshot.Target? target)
            {
                var shared = root.Agent == "共享" || root.Directory.EndsWith(@"\.agents\skills", StringComparison.OrdinalIgnoreCase);
                var agent = new CatalogAgent($"a{agents.Count + 1}", root.Agent, target?.Name ?? "",
                    root.Directory, target?.Mode ?? "", target?.Enabled ?? false, shared);
                Require(byPath.TryAdd(root.Directory, agent));
                agents.Add(agent);
            }

            var sources = new Dictionary<string, Skill>(Names);
            var others = new Dictionary<string, Skill>(Names);
            foreach (var item in inventory.Items.OrderBy(i => i.Path, StringComparer.Ordinal))
            {
                var root = DirectoryPath(item.Root.Directory);
                var path = DirectoryPath(item.Path);
                Require(SyncSnapshot.LocalPath(item.Physical) != null &&
                    path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
                    Names.Equals(Path.GetFileName(path), item.Folder));
                if (Names.Equals(root, sync.Source)) Require(sources.TryAdd(path, item));
                else
                {
                    if (!byPath.ContainsKey(root)) AddAgent(item.Root with { Directory = root }, null);
                    Require(others.TryAdd(path, item));
                }
            }

            var central = Resources(data.RootElement, sync.Source, sources, warnings);
            var enabled = central.Count(r => !r.Disabled);
            Require(sync.SourceCount <= enabled && (sync.SourceCount == 0) == (enabled == 0));
            Require(info.TryGetProperty("variantCount", out var count) ?
                count.GetInt32() == enabled : sync.SourceCount == enabled);
            if (list.TryGetProperty("sourceVariantCount", out var variants)) Require(variants.GetInt32() == enabled);
            if (sources.Count > 0) warnings.Add($"源目录另有 {sources.Count} 个入口不在官方清单中，请核实。");
            if (inventory.Items.Count == 0) warnings.Add("未扫描到本机技能，请核实目录与读取权限。");

            var rows = new List<CatalogRow>();
            var external = new ProviderCatalog(providers, agents);
            var packages = SkillOwner.Bundles(bundles, warnings);
            var groups = new Dictionary<string, string>(StringComparer.Ordinal);
            // A direct flat-name match is a comparison slot, never evidence of ownership.
            var mapped = central.ToDictionary(r => r.Key, _ => new List<Skill>(), Names);
            var packageKeys = central.Where(r => r.Bundle.Length > 0 ||
                r.Local != null && external.IsProtected(r.Local)).Select(r => r.Key).ToHashSet(Names);
            var localOnly = sync.Targets.ToDictionary(t => t.Name, t => t.Changes
                .Where(c => c.Kind == "skill" && (c.Action is "local" or "prune" ||
                    (c.Action == "skip" || c.Foreign) && packageKeys.Contains(c.Folder)))
                .Select(c => c.Folder).ToHashSet(Names));
            var byPhysical = central.Where(r => r.Local?.Physical.Length > 0).ToLookup(r => r.Local!.Physical);
            var candidates = new List<Skill>();
            foreach (var item in others.Values)
            {
                var agent = Agent(item);
                if (external.Reserve(item, agent)) continue;
                var physical = byPhysical[item.Physical].ToArray();
                if (physical.Length == 1) mapped[physical[0].Key].Add(item);
                else if (physical.Length == 0 && agent.Enabled && !nonFlat.Contains(agent.Target) &&
                    !localOnly[agent.Target].Contains(item.Folder) &&
                    Names.Equals(Path.GetDirectoryName(item.Path), agent.Path) &&
                    mapped.TryGetValue(item.Folder, out var copies))
                    copies.Add(item);
                else candidates.Add(item);
            }

            foreach (var resource in central)
            {
                var associated = mapped[resource.Key];
                var row = Row(resource, associated);
                if (resource.Bundle.Length > 0)
                {
                    if (!packages.TryGetValue(resource.Bundle, out var owner))
                        owner = SkillOwner.Bundle(resource.Bundle, "", []);
                    row = row with { Managed = false, Adoption = null, Owner = owner with { Dependencies = row.Owner.Dependencies },
                        Pending = [], Source = "Skillshare 插件包" };
                }
                else if (resource.Local != null && external.Attached(resource.Local, associated, Agent))
                    continue;
                rows.Add(row);
            }
            rows.AddRange(external.Rows());
            foreach (var family in candidates.GroupBy(i => string.IsNullOrWhiteSpace(i.Name)
                ? "path:" + i.Physical : "name:" + i.Name, Names))
                rows.Add(Row(null, [.. family]));
            if (providers?.Home != null)
            {
                var path = Path.GetFullPath(Path.Combine(providers.Home, ".gemini/config/plugins/migrated-settings/skills"));
                var target = sync.Targets.SingleOrDefault(t => Names.Equals(t.Path, path));
                if (target is { Enabled: true, Mode: "copy", Uncertain: false })
                {
                    AttachDistributions(rows, providers, others, target);
                    var standalone = byPath[path];
                    if (!rows.Any(r => r.Pending.Contains(standalone.Id) ||
                        r.Copies.Any(c => c.AgentId == standalone.Id)))
                        agents.Remove(standalone);
                }
            }
            return new(Field(info, "version"), agents, rows, warnings);

            CatalogAgent Agent(Skill item) => byPath[DirectoryPath(item.Root.Directory)];

            CatalogRow Row(Resource? resource, List<Skill> copies)
            {
                var local = resource?.Local;
                var all = new List<Skill>(copies);
                if (local != null) all.Add(local);
                var notes = new List<string>();
                var pending = new List<string>();
                if (resource != null)
                {
                    if (resource.Disabled) notes.Add("中央条目已停用，请核实链接。");
                    if (local == null) notes.Add("未读到中央文件，无法核对副本。");
                    else if (local.Linked) notes.Add("中央目录含链接，需核对实际来源。");
                    if (!resource.Disabled)
                    {
                        foreach (var target in sync.Targets)
                        {
                            var changes = target.Changes.Where(c => c.Kind == "skill" &&
                                Names.Equals(c.Folder, resource.Key)).ToArray();
                            if (changes.Length == 0 || !target.Enabled || nonFlat.Contains(target.Name)) continue;
                            var agentId = byPath[target.Path].Id;
                            bool present = copies.Any(c => Agent(c).Id == agentId) ||
                                others.ContainsKey(Path.Combine(target.Path, resource.Key));
                            if (changes is [{ Action: "link", Foreign: false,
                                Reason: "source only" or "missing (deleted from target)" }] &&
                                !target.Uncertain && !present) pending.Add(agentId);
                            else if (!present || changes.Any(c => c.Action == "link"))
                                notes.Add($"{target.Name} 的预览与本机入口需核实。");
                        }
                    }
                }
                else if (central.Any(r => copies.Any(c => Names.Equals(c.Name, r.Name) || Names.Equals(c.Folder, r.Key))))
                    notes.Add("中央库有同名条目，尚未确认归属。");

                var differences = Differences(all);
                if (differences.Count > 0) notes.Add("文件有差异，请先核对。");
                if (all.Any(s => s.Issues.Count != 0 || string.IsNullOrWhiteSpace(s.Name) ||
                    s.Files.Count(f => Names.Equals(f.Relative, "SKILL.md")) != 1))
                    notes.Add("名称或文件读取不完整。");
                if (all.Any(s => s.Source.Length != 0 || s.Root.Owner == "系统/插件只读" ||
                    s.Files.Any(f => f.Relative.EndsWith("-managed-skill", StringComparison.OrdinalIgnoreCase))))
                    notes.Add("存在原安装器标记或系统入口，请核对维护方式。");
                if (all.Select(s => s.Name).Distinct(Names).Count() > 1)
                    notes.Add("声明名称不一致，路径匹配不代表已接管。");
                if (resource != null && copies.Any(c => c.Physical != local?.Physical &&
                    (c.Linked || c.Source.Length > 0 || sync.Explain(c).Label is "保留本地副本" or "其他工具维护")))
                    notes.Add("有独立维护或链接入口，匹配路径仅用于比对。");
                bool needsReview = notes.Count > 0;
                var versions = all.Select(s => s.Version).Distinct().ToArray();
                if (versions.Any(string.IsNullOrWhiteSpace)) notes.Add("部分版本未知。");
                if (versions.Count(v => v.Length > 0) > 1) notes.Add("版本不同。");

                var entries = new List<CatalogCopy>();
                foreach (var item in copies)
                {
                    var agent = Agent(item);
                    var advice = sync.Explain(item);
                    if (advice.Label == "跟随来源" && (local == null || item.Physical != local.Physical))
                        advice = new("需核实", "链接未与中央实际路径对应。", true);
                    if (item.Issues.Count != 0 || item.Source.Length > 0 || item.Root.Owner == "系统/插件只读")
                        advice = new("需核实", string.Join(" ", new[] { advice.Detail, item.Source,
                            item.Issues.FirstOrDefault() }.Where(s => !string.IsNullOrEmpty(s))), true);
                    if (item.Linked && item.Physical != local?.Physical)
                        advice = advice with { Attention = true, Detail = advice.Detail + " 链接可能与其他入口共用文件。" };
                    if (!groups.TryGetValue(item.Physical, out var group))
                        groups[item.Physical] = group = $"P{groups.Count + 1}";
                    entries.Add(new(agent.Id, item.Path, item.Version, advice.Label, advice.Detail,
                        advice.Attention, item.Files.Count, group, item.Dependencies, item.OptionalServers));
                }

                // Presence and matching hashes alone do not prove that an entry follows the central directory.
                Adoption? Assess()
                {
                    int distinct = copies.Select(c => c.Physical).Distinct(Names).Count();
                    if (resource != null)
                    {
                        if (copies.Count == 0) return null;
                        int following = local is { Linked: false } ? copies.Count(c => c.Linked &&
                            Names.Equals(c.Physical, local.Physical) && c.Issues.Count == 0) : 0;
                        bool linked = following == copies.Count && !needsReview && pending.Count == 0;
                        return new(linked ? "linked" : "partial", linked
                            ? "这些入口指向同一份文件，修改中央版本会直接生效。"
                            : "仅统计已核实指向中央文件的入口。独立副本和待新增目标请逐项核对。",
                            following, distinct, "", []);
                    }

                    var present = entries.Select(e => e.AgentId).ToHashSet();
                    var absent = agents.Where(a => a.Enabled && !present.Contains(a.Id)).Select(a => a.Id).ToArray();
                    string reason = needsReview ? notes[0] :
                        versions.Length != 1 ? "版本声明不一致，请核对文件。" :
                        inventory.Incomplete ? "扫描不完整，请核对后刷新。" :
                        copies.Any(c => c.Linked || !Names.Equals(c.Path, c.Physical)) ? "存在链接入口，请核对实际维护位置。" :
                        copies.Any(c => c.Name != c.Folder || !Names.Equals(Path.GetDirectoryName(c.Path), c.Root.Directory))
                            ? "名称或目录层级不同，请核对收集范围。" :
                        entries.Any(e => e.Label != "仅在本机") || present.Count != entries.Count ||
                            copies.Any(c => nonFlat.Contains(Agent(c).Target))
                            ? "存在未确认的维护方式，请先核对各端状态。" : "";
                    if (reason.Length > 0) return new("review", reason, 0, distinct, "", absent);
                    var proposed = copies.Select(Agent).OrderByDescending(a => a.Shared).First();
                    return new(distinct > 1 ? "same" : "single", distinct > 1
                        ? "已扫描的目录和文件内容一致。只需收集一份，其他副本仍需核对。"
                        : "仅发现一处本机副本，请确认是否需要跨端使用。",
                        0, distinct, proposed.Id, absent);
                }

                var first = copies.FirstOrDefault();
                string id = resource == null
                    ? Hash(copies.Select(s => new { s.Path, s.Physical, s.Name, s.Version, s.Source, s.Root.Owner,
                        s.Linked, s.Issues, Content = Review.Fingerprint(s), Agent(s).Target }))
                    : Hash(new { sync.Source, resource.Key });
                return new(id, resource != null, resource?.Key ?? "",
                    resource?.Name ?? (string.IsNullOrWhiteSpace(first!.Name) ? first.Folder : first.Name),
                    resource?.Description ?? first!.Description,
                    resource?.Version ?? (versions.Length == 1 ? versions[0] : ""),
                    resource?.Source ?? copies.FirstOrDefault(s => s.Source.Length > 0)?.Source ?? "",
                    string.Join(" ", notes), entries, pending, differences)
                {
                    CentralSkill = local,
                    Adoption = Assess(),
                    Owner = (resource == null ? SkillOwner.Local : resource.Upstream ? SkillOwner.Upstream : SkillOwner.Central)
                        with
                        {
                            Dependencies = all.SelectMany(s => s.Dependencies).Distinct().Order().ToArray(),
                            Family = (resource == null || local != null) && all.Select(s => s.Family).Distinct().Take(2).ToArray() is [var familyId]
                                ? familyId : "",
                            OptionalServers = resource == null
                                ? all.SelectMany(s => s.OptionalServers).Distinct().Order(StringComparer.Ordinal).ToArray()
                                : local?.OptionalServers ?? []
                        }
                };
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or
            KeyNotFoundException or ArgumentException or FormatException)
        {
            throw new InvalidDataException("无法核实官方数据，请刷新后重试。", ex);
        }
    }

    private static string Hash<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // A provider path is still read-only. Only a configured copy target plus the
    // native manifest can establish distribution, even when two skills match.
    internal static void AttachDistributions(List<CatalogRow> rows, ProviderResult providers,
        Dictionary<string, Skill> others, SyncSnapshot.Target target)
    {
        var sources = rows.Where(r => r.Managed && r.CentralSkill != null).ToDictionary(r => r.Key, Names);
        foreach (var plugin in rows.Where(r => r.Owner is
            { Kind: "plugin", Package: "migrated-settings", Origin: "Antigravity" }).ToList())
        {
            if (plugin.Copies is not [var copy] || !providers.ManagedCopies.Contains(copy.Path) ||
                !others.TryGetValue(copy.Path, out var item) || item.Linked ||
                !Names.Equals(item.Path, item.Physical) || !Names.Equals(Path.GetDirectoryName(item.Path), target.Path) ||
                !sources.TryGetValue(item.Folder, out var row) || row.CentralSkill is not { Linked: false } source ||
                row.Name != item.Name || item.Name != plugin.Name || item.Folder != item.Name) continue;
            var differences = Differences([WithoutCache(source), WithoutCache(item)]);
            bool changed = differences.Count > 0 || item.Issues.Count != 0 || source.Issues.Count != 0 ||
                target.Changes.Any(c => c.Kind == "skill" && Names.Equals(c.Folder, row.Key));
            bool ready = !changed && row.Adoption?.Kind == "linked";
            row.Copies.Add(copy with
            {
                Label = changed ? "副本需核对" : "受管副本",
                Detail = "migrated-settings · " + copy.Label + "。Skillshare 复制同步，修改请在中央库进行。",
                Attention = changed, Files = item.Files.Count, PluginDistribution = true, Servers = [],
                Dependencies = item.Dependencies, OptionalServers = item.OptionalServers
            });
            row.Differences.AddRange(differences);
            rows[rows.IndexOf(row)] = row with
            {
                Adoption = new(ready ? "distributed" : "partial", changed
                    ? "Antigravity 副本需核对。同步可能覆盖本地修改，请先备份。"
                    : ready ? "原客户端直接跟随中央库，Antigravity 通过 Skillshare 复制同步。"
                    : "Antigravity 使用受管副本，请核对其他入口。",
                    row.Adoption?.Following ?? 0, (row.Adoption?.Distinct ?? 0) + 1, "", []),
                Warning = changed ? (row.Warning + " Antigravity 副本需核对。").Trim() : row.Warning
            };
            rows.Remove(plugin);
        }
    }

    // Exclude generated bytecode from distribution and version comparisons only.
    internal static Skill WithoutCache(Skill s) => s with
    {
        Files = s.Files.Where(f => !(f.Relative.Split('/').Contains("__pycache__") &&
            f.Relative.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase))).ToList(),
        Directories = s.Directories.Where(d => !d.Split('/').Contains("__pycache__")).ToList()
    };

    private static List<Resource> Resources(JsonElement data, string source, Dictionary<string, Skill> sources,
        List<string> warnings)
    {
        var entries = data.GetProperty("resources");
        var result = new List<Resource>();
        if (data.TryGetProperty("sourceLinkWarnings", out var links) && links.ValueKind != JsonValueKind.Null &&
            links.GetArrayLength() > 0) warnings.Add("官方报告来源链接异常，请核实。");
        if (entries.ValueKind == JsonValueKind.Null) return result;
        foreach (var row in entries.EnumerateArray())
        {
            var key = Field(row, "flatName");
            var relative = Field(row, "relPath").Replace('\\', '/');
            var path = DirectoryPath(Field(row, "sourcePath"));
            var name = Field(row, "name");
            Require(Field(row, "kind") == "skill" && key.Length > 0 &&
                key == relative.Replace("/", "__") && Names.Equals(path, source + "\\" + relative.Replace('/', '\\')) &&
                Names.Equals(Path.GetFileName(path), name));
            sources.Remove(path, out var local);
            string description = Field(row, "description");
            string version = Field(row, "metadataVersion");
            if (version.Length > 0 && local?.Version.Length > 0 && version != local.Version)
                warnings.Add($"{key} 的声明版本与官方元数据不符。");
            var origin = Field(row, "source");
            bool upstream = Field(row, "repoUrl").Length > 0 || Field(row, "repoKey").Length > 0 ||
                Field(row, "type") is "github" or "github-subdir" or "git" or "gitlab" or "url" or "tracked" ||
                (row.TryGetProperty("isInRepo", out var tracked) && tracked.ValueKind == JsonValueKind.True) ||
                (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh" or "git");
            result.Add(new(key, name, local?.Version.Length > 0 ? local.Version : version,
                description.Length > 0 ? description : local?.Description ?? "", origin,
                row.GetProperty("disabled").GetBoolean(), local, Field(row, "bundle"), upstream));
        }
        return result;
    }

    private static List<string> Differences(List<Skill> all)
    {
        if (all.Count < 2) return [];
        var result = new List<string>();
        var files = all.SelectMany(s => s.Files).GroupBy(f => f.Relative, StringComparer.Ordinal);
        foreach (var group in files.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            bool missing = group.Count() != all.Count;
            if (!missing && group.Select(f => f.Hash).Distinct().Count() == 1) continue;
            if (result.Count == 12)
            {
                result.Add("另有差异，请查看详细诊断。");
                break;
            }
            var detail = missing
                ? "未读到文件的入口为 " + string.Join("、", all.Where(s => !s.Files.Any(f => f.Relative == group.Key))
                    .Select(s => s.Root.Agent).Distinct())
                : "内容不同";
            result.Add($"{group.Key} · {Review.Tag(group.Key)} · {detail}");
        }
        if (all.Any(s => !s.Directories.SequenceEqual(all[0].Directories)))
            result.Add("目录结构不同。");
        return result;
    }
}
