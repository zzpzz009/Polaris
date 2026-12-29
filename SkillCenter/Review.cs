using System.Security.Cryptography;
using System.Text;

namespace SkillCenter;

internal sealed record Change(string File, string Action, string Current, string Next, string Note);
internal sealed record Plan(List<Change> Changes, List<string> Alerts)
{
    public string Summary => string.Join("   ·   ", Changes.GroupBy(c => c.Action).Select(g => $"{g.Key} {g.Count()}"));
}

internal static class Review
{
    internal static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
    public static bool Related(Skill a, Skill b) =>
        a.Physical==b.Physical || Names.Equals(a.Folder,b.Folder) ||
        (a.Name.Length>0 && Names.Equals(a.Name,b.Name));
    static bool Ambiguous(Skill s)=>s.Files.Count(f=>Names.Equals(f.Relative,"SKILL.md"))!=1;
    static string? Body(Skill s)=>s.Files.Single(f=>Names.Equals(f.Relative,"SKILL.md")).Hash;
    public static string Fingerprint(Skill s)
    {
        var tree=string.Concat(s.Files.OrderBy(f=>f.Relative,StringComparer.Ordinal)
            .Select(f=> $"{f.Relative.Length}:{f.Relative}:{f.Hash}\n"));
        tree+=string.Concat(s.Directories.Order(StringComparer.Ordinal).Select(d=>$"D{d.Length}:{d}\n"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tree)));
    }

    internal static bool Same(Skill a,Skill b)=>a.Physical==b.Physical &&
        Review.Fingerprint(a)==Review.Fingerprint(b) && a.Issues.Count==0 && b.Issues.Count==0;

    // A package can contain the folder selected as another input. Compare the shared subtree.
    internal static bool OverlapConflict(Skill a,Skill b)
    {
        if(a.Physical==b.Physical || a.Path==b.Path)return !Same(a,b);
        var (outer,inner)=a.Physical.Length<b.Physical.Length?(a,b):(b,a);
        string root=Path.EndsInDirectorySeparator(outer.Physical)?outer.Physical:outer.Physical+Path.DirectorySeparatorChar;
        if(!inner.Physical.StartsWith(root,StringComparison.Ordinal))return false;
        string folder=inner.Physical[root.Length..].Replace('\\','/');
        string prefix=folder+"/";
        bool Below(string name)=>name.StartsWith(prefix,StringComparison.Ordinal);
        return !outer.Directories.Contains(folder) ||
            !outer.Files.Where(x=>Below(x.Relative)).Select(x=>x with {Relative=x.Relative[prefix.Length..]}).SequenceEqual(inner.Files) ||
            !outer.Directories.Where(Below).Select(x=>x[prefix.Length..]).SequenceEqual(inner.Directories);
    }

    public static string Classify(Skill selected, List<Skill> family)
    {
        if(family.Any(x=>x.Issues.Count>0 || Ambiguous(x))) return "读取不全";
        if(family.Count==1) return "独有入口";
        if(family.All(x=>x.Physical==selected.Physical)) return "共享实体";
        if(family.Any(x=>Body(x)!=Body(selected))) return "正文有别";
        return family.All(x=>Fingerprint(x)==Fingerprint(selected))?"内容一致":"同文异包";
    }

    public static string Tag(string path)
    {
        var s=path.ToLowerInvariant();
        if(s.EndsWith(".bak") || s.EndsWith('~')) return "备份";
        if(s=="skill.md") return "技能正文";
        if(s.StartsWith("scripts/") || Path.GetExtension(s) is ".bat" or ".cmd" or ".ps1" or ".mjs" or ".js" or ".py" or ".sh") return "脚本";
        if(s.Contains(".bak") || s.Contains("backup") || s.Contains("备份")) return "备份";
        if(s.StartsWith("references/")) return "参考资料";
        return "资源";
    }

    // A name match is only a comparison hint. No write operation is produced.
    public static Plan Compare(Skill current, Skill proposed, Skill? baseline, List<Skill> family, bool preview)
    {
        var notes=new List<string>();
        var changes=new List<Change>();
        foreach(var skill in new[]{current,proposed,baseline}){
            if(skill!=null && (skill.Issues.Count>0 || Ambiguous(skill)))
                return new([],[$"{skill.Root.Agent} 读取不完整，已停止比较。",..skill.Issues]);
        }
        if(preview && family.Any(s=>s.Issues.Count>0 || Ambiguous(s)))
            return new([],["相关入口读取不完整，已停止预演。"]);
        if(preview && (string.IsNullOrWhiteSpace(current.Name) || current.Name!=proposed.Name))
            return new([],["候选与当前技能名称未确认一致，请在跨端对比中核对内容。"]);
        if(preview && baseline!=null && current.Name!=baseline.Name)
            return new([],["基准名称不符，无法判断本地修改。"]);
        var now=Index(current);
        var next=Index(proposed);
        var old=baseline==null?null:Index(baseline);
        var siblings=family.Where(s=>s.Physical!=current.Physical).ToList();
        if(preview){
            if(baseline==null) notes.Add("缺少上次分发基准，不能判定本地修改。");
            if(current.Physical==proposed.Physical) notes.Add("候选和当前指向同一目录。");
            if(current.Root.Agent=="共享" || family.Count(s=>current.Physical==s.Physical)>1 || current.Linked)
                notes.Add("链接或共享路径，所有读取者均可能受影响。");
            if(siblings.Count!=0) notes.Add("同名入口单独管理，其他目录不会随本次预演更新。");
            notes.Add("当前归属为"+current.Root.Owner+"，来源及写入权限须单独确认。");
        }
        var paths=now.Keys.Union(next.Keys,StringComparer.Ordinal)
            .Union(old?.Keys.AsEnumerable()??[],StringComparer.Ordinal).Order(Names).ToList();
        if(preview){
            var files=paths.ToHashSet(Names);
            if(files.Count!=paths.Count)
                return new([],["路径大小写冲突，请确认文件名后再预演。"]);
            var folders=new Dictionary<string,string>(Names);
            // Include real empty directories, which have no child filename to supply their prefix.
            var knownFolders=current.Directories.Concat(proposed.Directories).Concat(baseline?.Directories??[]);
            foreach(var path in paths.Concat(knownFolders.Select(d=>d+"/"))){
                for(int slash=path.IndexOf('/');slash>=0;slash=path.IndexOf('/',slash+1)){
                    var folder=path[..slash];
                    if(files.Contains(folder))
                        return new([],[$"文件与目录冲突 · {folder} 和 {path}，请确认后再预演。"]);
                    if(folders.TryGetValue(folder,out var earlier) && earlier!=folder)
                        return new([],[$"目录大小写冲突 · {earlier} 和 {folder}，请确认后再预演。"]);
                    folders[folder]=folder;
                }
            }
        }
        foreach(var file in paths){
            now.TryGetValue(file,out var a);
            next.TryGetValue(file,out var b);
            string? before=old?.GetValueOrDefault(file);
            var custom=old!=null && before!=a;
            var specific=Tag(file)!="技能正文" && siblings.Any(s=>s.Files.FirstOrDefault(x=>x.Relative==file)?.Hash!=a);
            string action;
            string note=Tag(file);
            if(!preview) action=a==b?"相同":a==null?"仅对照":b==null?"仅当前":"内容不同";
            else if(a==b) action="不变";
            else if(custom) {
                action=b!=before?"冲突":"保留本地";
                note+=b!=before?" · 双方有改动":" · 本地有改动";
            }
            // Unknown formats and backup names can be executable. Protect existing files by default.
            else if(b==null || (old==null && a!=null && !Names.Equals(file,"SKILL.md"))) action="保留待核";
            else action=a==null?"新增":"替换";
            if(preview && a!=null && b==null) note+=" · 候选拟删除";
            if(specific) note+=" · 端侧差异";
            if(preview && a!=b && (specific || Tag(file)=="脚本") && b!=null && !custom)
                note+=" · 入口需核实";
            changes.Add(new(file,action,Short(a),Short(b),note));
        }
        if(!preview){
            foreach(var dir in current.Directories.Except(proposed.Directories,StringComparer.Ordinal))
                changes.Add(new(dir+"/","仅当前","目录","—","目录"));
            foreach(var dir in proposed.Directories.Except(current.Directories,StringComparer.Ordinal))
                changes.Add(new(dir+"/","仅对照","—","目录","目录"));
        }
        if(preview && changes.Any(c=>c.Action is "冲突" or "保留本地" or "保留待核"))
            notes.Insert(0,"存在待核文件或冲突，暂停该项更新。");
        if(preview && changes.Any(c=>c.Note.Contains("入口需核实"))) notes.Insert(0,"专用文件或脚本有变动，需逐端核实。");
        return new(changes.OrderBy(c=>c.Action is "相同" or "不变").ThenBy(c=>c.File,Names).ToList(),notes);
    }

    static string Short(string? hash)=>hash==null?"—":hash[..Math.Min(10,hash.Length)];
    static Dictionary<string,string> Index(Skill s)=>s.Files.ToDictionary(f=>f.Relative,f=>f.Hash,StringComparer.Ordinal);
}
