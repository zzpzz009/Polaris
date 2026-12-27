using System.Text.Json;
using static Workspace.ConversationTitles;

namespace Workspace;

internal sealed partial class CodexClient
{
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> publish){
        string codex=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".codex");
        void put(string id,string title)=>publish(id,title,true,id);
        ReadPairs(Path.Combine(codex,"state_5.sqlite"),
            "SELECT id,name FROM threads WHERE archived=0 AND length(name)>0",
            put);
        var path=Path.Combine(codex,"session_index.jsonl");
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        while(reader.ReadLine() is string line){
            try{
                using var doc=JsonDocument.Parse(line);
                put(Field(doc.RootElement,"id")??"",Field(doc.RootElement,"thread_name")??"");
            }catch(Exception e) when(e is JsonException or InvalidOperationException){}
        }
    }

    // Older desktop sessions can finish without sending the newly installed Stop hook.
    // Include visible desktop forks and delegated chats, never internal workers or reviews.
    const string VisibleThread="archived=0 AND originator='Codex Desktop' AND agent_path IS NULL "+
        "AND thread_source IN ('user','agent_created_thread','agent_forked_thread','voice_chat')";
    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;
    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        string codex=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".codex");
        List<string> ids=[];
        if(!ReadPairs(Path.Combine(codex,"state_5.sqlite"),
            $"SELECT id,updated_at FROM threads WHERE {VisibleThread} AND updated_at>={since}",
            (id,_)=>{if(Guid.TryParseExact(id,"D",out var guid))ids.Add($"'{guid:D}'");}))return null;
        if(ids.Count==0)return [];
        Dictionary<string,RecoveredEvent> latest=[];
        if(!ReadRows(Path.Combine(codex,"thread_history_1.sqlite"),
            $"SELECT thread_id,completed_at,status FROM thread_turns WHERE thread_id IN ({string.Join(",",ids)}) "+
            $"AND status IN ('completed','failed') AND completed_at BETWEEN {since} AND {until} ORDER BY completed_at,started_at",
            (id,stamp,status)=>{
                if(long.TryParse(stamp,out long seconds) && seconds>=since && seconds<=until)
                    latest[id]=new(Key(Id,id),seconds,status=="failed"?"error":"done");
            }))return null;
        return [..latest.Values];
    }
}
