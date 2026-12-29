using System.Text.Json;

namespace SkillCenter;

// Only identifiers from the current snapshot can select a target or skill.
// Never accept a URL, a filesystem path or a command from a page.
internal static class Library
{
    internal static string Page()
    {
        static string Read(string name)
        {
            using var stream = typeof(Library).Assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        string nonce = Guid.NewGuid().ToString("N");
        string policy = $"<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'unsafe-inline'; img-src data:; form-action 'none'; base-uri 'none'\">";
        var page = Read("Library.html")
            .Replace("<head>", "<head>" + policy)
            .Replace("<link rel=\"stylesheet\" href=\"Library.css\">", $"<style>{Read("Library.css")}</style>")
            .Replace("<script src=\"Library.js\"></script>", $"<script nonce=\"{nonce}\">{Read("Library.js")}</script>");
        if (!page.Contains(policy) || !page.Contains($"<script nonce=\"{nonce}\">") || !page.Contains("<style>"))
            throw new InvalidDataException("未找到技能库页面资源。");
        return page;
    }

    internal static string TargetHint(CatalogData model, string id, string? rowId)
    {
        var target = model.Agents.Find(a => a.Id == id && a.Enabled);
        var row = model.Rows.Find(r => r.Id == rowId && !r.Managed && r.Hold == "");
        if (target == null || row == null) return "目标管理 · 修改分发范围后，请在同步页核对整批变更。";
        var copies = row.Copies.Where(c => c.AgentId == id).ToList();
        if (copies.Count == 1 && string.Equals(Path.GetDirectoryName(copies[0].Path), target.Path, StringComparison.OrdinalIgnoreCase))
            return $"在 {target.Name} 的技能页向下找「收集」。先取消全选，再只勾选「{Path.GetFileName(copies[0].Path)}」。";
        return "收集前先取消全选。未能唯一确定目标中的入口，请核对目录和文件。";
    }

    internal static string? Route(string action, string id, CatalogData? model)
    {
        static string? Detail(string route, string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Any(char.IsControl) ||
                name.IndexOfAny(['/', '\\', '%', '?', '#']) >= 0) return null;
            return route + Uri.EscapeDataString(name);
        }
        if (id.Length == 0)
            return action switch
            {
                "advanced" => "/",
                "install" => "/skills?install=search",
                "updates" => "/skills?tab=updates",
                "sync" => "/sync",
                "targets" => "/targets",
                _ => null
            };
        if (model == null) return null;
        if (action == "target")
            return Detail("/targets/", model.Agents.Find(a => a.Id == id)?.Target);
        if (action == "skill")
        {
            string? name = model.Rows.Find(r => r.Managed && r.Id == id)?.Key;
            return string.Equals(name, "new", StringComparison.OrdinalIgnoreCase) ? "/skills" : Detail("/skills/", name);
        }
        return null;
    }
}

// One local decision per group fingerprint. A new copy or change in contents
// reopens the question. No skill name, document, or path needs to be persisted.
internal sealed class Decisions(string directory)
{
    readonly string file = Path.Combine(directory, "intake.json");

    static bool Fingerprint(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);

    Dictionary<string, string> Read()
    {
        LocalStorage.Check(directory);
        var attr = LocalStorage.Attributes(file);
        if (attr == null) return [];
        if (attr.Value.HasFlag(FileAttributes.ReparsePoint) || new FileInfo(file).Length > 4 * 1024 * 1024)
            throw new InvalidDataException();
        var values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(file));
        if (values == null || values.Any(pair => !Fingerprint(pair.Key) ||
            pair.Value is not ("ignored" or "independent"))) throw new InvalidDataException();
        return values;
    }

    internal CatalogData Apply(CatalogData model)
    {
        try
        {
            var values = Read();
            return model with { Rows = model.Rows.Select(r => r.Managed ? r :
                r with { Hold = values.GetValueOrDefault(r.Id, "") }).ToList() };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            model.Warnings.Add("无法读取处理记录。已显示本次发现的所有待纳管项，原记录未改动。");
            return model;
        }
    }

    internal CatalogData Decide(CatalogData model, string action, string id)
    {
        if (!Fingerprint(id) || !model.Rows.Exists(r => !r.Managed && r.Id == id))
            throw new InvalidDataException();
        var values = Read();
        switch (action)
        {
            case "ignore": values[id] = "ignored"; break;
            case "independent": values[id] = "independent"; break;
            case "restore": values.Remove(id); break;
            default: throw new InvalidDataException();
        }
        Directory.CreateDirectory(directory);
        LocalStorage.Check(directory);
        string temp = Path.Combine(directory, Guid.NewGuid() + ".tmp");
        using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, values);
        try { File.Move(temp, file, true); }
        finally { File.Delete(temp); }
        return Apply(model);
    }
}
