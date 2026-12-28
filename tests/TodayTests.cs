using Workspace;

internal static class TodayTests
{
    internal static void Run(string root,Action<bool,string> check){
        var client=Client.All.SingleOrDefault(x=>x.Id=="today");
        if(client==null)return;
        var read=client.CompletionReader!;
        string home=Path.Combine(root,"today-fixture");
        var paths=new ConversationTitles(home,home,home);
        const long t=1798329000;
        check(read(paths,t,t+1) is {Count:0},"Today missing logs");
        string dir=Directory.CreateDirectory(Path.Combine(home,"Today CN","logs")).FullName;
        string log=Path.Combine(dir,"client.ndjson");
        const string task="""{"id":"canonical.ui.task_working_cycle","payload":{"surface":"task_chat","trigger_source":"server_working","conversation_ref":"conversation-1","diagnostic_session_id":"session-a","outcome":"completed","terminal_state":"completed","terminal_received_at_ms":1798329000999}}""";
        const string reply="""{"id":"canonical.ui.main_reply_cycle","payload":{"surface":"main_chat","trigger_source":"local_user","conversation_ref":"conversation-1","diagnostic_session_id":"session-a","outcome":"completed","output_visible_at_ms":1798329001000}}""";
        File.WriteAllLines(log,[
            "{broken canonical.ui.",task.Replace("server_working","remote_or_server"),
            task.Replace("terminal_received_at_ms","time"),task.Replace("task_chat","main_chat"),
            task.Replace("completed","cancelled"),task.Replace("terminal_state","status"),
            task.Replace("conversation-1",""),task.Replace("1798329000999","1798329000"),
            reply.Replace("conversation-1","conversation-0"),reply.Replace("session-a"," "),
            reply.Replace("local_user","remote_or_server"),reply.Replace("completed","superseded"),
            reply.Replace("output_visible_at_ms","time"),reply.Replace("main_reply_cycle","send_failed")
        ]);
        check(read(paths,t,t+1) is {Count:0},"Today rejects invalid, incomplete, cancelled and remote cycles");
        File.AppendAllText(log,task+"\n"+reply[..20]);
        var done=new RecoveredEvent(ConversationTitles.Key(client.Id,"task_chat|session-a|conversation-1"),t);
        var received=new RecoveredEvent(ConversationTitles.Key(client.Id,"main_chat|session-a|conversation-1"),t+1,"reply");
        check(read(paths,t,t+1) is [var first] && first==done,"Today task terminal time and incomplete final line");
        File.AppendAllText(log,reply[20..]+"\n");
        check(read(paths,t+1,t+1) is [var second] && second==received,"Today local reply and inclusive time bounds");
        File.Move(log,log+".seg.0001.ndjson");
        File.WriteAllText(log,reply+"\n"+reply.Replace("session-a","session-b")+"\n");
        var rotated=read(paths,t,t+1);
        check(rotated is {Count:3} && rotated.Contains(done) && rotated.Contains(received)
            && rotated.Select(e=>e.Key).Distinct().Count()==3,"Today rotation, duplicates and per-session keys");
        File.WriteAllText(log,task+"\n");
        check(read(paths,t,t+1) is {Count:2},"Today handles log truncation");
        File.AppendAllText(log,task.Replace("conversation-1","conversation-3")+"\n"+new string('x',1_100_000)+"\n");
        check(read(paths,t,t+1)?.Count==3,"Today does not lose a cycle followed by a large log burst");
        using(var locked=File.Open(log,FileMode.Open,FileAccess.Read,FileShare.None)){
            check(read(paths,t,t+1)==null && client.Running(paths,t)==null,"Today retries on transient read failure");
        }

        long now=t+60;
        var stamp=DateTimeOffset.FromUnixTimeSeconds(now).UtcDateTime.ToString("O");
        var start="""{"id":"canonical.ui.presentation_sla_started","payload":{"surface":"main_chat","trigger_source":"local_user","conversation_ref":"conversation-1","diagnostic_session_id":"session-a","presentation_mode":"main_bubble","sla_cycle_id":"cycle-a","diagnostic_timestamp":"STAMP"}}""".Replace("STAMP",stamp);
        var working=start.Replace("main_chat","task_chat").Replace("local_user","server_working")
            .Replace("main_bubble","task_working").Replace("\"cycle-a\"","\"cycle-b\",\"presentation_source\":\"realtime\"");
        File.AppendAllLines(log,[start.Replace("local_user","remote_or_server"),working.Replace("realtime","cached"),
            start.Replace("cycle-a",""),start.Replace("presentation_sla_started","conversation_initialize")]);
        check(client.Running(paths,now) is {Count:0},"Today excludes remote, cached, page initialization and invalid cycles");
        File.AppendAllLines(log,[start,working]);
        var live=client.Running(paths,now+1);
        check(live is {Count:2} && live.Contains(new RunningChat(done.Key,now)) && live.Contains(new RunningChat(received.Key,now))
            && read(paths,now,now+1) is {Count:0},"Today starts share completion keys and do not emit notifications");
        check(client.Running(paths,now+120) is [var ongoing] && ongoing.Key==done.Key &&
            client.Running(paths,now+300) is {Count:0},"Today stale running state expires");
        File.AppendAllLines(log,[start.Replace("sla_started","sla_completed").Replace("cycle-a","old-cycle"),
            working.Replace("sla_started","sla_completed")]);
        check(client.Running(paths,now+2) is [var next] && next.Key==received.Key,"Today closes only matching cycles");
        File.AppendAllLines(log,[start.Replace("sla_started","sla_timed_out")]);
        check(client.Running(paths,now+3) is {Count:0},"Today timed-out cycle disappears");
        File.AppendAllLines(log,[start.Replace("cycle-a","cycle-c"),start.Replace("presentation_sla_started","send_failed")]);
        check(client.Running(paths,now+4) is {Count:0},"Today failed send clears running state");

        const string update="""{"id":"desktop_notification_delivery","time":1798420061775,"payload":{"stage":"dropped","reason":"presence"}}""";
        long at=1798420061;
        File.AppendAllLines(log,[update.Replace("dropped","received"),update.Replace("presence","duplicate"),
            update.Replace("dropped","presentation_shown"),update.Replace("presence","muted"),
            update.Replace("1798420061775","1798420061"),update.Replace("1798420061775","null")]);
        check(read(paths,at,at+1) is {Count:0},"Today ignores native displays, mere receipts, malformed and other drops");
        File.AppendAllLines(log,[update,update]);
        var missed=read(paths,at,at+1);
        check(missed is [{Kind:"update",Seconds:1798420061}] && client.Running(paths,at+1) is [],
            "Today recovers a single presence drop without inventing a running task");
        var feed=new Feed(Path.Combine(home,"updates"));
        var liveAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-4;
        feed.Recover(client,[missed!.Single() with {Seconds=liveAt-600}]);
        check(feed.Display() is [{Kind:"update",WindowOnly:true,Popup:false}],"Today old updates stay silent");
        var current=new RecoveredEvent(missed!.Single().Key,liveAt,"update");
        feed.MarkAllRead();
        feed.Recover(client,[current]);
        check(feed.Display() is [{Kind:"update",Unread:true,Popup:true}],"Today fresh updates alert on one existing card");
        feed.MarkAllRead();
        feed=new Feed(Path.Combine(home,"updates"));
        feed.Recover(client,[current]);
        check(feed.Display() is [{Kind:"update",Unread:false}],"Today delivery replay does not re-alert after restart");
    }
}
