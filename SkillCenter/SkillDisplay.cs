using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkillCenter;

internal sealed record Introduction(string Title, string Summary, string Kind);

internal sealed class SkillDisplay
{
    const string FileName = "Introductions.zh-CN.json";
    static readonly Lazy<Dictionary<string, Introduction>> Standard = new(() =>
    {
        using var stream = typeof(SkillDisplay).Assembly.GetManifestResourceStream(FileName)!;
        return JsonSerializer.Deserialize<Dictionary<string, Introduction>>(stream, JsonSerializerOptions.Web)!;
    });
    readonly Dictionary<string, Introduction> local;

    internal SkillDisplay(string directory)
    {
        local = Read<Dictionary<string, Introduction>>(directory, FileName) ?? [];
    }

    static T? Read<T>(string directory, string file) where T : class
    {
        try
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path)) return null;
            LocalStorage.Check(directory);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                new FileInfo(path).Length > 2 * 1024 * 1024) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }

    // Two providers can publish unrelated skills with the same name.
    internal static string Key(string name, string text)
    {
        var normalized = Regex.Replace(text.Trim(), @"\s+", " ");
        return name + "@" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    internal Introduction Describe(string name, string text)
    {
        var key = Key(name, text);
        var found = local.GetValueOrDefault(key) ?? Standard.Value.GetValueOrDefault(key);
        if (found is { Title.Length: > 0 and <= 72, Summary.Length: > 0 and <= 400 } &&
            found.Summary.Any(c => c is >= '一' and <= '鿿')) return found;
        // Never reuse a translation for a different description, or send content off-device.
        var summary = text.Trim();
        if (summary.Length == 0) summary = "该技能尚未提供功能说明。";
        else if (!Regex.IsMatch(summary, @"[\u4e00-\u9fff]{3}"))
            summary = "暂无对应的中文简介，可在原技能文件中查看说明。";
        return new(name, summary, "tools");
    }

    internal CatalogData Apply(CatalogData catalog, string? home)
    {
        var directory = home == null ? null : Path.Combine(home, ".config", "polaris-skill-updates");
        var profile = directory == null ? null : Read<Subscriptions>(directory, "profile.json");
        var enabled = profile?.Repos != null && TaskEnabled(directory!);
        return catalog with
        {
            Rows = catalog.Rows.Select(r => r with
            {
                Intro = Describe(r.Name, r.Description),
                AutoUpdate = enabled && profile!.Matches(r)
            }).ToList()
        };
    }

    internal sealed record Subscriptions(string Source, Dictionary<string, string> Repos)
    {
        internal bool Matches(CatalogRow row)
        {
            if (!row.Managed || row.Owner.Kind != "upstream" || row.CentralSkill is not { } skill ||
                string.IsNullOrEmpty(Source) || !string.Equals(Path.GetDirectoryName(skill.Path), Source,
                    StringComparison.OrdinalIgnoreCase) || Repos == null ||
                !Repos.TryGetValue(row.Key, out var url) || string.IsNullOrEmpty(url) ||
                !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ||
                !url.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) return false;
            return string.Equals(row.Source, url[8..^4] + "/skills/" + row.Key, StringComparison.OrdinalIgnoreCase);
        }
    }

    // The local updater is optional. No task is installed or modified by the UI.
    static bool TaskEnabled(string directory)
    {
        try
        {
            var script = Path.Combine(directory, "update.ps1");
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null || !File.Exists(script)) return false;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            dynamic task = service.GetFolder("\\").GetTask("Polaris-Skillshare-Updates");
            if (!task.Enabled) return false;
            dynamic definition = task.Definition;
            dynamic action = definition.Actions.Item(1);
            if (!string.Equals(Path.GetFileName((string)action.Path), "pwsh.exe", StringComparison.OrdinalIgnoreCase) ||
                !((string)action.Arguments).EndsWith($"-File \"{script}\"", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (dynamic trigger in definition.Triggers)
                if (trigger.Enabled) return true;
            return false;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or System.Reflection.TargetInvocationException)
        { return false; }
    }
}
