using System.Text.Json;

namespace Workspace;

internal sealed partial class ClaudeClient
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,(DateTime Stamp,string Id,string Desktop,string Title,long Done,long Frame)> claudeFiles=new();
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> put)=>
        ReadSessions(paths,false,(id,desktop,title,_,_)=>{
            put(id,title,false,desktop);
            put(desktop,title,false,desktop);
        });

    // A missing title is not evidence of automation. Desktop membership wins even without a title.
    internal override void ClassifyCompletions(ConversationTitles paths,IEnumerable<Note> notes){
        var pending=notes.Where(n=>n.Key.Length==16).ToLookup(n=>n.Key);
        var wanted=pending.Select(g=>g.Key).ToHashSet();
        if(wanted.Count==0 || !ReadSessions(paths,false,(id,host,_,_,_)=>{
            wanted.Remove(ConversationTitles.Key(Id,id));
            wanted.Remove(ConversationTitles.Key(Id,host));
        }) || wanted.Count==0)return;
        var projects=new DirectoryInfo(Path.Combine(SessionDir(paths),"..","projects"));
        var options=new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true};
        try{
            if(!projects.Exists || projects.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            var indexed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var dir in projects.EnumerateDirectories("*",options)){
                indexed.Add(dir.Name);
                foreach(var file in dir.EnumerateFiles("*.jsonl",options)){
                    var id=Path.GetFileNameWithoutExtension(file.Name);
                    if(!Guid.TryParseExact(id,"D",out _))continue;
                    var key=ConversationTitles.Key(Id,id);
                    if(!wanted.Remove(key))continue;
                    if(IsSdkSession(file,id))
                        foreach(var note in pending[key])note.Background=true;
                    if(wanted.Count==0)return;
                }
            }
            // Non-persistent jobs can leave a project directory but no transcript.
            // Only classify unmatched completions from a known temporary workspace.
            foreach(var key in wanted){
                foreach(var note in pending[key]){
                    if(note.Project.Length==0)continue;
                    var path=Path.Combine(Path.GetTempPath(),note.Project);
                    var slug=System.Text.RegularExpressions.Regex.Replace(path,"[^a-zA-Z0-9]","-");
                    if(indexed.Contains(slug))note.Background=true;
                }
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }

    static bool IsSdkSession(FileInfo file,string id){
        // Inspect only top-level provenance in a bounded header, never infer from message text.
        try{
            using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var buffer=new byte[32768];
            int length=stream.ReadAtLeast(buffer,buffer.Length,throwOnEndOfStream:false);
            ReadOnlyMemory<byte> data=buffer.AsMemory(0,length);
            while(!data.IsEmpty){
                int end=data.Span.IndexOf((byte)'\n');
                if(end<0)break;
                using var doc=JsonDocument.Parse(data[..end]);
                data=data[(end+1)..];
                var row=doc.RootElement;
                if(Field(row,"entrypoint") is string source)
                    return source=="sdk-cli" && Field(row,"sessionId")==id;
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        return false;
    }

    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;
    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        List<RecoveredEvent> result=[];
        bool ok=ReadSessions(paths,true,(id,_,_,seconds,_)=>{
            if(seconds>0 && seconds>=since && seconds<=until)
                result.Add(new(ConversationTitles.Key(Id,id),seconds));
        });
        return ok || result.Count>0?result:null;
    }

    // The desktop also records a turn edge for stops and errors. Only accept an
    // uninterrupted assistant turn after the most recent user frame in this CLI session.
    static long Number(JsonElement obj,string key)=>obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number && v.TryGetInt64(out long n)?n:0;
    static long CompletedAt(JsonElement obj,string id,out long pending){
        pending=0;
        bool marked(string key)=>obj.TryGetProperty(key,out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.False);
        if(obj.ValueKind!=JsonValueKind.Object || string.IsNullOrWhiteSpace(id) || id.Length>256
            || !obj.TryGetProperty("isArchived",out var archived) || archived.ValueKind!=JsonValueKind.False
            || marked("scheduledTaskId") || marked("cronMade")
            || (marked("spawnedFrom") && (!obj.TryGetProperty("lineageDetached",out var detached) || detached.ValueKind!=JsonValueKind.True))
            || marked("lastTurnCutShort") || marked("lastTurnStopped") || marked("error")
            || marked("standingAsk") || marked("interruptedAwaitingPerson"))return 0;
        long frame=Number(obj,"latestUserFrameAt"),edge=Number(obj,"lastTurnEdgeAt"),error=Number(obj,"errorAt");
        if(marked("errorAt") && (error<=0 || error>=frame))return 0;
        // Claude Desktop also writes lastTurnEdgeAt on entry, before refreshing the user frame.
        // An open turn cannot confirm the preceding assistant's completion.
        long opened=Number(obj,"turnOpenAt");
        if(opened>0 && opened>=edge){
            if(!marked("personsMessageFailed"))pending=opened;
            return 0;
        }
        if(frame>edge && !marked("personsMessageFailed"))pending=frame;
        if(Field(obj,"lastAssistantCliSessionId")!=id || Number(obj,"completedTurns")<=0)return 0;
        return frame>0 && edge>frame?edge/1000:0;
    }

    string SessionDir(ConversationTitles paths)=>Path.Combine(
        paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".claude"),"sessions");

    internal override List<RunningChat>? Running(ConversationTitles paths,long now){
        var dir=new DirectoryInfo(SessionDir(paths));
        if(!dir.Exists)return [];
        Dictionary<(string,string),(long Start,long Busy)> busy=[];
        try{
            foreach(var file in dir.EnumerateFiles("*.json",new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint})){
                if(file.Length>2_097_152)continue;
                try{
                    using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var doc=JsonDocument.Parse(stream);
                    var obj=doc.RootElement;
                    if(Field(obj,"kind")!="interactive" || Field(obj,"status")!="busy"
                        || Field(obj,"sessionId") is not string id || Field(obj,"hostSessionId") is not string host
                        || !long.TryParse(Field(obj,"procStart"),out long started))continue;
                    long pid=Number(obj,"pid"),stamp=Number(obj,"statusUpdatedAt"),start=Number(obj,"startedAt");
                    if(pid is <=0 or >int.MaxValue || start<=0 || stamp/1000>now || stamp<start)continue;
                    // Stale session files survive exits and Windows can reuse their PIDs.
                    using var process=System.Diagnostics.Process.GetProcessById((int)pid);
                    if(process.StartTime.ToFileTimeUtc()==started && !process.HasExited)busy[(id,host)]=(start,stamp);
                }catch(Exception e) when(e is JsonException or ArgumentException or InvalidOperationException){}
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){return null;}
        if(busy.Count==0)return [];
        List<RunningChat> result=[];
        bool ok=ReadSessions(paths,true,(id,host,_,done,frame)=>{
            if(!busy.TryGetValue((id,host),out var active))return;
            // A continuation can enter busy again without a new user frame.
            // Only a new busy transition in the same live process can supersede an edge.
            if(frame==0 && done>0 && done*1000>=active.Start-5000 && active.Busy/1000>done+5)
                frame=active.Busy;
            // A cold launch can register the process just after the desktop records the prompt.
            if(frame>0 && frame/1000<=now
                && frame>=active.Start-5000 && frame<=active.Busy+5000)
                result.Add(new(ConversationTitles.Key(Id,id),frame/1000,(int)(frame%1000)));
        });
        return ok?result:null;
    }

    bool ReadSessions(ConversationTitles paths,bool desktopOnly,Action<string,string,string,long,long> put){
        bool ok=true;
        var dirs=from root in new[]{paths.Local,paths.Roaming}
                 from client in new[]{"Claude-3p","Claude"}
                 select Path.Combine(root,client,"claude-code-sessions");
        if(!desktopOnly)dirs=dirs.Append(SessionDir(paths));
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
                        if(!desktop && Field(obj,"kind") is string kind && kind!="interactive")continue;
                        string id=Field(obj,desktop?"cliSessionId":"sessionId")??"";
                        long frame=0,done=desktop?CompletedAt(obj,id,out frame):0;
                        row=(file.LastWriteTimeUtc,id,Field(obj,desktop?"sessionId":"hostSessionId")??"",
                            Field(obj,desktop?"title":"name")??"",done,frame);
                        claudeFiles[file.FullName]=row;
                    }
                    put(row.Id,row.Desktop,row.Title,row.Done,row.Frame);
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException){ok=false;}
                catch(Exception e) when(e is JsonException or InvalidOperationException){}
            }
        }
        return ok;
    }
}
