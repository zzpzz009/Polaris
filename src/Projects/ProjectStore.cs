using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Workspace;

internal record ProjectFeed(int Schema,long Start,long End,long Generated,long Next,bool Stopped,ProjectItem[] Projects);
internal record ProjectItem(string Id,string Name,string Goal,string Status,string NextStep,long Cut,
    int Rounds,int Files,int Errors,int Missing,int Codex,int Claude,string Note,long ReviewDue,
    ProjectChange[] Changes,ProjectIssue[] Issues,ProjectReview[] Reviews,ProjectRecord[] Records){
    // Older sources only have the individual observations.
    public ProjectChange[]? Highlights {get;init;}
}
internal record ProjectRecord(string Title,string Body);
internal record ProjectChange(long Time,string Kind,string Title,string Body){
    public string? Evidence {get;init;}
}
internal record ProjectIssue(string Id,string Title,string Body,string Evidence,long Time){
    public IssueComparison? Comparison {get;init;}
    public Resolution? Resolution {get;init;}
    // Optional illustrations never change the identity of the underlying finding.
    public JsonElement? Visual {get;init;}
    public JsonElement? VisualOptions {get;init;}
    internal IEnumerable<(string Caption,JsonElement Source)> Suggestions(){
        if(VisualOptions is not {ValueKind:JsonValueKind.Array} options)yield break;
        foreach(var option in options.EnumerateArray().Take(4)){
            string? caption;
            try{
                if(option.ValueKind!=JsonValueKind.Object || !option.TryGetProperty("title",out var name) ||
                    name.ValueKind!=JsonValueKind.String)continue;
                caption=name.GetString();
                if(string.IsNullOrWhiteSpace(caption) || caption.Length>120 || caption.Any(char.IsControl))continue;
                var left=Digest(option,"left");
                var right=Digest(option,"right");
                if(left==null || right==null || left==right)continue;
            }catch(InvalidOperationException){continue;} // Unpaired Unicode escape in optional metadata.
            yield return (caption,option);
        }
        static string? Digest(JsonElement item,string side)=>
            item.TryGetProperty(side,out var image) && image.ValueKind==JsonValueKind.Object &&
            image.TryGetProperty("label",out var label) && label.ValueKind==JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(label.GetString()) &&
            image.TryGetProperty("sha256",out var sha) && sha.ValueKind==JsonValueKind.String &&
            sha.GetString() is {Length:64} id && id.All(char.IsAsciiHexDigitLower)?id:null;
    }
    internal bool HasPictures=>Visual!=null || Suggestions().Any();
}
internal record IssueComparison(string Heading,string LeftLabel,string Left,string RightLabel,string Right,
    string Meaning,string Action,string Source,string Detail,string Location);
internal record ProjectReview(string Id,long Time,string Title,string State,string Model,int Calls,double Seconds,
    long Input,long Cached,long Output,string Summary,string Diff,string Evidence);
internal record ProjectFeedback(long Trial,string Project,string Subject,string Title,string Choice,string Note,long Time);
internal record ProjectSnapshot(ProjectFeed Feed,ProjectFeedback[] History,string Fingerprint){
    internal string? Visuals {get;init;}
    internal ProjectDecision[] Decisions {get;init;}=[];
    internal string? DecisionStamp {get;init;}="";
    internal bool Waiting(ProjectItem p,Resolution r)=>Decisions.LastOrDefault(x=>x.Trial==Feed.Start &&
        x.Project==p.Id && x.CaseId==r.CaseId && x.Revision==r.Revision) is {} last && last.Id!=r.LastId;
}

internal sealed partial class ProjectStore(string home)
{
    internal static readonly string[] Choices=["判断正确","已知，无需提醒","判断错误","遗漏重要事项","需要进一步调查"];
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,RespectNullableAnnotations=true,
        RespectRequiredConstructorParameters=true,MaxDepth=12};
    internal string Source=>Path.Combine(home,"project-source.txt");
    internal string Feedback=>Path.Combine(home,"project-feedback.json");
    byte[] Read(string file,int max=6*1024*1024){
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file==Decisions)CheckFile(stream);
        if(stream.Length>max)throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
    static bool Unique<T>(T[] items,Func<T,string> key) where T:class =>
        items.All(i=>i!=null && key(i).Length is >0 and <=96) &&
        items.Select(key).Distinct().Count()==items.Length;
    internal static ProjectFeed Decode(byte[] bytes){
        var f=JsonSerializer.Deserialize<ProjectFeed>(bytes,Options) ?? throw new InvalidDataException();
        static bool Stamp(long time)=>time>=0 && time<253402214400;
        if(f.Schema!=1 || !Stamp(f.End) || f.Start<=0 || f.Start>=f.End || !Stamp(f.Next) || !Stamp(f.Generated)
            || f.Projects.Length is <1 or >100 || !Unique(f.Projects,p=>p.Id))throw new InvalidDataException();
        foreach(var p in f.Projects){
            if(!Stamp(p.Cut) || !Stamp(p.ReviewDue) || p.Rounds<0 || p.Files<0 || p.Missing<0 ||
                !Unique(p.Issues,i=>i.Id) || !Unique(p.Reviews,r=>r.Id) ||
                p.Changes.Any(x=>x==null||!Stamp(x.Time)) || p.Highlights?.Any(x=>x==null||!Stamp(x.Time))==true ||
                p.Records.Any(x=>x==null) ||
                p.Issues.Any(x=>!Stamp(x.Time) || x.Resolution is {Valid:false}) ||
                !Unique(p.Issues.Where(x=>x.Resolution!=null).ToArray(),i=>i.Resolution!.CaseId) ||
                p.Reviews.Any(x=>!Stamp(x.Time)))
                throw new InvalidDataException();
        }
        return f;
    }
    internal ProjectSnapshot? Load(){
        if(!File.Exists(Source))return null;
        string path=Encoding.UTF8.GetString(Read(Source,4096)).TrimStart('\uFEFF').Trim();
        if(!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1]!=':' ||
           new DriveInfo(path[..1]).DriveType!=DriveType.Fixed || !path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        byte[] source=Read(path);
        byte[] log=File.Exists(Feedback)?Read(Feedback):"[]"u8.ToArray();
        var feedback=JsonSerializer.Deserialize<ProjectFeedback[]>(log,Options) ?? throw new InvalidDataException();
        if(feedback.Any(x=>x==null || !Choices.Contains(x.Choice) || x.Time<=0 || x.Time>=253402214400))
            throw new InvalidDataException();
        string basePath=Path.GetFullPath(path);
        return WithDecisions(new(Decode(source),feedback,Convert.ToHexString(SHA256.HashData(source))+Convert.ToHexString(SHA256.HashData(log))+basePath){
            Visuals=Path.Combine(Path.GetDirectoryName(basePath)!,"visuals")});
    }
    // A user judgment is attached to one observation. Never update the source or a project file.
    internal void Save(ProjectSnapshot snapshot,ProjectFeedback entry){
        if(!Choices.Contains(entry.Choice) || entry.Trial!=snapshot.Feed.Start ||
            !snapshot.Feed.Projects.Any(p=>p.Id==entry.Project) || entry.Note.Length>500 ||
            (entry.Choice==Choices[3] && string.IsNullOrWhiteSpace(entry.Note)))throw new ArgumentException();
        using var guard=new FileStream(Feedback+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        if(Load()?.Fingerprint!=snapshot.Fingerprint)throw new InvalidOperationException("数据已刷新");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(snapshot.History.Append(entry),Options);
        AtomicWrite(Feedback,bytes);
    }
    void AtomicWrite(string path,byte[] bytes){
        if(bytes.Length>6*1024*1024)throw new IOException();
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(bytes);
                file.Flush(true);
            }
            if(path==Decisions)Regular(path);
            File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
