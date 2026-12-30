using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkillCenter;

// A catalog key is scoped to the official source directory. Unknown provenance
// defaults to a local record, never permission to edit an installed skill.
internal sealed class VersionBook(string directory)
{
    internal sealed record Plan(string Fingerprint, int Patch);
    internal sealed record Revision(string Fingerprint, int Patch, bool Self, Plan? Pending = null)
    {
        internal string Number => $"0.1.{Patch}";
    }

    readonly string file = Path.Combine(directory, "versions.json");
    readonly JsonSerializerOptions format = new() { RespectRequiredConstructorParameters = true };
    const string Marker = " # Polaris SkillCenter";

    Dictionary<string, Revision> Read()
    {
        LocalStorage.Check(directory);
        var attr = LocalStorage.Attributes(file);
        if (attr == null) return [];
        if (attr.Value.HasFlag(FileAttributes.ReparsePoint) || new FileInfo(file).Length > 4 * 1024 * 1024)
            throw new InvalidDataException();
        var values = JsonSerializer.Deserialize<Dictionary<string, Revision>>(File.ReadAllBytes(file), format);
        static bool Digest(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);
        if (values == null || values.Any(p => !Digest(p.Key) || p.Value == null ||
            !Digest(p.Value.Fingerprint) || p.Value.Patch < 0 ||
            p.Value.Pending is { } plan && (!Digest(plan.Fingerprint) || plan.Patch < 0))) throw new InvalidDataException();
        return values;
    }

    void Save(Dictionary<string, Revision> values)
    {
        Directory.CreateDirectory(directory);
        LocalStorage.Check(directory);
        var temp = Path.Combine(directory, Guid.NewGuid() + ".tmp");
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, values, format);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    static bool Writable(CatalogRow row, Skill skill)
    {
        if (skill.Root.Owner == "系统/插件只读" || row.Owner.Kind != "central" || skill.Linked || skill.Source.Length != 0 ||
            skill.Name != row.Name || skill.Path != skill.Physical || row.Source.Length != 0 ||
            skill.Files.Any(f => f.Relative.EndsWith("-managed-skill", StringComparison.OrdinalIgnoreCase)))
            return false;
        for (var dir = new DirectoryInfo(skill.Path); dir != null; dir = dir.Parent)
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                LocalStorage.Attributes(Path.Combine(dir.FullName, ".git")) != null ||
                LocalStorage.Attributes(Path.Combine(dir.FullName, ".skillshare-meta.json")) != null) return false;
            if (Review.Names.Equals(dir.FullName, skill.Root.Directory)) return true;
        }
        return false;
    }

    // Insert only our scalar. Preserve BOM, line endings, front matter and body byte-for-byte.
    static byte[] WithVersion(byte[] original, Skill skill, string number)
    {
        var utf8 = new UTF8Encoding(false, true);
        var text = utf8.GetString(original);
        var newline = text.IndexOf('\n');
        if (newline <= 0 || text[..newline].TrimStart('\uFEFF').TrimEnd() != "---") throw new InvalidDataException();
        var nl = text[newline - 1] == '\r' ? "\r\n" : "\n";
        var start = newline + 1;
        int originalLength = text.Length;
        var close = Regex.Match(text[start..], @"(?m)^---[ \t]*\r?$");
        if (!close.Success || close.Index > 60000) throw new InvalidDataException();
        var header = text.Substring(start, close.Index);
        var field = $"version: \"{number}\"";
        if (skill.Version.Length != 0)
        {
            var previous = $"version: \"{skill.Version}\"";
            var match = Regex.Match(header, @"(?m)^ +" + Regex.Escape(previous) + ",?" + Marker + @"\r?$");
            if (!match.Success) throw new InvalidDataException();
            var pos = start + header.IndexOf(previous, match.Index, StringComparison.Ordinal);
            text = text.Remove(pos, previous.Length).Insert(pos, field);
        }
        else
        {
            var meta = Regex.Match(header, @"(?m)^metadata:[ \t]*(?:#.*)?\r?\n(?:[ \t]*(?:#.*)?\r?\n)*( +)\S", RegexOptions.NonBacktracking);
            var flow = Regex.Match(header, @"(?m)^metadata:[ \t]*\{");
            if (meta.Success)
                text = text.Insert(start + meta.Groups[1].Index, meta.Groups[1].Value + field + Marker + nl);
            else if (flow.Success)
                text = text.Insert(start + flow.Index + flow.Length, nl + "  " + field + "," + Marker + nl + "  ");
            else
                text = text.Insert(start + close.Index, "metadata:" + nl + "  " + field + Marker + nl);
        }
        var issues = new List<string>();
        var (name, description, version) = InventoryScanner.Fields(text, issues);
        if (issues.Count != 0 || name != skill.Name || description != skill.Description || version != number ||
            utf8.GetByteCount(text.AsSpan(0, start + close.Index + text.Length - originalLength + 3)) > 64000)
            throw new InvalidDataException();
        return utf8.GetBytes(text);
    }

    static string Write(CatalogRow row, Skill skill, string number, Action<string> prepare)
    {
        LocalStorage.Check(skill.Root.Directory);
        var before = InventoryScanner.Read(skill.Root, skill.Path);
        if (!Review.Same(before, skill) || !Writable(row, before)) throw new InvalidDataException();
        var entry = before.Files.Single(f => f.Relative.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase));
        if (entry.Bytes > 4 * 1024 * 1024) throw new InvalidDataException();
        string path = Path.Combine(before.Path, entry.Relative);
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var original = new byte[entry.Bytes];
        input.ReadExactly(original);
        if (input.Length != entry.Bytes || Convert.ToHexStringLower(SHA256.HashData(original)) != entry.Hash)
            throw new InvalidDataException();
        var bytes = WithVersion(original, before, number);
        var files = before.Files.Select(f => f == entry
            ? f with { Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)), Bytes = bytes.Length } : f).ToList();
        var result = Review.Fingerprint(Catalog.WithoutCache(before with { Files = files }));
        // Save intent first. A crash after replacement is reconciled on the next scan.
        prepare(result);
        var temp = Path.Combine(before.Path, Guid.NewGuid() + ".tmp");
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes);
            if (!Writable(row, before) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                !File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw new InvalidDataException();
            File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
        return result;
    }

    internal CatalogData Apply(CatalogData catalog, out bool written, CatalogRow? claim = null)
    {
        written = false;
        var rows = new List<CatalogRow>();
        var warnings = new List<string>(catalog.Warnings);
        bool dirty = false, claimed = false;
        try
        {
            var values = Read();
            foreach (var row in catalog.Rows)
            {
                rows.Add(row);
                if (!row.Managed || row.CentralSkill is not { } skill || skill.Issues.Count != 0) continue;
                try
                {
                    var identity = JsonSerializer.SerializeToUtf8Bytes(new { skill.Physical, row.Owner.Kind, row.Source });
                    var key = Convert.ToHexStringLower(SHA256.HashData(identity));
                    var previous = values.GetValueOrDefault(key);
                    if (previous?.Pending is { } plan)
                    {
                        previous = skill.Version == $"0.1.{plan.Patch}"
                            ? new Revision(plan.Fingerprint, plan.Patch, true)
                            : previous with { Pending = null };
                        values[key] = previous;
                        dirty = true;
                    }
                    bool self = previous?.Self == true && previous.Number == skill.Version &&
                        previous.Number == row.Version && Writable(row, skill);
                    if (row.Version.Length > 0 && !self) continue;
                    bool request = claim?.Id == row.Id;
                    bool eligible = !self && row.Version.Length == 0 && Writable(row, skill);
                    if (request && (!eligible || previous == null || !claim!.CanSelfVersion || claim.CentralSkill == null ||
                        !Review.Same(skill, claim.CentralSkill))) throw new InvalidDataException();

                    var fingerprint = Review.Fingerprint(Catalog.WithoutCache(skill));
                    int patch = previous == null ? 0 : previous.Fingerprint == fingerprint
                        ? previous.Patch : checked(previous.Patch + 1);
                    var next = new Revision(fingerprint, patch, self || request);
                    if (request || self && next != previous)
                    {
                        var updated = Write(row, skill, next.Number, expected =>
                        {
                            values[key] = previous! with { Pending = new Plan(expected, next.Patch) };
                            Save(values);
                        });
                        next = next with { Fingerprint = updated };
                        written = true;
                        claimed |= request;
                    }
                    if (next != previous) { values[key] = next; dirty = true; }
                    rows[^1] = row with
                    {
                        Version = next.Number,
                        VersionNote = next.Self ? "自维护 · 已写入 SKILL.md" : "中心记录 · 原文件未声明版本",
                        SelfMaintained = next.Self,
                        CanSelfVersion = eligible && !request
                    };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                    ArgumentException or OverflowException)
                {
                    warnings.Add($"{row.Name} 的版本未能更新，请核对文件和维护来源后刷新。");
                }
            }
            if (claim != null && !claimed) warnings.Add("未切换为自维护，请核对当前内容和文件权限。");
            if (dirty) Save(values);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            warnings.Add("版本记录无法读写，请核对数据目录后刷新。未重置原记录。");
            return catalog with { Warnings = warnings };
        }
        return catalog with { Rows = rows, Warnings = warnings };
    }
}
