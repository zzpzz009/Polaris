using System.Runtime.InteropServices;
using Workspace;

internal static class FixtureDb
{
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out nint db,int flags,nint vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,nint callback,nint arg,nint error);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(nint db);
    internal static void Execute(string path,string sql){
        int rc=sqlite3_open_v2(path,out var db,6,0);
        try{
            if(rc!=0 || sqlite3_exec(db,sql,0,0,0)!=0)throw new IOException("Cannot create test database "+path);
        }finally{if(db!=0)sqlite3_close(db);}
    }
}

internal static class CodexTests
{
    internal static void Run(string root,Action<bool,string> check){
        if(Client.All.SingleOrDefault(c=>c.Id=="codex") is not {} app)return;
        var home=Path.Combine(root,"codex-profile");
        var folder=Directory.CreateDirectory(Path.Combine(home,".codex")).FullName;
        var paths=new ConversationTitles(home,home,home);
        var state=Path.Combine(folder,"state_5.sqlite");
        var history=Path.Combine(folder,"thread_history_1.sqlite");
        var read=app.CompletionReader!;
        check(read(paths,100,200)==null,"missing Codex database is retryable");
        FixtureDb.Execute(state,"CREATE TABLE threads(id TEXT,updated_at INT,thread_source TEXT,originator TEXT,archived INT,agent_path TEXT)");
        string Add(string source,string status="completed",int time=160,int archived=0,string origin="Codex Desktop",string agent="NULL"){
            var id=Guid.NewGuid().ToString("D");
            FixtureDb.Execute(state,$"INSERT INTO threads VALUES('{id}',250,'{source}','{origin}',{archived},{agent})");
            FixtureDb.Execute(history,$"INSERT INTO thread_turns VALUES('{id}',80,{time},'{status}')");
            return id;
        }
        FixtureDb.Execute(history,"CREATE TABLE thread_turns(thread_id TEXT,started_at INT,completed_at INT,status TEXT)");
        string Key(string id)=>ConversationTitles.Key(app.Id,id);
        var user=Add("user",time:100);
        var fork=Add("agent_forked_thread");
        var created=Add("agent_created_thread",time:200);
        var voice=Add("voice_chat");
        var error=Add("user","failed");
        var sub=Add("subagent");
        var review=Add("guardian_review");
        var archived=Add("agent_created_thread",archived:1);
        Add("user",agent:"'/root/job'");Add("user",origin:"CLI");
        Add("user","interrupted");Add("user","inProgress");Add("user",time:99);Add("user",time:201);
        FixtureDb.Execute(history,$"INSERT INTO thread_turns VALUES('{fork}',30,120,'failed')");
        var rows=read(paths,100,200)!;
        check(rows.Count==5 && rows.Contains(new(Key(user),100)) && rows.Contains(new(Key(fork),160)) &&
            rows.Contains(new(Key(created),200)) && rows.Contains(new(Key(voice),160)) && rows.Contains(new(Key(error),160,"error")),
            "Codex desktop user, fork, agent-created, voice and failure only, latest terminal per chat");
        check(read(paths,201,205) is {Count:1},"Codex recovery window excludes stale completions");
        string? old=Environment.GetEnvironmentVariable("CODEX_HOME");
        try{
            Environment.SetEnvironmentVariable("CODEX_HOME",folder);
            bool Stop(string id)=>Alerts.Parse("codex",System.Text.Json.JsonSerializer.Serialize(new{session_id=id,hook_event_name="Stop"}))!=null;
            check(Stop(fork) && Stop(created) && Stop(Guid.NewGuid().ToString()) && !Stop(sub) && !Stop(review) && !Stop(archived),
                "live Codex Stop keeps standalone CLI and visible forks but filters internal and archived threads");
            using(var locked=File.Open(state,FileMode.Open,FileAccess.Read,FileShare.None))
                check(!Stop(sub) && read(paths,100,200)==null,"busy Codex state is not a standalone CLI verdict");
        }finally{Environment.SetEnvironmentVariable("CODEX_HOME",old);}
        using(var locked=File.Open(history,FileMode.Open,FileAccess.Read,FileShare.None))
            check(read(paths,100,200)==null,"busy turn database does not advance polling");
        check(read(paths,100,200)?.Count==5,"retry recovers after unlock");
        FixtureDb.Execute(history,$"""
            ALTER TABLE thread_turns ADD COLUMN rollout_ordinal INTEGER DEFAULT 2;
            INSERT INTO thread_turns VALUES('{fork}',210,NULL,'inProgress',3);
            INSERT INTO thread_turns VALUES('{created}',215,NULL,'inProgress',4);
            INSERT INTO thread_turns VALUES('{user}',25,NULL,'inProgress',1);
            INSERT INTO thread_turns VALUES('{sub}',210,NULL,'inProgress',3);
            INSERT INTO thread_turns VALUES('{review}',210,NULL,'inProgress',3);
            INSERT INTO thread_turns VALUES('{archived}',210,NULL,'inProgress',3);
            """);
        var live=app.Running(paths,250);
        check(live?.Count==2 && live.Contains(new RunningChat(Key(fork),210)) && live.Contains(new RunningChat(Key(created),215)),
            "only current visible Codex runs, not stale inProgress rows, background or archived tasks");
        FixtureDb.Execute(history,$"UPDATE thread_turns SET status='completed',completed_at=260 WHERE thread_id='{fork}' AND rollout_ordinal=3");
        check(app.Running(paths,270) is [var stillRunning] && stillRunning.Key==Key(created),
            "Codex completed chat leaves live list while the other continues");
    }
}
