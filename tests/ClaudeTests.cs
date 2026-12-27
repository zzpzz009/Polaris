using System.Text.Json;
using System.Text.Json.Nodes;
using Workspace;

internal static class ClaudeTests
{
    internal static void Run(string root,Action<bool,string> check){
        var client=Client.All.SingleOrDefault(x=>x.Id=="claude");
        if(client==null)return;
        var read=client.CompletionReader!;
        string home=Directory.CreateDirectory(Path.Combine(root,"claude-recovery")).FullName;
        var paths=new ConversationTitles(home,home,Path.Combine(home,"roaming"));
        string folder=Directory.CreateDirectory(Path.Combine(home,"Claude-3p","claude-code-sessions","org","team")).FullName;
        const long t=1798295062;
        string id=Guid.NewGuid().ToString();
        string file=Path.Combine(folder,"local_"+id+".json");
        var row=new JsonObject{
            ["sessionId"]="local_"+id,["cliSessionId"]=id,["lastAssistantCliSessionId"]=id,
            ["completedTurns"]=2,["lastTurnEdgeAt"]=t*1000+804,["latestUserFrameAt"]=t*1000-400,
            ["isArchived"]=false,["interruptedAwaitingPerson"]=null
        };
        File.WriteAllText(Path.Combine(folder,"local_broken.json"),"{");
        File.WriteAllText(file,row.ToJsonString());
        var expected=new RecoveredEvent(ConversationTitles.Key(client.Id,id),t);
        check(read(paths,t,t) is [var hit] && hit==expected,"Claude desktop event uses the CLI key and exact turn second despite malformed sibling");
        check(read(paths,t+1,t+5) is [] && read(paths,t-5,t-1) is [],"Claude ignores file and title update times outside the turn window");
        int i=0;
        foreach(var (key,value) in new (string,JsonNode?)[]{
            ("isArchived",true),("completedTurns",0),("lastTurnStopped",true),("lastTurnCutShort",true),
            ("error","failed"),("errorAt",t*1000),("standingAsk",new JsonObject()),("interruptedAwaitingPerson",true),
            ("spawnedFrom",new JsonObject()),("scheduledTaskId","task"),("cronMade",true),
            ("lastAssistantCliSessionId","other"),("latestUserFrameAt",t*1000+805),("lastTurnEdgeAt",null)
        }){
            var bad=row.DeepClone();
            bad[key]=value;
            File.WriteAllText(Path.Combine(folder,$"local_bad{i++}.json"),bad.ToJsonString());
        }
        string second=Guid.NewGuid().ToString();
        row["sessionId"]="local_"+second;
        row["cliSessionId"]=second;
        row["lastAssistantCliSessionId"]=second;
        row["spawnedFrom"]=new JsonObject();
        row["lineageDetached"]=true;
        string detached=Path.Combine(folder,"local_"+second+".json");
        File.WriteAllText(detached,row.ToJsonString());
        using(var locked=File.Open(detached,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            check(read(paths,t,t) is [var visible] && visible==expected,"one locked Claude file does not suppress unrelated conversations");
        var recovered=read(paths,t,t);
        check(recovered?.Count==2 && recovered.Contains(expected)
            && recovered.Contains(new RecoveredEvent(ConversationTitles.Key(client.Id,second),t)),
            "Claude accepts detached and main sessions but skips cancelled, failed, waiting, stale and internal sessions");
        string? Kind(string name,string? agent=null,string? type=null)=>
            client.ParseHook(JsonSerializer.SerializeToElement(new{hook_event_name=name,session_id=id,agent_id=agent,notification_type=type}))?.Kind;
        check(Kind("Stop")=="done" && Kind("StopFailure")=="error" && Kind("Stop","sub")==null
            && Kind("Notification",null,"agent_completed")==null,"Claude only reports main Stop hooks");
        check(Kind("PermissionRequest","sub")=="permission" && Kind("Notification","sub","agent_needs_input")=="input",
            "Claude keeps actionable permission and input hooks");

        using var process=System.Diagnostics.Process.GetCurrentProcess();
        string liveId=Guid.NewGuid().ToString();
        string host="local_"+liveId;
        long start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string session=Path.Combine(Directory.CreateDirectory(Path.Combine(home,".claude","sessions")).FullName,process.Id+".json");
        var state=new JsonObject{
            ["pid"]=process.Id,["procStart"]=process.StartTime.ToFileTimeUtc().ToString(),
            ["kind"]="interactive",["sessionId"]=liveId,["hostSessionId"]=host,
            ["startedAt"]=start*1000-1000,["status"]="busy",["statusUpdatedAt"]=start*1000
        };
        var desktop=new JsonObject{
            ["sessionId"]=host,["cliSessionId"]=liveId,["isArchived"]=false,["latestUserFrameAt"]=start*1000-100
        };
        string index=Path.Combine(folder,host+".json");
        File.WriteAllText(index,desktop.ToJsonString());
        File.WriteAllText(session,state.ToJsonString());
        var live=new RunningChat(ConversationTitles.Key(client.Id,liveId),start-1);
        check(client.Running(paths,start) is [var current] && current==live,"Claude shows a busy live process matched to a pending desktop turn");
        foreach(var (key,value) in new[]{("status","idle"),("status","waiting"),("kind","background"),("procStart","1"),("hostSessionId","local_other")}){
            var stale=state.DeepClone();
            stale[key]=value;
            File.WriteAllText(session,stale.ToJsonString());
            check(client.Running(paths,start) is [],"Claude rejects mismatched or inactive session "+key+"="+value);
        }
        File.WriteAllText(session,state.ToJsonString());
        desktop["lastTurnEdgeAt"]=start*1000;
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(2));
        check(client.Running(paths,start) is [],"Claude turn edge clears busy state even before the process goes idle");
        desktop["completedTurns"]=1;
        desktop["lastAssistantCliSessionId"]=liveId;
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(3));
        state["statusUpdatedAt"]=(start+335)*1000;
        File.WriteAllText(session,state.ToJsonString());
        check(client.Running(paths,start+340) is [var resumed] && resumed==live with {Started=start+335},
            "Claude re-enters busy after a completed turn without another user frame");
        desktop["lastTurnEdgeAt"]=(start+610)*1000;
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(4));
        check(client.Running(paths,start+620) is [],"Claude continuation ends on the next desktop edge");
    }
}
