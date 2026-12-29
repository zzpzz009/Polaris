using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace SkillCenter;

public static class InventoryScanner
{
    public static List<Root> Defaults(string home) =>
    [
        new("共享", Path.Combine(home, ".agents", "skills")),
        new("Codex", Path.Combine(home, ".codex", "skills")),
        new("Claude Code", Path.Combine(home, ".claude", "skills")),
        new("Cursor", Path.Combine(home, ".cursor", "skills")),
        new("Antigravity", Path.Combine(home, ".gemini", "config", "skills")),
        new("AG 旧目录", Path.Combine(home, ".gemini", "antigravity", "skills")),
        new("AG CLI", Path.Combine(home, ".gemini", "antigravity-cli", "skills"))
    ];

    static bool ReadError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    static bool IsLink(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

    static bool HasManifest(string directory)
    {
        FileAttributes flags;
        try { flags = File.GetAttributes(Path.Combine(directory, "SKILL.md")); }
        catch (FileNotFoundException) { return false; }
        if (IsLink(flags) || flags.HasFlag(FileAttributes.Directory))
            throw new IOException("SKILL.md 是链接或目录，已跳过");
        return true;
    }

    internal static HashSet<string> NewEntrances() => new(StringComparer.Ordinal);

    // Check each component before opening a child through a junction or symbolic link.
    static void RequireLocal(DirectoryInfo dir, int hops = 0)
    {
        if (hops > 32) throw new IOException("目录链接层级过深");
        if (dir.FullName.StartsWith(@"\\", StringComparison.Ordinal)
            || new DriveInfo(dir.Root.FullName).DriveType == DriveType.Network)
            throw new IOException("仅支持本机目录");
        var chain = new Stack<DirectoryInfo>();
        for (var part = dir; part != null; part = part.Parent) chain.Push(part);
        while (chain.TryPop(out var part))
        {
            if (part.LinkTarget is not { } target) continue;
            RequireLocal(new DirectoryInfo(Path.GetFullPath(target, part.Parent?.FullName ?? part.FullName)), hops + 1);
        }
    }

    public static Inventory Scan(IEnumerable<Root> roots, CancellationToken token = default)
    {
        var result = new Inventory([], []);
        token.ThrowIfCancellationRequested();
        const string conflict = "重叠目录复读不一致或读取不完整，请重新扫描";
        var observed = result.Observed;
        var entrances = NewEntrances();
        var byPhysical = new Dictionary<string, Skill>(StringComparer.Ordinal);
        foreach (var root in roots)
            Discover(root, root.Directory, 0);
        // An overlapping root may start several levels below a directory enumerated later.
        // Reconfirm the directory identity and manifest presence before exposing the snapshot.
        foreach (var (path, state) in observed)
        {
            token.ThrowIfCancellationRequested();
            if (state.Physical.Length == 0) continue;
            try
            {
                RequireLocal(new DirectoryInfo(path));
                if (result.MissingFromTree(path) || FinalDirectory(path) != state.Physical ||
                    HasManifest(path) != state.Manifest) Flag(path);
            }
            catch (Exception ex) when (ReadError(ex)) { Flag(path); }
        }
        foreach (var item in result.Items)
            if (result.DirectoryConflict(item)) Flag(item.Path);
        foreach (var item in byPhysical.Values)
            for (var parent = Path.GetDirectoryName(item.Physical); parent != null; parent = Path.GetDirectoryName(parent))
                if (byPhysical.TryGetValue(parent, out var outer) && Review.OverlapConflict(outer, item))
                    Flag(parent);
        return result;

        void Flag(string path)
        {
            result.Incomplete = true;
            result.Warnings.Add($"{path} · {conflict}");
            string prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
            foreach (var item in result.Items)
                if (item.Path == path || item.Physical == path || item.Path.StartsWith(prefix,StringComparison.Ordinal)
                    || item.Physical.StartsWith(prefix,StringComparison.Ordinal))
                    if (!item.Issues.Contains(conflict)) item.Issues.Add(conflict);
        }

        void Discover(Root root, string path, int depth)
        {
            token.ThrowIfCancellationRequested();
            void Warn(string message) => result.Warnings.Add($"{root.Agent} · {path} · {message}");
            bool optionalRoot = depth == 0;
            string entry = path;
            bool Record(string physical, bool manifest)
            {
                var state = (physical, manifest);
                bool mismatch = !observed.TryAdd(entry, state) && observed[entry] != state;
                if (physical.Length > 0 && !observed.TryAdd(physical, state) && observed[physical] != state)
                    mismatch = true;
                if (!mismatch) return true;
                Flag(entry);
                if (physical.Length > 0 && physical != entry) Flag(physical);
                return false;
            }
            try
            {
                var dir = new DirectoryInfo(path);
                entry = Path.TrimEndingDirectorySeparator(dir.FullName);
                if (depth == 0) RequireLocal(dir);
                bool linked = IsLink(File.GetAttributes(dir.FullName));
                optionalRoot = false;
                if (depth > 1 && linked)
                {
                    result.Incomplete = true;
                    Warn("已跳过嵌套链接，清点不完整");
                    return;
                }
                if (linked && depth > 0) RequireLocal(dir);
                // Record absence too, otherwise a disappearing manifest bypasses de-duplication.
                bool manifest = HasManifest(dir.FullName);
                if (!Record(FinalDirectory(dir.FullName), manifest)) return;
                if (manifest)
                {
                    var skill = Read(root, dir.FullName, token);
                    if (skill.Physical != observed[entry].Physical && !Record(skill.Physical, true)) return;
                    // De-duplicate the listing, not evidence that the underlying files changed.
                    bool duplicate = !entrances.Add(skill.Path);
                    var first = duplicate ? result.Items.First(item => item.Path == skill.Path)
                        : byPhysical.GetValueOrDefault(skill.Physical);
                    if (first != null && !Review.Same(first, skill))
                    {
                        result.Incomplete = true;
                        if (!first.Issues.Contains(conflict)) first.Issues.Add(conflict);
                        skill.Issues.Add(conflict);
                    }
                    if (duplicate)
                    {
                        Warn("已由其他扫描根收录，未重复计入");
                        foreach (var issue in skill.Issues) Warn(issue);
                        return;
                    }
                    byPhysical.TryAdd(skill.Physical, skill);
                    result.Items.Add(skill);
                    if (skill.Issues.Count != 0) result.Incomplete = true;
                    foreach (var issue in skill.Issues) Warn(issue);
                    return;
                }
                if (linked && depth > 0)
                {
                    result.Incomplete = true;
                    Warn("链接目录缺少 SKILL.md，已跳过，清点不完整");
                    return;
                }
                if (depth >= 32)
                {
                    result.Incomplete = true;
                    Warn("嵌套层级过深，清点不完整");
                    return;
                }
                bool empty = true;
                var children = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    empty = false;
                    if (child.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                    if (child.Name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                    {
                        // This directory had no manifest just before enumeration.
                        Flag(entry);
                        continue;
                    }
                    if (child is DirectoryInfo)
                    {
                        children.Add(child.Name);
                        Discover(root, child.FullName, depth + 1);
                    }
                    else if (IsLink(child.Attributes)) Warn($"已跳过链接 {child.Name}");
                }
                foreach (var directory in new[] { entry, observed[entry].Physical })
                    if (!result.Children.TryAdd(directory, children) && !result.Children[directory].SetEquals(children))
                        Flag(directory);
                if (children.Count == 0) Warn(empty ? "空目录" : "未找到 SKILL.md");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Record("", false);
                if (!optionalRoot) result.Incomplete = true;
                Warn("目录或入口不存在，可能是失效链接");
            }
            catch (Exception ex) when (ReadError(ex))
            {
                // Rejected roots are not missing roots. Never schedule another lookup.
                Flag(entry);
                Warn($"读取失败 · {ex.Message}");
            }
        }
    }

    public static Skill Read(Root root, string directory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        RequireLocal(new DirectoryInfo(path));
        var physical = FinalDirectory(path);
        if (!HasManifest(physical)) throw new IOException("此目录缺少 SKILL.md");
        if (path.Split(Path.DirectorySeparatorChar).Contains(".system", StringComparer.OrdinalIgnoreCase)
            || physical.Split(Path.DirectorySeparatorChar).Contains(".system", StringComparer.OrdinalIgnoreCase))
            root = root with { Owner = "系统/插件只读" };
        var linked = !string.Equals(path, physical, StringComparison.OrdinalIgnoreCase)
            || IsLink(File.GetAttributes(path));
        var files = new List<EntryFile>();
        var directories = new List<string>();
        var issues = new List<string>();
        var buffer = new byte[64 * 1024];
        string? header = null, agentMetadata = null;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(physical));
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (IsLink(File.GetAttributes(dir.FullName)))
                {
                    issues.Add($"已跳过链接，文件树不完整 · {dir.Name}");
                    continue;
                }
                foreach (var child in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (child.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                    var relative = Path.GetRelativePath(physical, child.FullName).Replace('\\', '/');
                    try
                    {
                        if (IsLink(child.Attributes))
                        {
                            issues.Add($"已跳过链接，文件树不完整 · {relative}");
                            continue;
                        }
                        if (child is DirectoryInfo subdir)
                        {
                            directories.Add(relative);
                            pending.Push(subdir);
                            continue;
                        }
                        using var stream = File.OpenRead(child.FullName);
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        bool manifest = relative.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase);
                        // Validate the entire manifest while hashing. Keep decoder state across buffers.
                        var decoder = manifest ? new UTF8Encoding(false, true).GetDecoder() : null;
                        char[] text = manifest ? new char[buffer.Length + 1] : [];
                        int count;
                        while ((count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (relative.Equals("agents/openai.yaml", StringComparison.OrdinalIgnoreCase)
                                && stream.Position == stream.Length && stream.Position == count)
                                agentMetadata = Encoding.UTF8.GetString(buffer, 0, count);
                            if (decoder != null)
                            {
                                try
                                {
                                    int chars = decoder.GetChars(buffer, 0, count, text, 0, stream.Position == stream.Length);
                                    if (header == null)
                                    {
                                        // Only complete lines count at the 64 KiB boundary.
                                        int end = chars;
                                        if (stream.Position < stream.Length)
                                        {
                                            end = text.AsSpan(0, chars).LastIndexOfAny('\n', '\r') + 1;
                                            if (end == 0) issues.Add("首行超出读取上限，无法核对前置元数据");
                                        }
                                        header = new string(text, 0, end);
                                    }
                                }
                                catch (DecoderFallbackException)
                                {
                                    header = "";
                                    decoder = null;
                                    issues.Add("SKILL.md 存在无效 UTF-8，无法核对名称");
                                }
                            }
                            hash.AppendData(buffer, 0, count);
                        }
                        if (manifest) header ??= "";
                        files.Add(new(relative, Convert.ToHexStringLower(hash.GetHashAndReset()), stream.Position));
                    }
                    catch (Exception ex) when (ReadError(ex))
                    {
                        issues.Add($"文件读取失败 · {relative} · {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ReadError(ex))
            {
                issues.Add($"目录读取失败 · {ex.Message}");
            }
        }
        if (!files.Any(f => f.Relative.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)))
        {
            // Keep the discovered entry and its directory for comparison even if its manifest is locked.
            issues.Add("缺少可读的普通文件 SKILL.md，读取失败");
            header = "";
        }
        if (files.Count(f => f.Relative.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) > 1)
        {
            issues.Add("存在多份仅大小写不同的 SKILL.md，无法判定正文");
            header = "";
        }
        directories.Sort(StringComparer.Ordinal);
        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Relative, b.Relative));
        var (name, description, version, author, compatibility) = ManifestFields(header!, issues);
        if (string.IsNullOrWhiteSpace(name) && issues.Count==0)
            issues.Add("未能核实技能名称，不能按目录名推断身份");
        var source = LockHint(new DirectoryInfo(physical), issues);
        return new(root, Path.GetFileName(path), name, description, version, path, physical, linked,
            files, issues, source)
        {
            Directories = directories,
            Dependencies = McpDependencies.Read(header!, agentMetadata),
            Family = Family(name, author),
            OptionalServers = McpDependencies.Optional(compatibility)
        };
    }

    static string Family(string name, string author)
    {
        const string suffix = "-agent-skills";
        if (author.Length > 128 || name.Length > 128 || !author.EndsWith(suffix, StringComparison.Ordinal) ||
            !Regex.IsMatch(name, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")) return "";
        var stem = author[..^suffix.Length];
        return stem.Length > 0 && name.StartsWith(stem + "-", StringComparison.Ordinal) ? author : "";
    }

    // Only consume scalar events. Never construct objects or expand aliases from a skill.
    internal static (string, string, string) Fields(string header, List<string> issues)
    {
        var (name, description, version, _, _) = ManifestFields(header, issues);
        return (name, description, version);
    }

    static (string, string, string, string, string) ManifestFields(string header, List<string> issues)
    {
        var lines = header.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r','\n').Split('\n');
        if (lines[0].TrimEnd() != "---") return ("", "", "", "", "");
        int end = Array.FindIndex(lines, 1, line => line.TrimEnd() == "---");
        if (end < 0)
        {
            issues.Add("前置元数据未闭合或超出读取上限，字段未采信");
            return ("", "", "", "", "");
        }
        try
        {
            try { return Parse(); }
            catch (YamlException error)
            {
                // Some existing skills have unquoted "label: text" in a one-line description.
                // Retry only that specific line on a parse failure. Never rewrite a name.
                int line = (int)error.Start.Line;
                if (line <= 0 || line >= end || !lines[line].StartsWith("description: ", StringComparison.Ordinal))
                    throw;
                string value = lines[line]["description: ".Length..].Trim();
                if (value.Length == 0 || !char.IsLetterOrDigit(value[0]) || !value.Contains(": ")) throw;
                lines[line] = "description: " + JsonSerializer.Serialize(value);
                return Parse();
            }
        }
        catch (Exception ex) when (ex is YamlException or ArgumentException or FormatException or OverflowException)
        {
            issues.Add($"无法核实 YAML 字段 · {ex.Message}");
            return ("", "", "", "", "");
        }

        (string, string, string, string, string) Parse()
        {
            var parser = new Parser(new StringReader(string.Join('\n', lines[1..end]) + "\n"));
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            string name = "", description = "", version = "", nestedVersion = "";
            string author = "", compatibility = "";
            ReadMapping(0);
            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
            return (name, description, version == "" ? nestedVersion : version, author, compatibility);

            string Text(bool identity = false)
            {
                var field = parser.Consume<Scalar>();
                if (!field.Tag.IsEmpty || !field.Anchor.IsEmpty)
                    throw new YamlException("不支持带标签或锚点的字段");
                if (identity && field.Style == ScalarStyle.Plain &&
                    field.Value is "~" or "null" or "Null" or "NULL")
                    throw new YamlException("名称是 YAML 空值");
                return field.Value;
            }

            // Walk unused nodes too. A malformed nested mapping invalidates the document.
            void ReadNode(int depth)
            {
                if (depth > 64) throw new YamlException("字段嵌套过深");
                if (parser.Current is not NodeEvent node || !node.Tag.IsEmpty || !node.Anchor.IsEmpty)
                    throw new YamlException("不支持引用、标签或锚点");
                if (parser.TryConsume<SequenceStart>(out _))
                {
                    while (!parser.TryConsume<SequenceEnd>(out _)) ReadNode(depth + 1);
                }
                else if (parser.Accept<MappingStart>(out _)) ReadMapping(depth);
                else Text();
            }

            void ReadMapping(int depth, bool metadata = false)
            {
                var map = parser.Consume<MappingStart>();
                if (!map.Tag.IsEmpty || !map.Anchor.IsEmpty)
                    throw new YamlException("不支持带标签或锚点的映射");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = Text();
                    if (key == "<<" || !seen.Add(key))
                        throw new YamlException("不支持合并或重复字段");
                    if (metadata && key == "version") nestedVersion = Text();
                    else if (metadata && key == "author" && parser.Accept<Scalar>(out _)) author = Text();
                    else if (depth == 0 && key == "compatibility" && parser.Accept<Scalar>(out _)) compatibility = Text();
                    else if (depth == 0 && key == "version") version = Text();
                    else if (depth == 0 && key == "name")
                    {
                        name = Text(identity: true);
                        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
                            throw new YamlException("名称为空或含控制字符");
                    }
                    else if (depth == 0 && key == "description") description = Text();
                    else if (depth == 0 && key == "metadata" && parser.Accept<MappingStart>(out _))
                        ReadMapping(1, metadata: true);
                    else ReadNode(depth + 1);
                }
            }
        }

    }

    static string LockHint(DirectoryInfo dir, List<string> issues)
    {
        if (dir.Parent is not { } skills || !skills.Name.Equals("skills", StringComparison.OrdinalIgnoreCase)
            || skills.Parent is not { } agents || !agents.Name.Equals(".agents", StringComparison.OrdinalIgnoreCase))
            return "";
        try
        {
            var file = new FileInfo(Path.Combine(agents.FullName, ".skill-lock.json"));
            if (!file.Exists) return "";
            if (IsLink(file.Attributes) || file.Length > 8 * 1024 * 1024)
            {
                issues.Add("已跳过链接或过大的来源锁文件");
                return "";
            }
            using var json = JsonDocument.Parse(File.ReadAllText(file.FullName));
            if (!json.RootElement.TryGetProperty("skills", out var entries)
                || !entries.TryGetProperty(dir.Name, out var item)) return "";
            if (item.TryGetProperty("source", out var field) && field.ValueKind == JsonValueKind.String
                && field.GetString() is string source
                && Regex.IsMatch(source, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z"))
            {
                var revision = item.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String
                    && commit.GetString() is string id && Regex.IsMatch(id, @"\A[0-9A-Fa-f]{7,64}\z")
                    ? " @ " + id[..Math.Min(id.Length, 12)] : "";
                return $"锁文件线索 · {source}{revision}";
            }
            return "锁文件线索 · 有同名记录，来源未核实";
        }
        catch (Exception ex) when (ReadError(ex) || ex is JsonException or InvalidOperationException)
        {
            issues.Add("无法读取来源锁文件");
            return "";
        }
    }

    // Resolve through a directory handle so junctions in ancestor components count as well.
    internal static string FinalDirectory(string path)
    {
        const uint backupSemantics = 0x02000000, openExisting = 3;
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException($"无法打开目录或链接失效，错误 {Marshal.GetLastWin32Error()}");
        var buffer = new StringBuilder(32768);
        uint count = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (count == 0 || count >= buffer.Capacity) throw new IOException("无法解析实际目录");
        var final = buffer.ToString();
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
        return final.StartsWith(@"\\?\", StringComparison.Ordinal) && final[5] == ':' ? final[4..] : final;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
}
