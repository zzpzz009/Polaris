using System.Text;
using System.Text.Json;

namespace SkillCenter;

internal static class VersionTests
{
    internal static void Run(string root)
    {
        var source = new Root("中央技能库", Directory.CreateDirectory(Path.Combine(root, "skills")).FullName);
        var directory = Directory.CreateDirectory(Path.Combine(source.Directory, "demo")).FullName;
        var path = Path.Combine(directory, "SKILL.md");
        var data = Path.Combine(root, "local");
        var versions = Path.Combine(data, "versions.json");
        var id = new string('a', 64);
        int checks = 0;
        void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException("versions: " + reason);
            checks++;
        }
        CatalogData Read(bool upstream = false, bool managed = true)
        {
            var skill = InventoryScanner.Read(source, directory);
            CatalogRow row = new(id, managed, "demo", "demo", "desc", skill.Version, "", "", [], [], [])
            {
                CentralSkill = skill,
                Owner = upstream ? SkillOwner.Upstream : managed ? SkillOwner.Central : SkillOwner.Local
            };
            return new("test", [], [row], []);
        }
        CatalogRow Scan(bool write = false, CatalogRow? claim = null, bool upstream = false)
        {
            var result = new VersionBook(data).Apply(Read(upstream), out bool edited, claim);
            Check(result.Warnings.Count == 0 && edited == write, $"write={edited} {string.Join(" ", result.Warnings)}");
            return result.Rows.Single();
        }
        string body = "---\r\nname: demo\r\ndescription: desc\r\nmetadata:\r\n  author: User\r\n---\r\n正文\r\n---\r\n";
        File.WriteAllText(path, body, new UTF8Encoding(true));
        var original = File.ReadAllBytes(path);
        var book = new VersionBook(data);
        book.Apply(Read(managed: false), out var written);
        Check(!written && !File.Exists(versions), "pending is excluded");
        var local = Scan();
        Check(!local.SelfMaintained && local.CanSelfVersion && local.Version == "0.1.0", "local only until explicit choice");
        var old = File.GetLastWriteTimeUtc(versions);
        Check(Scan().Version == "0.1.0" && old == File.GetLastWriteTimeUtc(versions), "no repeated writes");
        var cache = Directory.CreateDirectory(Path.Combine(directory, "__pycache__")).FullName;
        File.WriteAllText(Path.Combine(cache, "gate.pyc"), "compiled");
        Check(Scan().Version == "0.1.0", "runtime bytecode does not increment a skill version");
        File.Delete(Path.Combine(cache, "gate.pyc"));
        Directory.Delete(cache);
        var forged = book.Apply(Read(upstream:true), out written, local);
        Check(!written && forged.Warnings.Count > 0 && File.ReadAllBytes(path).SequenceEqual(original), "upstream not claimable");
        File.WriteAllText(Path.Combine(directory, "extra.md"), "v1");
        Check(book.Apply(Read(), out written, local).Warnings.Count != 0 && !written, "stale confirmation");
        var current = Scan(upstream:true);
        Check(!current.CanSelfVersion && current.Version == "0.1.0" &&
            File.ReadAllBytes(path).SequenceEqual(original), "missing version upstream is tracked only");
        current = Scan();
        Check(Scan(true, current).Version == "0.1.1", "claim retains current revision");
        var initial = File.ReadAllBytes(path);
        Check(new UTF8Encoding(false).GetString(initial).Replace("  version: \"0.1.1\" # Polaris SkillCenter\r\n", "") ==
            "\uFEFF" + body, "preserve BOM, metadata, line breaks and body");
        Check(Scan().SelfMaintained && !Scan().CanSelfVersion && Scan().Version == "0.1.1", "stable after own write");
        File.AppendAllText(path, "change");
        Check(Scan(true).Version == "0.1.2" && Scan().Version == "0.1.2", "edit increments only once");
        File.Delete(Path.Combine(directory, "extra.md"));
        Check(Scan(true).Version == "0.1.3", "removed attachment");
        File.WriteAllText(path, File.ReadAllText(path).Replace("0.1.3", "2.0.4"));
        var manual = File.ReadAllBytes(path);
        Check(Scan().Version == "2.0.4" && File.ReadAllBytes(path).SequenceEqual(manual), "manual version wins");
        File.WriteAllText(path, "---\nname: demo\ndescription: desc\nversion: 9.1\n---\n");
        Check(Scan(upstream:true).Version == "9.1", "author version");
        File.Delete(versions);
        File.WriteAllText(path, "---\nname: demo\ndescription: desc\n---\n# demo\n");
        var git = Directory.CreateDirectory(Path.Combine(directory, ".git"));
        Check(!Scan().CanSelfVersion, "git read only");
        git.Delete();
        Check(Scan(true, Scan()).Version == "0.1.0" && Read().Rows.Single().Version == "0.1.0", "initial self version");
        var declared = File.ReadAllText(path);
        Check(declared.EndsWith("---\n# demo\n", StringComparison.Ordinal), "body unchanged");
        File.WriteAllText(versions, "broken");
        File.AppendAllText(path, "edited");
        Check(book.Apply(Read(), out written).Warnings.Count != 0 && !written &&
            File.ReadAllText(versions) == "broken" && File.ReadAllText(path) == declared + "edited", "fail closed");
        File.Delete(versions);
        File.WriteAllText(path, "---\nname: demo\ndescription: desc\nmetadata: {author: Alice}\n---\ntext");
        Scan(true, Scan());
        File.AppendAllText(path, "new");
        Check(Scan(true).Version == "0.1.1" && File.ReadAllText(path).Contains("author: Alice"), "flow mapping");
        var saved = JsonSerializer.Deserialize<Dictionary<string, VersionBook.Revision>>(File.ReadAllBytes(versions))!;
        var pair = saved.Single();
        saved[pair.Key] = new VersionBook.Revision(new string('f',64), 0, true,
            new VersionBook.Plan(pair.Value.Fingerprint, 1));
        File.WriteAllBytes(versions, JsonSerializer.SerializeToUtf8Bytes(saved));
        Check(Scan().Version == "0.1.1", "recover replaced file");
        File.AppendAllText(path, "more");
        Check(Scan(true).Version == "0.1.2", "continue versioning after recovery");
        File.AppendAllText(path, "locked");
        var snapshot = File.ReadAllBytes(path);
        using (File.Open(versions, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(book.Apply(Read(), out written).Warnings.Count != 0 && !written &&
                File.ReadAllBytes(path).SequenceEqual(snapshot), "cannot save record blocks write");
        Check(Scan(true).Version == "0.1.3", "retry after lock");
        File.WriteAllText(path, body);
        var stale = Read();
        stale.Rows[0] = stale.Rows[0] with { Version = "0.1.3" };
        book.Apply(stale, out written);
        Check(!written && File.ReadAllText(path) == body, "stale official version is not a claim");
        File.Delete(versions);
        File.WriteAllText(path, body.Replace("metadata:", "metadata:\r\n\r\n  # comment"));
        Scan(true, Scan());
        Check(Scan().Version == "0.1.0", "comment and empty line");
        File.WriteAllText(path, body);
        var nestedPath = Directory.CreateDirectory(Path.Combine(source.Directory, "set", "demo")).FullName;
        File.WriteAllText(Path.Combine(nestedPath,"SKILL.md"), body);
        var alt = Read();
        alt.Rows[0] = alt.Rows[0] with { CentralSkill = InventoryScanner.Read(source,nestedPath) };
        Check(book.Apply(alt, out written).Rows.Single().Version == "0.1.0" && !written, "same flat key, different physical source");
        Console.WriteLine($"OK central versioning {checks} checks");
    }
}
