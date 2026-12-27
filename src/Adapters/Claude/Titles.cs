using System.Text.Json;

namespace Workspace;

internal sealed partial class ClaudeClient
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,(DateTime Stamp,string Id,string Desktop,string Title,long Done)> claudeFiles=new();
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> put)=>
        ReadSessions(paths,false,(id,desktop,title,_)=>{
            put(id,title,false,desktop);
            put(desktop,title,false,desktop);
        });

    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;
    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        List<RecoveredEvent> result=[];
        bool ok=ReadSessions(paths,true,(id,_,_,seconds)=>{
            if(seconds>0 && seconds>=since && seconds<=until)
                result.Add(new(ConversationTitles.Key(Id,id),seconds));
        });
        return ok || result.Count>0?result:null;
    }

    // The desktop also records a turn edge for stops and errors. Only accept an
    // uninterrupted assistant turn after the most recent user frame in this CLI session.
    static long CompletedAt(JsonElement obj,string id){
        bool marked(string key)=>obj.TryGetProperty(key,out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.False);
        long number(string key)=>obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number && v.TryGetInt64(out long n)?n:0;
        if(obj.ValueKind!=JsonValueKind.Object || string.IsNullOrWhiteSpace(id) || id.Length>256 || Field(obj,"lastAssistantCliSessionId")!=id
            || !obj.TryGetProperty("isArchived",out var archived) || archived.ValueKind!=JsonValueKind.False
            || marked("scheduledTaskId") || marked("cronMade")
            || (marked("spawnedFrom") && (!obj.TryGetProperty("lineageDetached",out var detached) || detached.ValueKind!=JsonValueKind.True))
            || marked("lastTurnCutShort") || marked("lastTurnStopped") || marked("error")
            || marked("standingAsk") || marked("interruptedAwaitingPerson") || number("completedTurns")<=0)return 0;
        long frame=number("latestUserFrameAt"),edge=number("lastTurnEdgeAt"),error=number("errorAt");
        if(marked("errorAt") && (error<=0 || error>=frame))return 0;
        return frame>0 && edge>frame?edge/1000:0;
    }

    bool ReadSessions(ConversationTitles paths,bool desktopOnly,Action<string,string,string,long> put){
        bool ok=true;
        var dirs=from root in new[]{paths.Local,paths.Roaming}
                 from client in new[]{"Claude-3p","Claude"}
                 select Path.Combine(root,client,"claude-code-sessions");
        if(!desktopOnly){
            string claude=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".claude");
            dirs=dirs.Append(Path.Combine(claude,"sessions"));
        }
        foreach(string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase)){
            bool desktop=dir.EndsWith("claude-code-sessions",StringComparison.Ordinal);
            var options=new EnumerationOptions{RecurseSubdirectories=desktop,MaxRecursionDepth=2,
                IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            if(!Directory.Exists(dir))continue;
            FileInfo[] files;
            try{files=new DirectoryInfo(dir).GetFiles(desktop?"local_*.json":"*.json",options);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ok=false;continue;}
            foreach(var file in files){
                try{
                    if(file.Length>2_097_152)continue;
                    if(!claudeFiles.TryGetValue(file.FullName,out var row)||row.Stamp!=file.LastWriteTimeUtc){
                        using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        using var doc=JsonDocument.Parse(stream);
                        var obj=doc.RootElement;
                        string id=Field(obj,desktop?"cliSessionId":"sessionId")??"";
                        row=(file.LastWriteTimeUtc,id,Field(obj,desktop?"sessionId":"hostSessionId")??"",
                            Field(obj,desktop?"title":"name")??"",desktop?CompletedAt(obj,id):0);
                        claudeFiles[file.FullName]=row;
                    }
                    put(row.Id,row.Desktop,row.Title,row.Done);
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException){ok=false;}
                catch(Exception e) when(e is JsonException or InvalidOperationException){}
            }
        }
        return ok;
    }
}
