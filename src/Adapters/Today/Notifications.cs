using System.Buffers;
using System.Text.Json;

namespace Workspace;

internal sealed partial class TodayClient
{
    const string TaskCycle="canonical.ui.task_working_cycle", ReplyCycle="canonical.ui.main_reply_cycle";
    readonly Dictionary<string,(DateTime Created,DateTime Modified,long Length,long Offset,List<RecoveredEvent> Rows)> logsRead=new();
    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;

    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        var logs=new DirectoryInfo(Path.Combine(paths.Roaming,"Today CN","logs"));
        List<RecoveredEvent> events=[];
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
                byte[] buffer=ArrayPool<byte>.Shared.Rent(size);
                try{
                    stream.ReadExactly(buffer,0,size);
                    var tail=buffer.AsMemory(0,size);
                    bool partial=length-offset>size;
                    int end;
                    while((end=tail.Span.IndexOf((byte)'\n'))>=0){
                        var line=tail[..end];
                        tail=tail[(end+1)..];
                        if(partial){partial=false;continue;}
                        if(line.Span.IndexOf("canonical.ui.task_working_cycle"u8)<0 &&
                            line.Span.IndexOf("canonical.ui.main_reply_cycle"u8)<0)continue;
                        if(line.Span.StartsWith("\uFEFF"u8))line=line[3..];
                        try{
                            using var doc=JsonDocument.Parse(line);
                            if(ParseCycle(doc.RootElement) is {} item)rows.Add(item);
                        }catch(JsonException){}
                    }
                    logsRead[file.FullName]=(file.CreationTimeUtc,file.LastWriteTimeUtc,length,length-tail.Length,rows);
                    events.AddRange(rows.Where(e=>e.Seconds>=since && e.Seconds<=until));
                }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
            }
        }catch(DirectoryNotFoundException) when(!logs.Exists){return [];}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
        return events.Distinct().OrderBy(e=>e.Seconds).ToList();
    }

    RecoveredEvent? ParseCycle(JsonElement root){
        var id=Field(root,"id");
        if(id is not (TaskCycle or ReplyCycle) || !root.TryGetProperty("payload",out var p)
            || Field(p,"outcome")!="completed")return null;
        var surface=Field(p,"surface");
        bool task=id==TaskCycle;
        if(task){
            if(surface!="task_chat" || Field(p,"terminal_state")!="completed"
                || Field(p,"trigger_source")!="server_working")return null;
        }else if(surface!="main_chat" || Field(p,"trigger_source")!="local_user")return null;

        var session=Field(p,"diagnostic_session_id");
        var reference=Field(p,"conversation_ref");
        const string prefix="conversation-";
        if(session is not {Length:>0 and <=128} || session.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c=='|')
            || reference==null || !reference.StartsWith(prefix,StringComparison.Ordinal)
            || !int.TryParse(reference.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,null,out int n)
            || n<=0 || reference[prefix.Length]=='0')return null;
        if(!p.TryGetProperty(task?"terminal_received_at_ms":"output_visible_at_ms",out var time)
            || time.ValueKind!=JsonValueKind.Number || !time.TryGetInt64(out long ms)
            || ms is <1000000000000 or >9999999999999)return null;
        // Today reuses conversation-1, conversation-2, ... in each diagnostic session.
        return new(ConversationTitles.Key(Id,$"{surface}|{session}|{reference}"),ms/1000,task?"done":"reply");
    }
}
