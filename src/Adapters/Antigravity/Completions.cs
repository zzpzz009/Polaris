using System.Text.Json;
using static Workspace.ConversationTitles;

namespace Workspace;

internal sealed partial class AntigravityClient
{
    static string DesktopData(ConversationTitles paths)=>
        Path.Combine(paths.Home??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".gemini","antigravity");

    internal override List<RunningChat>? Running(ConversationTitles paths,long now){
        string db=Path.Combine(DesktopData(paths),"conversation_summaries.db");
        if(!File.Exists(db))return [];
        const string sql="""
            SELECT conversation_id,strftime('%s',last_user_input_time),strftime('%s',last_modified_time)
            FROM conversation_summaries
            WHERE source='' AND parent_conversation_id='' AND nesting_depth=0
              AND status='CASCADE_RUN_STATUS_RUNNING' AND not_fully_idle=1 AND killed=0 AND step_count>0
            """;
        List<RunningChat> result=[];
        try{
            // RUNNING can survive a crash. A recent update alone never starts a card.
            if(!ReadRows(db,sql,(id,input,modified)=>{
                if(Guid.TryParseExact(id,"D",out var guid) && guid!=Guid.Empty &&
                   long.TryParse(input,out var started) && long.TryParse(modified,out var updated) &&
                   started>0 && started<=updated && updated<=now && now-updated<=600)
                    result.Add(new(Key(Id,id),started));
            }))return null;
            return result;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){
            return null;
        }
    }

    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;
    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        string app=DesktopData(paths);
        string db=Path.Combine(app,"conversation_summaries.db");
        if(!File.Exists(db))return [];
        // Modification time narrows the search only. The last step supplies the stable event time.
        string sql=$"""
            SELECT conversation_id,step_count FROM conversation_summaries
            WHERE source='' AND parent_conversation_id='' AND nesting_depth=0
              AND status='CASCADE_RUN_STATUS_IDLE' AND not_fully_idle=0 AND killed=0
              AND last_user_input_step_index>=0 AND step_count>last_user_input_step_index+1
              AND CAST(strftime('%s',last_modified_time) AS INTEGER)>={since}
            """;
        List<(string Id,int Count)> candidates=[];
        List<RecoveredEvent> result=[];
        try{
            if(!ReadPairs(db,sql,(id,count)=>{
                if(Guid.TryParseExact(id,"D",out var guid) && guid!=Guid.Empty && int.TryParse(count,out var steps))
                    candidates.Add((id,steps));
            }))return null;
            if(candidates.Count==0)return result;
            byte[] tail=new byte[128*1024];
            bool busy=false;
            foreach(var (id,count) in candidates){
                string path=Path.Combine(app,"brain",id,".system_generated","logs","transcript.jsonl");
                try{
                    if(LastReply(path,tail,count) is long seconds && seconds>=since && seconds<=until)
                        result.Add(new(Key(Id,id),seconds));
                }catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException or JsonException){}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){busy=true;}
            }
            return busy && result.Count==0?null:result;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){
            return null;
        }
    }

    static long? LastReply(string path,byte[] buffer,int count){
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long length=file.Length;
        var tail=buffer.AsSpan(0,(int)Math.Min(length,buffer.Length));
        file.Position=length-tail.Length;
        file.ReadExactly(tail);
        if(file.Length!=length)return null;
        while(!tail.IsEmpty && tail[^1] is 10 or 13)tail=tail[..^1];
        int start=tail.LastIndexOf((byte)'\n')+1;
        if(start==0 && length>buffer.Length)return null;
        // Never decode message fields or search backwards for an earlier successful reply.
        var reader=new Utf8JsonReader(tail[start..]);
        if(!reader.Read() || reader.TokenType!=JsonTokenType.StartObject)return null;
        bool index=false,model=false,response=false,done=false;
        long? seconds=null;
        while(reader.Read() && reader.TokenType==JsonTokenType.PropertyName){
            if(reader.ValueTextEquals("error"))return null;
            if(reader.ValueTextEquals("step_index"))
                index=reader.Read() && reader.TokenType==JsonTokenType.Number && reader.TryGetInt32(out int i) && i==count-1;
            else if(reader.ValueTextEquals("source"))
                model=reader.Read() && reader.TokenType==JsonTokenType.String && reader.ValueTextEquals("MODEL");
            else if(reader.ValueTextEquals("type"))
                response=reader.Read() && reader.TokenType==JsonTokenType.String && reader.ValueTextEquals("PLANNER_RESPONSE");
            else if(reader.ValueTextEquals("status"))
                done=reader.Read() && reader.TokenType==JsonTokenType.String && reader.ValueTextEquals("DONE");
            else if(reader.ValueTextEquals("created_at")){
                if(!reader.Read() || reader.TokenType!=JsonTokenType.String || !reader.TryGetDateTimeOffset(out var time))return null;
                seconds=time.ToUnixTimeSeconds();
            }else reader.Skip();
        }
        return index && model && response && done && reader.TokenType==JsonTokenType.EndObject && !reader.Read()?seconds:null;
    }
}
