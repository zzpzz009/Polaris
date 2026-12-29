using System.Text.Json;

namespace SkillCenter;

internal sealed record SyncAdvice(string Label, string Detail, bool Attention);

internal sealed class SyncSnapshot
{
    internal sealed record Change(string Folder, string Action, string Reason, string Kind, bool Foreign);
    internal sealed record Target(string Name, string Path, string Mode, bool Enabled, bool Uncertain, Change[] Changes);

    private readonly string source;
    private readonly List<Target> targets = [];
    internal IReadOnlyList<Target> Targets => targets;
    internal string Source => source;
    internal int TargetCount => targets.Count;
    internal int SourceCount { get; }

    private SyncSnapshot(string source, int count) => (this.source, SourceCount) = (source, count);

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Skillshare 返回不完整或不一致，请刷新后核实。");
    }

    private static string Text(JsonElement element, string key)
    {
        var value = element.GetProperty(key).GetString();
        Require(!string.IsNullOrWhiteSpace(value));
        return value!;
    }

    internal static string? LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0])) return null;
        var result = Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        if (result.Length > 3 && result[3..].Split('\\').Any(part => part.Length == 0 ||
            part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return null;
        return result;
    }

    private static string DirectoryPath(string path) => LocalPath(path) ??
        throw new InvalidDataException("无法核实 Skillshare 的本机目录。");

    private static bool Any(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null && value.GetArrayLength() > 0;

    internal static SyncSnapshot Parse(string overview, string targets, string diff)
    {
        using var summary = JsonDocument.Parse(overview);
        using var config = JsonDocument.Parse(targets);
        using var plan = JsonDocument.Parse(diff);
        var info = summary.RootElement;
        var list = config.RootElement;
        var data = plan.RootElement;
        var count = info.GetProperty("skillCount").GetInt32();
        Require(!info.GetProperty("isProjectMode").GetBoolean() && count >= 0 &&
            count == list.GetProperty("sourceSkillCount").GetInt32() &&
            info.GetProperty("targetCount").GetInt32() == list.GetProperty("targets").GetArrayLength());
        var result = new SyncSnapshot(DirectoryPath(Text(info, "source")), count);
        var differences = data.GetProperty("diffs").EnumerateArray().ToDictionary(d => Text(d, "target"));
        // Go serializes a nil slice as null. Both null and [] mean no conflicts.
        Require(data.TryGetProperty("folder_conflicts", out _));
        bool incomplete = Any(data, "folder_conflicts") || Any(data, "unavailable_source_links");
        foreach (var target in list.GetProperty("targets").EnumerateArray())
        {
            var name = Text(target, "name");
            Require(differences.Remove(name, out var row));
            var mode = Text(target, "mode");
            Require(mode is "merge" or "copy" or "symlink");
            bool enabled = target.GetProperty("skillsEnabled").GetBoolean();
            var changes = row.GetProperty("items").EnumerateArray().Select(i => new Change(
                Text(i, "skill"), Text(i, "action"), Text(i, "reason"), Text(i, "kind"),
                i.TryGetProperty("foreign", out var foreign) && foreign.GetBoolean())).ToArray();
            Require(changes.All(c => c.Kind == "agent" || enabled && c.Kind == "skill"));
            bool uncertain = incomplete || Any(target, "warnings") || Any(row, "warnings") ||
                changes.Any(c => c.Kind == "skill" && (c.Folder.StartsWith('(') ||
                    c.Folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0));
            result.targets.Add(new(name, DirectoryPath(Text(target, "path")), mode, enabled, uncertain, changes));
        }
        Require(differences.Count == 0);
        return result;
    }

    private static bool Same(string? left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // A missing destination has no local package to compare. Match the directory name only.
    internal string[] Pending(Skill item) => targets
        .Where(t => t.Enabled && !t.Uncertain && t.Changes.Count(c => c.Kind == "skill" &&
            Same(c.Folder, item.Folder)) == 1 && t.Changes.Any(c => c.Kind == "skill" &&
            Same(c.Folder, item.Folder) && c.Action == "link" &&
            c.Reason is "source only" or "missing (deleted from target)"))
        .Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();

    internal SyncAdvice Explain(Skill item)
    {
        static SyncAdvice Advice(string label, string detail, bool attention = true) =>
            new(label, detail, attention);
        static SyncAdvice Unknown() => Advice("需核实", "请在官方页面核对目标路径、链接和同步预览。");

        if (LocalPath(item.Path) is not { } path) return Unknown();
        var matches = targets.Where(t => Same(Path.GetDirectoryName(path), t.Path)).ToArray();
        if (matches.Length == 0)
        {
            // A nested package may be affected by synchronization of its enclosing folder.
            if (targets.Any(t => Same(path, t.Path) ||
                path.StartsWith(Path.EndsInDirectorySeparator(t.Path) ? t.Path : t.Path + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))) return Unknown();
            return Advice("未列为目标", "此目录不在当前目标中。如需加入，请先核对官方配置。", false);
        }
        if (matches.Length != 1 || !Same(Path.GetFileName(path), item.Folder)) return Unknown();
        var target = matches[0];
        if (!target.Enabled) return Advice("已停用", "此目标已关闭技能同步。启用前请核对现有内容。", false);
        var rows = target.Changes.Where(c => Same(c.Folder, item.Folder)).ToArray();
        var skills = rows.Where(c => c.Kind == "skill").ToArray();
        if (skills.Length > 1) return Unknown();
        var change = skills.SingleOrDefault();
        if (change?.Action == "prune") return Advice("可能移除", "官方预览列为清理项，请先备份本地内容。");
        if (change?.Action == "update")
            return !target.Uncertain && change.Reason == "content changed"
                ? Advice("同步将变更", "普通同步预计会更新此入口，请先比对并备份。")
                : Advice("可能变更", "官方预览标记为更新，原因可能包括读取失败。请在同步页核实。");
        if (target.Uncertain || item.Issues.Count != 0 || LocalPath(item.Physical) is not { } physical) return Unknown();
        if (change != null)
            return change switch
            {
                { Action: "local", Foreign: true } or
                { Action: "skip", Reason: "link from another tool (sync --force to replace)" } =>
                    Advice("其他工具维护", "请到原工具核对来源，避免多处写入。"),
                { Action: "local", Foreign: false, Reason: "local only" } =>
                    Advice("仅在本机", "普通同步不会自动接管这份技能。"),
                { Action: "skip", Foreign: false, Reason: "local copy (sync --force to replace)" } =>
                    Advice("保留本地副本", "普通同步预计跳过，强制同步可能覆盖。请先备份。"),
                _ => Unknown()
            };
        if (rows.Length != 0) return Unknown();
        if (item.Linked && SourceCount > 0 && !Same(physical, path) && Same(physical, Path.Combine(source, item.Folder)))
            return Advice("跟随来源", "来源更新会直接影响这里，无需再同步。修改前请核对中央库。", false);
        if (!item.Linked && Same(path, physical) && target.Mode == "copy")
            return Advice("未列出变更", "预览未列出此副本，仍可能有手动修改。请先比对并备份。");
        return Unknown();
    }
}
