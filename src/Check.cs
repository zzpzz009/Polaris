using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Workspace;
internal static class Check
{
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Rectangle r);
    [DllImport("user32")] static extern uint GetWindowLongW(nint h,int n);
    [DllImport("user32")] static extern nint SendMessageW(nint h,int message,nint w,nint l);
    static IEnumerable<Button> Buttons(Control parent){
        foreach(Control c in parent.Controls){
            if(c is Button b)yield return b;
            else foreach(var child in Buttons(c))yield return child;
        }
    }
    static void CheckHeader(Shell shell){
        Button Find(string name)=>Buttons(shell).Single(b=>b.Text==name);
        var bar=Find("Polaris").Parent!;
        int x=(bar.Controls.OfType<Button>().Single(b=>b.Text.Contains("Antigravity")).Right+
            bar.Controls.OfType<Button>().Single(b=>b.Text.StartsWith("通知中心")).Left)/2;
        var p=bar.PointToScreen(new Point(x,bar.Height/2));
        nint pos=(p.X&65535)|(p.Y<<16);
        Require(bar.PointToScreen(Point.Empty).Y==shell.Top,"extra title row");
        Require(SendMessageW(bar.Handle,0x84,0,pos)==-1 && SendMessageW(shell.Handle,0x84,0,pos)==2,"caption drag area");
        Require(bar.Controls.OfType<Button>().All(b=>b.Top<=bar.Height/2 && b.Bottom>=bar.Height/2),"misaligned header");
        var initial=shell.Bounds;
        SendMessageW(shell.Handle,0xA3,2,pos);Pump(320);
        var work=Screen.FromControl(shell).WorkingArea;
        Require(shell.WindowState==FormWindowState.Maximized && shell.RectangleToScreen(shell.ClientRectangle)==work,
            $"maximize fit {shell.RectangleToScreen(shell.ClientRectangle)} vs {work}");
        Find("还原").PerformClick();Pump(320);
        Require(shell.Bounds==initial,"restore bounds");
        Find("最大化").PerformClick();Pump(320);
        Require(shell.WindowState==FormWindowState.Maximized,"maximize button");
        SendMessageW(shell.Handle,0xA3,2,pos);Pump(320);
        Require(shell.Bounds==initial,"double click restore");
        Find("最小化").PerformClick();Pump(320);
        Require(shell.WindowState==FormWindowState.Minimized,"minimize button");
        shell.WindowState=FormWindowState.Normal;Pump(320);
        Require(shell.Bounds==initial,"restore from minimized");
    }
    static (Rectangle rect,uint style,uint extended,bool visible) State(nint h){
        GetWindowRect(h,out var r);
        return (r,GetWindowLongW(h,-16),GetWindowLongW(h,-20),Windows.IsWindowVisible(h));
    }
    [DllImport("user32")] static extern bool ClientToScreen(nint win,ref Point point);
    static Rectangle Surface(nint win,Client app){
        if(app.Id!="antigravity"){GetWindowRect(win,out var bounds);return bounds;}
        Point origin=default;
        if(!Windows.GetClientRect(win,out var content)||!ClientToScreen(win,ref origin))throw new Exception("client area");
        return new Rectangle(origin.X,origin.Y,origin.X+content.Width,origin.Y+content.Height);
    }
    static void Pump(int ms=180){
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(10);}
    }
    static void Require(bool good,string message){if(!good)throw new Exception(message);}
    internal static int Run(string[] args){
        if(args is ["--sample",var folder,var id] && Guid.TryParseExact(folder,"N",out _))
            return Alerts.Receive(["--notify",id],Path.Combine(AppContext.BaseDirectory,"checks","smoke",folder));
        if(args is ["--fixture"]){
            using var form=new Form{Text="Workspace · 测试窗口",Size=new Size(604,431)};
            form.Controls.Add(new TextBox(){Text="test",Dock=DockStyle.Fill,Multiline=true});
            using var end=new System.Windows.Forms.Timer(){Interval=50000};
            end.Tick+=(_,_)=>form.Close();end.Start();Application.Run(form);return 0;
        }
        if(args is not ["--smoke" or "--scan" or "--real-check"])return 2;
        var mode=args[0];
        var dir=Path.Combine(AppContext.BaseDirectory,"checks",mode[2..]);
        Directory.CreateDirectory(dir);
        using var output=new StreamWriter(Path.Combine(dir,"result.log")){AutoFlush=true};
        var foreground=Windows.GetForegroundWindow();
        List<Process> children=[];
        Dictionary<Client,nint> targets=[];
        var inbox=Path.Combine(dir,Guid.NewGuid().ToString("N"));
        bool pass=false;
        try{
            if(mode=="--smoke"){
                Directory.CreateDirectory(inbox);
                Alerts.Examples(inbox,Application.ExecutablePath);
                var codex=Client.All.Single(app=>app.Id=="codex");
                string CodexCommand(string path,string evt)=>Alerts.Template(codex,path)["hooks"]![evt]![0]!["hooks"]![0]!["command"]!.GetValue<string>();
                foreach(var evt in new[]{"Stop","PermissionRequest"}){
                    Require(CodexCommand(@"C:\Apps\AIWorkspace.exe",evt)==@"C:\Apps\AIWorkspace.exe --notify codex","PowerShell command path");
                    Require(CodexCommand(@"C:\My Apps\AIWorkspace.exe",evt)=="\"C:\\My Apps\\AIWorkspace.exe\" --notify codex","quoted command path");
                }
                foreach(var app in Client.All){
                    var target=Path.Combine(inbox,"sample.json");
                    var example=Alerts.Template(app,Application.ExecutablePath);
                    string original=app.Id=="antigravity"?"""{"other":{"Stop":[]}}""":"""{"hooks":{"Stop":[{"hooks":[{"type":"command","command":"old"}]}]},"keep":true}""";
                    File.WriteAllText(target,original);
                    Require(Integration.Inspect(target,example)==Integration.State.NotConfigured,"false positive integration");
                    Integration.Change(target,example,false);
                    Require(Integration.Inspect(target,example)==Integration.State.Configured,"hook missing");
                    Require(Integration.Inspect(target,Alerts.Template(app,Path.Combine(inbox,"AIWorkspace.exe")))==Integration.State.Partial,"wrong exe");
                    var modified=File.ReadAllText(target);
                    Require(modified.Contains("--notify") && modified.Contains(app.Id) && modified.Contains(app.Id=="antigravity"?"other":"old"),"config merge");
                    File.AppendAllText(target," ");
                    try{Integration.Change(target,example,true);throw new Exception("rollback clobbered concurrent change");}catch(IOException){}
                    File.WriteAllText(target,modified);
                    Integration.Change(target,example,true);
                    Require(File.ReadAllText(target)==original,"rollback");
                }
                output.WriteLine("3 synthetic hook configs: merge / refuse changed config / rollback PASS");
                foreach(var app in Client.All){
                    var child=Process.Start(Application.ExecutablePath,"--fixture")!;
                    children.Add(child);
                    child.WaitForInputIdle(6000);
                    Pump();child.Refresh();
                    targets.Add(app,child.MainWindowHandle);
                    Require(child.MainWindowHandle!=0,"fixture missing");
                }
            }else{
                var all=Windows.Find();
                foreach(var app in Client.All){
                    var wins=all.Where(x=>x.App==app).ToArray();
                    output.WriteLine($"{app.Id} candidates={wins.Length}");
                    if(wins.Length==1)targets[app]=wins[0].Win;
                }
                Require(targets.Count==3,"need exactly three unambiguous desktop windows");
                if(mode=="--scan")return 0;
            }
            var before=targets.ToDictionary(x=>x.Key,x=>State(x.Value));
            using var shell=new Shell(inbox,true);
            shell.Show();Pump();
            try{
                if(mode=="--smoke"){
                    var product=FileVersionInfo.GetVersionInfo(Application.ExecutablePath).ProductVersion;
                    Require("v"+product==Shell.VersionLabel && shell.Text.Contains(Shell.VersionLabel),"desktop version mismatch");
                    output.WriteLine($"Polaris {Shell.VersionLabel} version PASS");
                    CheckHeader(shell);
                    output.WriteLine("Single header, caption hit test, double click, maximize fit, minimize and restore PASS");
                    using var bmp=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                    bmp.Save(Path.Combine(dir,"home.png"));
                }
                foreach(var (app,win) in targets){
                    Require(shell.Attach(app,win),app.Name+" attach failed: "+shell.StatusText);
                    Pump();
                    Require(app.Id=="codex"?GetWindow(win,4)==shell.Handle:Windows.GetParent(win)==shell.Slot(app),"wrong parent or owner");
                    if(app.Id=="codex")Require((GetWindowLongW(win,-16)&0x40000000)==0,"Codex must retain top-level composition");
                    if(app.Id=="codex")Require((GetWindowLongW(win,-16)&0xCF0000)==0,"Codex frame");
                    output.WriteLine(app.Name+" parent/owner PASS");
                }
                foreach(var app in Client.All){
                    shell.SelectTab(app);Pump(260);
                    foreach(var (a,h) in targets)Require(Windows.IsWindowVisible(h)==(a==app),a.Id+" visibility");
                    var win=targets[app];
                    var panel=shell.Slot(app);
                    GetWindowRect(panel,out var r);var child=Surface(win,app);
                    output.WriteLine($"{app.Name} visibility PASS fit={r==child} offset={r.X-child.X},{r.Y-child.Y},{r.Width-child.Width},{r.Height-child.Height}");
                    Require(r==child,app.Name+" size mismatch");
                }
                shell.SelectTab(Client.All[0]);Pump();
                shell.Left+=23;shell.Top+=14;shell.Width-=51;shell.Height-=35;Pump(300);
                GetWindowRect(shell.Slot(Client.All[0]),out var view);
                GetWindowRect(targets[Client.All[0]],out var actual);
                Require(view==actual,"Codex move and fit");
                output.WriteLine("Codex move and fit PASS");
                shell.SelectTab(Client.All[2]);Pump(300);
                var last=targets[Client.All[2]];
                GetWindowRect(Windows.GetParent(last),out var after);var frame=Surface(last,Client.All[2]);
                Require(after==frame,"resize failed");output.WriteLine("resize PASS");
                Directory.CreateDirectory(inbox);
                if(mode=="--smoke"){
                    void Send(string id,string payload){
                        // Use the exported command format, routing only the output to the isolated test inbox.
                        var template=Alerts.Template(Client.All.Single(c=>c.Id==id),Application.ExecutablePath);
                        var command=(id=="antigravity"?template["AIWorkspace"]!["Stop"]![0]:
                            template["hooks"]!["Stop"]![0]!["hooks"]![0])!;
                        string sample="--sample "+Path.GetFileName(inbox);
                        string exe=command["command"]!.GetValue<string>();
                        var start=id=="claude"
                            ? new ProcessStartInfo(exe,sample+" "+command["args"]![1]!.GetValue<string>())
                            : new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                                "/D /S /C \""+exe.Replace("--notify",sample)+"\"");
                        start.UseShellExecute=false;start.RedirectStandardInput=true;start.CreateNoWindow=true;
                        start.StandardInputEncoding=new System.Text.UTF8Encoding(false);
                        using var receiver=Process.Start(start)!;
                        receiver.StandardInput.Write(payload);receiver.StandardInput.Close();
                        Require(receiver.WaitForExit(5000)&&receiver.ExitCode==0,"hook receiver");
                    }
                    Send("claude","""{"session_id":"x","hook_event_name":"StopFailure","cwd":"C:/confidential/Project-X","last_assistant_message":"private words"}""");
                    Send("claude","""{"session_id":"y","hook_event_name":"Notification","notification_type":"idle_prompt"}""");
                    Send("antigravity","""{"conversationId":"test","hookEventName":"Stop","fullyIdle":false,"terminationReason":"NO_TOOL_CALL"}""");
                    Send("antigravity","""{"conversationId":"test","hookEventName":"Stop","fullyIdle":true,"terminationReason":"NO_TOOL_CALL","workspacePaths":["C:/hidden/Project-Y"]}""");
                    Send("codex","""{"session_id":"a","hook_event_name":"Stop"}""");
                    for(int i=0;i<2;i++)Send("codex","""{"session_id":"b","hook_event_name":"PermissionRequest"}""");
                }else{
                    foreach(var line in new[]{"claude|error|a","antigravity|done|a","codex|done|a","codex|permission|b","codex|permission|b"})
                        File.WriteAllText(Path.Combine(inbox,Guid.NewGuid()+".evt"),line);
                }
                Require(shell.Feed.Read()==4 && shell.Feed.Items.All(n=>n.Unread),"alert/dedup");
                foreach(var n in shell.Feed.Items)n.Conversation=n.Client.Id switch{
                    "claude"=>"设计说明与图纸目录核对","antigravity"=>"AI Innovation Presentation Planning",
                    _=>n.Kind=="permission"?"更新桌面工作台的通知设置":"整理项目文件"};
                shell.DrawFeed();
                var selected=shell.Feed.Items.Single(n=>n.Kind=="permission");
                Require(Shell.ToAlert(shell.Feed.Items,0).First()==selected,"batch priority");
                Require(Shell.ToAlert(shell.Feed.Items,1).Length==2 && Shell.ToAlert(shell.Feed.Items,2).Length==0,"notification modes");
                if(mode=="--smoke"){
                    Require(shell.Feed.Items.Single(n=>n.Client.Id=="claude").Project=="Project-X","project label");
                    string persisted=File.ReadAllText(Path.Combine(inbox,"history.json"));
                    Require(!persisted.Contains("private words") && !persisted.Contains("confidential"),"private content leaked");
                    Require(shell.Feed.Items.Single(n=>n.Client.Id=="antigravity").Project=="Project-Y","workspace label");
                    Buttons(shell).Single(b=>b.Text=="Polaris").PerformClick();Pump();
                    Require(targets.Values.All(h=>!Windows.IsWindowVisible(h)),"home leaves a native client visible");
                    using var snapshot=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(snapshot,new Rectangle(Point.Empty,snapshot.Size));
                    snapshot.Save(Path.Combine(dir,"notifications.png"));
                    var normal=shell.Size;
                    shell.Size=shell.MinimumSize;Pump();
                    using var compact=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(compact,new Rectangle(Point.Empty,compact.Size));
                    compact.Save(Path.Combine(dir,"compact.png"));
                    shell.Size=normal;Pump();
                    Buttons(shell).Single(b=>b.AccessibleName=="打开 Codex").PerformClick();Pump();
                    Require(Windows.IsWindowVisible(targets[Client.All[0]]),"home launcher");
                    var toggle=Buttons(shell).Single(b=>b.Text.StartsWith("通知中心"));
                    int originalWidth=shell.ClientSize.Width;
                    toggle.PerformClick();Pump();
                    GetWindowRect(shell.Slot(Client.All[0]),out var full);
                    GetWindowRect(targets[Client.All[0]],out var expanded);
                    // GetWindowRect writes the right and bottom edges into Width and Height.
                    Require(full.Width-full.X==originalWidth && full==expanded,"closing sidebar does not expand Codex");
                    toggle.PerformClick();Pump();
                    GetWindowRect(shell.Slot(Client.All[0]),out var narrowed);
                    GetWindowRect(targets[Client.All[0]],out var fitted);
                    Require(narrowed.Width<full.Width && fitted==narrowed,"reopening sidebar breaks fit");
                    output.WriteLine("Home, client launcher, compact layout and sidebar fit PASS");
                }
                shell.OpenNote(selected);Pump();
                Require(!selected.Unread && shell.Feed.Items.Count(n=>n.Unread)==3 && Windows.IsWindowVisible(targets[Client.All[0]]),"notification navigation");
                output.WriteLine("3 clients / 4 alerts / dedup / one read / navigation PASS");
                var restored=new Feed(inbox);
                Require(restored.Items.Count==4 && restored.Items.Count(n=>n.Unread)==3,"restart after read");
                restored.MarkAllRead();
                restored=new Feed(inbox);
                Require(restored.Items.Count==4 && restored.Items.All(n=>!n.Unread),"read all after restart");
                restored.ClearRead();
                Require(new Feed(inbox).Items.Count==0,"clear read");
                output.WriteLine("priority + mute + saved read state + restart + clear PASS");
                var turns=new Feed(inbox);
                var t=DateTime.Now;
                Require(turns.Add(Client.All[0],"permission","turns",t) &&
                    turns.Add(Client.All[0],"done","turns",t.AddSeconds(1)) &&
                    turns.Add(Client.All[0],"permission","turns",t.AddSeconds(2)) &&
                    turns.Items.Count==1 && turns.Items[0].Unread && Shell.ToAlert(turns.Items,0).Length==1,"second permission across turns");
                turns.Add(Client.All[0],"done","turns",t.AddMinutes(2));
                Require(turns.Items.Count==1 && Shell.ToAlert(turns.Items,0).Length==0,"repeat completion must stay silent");
                output.WriteLine("second permission across turns survives debounce PASS");
                pass=true;
            }finally{
                if(mode=="--smoke" && pass)Buttons(shell).Single(b=>b.Text=="关闭").PerformClick();
                else shell.Close();
                Pump(400);
                foreach(var (app,h) in targets){
                    var now=State(h);var old=before[app];
                    var ok=Windows.GetParent(h)==0 && GetWindow(h,4)==0 && now==old;
                    output.WriteLine($"{app.Name} restore={ok} parent={Windows.GetParent(h)} rect={now.rect==old.rect} style={now.style==old.style} extended={now.extended==old.extended} visible={now.visible}");
                    pass&=ok;
                }
            }
        }catch(Exception e){output.WriteLine(e.Message);pass=false;}
        finally{
            foreach(var p in children){if(!p.HasExited)p.CloseMainWindow();p.Dispose();}
            Windows.SetForegroundWindow(foreground);
        }
        output.WriteLine(pass?"PASS":"FAIL");return pass?0:1;
    }
}
