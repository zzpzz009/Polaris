using System.Text;
using System.Text.Json;

namespace Workspace;

internal sealed partial class TodayClient
{
    const string TaskCycle="canonical.ui.task_working_cycle", ReplyCycle="canonical.ui.main_reply_cycle";
    readonly record struct Cycle(string Key,long Millis,string Kind,string? Round=null);
    readonly Dictionary<string,(DateTime Created,DateTime Modified,long Length,long Offset,List<Cycle> Rows)> logsRead=new();
    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;

    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        lock(logsRead)return ReadCycles(paths,since,until)?.Where(e=>e.Kind is "reply" or "done" or "update")
            .Select(e=>new RecoveredEvent(e.Key,e.Millis/1000,e.Kind)).Distinct().OrderBy(e=>e.Seconds).ToList();
    }

    internal override List<RunningChat>? Running(ConversationTitles paths,long now){
        List<Cycle>? rows;
        lock(logsRead)rows=ReadCycles(paths,now-300,now);
        if(rows==null)return null;
        List<RunningChat> active=[];
        foreach(var chat in rows.GroupBy(e=>e.Key)){
            var start=chat.Where(e=>e.Kind is "main_chat" or "task_chat").OrderByDescending(e=>e.Millis).FirstOrDefault();
            if(start.Round==null || now-start.Millis/1000>=(start.Kind=="main_chat"?120:300))continue;
            if(chat.Any(e=>(e.Kind is "end" or "done" or "reply") && e.Millis>=start.Millis
                && (e.Round==null || e.Round==start.Round)))continue;
            active.Add(new(chat.Key,start.Millis/1000));
        }
        return active;
    }

    List<Cycle>? ReadCycles(ConversationTitles paths,long since,long until){
        var logs=new DirectoryInfo(Path.Combine(paths.Roaming,"Today CN","logs"));
        List<Cycle> events=[];
        try{
            // Read recent segments once, then only complete appended lines. Never cache log text.
            var files=logs.EnumerateFiles("client*.ndjson")
                .Where(f=>f.Name=="client.ndjson" || new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds()>=since)
                .Where(f=>!f.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToArray();
            foreach(var key in logsRead.Keys.Except(files.Select(f=>f.FullName)).ToArray())logsRead.Remove(key);
            foreach(var file in files){
                using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                const int limit=20*1024*1024;
                long length=stream.Length;
                bool reuse=logsRead.TryGetValue(file.FullName,out var old) && old.Created==file.CreationTimeUtc &&
                    (length>old.Length || (length==old.Length && file.LastWriteTimeUtc==old.Modified));
                var rows=reuse?old.Rows:[];
                long offset=reuse?old.Offset:0;
                int size=(int)Math.Min(length-offset,limit);
                stream.Position=length-size;
                if(size>0){
                    var bytes=new byte[size];
                    stream.ReadExactly(bytes,0,size);
                    int complete=Array.LastIndexOf(bytes,(byte)'\n')+1;
                    offset=length-size+complete;
                    using var lines=new StreamReader(new MemoryStream(bytes,0,complete,false),Encoding.UTF8);
                    if(length-size>(reuse?old.Offset:0))lines.ReadLine();
                    ReadRecords(lines,rows);
                }
                logsRead[file.FullName]=(file.CreationTimeUtc,file.LastWriteTimeUtc,length,offset,rows);
                events.AddRange(rows.Where(e=>e.Millis/1000>=since && e.Millis/1000<=until));
            }
        }catch(DirectoryNotFoundException) when(!logs.Exists){return [];}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
        return events;
    }

    void ReadRecords(TextReader lines,List<Cycle> rows){
        while(lines.ReadLine() is string line){
            if(line.Length>262144 || (!line.Contains("canonical.ui.",StringComparison.Ordinal)
                && !line.Contains("desktop_notification_delivery",StringComparison.Ordinal)))continue;
            try{
                using var doc=JsonDocument.Parse(line);
                if(ParseCycle(doc.RootElement) is {} item)rows.Add(item);
            }catch(JsonException){}
        }
    }

    Cycle? ParseCycle(JsonElement root){
        var id=Field(root,"id");
        if(id==null || !root.TryGetProperty("payload",out var p) || p.ValueKind!=JsonValueKind.Object)return null;
        // Today suppresses native delivery when it considers the user present. This event
        // carries no conversation ID, so keep one app-level card and never infer task success.
        if(id=="desktop_notification_delivery"){
            if(Field(p,"stage")!="dropped" || Field(p,"reason")!="presence"
                || !root.TryGetProperty("time",out var timestamp) || timestamp.ValueKind!=JsonValueKind.Number
                || !timestamp.TryGetInt64(out long at) || at is <1000000000000 or >9999999999999)return null;
            return new(ConversationTitles.Key(Id,"desktop-notification"),at,"update");
        }
        bool failed=id=="canonical.ui.send_failed";
        var surface=failed?"main_chat":Field(p,"surface");
        bool task=surface=="task_chat";
        if(!failed && ((!task && surface!="main_chat") ||
            Field(p,"trigger_source")!=(task?"server_working":"local_user")))return null;

        var session=Field(p,"diagnostic_session_id");
        var reference=Field(p,"conversation_ref");
        const string prefix="conversation-";
        if(session is not {Length:>0 and <=128} || session.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c=='|')
            || reference==null || !reference.StartsWith(prefix,StringComparison.Ordinal)
            || !int.TryParse(reference.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,null,out int n)
            || n<=0 || reference[prefix.Length]=='0')return null;
        // Today reuses conversation-1, conversation-2, ... in each diagnostic session.
        string key=ConversationTitles.Key(Id,$"{surface}|{session}|{reference}");
        string? round=Field(p,"sla_cycle_id");
        if(id is not (TaskCycle or ReplyCycle)){
            if(!p.TryGetProperty("diagnostic_timestamp",out var when) || when.ValueKind!=JsonValueKind.String
                || !when.TryGetDateTimeOffset(out var stamp))return null;
            if(failed)return new(key,stamp.ToUnixTimeMilliseconds(),"end");
            if(string.IsNullOrWhiteSpace(round) || round.Length>160)return null;
            if(id is "canonical.ui.presentation_sla_completed" or "canonical.ui.presentation_sla_timed_out"
                or "canonical.ui.presentation_sla_late_resolution")return new(key,stamp.ToUnixTimeMilliseconds(),"end",round);
            if(id!="canonical.ui.presentation_sla_started" ||
                Field(p,"presentation_mode")!=(task?"task_working":"main_bubble") ||
                (task && Field(p,"presentation_source")!="realtime"))return null;
            return new(key,stamp.ToUnixTimeMilliseconds(),surface!,round);
        }
        if((task?id!=TaskCycle || Field(p,"terminal_state")!="completed":id!=ReplyCycle)
            || Field(p,"outcome")!="completed")return null;
        if(!p.TryGetProperty(task?"terminal_received_at_ms":"output_visible_at_ms",out var time)
            || time.ValueKind!=JsonValueKind.Number || !time.TryGetInt64(out long ms)
            || ms is <1000000000000 or >9999999999999)return null;
        return new(key,ms,task?"done":"reply",round);
    }
}
