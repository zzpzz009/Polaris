using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Workspace;

internal record Resolution(string CaseId,string Revision,string Kind,string State,string Question,string[] Options,
    string Answer,string Detail,string Result,string History,string LastId)
{
    internal static bool Hex(string id,int length)=>id.Length==length && id.All(char.IsAsciiHexDigitLower);
    internal bool Valid=>Hex(CaseId,64) && Hex(Revision,64) && Kind is "decision" or "investigation" or "correction" &&
        State is "ask" or "queued" or "investigating" or "verifying" or "blocked" or "resolved" or "stale" &&
        !string.IsNullOrWhiteSpace(Question) && Options.Length<=4 &&
        Options.All(x=>!string.IsNullOrWhiteSpace(x) && x.Length<=500) && (LastId=="" || Hex(LastId,32));
    internal bool NeedsInput=>State is "ask" or "blocked" or "stale";
    internal bool Running=>State is "queued" or "investigating" or "verifying";
    internal string Status=>State switch{
        "queued"=>"排队中","investigating"=>"自行调查中","verifying"=>"复核中",
        "blocked"=>"待补证","resolved"=>"已解决","stale"=>"依据有变化",_=>"需你决定"};
    internal static bool Expired(ProjectFeed feed,ProjectItem p,long now)=>
        feed.Stopped || now<feed.Start || now>=feed.End || p.Rounds==0 ||
        now-p.Cut>55*60 || p.Cut>now+60 || now-feed.Generated>55*60 || feed.Generated>now+60;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record ProjectDecision(string Id,long Trial,string Project,string CaseId,string Revision,string Action,string Answer,long Time)
{
    internal bool Valid=>Resolution.Hex(Id,32) && Trial>0 && Project.Length is >0 and <=96 &&
        Resolution.Hex(CaseId,64) && Resolution.Hex(Revision,64) && Time is >0 and <253402214400 &&
        (Action=="decide" ? !string.IsNullOrWhiteSpace(Answer) && Answer.Length<=500 :
            Action is "investigate" or "withdraw" && Answer=="");
}

internal sealed partial class ProjectStore
{
    internal string Decisions=>Path.Combine(home,"project-decisions.json");

    // Check each parent before following any part of a path. Reject hard links on open handles too.
    static bool Regular(string path){
        var parent=Path.GetDirectoryName(path);
        if(parent!=null && !Regular(parent))throw new DirectoryNotFoundException();
        try{
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
            return true;
        }catch(FileNotFoundException){return false;}
    }
    [StructLayout(LayoutKind.Explicit,Size=52)]
    struct FileInfoByHandle { [FieldOffset(40)] public uint NumberOfLinks; }
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,out FileInfoByHandle info);
    static void CheckFile(FileStream stream){
        if(!GetFileInformationByHandle(stream.SafeFileHandle,out var info) || info.NumberOfLinks!=1)throw new InvalidDataException();
    }

    ProjectSnapshot WithDecisions(ProjectSnapshot source){
        try{
            if(!Regular(Decisions))return source;
            var bytes=Read(Decisions);
            using var json=JsonDocument.Parse(bytes);
            if(json.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
            var entries=json.RootElement.Deserialize<ProjectDecision[]>(Options) ?? throw new InvalidDataException();
            if(!Unique(entries,x=>x.Id) || entries.Any(x=>!x.Valid) ||
                json.RootElement.EnumerateArray().Any(x=>x.EnumerateObject().Count()!=8))throw new InvalidDataException();
            return source with {Decisions=entries,DecisionStamp=Convert.ToHexString(SHA256.HashData(bytes))};
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){
            // A damaged queue is read-only. Keep independent feedback and the project view available.
            return source with {DecisionStamp=null};
        }
    }

    internal void Decide(ProjectSnapshot seen,string project,Resolution target,string action,string answer){
        string path=Decisions+".lock";
        Regular(path);
        using var guard=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        CheckFile(guard);
        var current=Load();
        if(current==null || current.Fingerprint!=seen.Fingerprint || current.DecisionStamp!=seen.DecisionStamp)
            throw new InvalidOperationException();
        if(current.DecisionStamp==null)throw new InvalidDataException();
        var p=current.Feed.Projects.FirstOrDefault(x=>x.Id==project);
        var r=p?.Issues.Select(x=>x.Resolution).FirstOrDefault(x=>x?.CaseId==target.CaseId && x.Revision==target.Revision);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(p==null || r==null || !seen.Feed.Projects.Any(x=>x.Id==project && x.Issues.Any(i=>ReferenceEquals(i.Resolution,target))) ||
            r.Running || current.Waiting(p,r) || Resolution.Expired(current.Feed,p,now) ||
            action=="withdraw" && r.Answer=="" && r.State!="resolved")throw new InvalidOperationException();
        var entry=new ProjectDecision(Guid.NewGuid().ToString("N"),current.Feed.Start,p.Id,r.CaseId,r.Revision,action,answer,now);
        if(!entry.Valid)throw new ArgumentException();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(current.Decisions.Append(entry),Options);
        AtomicWrite(Decisions,bytes);
    }
}
