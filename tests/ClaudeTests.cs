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

        var inbox=Directory.CreateDirectory(Path.Combine(home,"background")).FullName;
        var projects=Directory.CreateDirectory(Path.Combine(home,".claude","projects","sample")).FullName;
        string Emit(string kind,string source="sdk-cli",bool mapped=false,bool mismatch=false){
            var sessionId=Guid.NewGuid().ToString();
            var key=ConversationTitles.Key(client.Id,sessionId);
            var header=new {entrypoint=source,sessionId=mismatch?"other":sessionId};
            File.WriteAllText(Path.Combine(projects,sessionId+".jsonl"),
                "{}\n"+JsonSerializer.Serialize(header)+"\n");
            if(mapped)File.WriteAllText(Path.Combine(folder,"local_"+sessionId+".json"),
                JsonSerializer.Serialize(new{cliSessionId=sessionId,sessionId="local_"+sessionId,isArchived=false}));
            File.WriteAllText(Path.Combine(inbox,sessionId+".evt"),$"claude|{kind}|{key}");
            return key;
        }
        var tray=new Feed(inbox,paths);
        var sdk=Emit("done");
        var protectedKeys=new[]{Emit("done",mapped:true),Emit("done","cli"),Emit("done",mismatch:true),
            Emit("permission"),Emit("input"),Emit("error")};
        check(tray.Read()==7 && tray.Items.Count==7 && tray.Display().Count==6 &&
            tray.Display().All(n=>protectedKeys.Contains(n.Key)) && !tray.Visible(tray.Items.Single(n=>n.Key==sdk)),
            "Claude hides only verified SDK completions, keeps untitled desktop, CLI, mismatches and actions");
        var restored=new Feed(inbox,paths);
        check(restored.Items.Count==7 && restored.Display().Count==6 && !restored.Display().Any(n=>n.Key==sdk),
            "Claude SDK filtering applies to history without deleting it");
        var sdk2=Emit("done");
        check(restored.Read()==1 && !restored.Display().Any(n=>n.Key==sdk2),
            "Claude later SDK completions stay out of the visible inbox");
        restored.Add(client,"permission",sdk,DateTime.Now.AddMinutes(1));
        check(restored.Display().Any(n=>n.Key==sdk && n.Kind=="permission"),
            "Claude permissions remain visible on a previously filtered session");

        const string tempProject="isolated_review-708";
        var slug=System.Text.RegularExpressions.Regex.Replace(Path.Combine(Path.GetTempPath(),tempProject),"[^a-zA-Z0-9]","-");
        Directory.CreateDirectory(Path.Combine(home,".claude","projects",slug,"memory"));
        string Temporary(string kind,string project=tempProject,bool desktop=false,bool interactive=false){
            var sessionId=Guid.NewGuid().ToString();
            var key=ConversationTitles.Key(client.Id,sessionId);
            if(desktop)File.WriteAllText(Path.Combine(folder,"local_"+sessionId+".json"),
                JsonSerializer.Serialize(new{cliSessionId=sessionId,sessionId="local_"+sessionId,isArchived=false}));
            if(interactive){
                var sessions=Directory.CreateDirectory(Path.Combine(home,".claude","sessions")).FullName;
                File.WriteAllText(Path.Combine(sessions,sessionId+".json"),JsonSerializer.Serialize(new{sessionId,kind="interactive"}));
            }
            var name=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(project));
            File.WriteAllText(Path.Combine(inbox,sessionId+".evt"),$"claude|{kind}|{key}|{name}");
            return key;
        }
        var ephemeral=Temporary("done");
        var kept=new[]{Temporary("done","ordinary"),Temporary("done",desktop:true),Temporary("done",interactive:true),
            Temporary("input"),Temporary("error"),Temporary("permission")};
        check(restored.Read()==7 && restored.Items.Single(n=>n.Key==ephemeral).Background &&
            !restored.Display().Any(n=>n.Key==ephemeral),"Claude hides temporary completions with no saved session");
        check(kept.All(k=>restored.Display().Any(n=>n.Key==k)),
            "Claude keeps desktop, interactive, unknown projects and actionable temporary events");
        var restart=new Feed(inbox,paths);
        check(!restart.Display().Any(n=>n.Key==ephemeral) && kept.All(k=>restart.Display().Any(n=>n.Key==k)),
            "Claude temporary session filtering survives restart without hiding actions");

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
        var live=new RunningChat(ConversationTitles.Key(client.Id,liveId),start-1,900);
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
        check(client.Running(paths,start+340) is [var resumed] && resumed==live with {Started=start+335,Milliseconds=0},
            "Claude re-enters busy after a completed turn without another user frame");
        desktop["lastTurnEdgeAt"]=(start+610)*1000;
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(4));
        check(client.Running(paths,start+620) is [],"Claude continuation ends on the next desktop edge");

        // Replay a new turn with the previous user frame and a start edge 3 ms before turnOpenAt.
        long next=start+780;
        desktop["lastTurnEdgeAt"]=next*1000+124;
        desktop["turnOpenAt"]=next*1000+127;
        state["statusUpdatedAt"]=next*1000+138;
        File.WriteAllText(session,state.ToJsonString());
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(5));
        var active=client.Running(paths,next+30);
        check(active is [var open] && open==new RunningChat(live.Key,next,127) && read(paths,next,next+30) is [],
            "Claude opening edge is live, not a completion, with an old user frame");
        var feed=new Feed(Path.Combine(home,"demo"));
        feed.Add(client,"done",live.Key,DateTimeOffset.FromUnixTimeSeconds(next).LocalDateTime);
        feed.UpdateRunning(client,active!);
        check(feed.Display() is [{Kind:"running"}],"Claude open turn supersedes a stale same-second completion");
        state["status"]="idle";
        File.WriteAllText(session,state.ToJsonString());
        check(client.Running(paths,next+31) is [] && read(paths,next,next+31) is [],
            "Claude open marker alone never starts a spinner or confirms completion");
        desktop.Remove("turnOpenAt");
        desktop["lastTurnEdgeAt"]=(next+40)*1000;
        File.WriteAllText(index,desktop.ToJsonString());
        File.SetLastWriteTimeUtc(index,DateTime.UtcNow.AddSeconds(6));
        check(client.Running(paths,next+41) is [] && read(paths,next,next+41) is [var end] && end.Seconds==next+40,
            "Claude replaces open turn with only the final completion");
    }
}
