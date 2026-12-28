using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Workspace;

internal sealed record Note(Client Client,string Kind,string Key,DateTime Time)
{
    internal bool Unread=true;
    internal string Project { get; set; }="";
    internal string Conversation="";
    internal bool Popup=true;
    internal bool Background;
    internal bool WindowOnly=>Key=="" || !Client.HasHooks;
    internal string DisplayName=>Kind=="update"?Client.Name+" · 消息更新":Conversation!=""?Conversation:WindowOnly?Client.Name:"暂未获取对话名";
    internal string Detail=>Conversation!="" || WindowOnly?Project:(Project+" #"+Key[..Math.Min(6,Key.Length)]).Trim();
    internal int Priority=>Kind switch{
        "permission" or "input"=>2,"error" or "attention"=>1,_=>0};
    internal string Title=>Kind switch{
        "done"=>"本轮已结束","input"=>"等待输入","error"=>"执行异常",
        "running"=>"执行中","reply"=>"收到回复","update"=>"收到新消息","permission"=>"等待授权",_=>"客户端请求关注"};
}

internal sealed class Feed
{
    const int Limit=200;
    static readonly UTF8Encoding Utf8=new(false,true);
    readonly string inbox,state;
    readonly Queue<string> seen=new();
    readonly Dictionary<string,long> cleared=[];
    bool loaded,dirty,full;
    string warning="",recovery="";
    internal string Warning=>warning!="" ? warning :
        full && Items.Count==Limit && Items.All(n=>n.Unread) ? "未读通知已满，请先处理部分通知" : recovery;
    internal readonly List<Note> Items=[];
    // Live activity is never saved as a notification or counted as a new alert.
    internal readonly List<Note> Running=[];
    // Hide the conversation, including future replacements, only for this process.
    readonly HashSet<(Client,string)> hidden=[];
    internal void Hide(Note n)=>hidden.Add((n.Client,n.Key));
    internal bool Visible(Note n)=>!n.Background && !hidden.Contains((n.Client,n.Key));
    internal bool UpdateRunning(Client app,List<RunningChat> chats){
        var existing=Running.Where(n=>n.Client==app).ToDictionary(n=>n.Key);
        bool changed=false;
        foreach(var chat in chats.DistinctBy(c=>c.Key)){
            var start=DateTimeOffset.FromUnixTimeSeconds(chat.Started).AddMilliseconds(chat.Milliseconds).LocalDateTime;
            if(existing.Remove(chat.Key,out var old)){
                if(old.Time==start)continue;
                Running.Remove(old);
            }
            var previous=Items.Find(n=>n.Client==app && n.Key==chat.Key);
            Running.Add(new(app,"running",chat.Key,start){
                Unread=false,Popup=false,Conversation=previous?.Conversation??"",Project=previous?.Project??""
            });
            changed=true;
        }
        foreach(var old in existing.Values)Running.Remove(old);
        return changed || existing.Count>0;
    }

    internal List<Note> Display(){
        var cards=Items.ToDictionary(n=>(n.Client,n.Key));
        foreach(var active in Running){
            var key=(active.Client,active.Key);
            if(cards.TryGetValue(key,out var current) && !current.Background && current.Time>=active.Time &&
                (current.Kind is "done" or "reply" or "error" || current.Unread))continue;
            cards[key]=active;
        }
        return [..cards.Values.Where(Visible)];
    }

    readonly ConversationTitles paths;
    void Classify(IEnumerable<Note> batch){
        foreach(var group in batch.Where(n=>n.Kind=="done").GroupBy(n=>n.Client))
            group.Key.ClassifyCompletions(paths,group);
    }
    internal Feed(string inbox,ConversationTitles? paths=null){
        this.paths=paths??new();
        this.inbox=inbox;
        state=Path.Combine(inbox,"history.json");
        Restore();
    }

    static Note? Parse(string text,DateTime time)=>Parse(text,time,out _);
    static Note? Parse(string text,DateTime time,out bool missingAdapter){
        missingAdapter=false;
        var p=text.Split('|');
        if(p.Length is not (3 or 4) || p[0].Length is 0 or >64 || !p[0].All(char.IsAsciiLetterOrDigit) ||
            p[1] is not ("done" or "reply" or "update" or "error" or "permission" or "input" or "attention") ||
            (p[1]!="attention" && p[2]=="") || p[2].Length>64 ||
            p[2].Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-' && c!='_'))return null;
        string project=p.Length==4 ? Utf8.GetString(Convert.FromBase64String(p[3])) : "";
        if(project.Length>80 || project is "." or ".." || project.Any(char.IsControl) ||
            project.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
        if(Client.All.FirstOrDefault(c=>c.Id==p[0]) is not Client app){missingAdapter=true;return null;}
        return new(app,p[1],p[2],time){Project=project};
    }

    // True means consumed (including duplicates). Leave overflow on disk until space opens.
    bool Accept(Note note,out bool added,bool confirmed=false){
        added=false;
        var previous=Items.Find(n=>n.Client==note.Client && n.Key==note.Key);
        if(previous!=null){
            if(previous.Time>note.Time || (previous.Time==note.Time && (previous.Kind is "done" or "error") && note.Priority==2))return true;
            if(previous.Kind==note.Kind && (note.Time-previous.Time).TotalSeconds<4){
                // Two confirmed rounds have distinct stable timestamps. Debounce only unconfirmed hook echoes.
                long previousSecond=new DateTimeOffset(previous.Time).ToUnixTimeSeconds();
                if(!confirmed || !seen.Contains(ReplayId(previous.Client,previous.Kind,previous.Key,previousSecond)))return true;
            }
            note.Conversation=previous.Conversation;
            if(note.Project=="")note.Project=previous.Project;
            if(note.Kind is "done" or "reply")note.Popup=false;
            Items.Remove(previous);
        }
        if(Items.Count==Limit){
            int i=Items.FindLastIndex(n=>n.Background);
            if(i<0)i=Items.FindLastIndex(n=>!n.Unread);
            if(i<0){full=true;return false;}
            Items.RemoveAt(i);
        }
        int index=Items.FindIndex(n=>n.Time<=note.Time);
        Items.Insert(index<0 ? Items.Count : index,note);
        added=dirty=true;
        return true;
    }

    internal bool Add(Client client,string kind,string key,DateTime time){
        string line=$"{client.Id}|{kind}|{key}";
        if(line.Count(c=>c=='|')!=2 || Parse(line,time) is not Note note)return false;
        if(loaded && Accept(note,out bool added)){Save();return added;}
        try{
            Directory.CreateDirectory(inbox);
            var file=Path.Combine(inbox,Guid.NewGuid()+".evt");
            File.WriteAllText(file,line);
            File.SetLastWriteTime(file,time);
        }catch(Exception e) when(IsIO(e)){warning="无法暂存新通知，请检查收件箱权限和磁盘空间";}
        return false;
    }

    internal void MarkRead(Note note){
        if(!note.Unread || !Items.Exists(n=>ReferenceEquals(n,note)))return;
        note.Unread=false;
        dirty=true;
        Save();
    }
    internal void MarkAllRead(){
        if(!Items.Any(n=>n.Unread && Visible(n)))return;
        foreach(var n in Items.Where(Visible))n.Unread=false;
        dirty=true;
        Save();
    }
    internal void ClearRead(){
        // A hook can be read and cleared before its first metadata poll, or arrive later than the metadata.
        foreach(var n in Items.Where(n=>!n.Unread && n.Key!="" && Visible(n))){
            string key=ConversationTitles.Key(n.Client.Id,n.Key);
            cleared[key]=new DateTimeOffset(n.Time).ToUnixTimeSeconds();
        }
        while(cleared.Count>Limit*2)cleared.Remove(cleared.MinBy(p=>p.Value).Key);
        if(Items.RemoveAll(n=>!n.Unread && Visible(n))==0)return;
        dirty=true;
        Save();
    }

    static bool IsIO(Exception e)=>e is IOException or UnauthorizedAccessException;
    void Remember(string id){
        seen.Enqueue(id);
        if(seen.Count>Limit*2)seen.Dequeue();
        dirty=true;
    }

    static string ReplayId(Client client,string kind,string key,long seconds)=>
        Convert.ToHexString(SHA256.HashData(Utf8.GetBytes($"{client.Id}/{kind}/{key}/{seconds}")),0,16);

    internal void Recover(Client client,IEnumerable<RecoveredEvent> turns){
        if(!loaded)return;
        foreach(var (key,seconds,kind) in turns.GroupBy(t=>t.Key).Select(g=>g.MaxBy(t=>t.Seconds))){
            // A stable replay ID keeps cleared notifications cleared, including after a restart.
            string id=ReplayId(client,kind,key,seconds);
            if(seen.Contains(id) || cleared.GetValueOrDefault(ConversationTitles.Key(client.Id,key))>=seconds)continue;
            var note=new Note(client,kind,key,DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime);
            // Keep missed message updates in the list without popping yesterday's messages on attach.
            if(kind=="update")note.Popup=seconds>=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-120;
            if(Accept(note,out _,confirmed:true))Remember(id);
        }
        Save();
    }

    static byte[] ReadBytes(string path,int limit){
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var stream=File.OpenRead(path);
        if(stream.Length>limit)throw new InvalidDataException();
        byte[] bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    internal int Read(){
        if(!loaded && !Restore())return 0;
        if(!Directory.Exists(inbox)){Save();return 0;}
        List<Note> incoming=[];
        full=false;
        List<string> consumed=[];
        try{
            foreach(var file in new DirectoryInfo(inbox).EnumerateFiles("*.evt").OrderBy(f=>f.LastWriteTimeUtc)){
                try{
                    if(file.Length>1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                    string line=Utf8.GetString(ReadBytes(file.FullName,1024)).TrimStart('\uFEFF').TrimEnd('\r','\n');
                    if(Parse(line,file.LastWriteTime) is not Note note)continue;
                    string id=Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(file.Name+"|"+line)),0,16);
                    if(!seen.Contains(id)){
                        if(!Accept(note,out bool added))continue;
                        if(added)incoming.Add(note);
                        Remember(id);
                    }
                    consumed.Add(file.FullName);
                }catch(Exception e) when(IsIO(e) || e is FormatException or InvalidDataException or DecoderFallbackException){}
            }
        }catch(DirectoryNotFoundException){}
        catch(Exception e) when(IsIO(e)){warning="通知目录暂时无法访问";}
        if(Save())
            foreach(string path in consumed)
                try{File.Delete(path);}catch(Exception e) when(IsIO(e)){}
        if(incoming.Count>0)Classify(incoming);
        return incoming.Count;
    }

    // Persist only validated event fields and short replay IDs, never the client definition.
    sealed record Row(string Event,DateTime Time,bool Unread);
    Row[] inactive=[];
    sealed record Snapshot(Row[] Items,string[] Seen,Dictionary<string,long>? Cleared=null);
    bool Restore(){
        warning="";
        foreach(string path in new[]{state,state+".bak"}){
            try{
                var bytes=ReadBytes(path,256*1024);
                var data=JsonSerializer.Deserialize<Snapshot>(bytes);
                if(data?.Items is not {Length:<=Limit} || data.Seen is not {Length:<=Limit*2} ||
                    data.Cleared?.Count>Limit*2 || data.Cleared?.Keys.Any(k=>k.Length!=16 || !k.All(char.IsAsciiHexDigit))==true ||
                    data.Seen.Any(id=>id is not {Length:32} || !id.All(char.IsAsciiHexDigit)))throw new InvalidDataException();
                List<Note> notes=[];
                List<Row> hidden=[];
                foreach(var row in data.Items){
                    if(row?.Event==null)throw new InvalidDataException();
                    // A reduced build must still load other clients and preserve withdrawn adapters' rows.
                    if(Parse(row.Event,row.Time,out var missing) is not Note n){
                        if(missing){hidden.Add(row);continue;}
                        throw new InvalidDataException();
                    }
                    n.Unread=row.Unread;
                    notes.Add(n);
                }
                inactive=hidden.ToArray();
                // Older histories kept each event. Only the newest state belongs on the card.
                Items.AddRange(notes.OrderByDescending(n=>n.Time).DistinctBy(n=>(n.Client.Id,n.Key)));
                Classify(Items);
                foreach(var id in data.Seen)seen.Enqueue(id);
                if(data.Cleared!=null)foreach(var pair in data.Cleared)cleared[pair.Key]=pair.Value;
                dirty=path!=state || Items.Count!=notes.Count;
                if(!dirty){
                    try{dirty=!bytes.SequenceEqual(ReadBytes(state+".bak",256*1024));}
                    catch(Exception e) when(IsIO(e) || e is InvalidDataException){dirty=true;}
                }
                break;
            }catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            catch(Exception e) when(e is FormatException or InvalidDataException or JsonException or DecoderFallbackException){
                try{File.Move(path,path+"."+Guid.NewGuid()+".broken");}
                catch(Exception ex) when(IsIO(ex)){warning="通知记录损坏，暂时无法恢复";return false;}
                recovery="通知记录损坏，已保留原文件";
            }
            catch(Exception e) when(IsIO(e)){warning="暂时无法读取通知记录";return false;}
        }
        loaded=true;
        return true;
    }

    bool Save(){
        if(!dirty)return true;
        try{
            Directory.CreateDirectory(inbox);
            var rows=Items.Select(n=>new Row($"{n.Client.Id}|{n.Kind}|{n.Key}|{Convert.ToBase64String(Utf8.GetBytes(n.Project))}",n.Time,n.Unread));
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new Snapshot(rows.Concat(inactive).Take(Limit).ToArray(),seen.ToArray(),cleared));
            foreach(var path in new[]{state,state+".bak"}){
                string temp=Path.Combine(inbox,Guid.NewGuid()+".tmp");
                try{
                    using(var file=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        file.Write(bytes);
                        file.Flush(true);
                    }
                    File.Move(temp,path,true);
                }finally{File.Delete(temp);}
            }
            dirty=false;
            warning="";
            return true;
        }catch(Exception e) when(IsIO(e)){warning="通知记录尚未保存，稍后重试";return false;}
    }
}
