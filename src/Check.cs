using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Workspace;
internal static class Check
{
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Rectangle r);
    [DllImport("user32")] static extern int GetWindowRgnBox(nint h,out Rectangle r);
    [DllImport("user32")] static extern uint GetWindowLongW(nint h,int n);
    [DllImport("user32")] static extern nint SendMessageW(nint h,int message,nint w,nint l);
    static IEnumerable<Button> Buttons(Control parent){
        foreach(Control c in parent.Controls){
            if(c is Button b)yield return b;
            else foreach(var child in Buttons(c))yield return child;
        }
    }
    static void CheckMenus(Shell shell,string dir){
        void Capture(ToolStrip menu,string name){
            Require(menu.Visible && menu.Width>200 && menu.Height>40,name+" bounds");
            using var image=new Bitmap(menu.Width,menu.Height);
            menu.DrawToBitmap(image,menu.ClientRectangle);
            image.Save(Path.Combine(dir,name+".png"));
        }
        foreach(bool tray in new[]{false,true}){
            using var menu=shell.NotificationMenu(tray);
            if(tray)menu.Show(shell,new Point(60,80));
            else shell.ShowSettingsMenu(menu);
            Pump();
            if(!tray){
                var button=Buttons(shell).Single(b=>b.Text.StartsWith("通知设置"));
                var anchor=button.PointToScreen(Point.Empty);
                Require(menu.Left==anchor.X && menu.Bottom<anchor.Y,"settings must open above its button");
            }
            var items=menu.Items.OfType<ToolStripMenuItem>().ToArray();
            Require(items.Any(i=>i.Text=="打开通知中心")==tray,"tray commands");
            Require(items.Count(i=>i.HasDropDownItems)==Client.All.Length,"source submenus");
            var source=items.First(i=>i.HasDropDownItems);
            source.Select();source.ShowDropDown();Pump();
            Capture(menu,tray?"tray-menu":"settings-menu");
            Capture(source.DropDown,"source-menu");
            menu.Close();Pump();
            menu.Show(shell,new Point(60,80));Pump();
            Require(menu.Items.OfType<ToolStripMenuItem>().Count()==items.Length,"menu reopened");
            menu.Close();Pump();
        }
        using(var tools=shell.ToolsMenu()){
            tools.Show(shell,new Point(40,70));Pump();
            Require(tools.Items.OfType<ToolStripMenuItem>().Select(i=>i.Text).SequenceEqual(["CC Switch","Antigravity Manager","技能管理中心"]),"management tools");
            Capture(tools,"tools-menu");
            tools.Close();Pump();
        }
        var updates=shell.Feed.Items.Where(n=>n.Client.Id=="today")
            .Select(n=>new Note(n.Client,"update","update",DateTime.Now)).ToArray();
        Require(Shell.ToAlert(updates,0).Length==updates.Length && Shell.ToAlert(updates,1).Length==0 &&
            Shell.ToAlert(updates,2).Length==0,"Today respects popup preference");
    }

    static void CheckLayout(Shell shell,bool attached){
        var bar=Buttons(shell).Single(b=>b.Text=="Polaris").Parent!;
        var buttons=bar.Controls.OfType<Button>().ToArray();
        void CheckBounds(Control b,IEnumerable<Control> siblings){
            Require(b.Visible && b.Width>0 && b.Height>0 && b.Parent!.ClientRectangle.Contains(b.Bounds) &&
                !siblings.Any(other=>other!=b && other.Bounds.IntersectsWith(b.Bounds)),"clipped or overlapping "+b.Text);
        }
        foreach(var b in buttons)CheckBounds(b,buttons);
        var cards=Client.All.Select(a=>Buttons(shell).Single(b=>b.AccessibleName=="打开 "+a.Name)).ToArray();
        foreach(var card in cards)CheckBounds(card,cards);
        int right=0;
        foreach(var app in Client.All){
            int count=shell.Feed.Items.Count(n=>n.Client==app && n.Unread);
            var label=(attached?"●  ":"")+app.Name+(count==0?"":"  "+count);
            var tab=buttons.SingleOrDefault(b=>b.Text==label);
            Require(tab!=null && tab.Left>=right,"tab order or badge: "+label);
            Require(tab!.Top==shell.ActionGroupBounds.Top && tab.Bottom==shell.ActionGroupBounds.Bottom,"header group vertical alignment");
            right=tab!.Right;
        }
        var projects=buttons.Single(b=>b.Text.StartsWith("项目中心"));
        var tools=buttons.Single(b=>b.Text=="工具");
        var hub=buttons.Single(b=>b.Text.StartsWith("中台"));
        var bell=buttons.Single(b=>b.Text.StartsWith("通知中心"));
        int gap=hub.Left-tools.Right;
        Require(projects.Left>right && projects.Size==tools.Size && projects.Top==tools.Top && Math.Abs(tools.Left-projects.Right-gap)<=2 && gap>0 && gap<=bar.DeviceDpi*6/96 && Math.Abs(bell.Left-hub.Right-gap)<=2 &&
            tools.Size==hub.Size && hub.Size==bell.Size && tools.Top==hub.Top && hub.Top==bell.Top,"header action group");
        int x=(right+projects.Left)/2;
        var p=bar.PointToScreen(new Point(x,bar.Height/2));
        nint pos=(p.X&65535)|(p.Y<<16);
        Require(bar.PointToScreen(Point.Empty).Y==shell.Top,"extra title row");
        Require(SendMessageW(bar.Handle,0x84,0,pos)==-1 && SendMessageW(shell.Handle,0x84,0,pos)==2,"caption drag area");
        Require(bar.Controls.OfType<Button>().All(b=>b.Top<=bar.Height/2 && b.Bottom>=bar.Height/2),"misaligned header");
        if(attached)return;
        Button Find(string name)=>buttons.Single(b=>b.Text==name);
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
    static void CheckRenderLayer(){
        using var parent=new Panel{Size=new Size(1463,800)};
        var layer=new Panel{Size=parent.ClientSize,Location=new Point(483,438)};
        parent.Controls.Add(layer);
        var root=parent.Handle;
        var child=layer.Handle;
        Dock.AlignRenderLayer(root,child);Pump(50);
        Require(layer.Location==Point.Empty && layer.Size==parent.ClientSize,"displaced render layer");
        layer.Bounds=new Rectangle(483,438,2048,800);
        Dock.AlignRenderLayer(root,child);Pump(50);
        Require(layer.Bounds==new Rectangle(0,0,2048,800),"oversized GPU buffer must keep its size");
        layer.Bounds=new Rectangle(25,33,240,120);
        Dock.AlignRenderLayer(root,child);Pump(50);
        Require(layer.Bounds==new Rectangle(25,33,240,120),"must not move a partial layer");
        using var unrelated=new Panel{Size=parent.Size};
        layer.Bounds=new Rectangle(10,11,1463,800);
        Dock.AlignRenderLayer(unrelated.Handle,child);Pump(50);
        Require(layer.Location==new Point(10,11),"must not move another window's layer");
    }
    static Rectangle Surface(nint win,Client app){
        if(!app.AlignContent){GetWindowRect(win,out var bounds);return bounds;}
        Point origin=default;
        if(!Windows.GetClientRect(win,out var content)||!ClientToScreen(win,ref origin))throw new Exception("client area");
        if(app.RenderLayerClass is string cls){
            // GPU buffers may temporarily be larger during resize. The origin must stay fixed.
            var elapsed=Stopwatch.StartNew();
            while(Dock.FindWindowExW(win,0,cls,null) is var layer && layer!=0){
                Point actual=default;
                Require(ClientToScreen(layer,ref actual) && actual==origin,app.Name+" render layer offset");
                if(Windows.GetClientRect(layer,out var size) && size.Size==content.Size)break;
                Require(elapsed.ElapsedMilliseconds<3000,app.Name+" render size did not settle");
                Pump(60);
            }
        }
        var client=new Rectangle(origin.X,origin.Y,origin.X+content.Width,origin.Y+content.Height);
        if(app.NativeSurface && GetWindowRect(win,out var outer) && outer!=client){
            Require(GetWindowRgnBox(win,out var clip)==2 && clip.X+outer.X==client.X && clip.Y+outer.Y==client.Y &&
                clip.Width+outer.X==client.Width && clip.Height+outer.Y==client.Height,app.Name+" frame outside host");
        }
        return client;
    }
    static void Pump(int ms=180){
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(10);}
    }
    static void Require(bool good,string message){if(!good)throw new Exception(message);}
    internal static int Run(string[] args){
        if(args is ["--sample",var folder,var id] && Guid.TryParseExact(folder,"N",out _))
            return Alerts.Receive(["--notify",id],Path.Combine(AppContext.BaseDirectory,"checks","smoke",folder));
        if(args is ["--project-test" or "--project-live"])return Shell.CheckProjects(args[0]=="--project-live");
        if(args is ["--hub-test" or "--hub-live"])return Shell.CheckHub(args[0]=="--hub-live");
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
            Require(Client.All.Length>0 && Client.All.Select(a=>a.Id).Distinct().Count()==Client.All.Length,"empty or duplicate client registry");
            var hooks=Client.All.Where(a=>a.HasHooks).ToArray();
            var codex=hooks.SingleOrDefault(app=>app.Id=="codex");
            if(mode=="--smoke"){
                CheckRenderLayer();
                output.WriteLine("Render offset 483,438 / partial and unrelated layers PASS");
                Directory.CreateDirectory(inbox);
                Alerts.Examples(inbox,Application.ExecutablePath);
                if(codex!=null){
                    string CodexCommand(string path,string evt)=>Alerts.Template(codex,path)["hooks"]![evt]![0]!["hooks"]![0]!["command"]!.GetValue<string>();
                    foreach(var evt in new[]{"Stop","PermissionRequest"}){
                        Require(CodexCommand(@"C:\Apps\AIWorkspace.exe",evt)==@"C:\Apps\AIWorkspace.exe --notify codex","PowerShell command path");
                        Require(CodexCommand(@"C:\My Apps\AIWorkspace.exe",evt)=="\"C:\\My Apps\\AIWorkspace.exe\" --notify codex","quoted command path");
                    }
                }
                Require(Directory.GetFiles(inbox,"*.example.json").Length==hooks.Length,"unexpected hook exports");
                foreach(var app in hooks){
                    Require(File.Exists(Path.Combine(inbox,app.Id+".example.json")),app.Name+" missing hook export");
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
                output.WriteLine($"{hooks.Length} synthetic hook configs: merge / refuse changed config / rollback PASS");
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
                Require(targets.Count==Client.All.Length,"need one unambiguous desktop window per registered client");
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
                    CheckLayout(shell,false);
                    output.WriteLine("Single header, caption hit test, double click, maximize fit, minimize and restore PASS");
                    using var bmp=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                    bmp.Save(Path.Combine(dir,"home.png"));
                }
                foreach(var (app,win) in targets){
                    Require(shell.Attach(app,win),app.Name+" attach failed: "+shell.StatusText);
                    Pump();
                    if(app.Id=="antigravity")Require(GetWindow(win,4)==shell.Handle &&
                        (GetWindowLongW(win,-16)&0x40000000)==0,"Antigravity must keep native input focus");
                    Require(app.NativeSurface?GetWindow(win,4)==shell.Handle:Windows.GetParent(win)==shell.Slot(app),"wrong parent or owner");
                    if(app.NativeSurface)Require((GetWindowLongW(win,-16)&0x40000000)==0,app.Name+" must retain top-level composition");
                    if(app.NativeSurface)Require((GetWindowLongW(win,-16)&0xCF0000)==0,app.Name+" frame");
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
                var moving=Client.All.FirstOrDefault(a=>a.NativeSurface)??Client.All.First();
                shell.SelectTab(moving);Pump();
                shell.Left+=23;shell.Top+=14;shell.Width-=51;shell.Height-=35;Pump(300);
                foreach(var app in Client.All.OrderByDescending(a=>a==moving)){
                    if(app!=moving){shell.SelectTab(app);Pump();}
                    GetWindowRect(shell.Slot(app),out var view);
                    Require(view==Surface(targets[app],app),app.Name+" move and fit");
                }
                output.WriteLine("Move and resize fit PASS");
                Directory.CreateDirectory(inbox);
                var claude=hooks.SingleOrDefault(a=>a.Id=="claude");
                var antigravity=hooks.SingleOrDefault(a=>a.Id=="antigravity");
                var approval=codex??claude;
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
                    if(claude!=null){
                        Send("claude","""{"session_id":"x","hook_event_name":"StopFailure","cwd":"C:/confidential/Project-X","last_assistant_message":"private words"}""");
                        Send("claude","""{"session_id":"y","hook_event_name":"Notification","notification_type":"idle_prompt"}""");
                    }
                    if(antigravity!=null){
                        Send("antigravity","""{"conversationId":"test","hookEventName":"Stop","fullyIdle":false,"terminationReason":"NO_TOOL_CALL"}""");
                        Send("antigravity","""{"conversationId":"test","hookEventName":"Stop","fullyIdle":true,"terminationReason":"NO_TOOL_CALL","workspacePaths":["C:/hidden/Project-Y"]}""");
                    }
                    if(codex!=null)Send("codex","""{"session_id":"a","hook_event_name":"Stop"}""");
                    if(approval!=null)
                        for(int i=0;i<2;i++)Send(approval.Id,"""{"session_id":"b","hook_event_name":"PermissionRequest"}""");
                }else{
                    void Emit(string line)=>File.WriteAllText(Path.Combine(inbox,Guid.NewGuid()+".evt"),line);
                    foreach(var app in hooks)Emit($"{app.Id}|{(app==claude?"error":"done")}|a");
                    if(approval!=null)for(int i=0;i<2;i++)Emit($"{approval.Id}|permission|b");
                }
                int extra=approval==null?0:1;
                Require(shell.Feed.Read()==hooks.Length+extra,"alert/dedup");
                foreach(var app in Client.All.Where(a=>!a.HasHooks)){
                    var t0=DateTime.Now;
                    Require(shell.Feed.Add(app,"attention","",t0) && !shell.Feed.Add(app,"attention","",t0.AddSeconds(1)),
                        app.Name+" window attention dedup");
                    output.WriteLine(app.Name+" simulated window attention / dedup PASS");
                }
                int expected=Client.All.Length+extra;
                Require(shell.Feed.Items.Count==expected && shell.Feed.Items.All(n=>n.Unread),"alert count / unread");
                foreach(var app in Client.All){
                    var sample=shell.Feed.Items.Single(n=>n.Client==app && n.Kind!="permission");
                    Require(sample.Kind==(!app.HasHooks?"attention":app==claude?"error":"done"),app.Name+" event mismatch");
                }
                foreach(var n in shell.Feed.Items.Where(n=>n.Kind!="attention"))n.Conversation=n.Client.Id switch{
                    "claude"=>"设计说明与图纸目录核对","antigravity"=>"AI Innovation Presentation Planning",
                    _=>n.Kind=="permission"?"更新桌面工作台的通知设置":"整理项目文件"};
                shell.DrawFeed();
                var selected=approval==null?shell.Feed.Items.MaxBy(n=>n.Priority)!:shell.Feed.Items.Single(n=>n.Kind=="permission");
                Require((approval==null || selected.Client==approval) && Shell.ToAlert(shell.Feed.Items,0).First()==selected,"batch priority");
                int important=extra+(claude==null?0:1)+Client.All.Length-hooks.Length;
                Require(Shell.ToAlert(shell.Feed.Items,1).Length==important && Shell.ToAlert(shell.Feed.Items,2).Length==0,"notification modes");
                if(mode=="--smoke"){
                    if(claude!=null)Require(shell.Feed.Items.Single(n=>n.Client==claude && n.Kind=="error").Project=="Project-X","project label");
                    string persisted=File.ReadAllText(Path.Combine(inbox,"history.json"));
                    Require(!persisted.Contains("private words") && !persisted.Contains("confidential"),"private content leaked");
                    if(antigravity!=null)Require(shell.Feed.Items.Single(n=>n.Client==antigravity).Project=="Project-Y","workspace label");
                    Buttons(shell).Single(b=>b.Text=="Polaris").PerformClick();Pump();
                    Require(targets.Values.All(h=>!Windows.IsWindowVisible(h)),"home leaves a native client visible");
                    using var snapshot=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(snapshot,new Rectangle(Point.Empty,snapshot.Size));
                    snapshot.Save(Path.Combine(dir,"notifications.png"));
                    CheckMenus(shell,dir);
                    output.WriteLine("Notification, source and tray menus / Today popup modes PASS");
                    var normal=shell.Size;
                    shell.Size=shell.MinimumSize;Pump();
                    CheckLayout(shell,true);
                    using var compact=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(compact,new Rectangle(Point.Empty,compact.Size));
                    compact.Save(Path.Combine(dir,"compact.png"));
                    shell.Size=normal;Pump();
                    var toggle=Buttons(shell).Single(b=>b.Text.StartsWith("通知中心"));
                    int originalWidth=shell.ClientSize.Width;
                    foreach(var (app,win) in targets){
                        Buttons(shell).Single(b=>b.AccessibleName=="打开 "+app.Name).PerformClick();Pump();
                        Require(Windows.IsWindowVisible(win),app.Name+" home launcher");
                        toggle.PerformClick();Pump();
                        GetWindowRect(shell.Slot(app),out var full);
                        // GetWindowRect writes the right and bottom edges into Width and Height.
                        Require(full.Width-full.X==originalWidth && full==Surface(win,app),app.Name+" closing sidebar breaks fit");
                        toggle.PerformClick();Pump();
                        GetWindowRect(shell.Slot(app),out var narrowed);
                        Require(narrowed.Width<full.Width && narrowed==Surface(win,app),app.Name+" reopening sidebar breaks fit");
                        shell.SelectTab(null);Pump();
                    }
                    output.WriteLine("Home, launcher, compact tabs, badges and sidebar fit PASS");
                }
                if(mode=="--smoke" && selected.Kind!="attention"){
                    shell.TestNavigation=_=>"定位失败";
                    shell.OpenNote(selected);Pump();
                    Require(selected.Unread && shell.StatusText.Contains("定位失败"),"missed destination must remain unread");
                    shell.TestNavigation=n=>n.Client==selected.Client && n.Key==selected.Key?null:"wrong destination";
                    output.WriteLine("Failed navigation retains unread; retry targets exact client and session PASS");
                }
                Buttons(shell).Single(b=>Equals(b.Tag,selected.Client.Id+":"+selected.Key)).PerformClick();Pump();
                Require(!selected.Unread && shell.Feed.Items.Count(n=>n.Unread)==expected-1 && Windows.IsWindowVisible(targets[selected.Client]),"notification navigation");
                output.WriteLine($"{targets.Count} clients / {expected} alerts / dedup / one read / navigation PASS");
                var restored=new Feed(inbox);
                Require(restored.Items.Count==expected && restored.Items.Count(n=>n.Unread)==expected-1,"restart after read");
                foreach(var note in shell.Feed.Items.Where(n=>n.Kind=="attention")){
                    shell.OpenNote(note);Pump();
                    Require(!note.Unread && Windows.IsWindowVisible(targets[note.Client]),note.Client.Name+" attention navigation");
                }
                restored.MarkAllRead();
                restored=new Feed(inbox);
                Require(restored.Items.Count==expected && restored.Items.All(n=>!n.Unread),"read all after restart");
                restored.ClearRead();
                Require(new Feed(inbox).Items.Count==0,"clear read");
                output.WriteLine("priority + mute + saved read state + restart + clear PASS");
                var turns=new Feed(inbox);
                var t=DateTime.Now;
                Require(turns.Add(selected.Client,"permission","turns",t) &&
                    turns.Add(selected.Client,"done","turns",t.AddSeconds(1)) &&
                    turns.Add(selected.Client,"permission","turns",t.AddSeconds(2)) &&
                    turns.Items.Count==1 && turns.Items[0].Unread && Shell.ToAlert(turns.Items,0).Length==1,"second permission across turns");
                turns.Add(selected.Client,"done","turns",t.AddMinutes(2));
                Require(turns.Items.Count==1 && Shell.ToAlert(turns.Items,0).Length==0,"repeat completion must stay silent");
                output.WriteLine("second permission across turns survives debounce PASS");
                var client=selected.Client;
                var start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                shell.Feed.UpdateRunning(client,[new("live-round",start)]);
                shell.DrawFeed();Pump(150);
                var activeCard=Buttons(shell).Single(b=>b.AccessibleName?.Contains(" · 执行中 · ")==true);
                using var first=new Bitmap(activeCard.Width,activeCard.Height);
                using var second=new Bitmap(activeCard.Width,activeCard.Height);
                activeCard.DrawToBitmap(first,activeCard.ClientRectangle);
                Pump(310);
                activeCard.DrawToBitmap(second,activeCard.ClientRectangle);
                int changed=0;
                for(int y=0;y<first.Height;y++)
                    for(int x=0;x<first.Width;x++)if(first.GetPixel(x,y)!=second.GetPixel(x,y))changed++;
                Require(changed>12 && changed<first.Width*first.Height/10,"only the live arc should move");
                if(mode=="--smoke"){
                    Button Row()=>Buttons(shell).Single(b=>Equals(b.Tag,client.Id+":live-round"));
                    var small=Row().Height;
                    Require(small<=shell.DeviceDpi*40/96,"default single row");
                    shell.CheckHover(Row(),Path.Combine(dir,"preview.png"));
                    Require(Row().Height==small,"preview keeps row height");
                    foreach(var app in Client.All)if(app!=client)
                        shell.Feed.UpdateRunning(app,[new("live-round",start)]);
                    shell.DrawFeed();Pump();
                    Require(Buttons(shell).Count(b=>b.AccessibleName?.Contains(" · 执行中 · ")==true)==Client.All.Length,"all clients show activity");
                    using var preview=new Bitmap(shell.Width,shell.Height);
                    shell.DrawToBitmap(preview,shell.ClientRectangle);
                    preview.Save(Path.Combine(dir,"rows.png"));
                    shell.CheckHover(Row());
                    Row().Controls.OfType<Button>().Single(b=>b.Text.StartsWith("本次移除")).PerformClick();Pump();
                    shell.DrawFeed();Pump();
                    Require(!Buttons(shell).Any(b=>Equals(b.Tag,client.Id+":live-round")),"dismiss survives refresh");
                    foreach(var app in Client.All)if(app!=client)shell.Feed.UpdateRunning(app,[]);
                    output.WriteLine("compact, hover, single click, four active adapters and session dismissal PASS");
                }
                shell.Feed.UpdateRunning(client,[]);
                shell.DrawFeed();
                Require(!Buttons(shell).Any(b=>b.AccessibleName?.Contains(" · 执行中 · ")==true),"stale running card");
                output.WriteLine($"running card animation changed {changed} pixels, stopped on removal PASS");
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
