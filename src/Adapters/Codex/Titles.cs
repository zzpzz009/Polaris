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
    static List<string>? Candidates(string codex,long since){
        List<string> ids=[];
        if(!ReadPairs(Path.Combine(codex,"state_5.sqlite"),
            $"SELECT id,updated_at FROM threads WHERE {VisibleThread} AND updated_at>={since}",
            (id,_)=>{if(Guid.TryParseExact(id,"D",out var guid))ids.Add($"'{guid:D}'");}))return null;
        return ids;
    }

    internal override List<RunningChat>? Running(ConversationTitles paths,long now){
        string codex=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".codex");
        var ids=Candidates(codex,now-86400);
        if(ids==null)return null;
        if(ids.Count==0)return [];
        List<RunningChat> live=[];
        // Interrupted sessions can leave an older inProgress row behind.
        if(!ReadPairs(Path.Combine(codex,"thread_history_1.sqlite"),
            $"SELECT t.thread_id,t.started_at FROM thread_turns t WHERE t.thread_id IN ({string.Join(",",ids)}) "+
            "AND t.status='inProgress' AND t.completed_at IS NULL AND t.rollout_ordinal="+
            "(SELECT max(last.rollout_ordinal) FROM thread_turns last WHERE last.thread_id=t.thread_id)",
            (id,stamp)=>{
                if(long.TryParse(stamp,out long seconds) && seconds>0 && seconds<=now)
                    live.Add(new(Key(Id,id),seconds));
            }))return null;
        return live;
    }
    internal override Func<ConversationTitles,long,long,List<RecoveredEvent>?> CompletionReader=>Completions;
    List<RecoveredEvent>? Completions(ConversationTitles paths,long since,long until){
        string codex=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".codex");
        var ids=Candidates(codex,since);
        if(ids==null)return null;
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
