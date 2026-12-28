using System.Text.Json;
using Workspace;

internal static class AntigravityTests
{
    internal static void Run(string root,Action<bool,string> check){
        var client=Client.All.SingleOrDefault(x=>x.Id=="antigravity");
        if(client==null)return;
        const string id="aaaaaaaa-1234-4321-8000-000000000001";
        const string parent="bbbbbbbb-1234-4321-8000-000000000002";
        var workspace=Path.Combine(root,"antigravity");
        string? Stop(string reason,string rootId=id,bool idle=true,string error="")=>
            Alerts.Parse(client.Id,JsonSerializer.Serialize(new {
                hookEventName="Stop",conversationId=id,rootConversationId=rootId,
                terminationReason=reason,fullyIdle=idle,error,workspacePaths=new[]{workspace}
            }))?.Kind;

        check(Stop("NO_TOOL_CALL")=="done" && Stop("TERMINAL_STEP_TYPE")=="done","Antigravity top-level idle stop");
        check(Stop("NO_TOOL_CALL",parent)==null && Stop("ERROR",parent)==null,"Antigravity ignores child completion and failure");
        check(Stop("NO_TOOL_CALL",idle:false)==null && Stop("USER_CANCELED",error:"canceled")==null,
            "Antigravity skips background work and cancellation");
        check(Stop("ERROR")=="error" && Stop("MAX_TOKEN_BUDGET_EXCEEDED")=="error" &&
            Stop("TERMINAL_STEP_TYPE",error:"system failure")=="error","Antigravity preserves explicit failures");
        check(Stop("TERMINAL_CUSTOM_HOOK")==null && Stop("INJECTED_RESPONSE")==null,
            "Antigravity never infers success from idle alone");
        var legacy=Alerts.Parse(client.Id,"""{"hookEventName":"Stop","conversationId":"old","terminationReason":"NO_TOOL_CALL","fullyIdle":true}""");
        check(legacy?.Kind=="done" && legacy?.Key==ConversationTitles.Key(client.Id,"old"),"Antigravity legacy stop without root ID");

        var read=client.CompletionReader!;
        var paths=new ConversationTitles(workspace,workspace,workspace);
        var app=Directory.CreateDirectory(Path.Combine(workspace,".gemini","antigravity")).FullName;
        var db=Path.Combine(app,"conversation_summaries.db");
        var dir=Directory.CreateDirectory(Path.Combine(app,"brain",id,".system_generated","logs"));
        string log=Path.Combine(dir.FullName,"transcript.jsonl");
        FixtureDb.Execute(db,$"""
            CREATE TABLE conversation_summaries(conversation_id TEXT,step_count INTEGER,source TEXT,parent_conversation_id TEXT,
                nesting_depth INTEGER,status TEXT,not_fully_idle INTEGER,killed INTEGER,last_user_input_step_index INTEGER,
                last_modified_time DATETIME,last_user_input_time DATETIME);
            INSERT INTO conversation_summaries VALUES('{id}',4,'','',0,'CASCADE_RUN_STATUS_IDLE',0,0,1,
                '2026-01-02 00:01:00.1234567+00:00','2026-01-02 00:00:00+00:00');
            """);
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
        var resolve=client.GetType().GetMethod("ProjectFor",flags)!;
        var match=client.GetType().GetMethod("MatchesProject",flags)!;
        Guid? Project(string chat)=>(Guid?)resolve.Invoke(null,[paths,ConversationTitles.Key(client.Id,chat)]);
        bool Matches(string url)=>(bool)match.Invoke(null,[url,Guid.Parse(parent)])!;
        check(Project(id)==null,"Antigravity old index without project column is safe");
        FixtureDb.Execute(db,$"ALTER TABLE conversation_summaries ADD COLUMN project_id TEXT; UPDATE conversation_summaries SET project_id='{parent}'");
        check(Project(id)==Guid.Parse(parent) && Project(parent)==null,"Antigravity resolves only the requested conversation's project");
        string prefix="http://127.0.0.1:3167/";
        check(Matches(prefix+"?project="+parent) && !Matches(prefix+"?project="+id) &&
            !Matches(prefix+"c/"+id+"?project="+parent) && !Matches(prefix+"?project="+parent+"&prompt=foo") &&
            !Matches("https://example.org/?project="+parent),"Antigravity requires an exact local project anchor");
        FixtureDb.Execute(db,$"INSERT INTO conversation_summaries(conversation_id,project_id) VALUES('{id}','{id}')");
        check(Project(id)==null,"Antigravity refuses conflicting project mappings");
        FixtureDb.Execute(db,$"DELETE FROM conversation_summaries WHERE project_id='{id}'");
        const string reply="""{"step_index":3,"source":"MODEL","type":"PLANNER_RESPONSE","status":"DONE","created_at":"2026-01-02T00:00:00Z"}""";
        long at=new DateTimeOffset(2026,1,2,0,0,0,TimeSpan.Zero).ToUnixTimeSeconds();
        File.WriteAllText(log,reply+"\n");
        check(read(paths,at,at) is [var hit] && hit==new RecoveredEvent(ConversationTitles.Key(client.Id,id),at),
            "Antigravity recovers matching top-level last reply at inclusive boundaries");
        check(read(paths,at+1,at+90) is [] && read(paths,at-20,at-1) is [],"Antigravity ignores rename time and future reply");
        foreach(var bad in new[]{reply.Replace("DONE","CANCELED"),reply.Replace("DONE","ERROR"),reply.Replace("MODEL","SYSTEM"),
            reply.Replace("PLANNER_RESPONSE","CHECKPOINT"),reply.Replace(":3,",":2,"),reply.Insert(1,"\"error\":true,"),"{"}){
            File.WriteAllText(log,reply+"\n"+bad+"\n");
            check(read(paths,at,at) is [],"Antigravity rejects nonfinal, inconsistent or invalid last step");
        }
        File.WriteAllText(log,reply);
        foreach(var condition in new[]{"not_fully_idle=1","killed=1","nesting_depth=1","parent_conversation_id='child'",
            "source='CORTEX_TRAJECTORY_SOURCE_CLI'","last_user_input_step_index=3","status='CASCADE_RUN_STATUS_RUNNING'"}){
            FixtureDb.Execute(db,"UPDATE conversation_summaries SET "+condition);
            check(read(paths,at,at) is [],"Antigravity rejects "+condition);
            FixtureDb.Execute(db,"UPDATE conversation_summaries SET not_fully_idle=0,killed=0,nesting_depth=0,parent_conversation_id='',source='',last_user_input_step_index=1,status='CASCADE_RUN_STATUS_IDLE'");
        }
        using(var locked=File.Open(log,FileMode.Open,FileAccess.Read,FileShare.None))
            check(read(paths,at,at)==null,"Antigravity retries a temporarily locked log");

        check(client.Running(paths,at+60) is [],"Antigravity recent title update on idle chat stays idle");
        const string active="""
            UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_RUNNING',not_fully_idle=1,killed=0,
                source='',parent_conversation_id='',nesting_depth=0,last_user_input_step_index=-1,
                last_user_input_time='2026-01-02 00:00:00+00:00';
            """;
        FixtureDb.Execute(db,active);
        check(client.Running(paths,at+60) is [var live] && live==new RunningChat(ConversationTitles.Key(client.Id,id),at),
            "Antigravity uses the matching top-level key and last user input time");
        check(client.Running(paths,at+59) is [] && client.Running(paths,at+661) is [],
            "Antigravity rejects future and stale running records");
        foreach(var condition in new[]{"not_fully_idle=0","killed=1","nesting_depth=1","parent_conversation_id='child'",
            "source='CORTEX_TRAJECTORY_SOURCE_CLI'","last_user_input_time=NULL","status='CASCADE_RUN_STATUS_IDLE'"}){
            FixtureDb.Execute(db,active+"UPDATE conversation_summaries SET "+condition);
            check(client.Running(paths,at+60) is [],"Antigravity not running for "+condition);
        }
        using(var locked=File.Open(db,FileMode.Open,FileAccess.Read,FileShare.None))
            check(client.Running(paths,at+60)==null,"Antigravity retries a temporarily locked running index");
    }
}
