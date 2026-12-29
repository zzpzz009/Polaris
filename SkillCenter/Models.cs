namespace SkillCenter;

public sealed record Root(string Agent, string Directory, string Owner = "未认领");
public sealed record EntryFile(string Relative, string Hash, long Bytes);
public sealed record Skill(Root Root, string Folder, string Name, string Description, string Version,
    string Path, string Physical, bool Linked, List<EntryFile> Files, List<string> Issues,
    string Source = "")
{
    public List<string> Directories {get;init;}=[];
    internal string[] Dependencies { get; init; } = [];
    internal string Family { get; init; } = "";
    internal string[] OptionalServers { get; init; } = [];
}
public sealed record Inventory(List<Skill> Items, List<string> Warnings)
{
    public bool Incomplete {get;set;}

    // Preserve negative observations as well as readable packages for this scan only.
    internal Dictionary<string,(string Physical,bool Manifest)> Observed {get;}=new(StringComparer.Ordinal);
    internal Dictionary<string,HashSet<string>> Children {get;}=new(StringComparer.Ordinal);

    internal bool MissingFromTree(string path)
    {
        while (Path.GetDirectoryName(path) is { } parent)
        {
            if (Observed.TryGetValue(parent,out var state) && state.Physical.Length==0)return true;
            if (Children.TryGetValue(parent,out var names) && !names.Contains(Path.GetFileName(path)))
                return true;
            path=parent;
        }
        return false;
    }

    // Reconcile both directions, including paths where discovery found no skill.
    internal bool DirectoryConflict(Skill input)
    {
        var folders=input.Directories.ToHashSet(StringComparer.Ordinal);
        var manifests=input.Files.Where(f=>Path.GetFileName(f.Relative).Equals("SKILL.md",StringComparison.OrdinalIgnoreCase))
            .Select(f=>Path.GetDirectoryName(f.Relative)!.Replace('\\','/')).ToHashSet(StringComparer.Ordinal);
        foreach(string path in new[]{input.Path,input.Physical}.Distinct(StringComparer.Ordinal))
        {
            if(Observed.TryGetValue(path,out var state) && state!=(input.Physical,true))return true;
            if(MissingFromTree(path))return true;
            var prefix=Path.EndsInDirectorySeparator(path)?path:path+Path.DirectorySeparatorChar;
            foreach(var (entry,seen) in Observed)
            {
                if(!entry.StartsWith(prefix,StringComparison.Ordinal))continue;
                string relative=entry[prefix.Length..].Replace('\\','/');
                if(folders.Contains(relative)!=(seen.Physical.Length>0) ||
                   manifests.Contains(relative)!=seen.Manifest)return true;
                // Read() rejects package-internal links. Every observed descendant must
                // therefore resolve to the same ordinary subtree as the enclosing input.
                if(seen.Physical.Length>0 && seen.Physical!=Path.Combine(input.Physical,entry[prefix.Length..]))
                    return true;
                if(Children.TryGetValue(entry,out var names))
                {
                    string childPrefix=relative+"/";
                    if(!names.SetEquals(folders.Where(f=>f.StartsWith(childPrefix,StringComparison.Ordinal))
                        .Select(f=>f[childPrefix.Length..]).Where(name=>!name.Contains('/'))))return true;
                }
            }
        }
        return false;
    }

    internal bool Conflicts(Skill input) =>
        DirectoryConflict(input) || Items.Any(x=>Review.OverlapConflict(x,input));
}
