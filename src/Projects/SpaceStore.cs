using System.Text.Json;

namespace Workspace;

internal record SpaceSnapshot(int Schema,long Generated,SpaceProject[] Projects);
internal record SpaceProject(string Id,string Name,string Host,string State,string Coverage,
    long Files,long Bytes,long Duplicates,SpaceBatch[] Batches){
    public bool DuplicatesChecked {get;init;}=true;
}
internal record SpaceBatch(string Id,string Stamp,string Category,string Title,string Status,
    long Count,long Bytes,string Reason,string Keep,string Missing,string Trace,string[] Samples);
internal record SpaceMark(string Project,string Batch,string Stamp,string Choice);

internal sealed class SpaceStore(string home,string marksDirectory,bool preview=false)
{
    const int MaxBytes=12*1024*1024;
    internal static readonly string[] Categories=["通用文件","Git 资产","设计与媒体","数据库及备份"];
    internal static readonly string[] States=["保护","待核","整理候选"];
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,RespectNullableAnnotations=true,
        RespectRequiredConstructorParameters=true,MaxDepth=12};
    readonly string source=Path.Combine(home,"space.json");
    readonly string marks=Path.Combine(marksDirectory,preview?"space-preview-marks.json":"space-marks.json");
    static bool Digest(string s)=>s.Length==64 && s.All(char.IsAsciiHexDigitLower);
    internal static bool ReadError(Exception e)=>e is IOException or UnauthorizedAccessException or
        JsonException or InvalidDataException or ArgumentException or NotSupportedException;

    static T Read<T>(string file) where T:class{
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>MaxBytes)throw new InvalidDataException();
        return JsonSerializer.Deserialize<T>(stream,Options) ?? throw new InvalidDataException();
    }
    static bool Valid(string choice)=>choice is "排除" or "保留" or "待核";
    internal long Revision(){
        try{return File.GetLastWriteTimeUtc(source).Ticks;}
        catch(Exception e) when(ReadError(e)){return -1;}
    }
    internal SpaceSnapshot? Load(){
        if(!File.Exists(source))return null;
        var data=Read<SpaceSnapshot>(source);
        if(data.Schema!=1 || data.Generated is <=0 or >253402214399 || data.Projects.Length>100)throw new InvalidDataException();
        var ids=new HashSet<string>();
        foreach(var p in data.Projects){
            if(p==null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id) || string.IsNullOrWhiteSpace(p.Name) ||
                p.Files<0 || p.Bytes<0 || p.Duplicates<0 || p.Duplicates>p.Bytes ||
                p.Batches.Length>500 || p.Name.Length>180 || p.Coverage.Length>4096)throw new InvalidDataException();
            var batches=new HashSet<string>();
            foreach(var b in p.Batches){
                if(b==null || string.IsNullOrWhiteSpace(b.Id) || !batches.Add(b.Id) || !Digest(b.Stamp) ||
                    !Categories.Contains(b.Category) || !States.Contains(b.Status) ||
                    b.Count<0 || b.Bytes<0 || b.Samples.Any(x=>x==null))throw new InvalidDataException();
            }
        }
        return data;
    }
    internal SpaceMark[] Marks(){
        if(!File.Exists(marks))return [];
        var items=Read<SpaceMark[]>(marks);
        var ids=new HashSet<(string,string)>();
        foreach(var m in items)
            if(m==null || !ids.Add((m.Project,m.Batch)) || !Digest(m.Stamp) || !Valid(m.Choice))
                throw new InvalidDataException();
        return items;
    }
    // Never use a snapshot field as a file name. Recheck the version before changing a local note.
    internal void Save(string project,SpaceBatch batch,string? choice,SpaceMark? seen){
        if(choice!=null && !Valid(choice))throw new ArgumentException(nameof(choice));
        using var guard=new Mutex(false,@"Local\AIWorkspace.SpaceMarks");
        try{
            if(!guard.WaitOne(1200))throw new IOException("标记文件忙");
        }catch(AbandonedMutexException){ /* The caller owns the mutex now. */ }
        try{SaveLocked(project,batch,choice,seen);}
        finally{guard.ReleaseMutex();}
    }
    void SaveLocked(string project,SpaceBatch batch,string? choice,SpaceMark? seen){
        var current=Load()?.Projects.FirstOrDefault(p=>p.Id==project)?.Batches.FirstOrDefault(b=>b.Id==batch.Id);
        if(current?.Stamp!=batch.Stamp)throw new InvalidOperationException();
        var items=Marks().ToList();
        var existing=items.Find(m=>m.Project==project && m.Batch==batch.Id);
        if(existing!=seen)throw new InvalidOperationException();
        if(existing!=null)items.Remove(existing);
        if(choice!=null)items.Add(new(project,batch.Id,batch.Stamp,choice));
        string temp=marks+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(file,items,Options);
                if(file.Length>MaxBytes)throw new InvalidDataException();
            }
            File.Move(temp,marks,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
