using System.Text.Json;

namespace SkillCenter;

internal sealed record Observation(string Path,string Physical,string Package,string Client,int Level,
    string Proof,DateTimeOffset Time)
{
    internal static readonly string[] Labels=["未验证","已核实加载路径","已核实实际调用","加载或调用失败"];

    public string Describe(Skill skill)
    {
        bool stale=skill.Issues.Count>0 || Path!=skill.Path || Physical!=skill.Physical ||
            Package!=Review.Fingerprint(skill);
        return $"{Client} · {(stale?"内容或路径已变，待复验":Labels[Level])} · {Time.LocalDateTime:yyyy-MM-dd HH:mm}\n{Proof}";
    }
}

// These are manually supplied observations, never inferred from file presence.
internal sealed class Ledger(string directory)
{
    readonly string file=Path.Combine(directory,"observations.json");
    public List<Observation> Items {get;private set;}=[];
    public string? Error {get;private set;}

    static readonly JsonSerializerOptions format=new(){
        RespectRequiredConstructorParameters=true,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    List<Observation> Read()
    {
        LocalStorage.Check(directory);
        FileAttributes attributes;
        try{attributes=File.GetAttributes(file);}
        catch(FileNotFoundException){return [];}
        catch(DirectoryNotFoundException){return [];}
        if((attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("记录文件为链接，未读取");
        using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var rows=JsonSerializer.Deserialize<List<Observation>>(input,format);
        if(rows==null || rows.Any(r=>r==null || r.Level is <0 or >3 || string.IsNullOrWhiteSpace(r.Path) ||
            string.IsNullOrWhiteSpace(r.Physical) || string.IsNullOrWhiteSpace(r.Package) ||
            string.IsNullOrWhiteSpace(r.Client) || string.IsNullOrWhiteSpace(r.Proof)))
            throw new InvalidDataException("记录格式无效");
        return rows;
    }

    public void Load()
    {
        try{Items=Read();Error=null;}
        catch(Exception e){Items=[];Error=e.Message;}
    }

    // Before creating even a lock file, rule out a package or a redirected data path.
    void CheckStorage(Skill skill)
    {
        LocalStorage.Check(directory,skill);
        foreach(var name in new[]{file,file+".lock"})
            if(LocalStorage.Attributes(name)?.HasFlag(FileAttributes.ReparsePoint)==true)
                throw new IOException("记录或锁文件是链接，已停止保存。");
    }

    // Lock a stable sibling because the JSON file itself is replaced on each save.
    FileStream LockForSave()
    {
        for(int attempt=0;;attempt++){
            try{return File.Open(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException e) when((e.HResult&0xffff)==32 && attempt<100){Thread.Sleep(10);}
        }
    }

    public void Save(Skill s,string client,int level,string proof)
    {
        if(Error!=null || !Path.IsPathFullyQualified(directory))throw new IOException(Error??"未取得本机数据位置");
        if(s.Issues.Count>0 || string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(proof) ||
            level is <0 or >3)throw new InvalidDataException("请填写客户端版本、核对依据，并确认扫描完整。");
        CheckStorage(s);
        Directory.CreateDirectory(directory);
        CheckStorage(s);
        using var guard=LockForSave();
        var next=Read();
        next.Add(new(s.Path,s.Physical,Review.Fingerprint(s),client.Trim(),level,proof.Trim(),DateTimeOffset.Now));
        var temp=Path.Combine(directory,Guid.NewGuid()+".tmp");
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(next));
            File.Move(temp,file,true);
            Items=next;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

// Both user notes and the optional CLI probe must stay outside real skill directories.
internal static class LocalStorage
{
    internal static FileAttributes? Attributes(string path)
    {
        try{return File.GetAttributes(path);}
        catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return null;}
    }

    internal static void Check(string directory,Skill? skill=null)
    {
        var path=new DirectoryInfo(directory);
        if(!Path.IsPathFullyQualified(directory) || path.FullName.StartsWith(@"\\",StringComparison.Ordinal) ||
            new DriveInfo(path.Root.FullName).DriveType==DriveType.Network)
            throw new IOException("仅允许本机目录。");
        // A substituted drive can hide all parent directories above a skill subfolder.
        var root=path.Root.FullName;
        if(!Review.Names.Equals(Path.TrimEndingDirectorySeparator(InventoryScanner.FinalDirectory(root)),
                                Path.TrimEndingDirectorySeparator(root)))
            throw new IOException("盘符指向其他目录，已停止操作。");
        var chain=new Stack<DirectoryInfo>();
        for(var part=path;part!=null;part=part.Parent)chain.Push(part);
        foreach(var part in chain){
            if(Attributes(part.FullName)?.HasFlag(FileAttributes.ReparsePoint)==true)
                throw new IOException("目录包含链接，已停止操作。");
            if(Review.Names.Equals(part.FullName,skill?.Path) || Review.Names.Equals(part.FullName,skill?.Physical) ||
                Attributes(Path.Combine(part.FullName,"SKILL.md"))!=null)
                throw new IOException("目录位于技能包内，已停止操作。");
        }
    }
}
