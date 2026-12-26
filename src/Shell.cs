using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Workspace;
internal sealed class Shell:Form
{
    static readonly Color Ink=Color.FromArgb(26,41,57), Muted=Color.FromArgb(84,101,119),
        Paper=Color.FromArgb(245,248,251), Teal=Color.FromArgb(0,105,98), Line=Color.FromArgb(224,231,237);
    readonly Panel nav=new(){BackColor=Ink}, stage=new(){BackColor=Paper}, side=new(){BackColor=Color.White},
        home=new(){BackColor=Paper}, bottom=new(){BackColor=Color.White};
    readonly FlowLayoutPanel rows=new(){AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Label status=LabelOf("",9,Muted);
    readonly Dictionary<Client,Panel> slots=[];
    readonly Dictionary<Client,Button> tabs=[];
    internal readonly Dictionary<Client,Workspace.Dock> Docks=[];
    internal readonly Feed Feed;
    readonly System.Windows.Forms.Timer timer=new(){Interval=850};
    readonly Button notifications,release;
    readonly NotifyIcon tray=new(){Icon=SystemIcons.Application,Text="AI Workspace"};
    readonly bool test;
    Client? active,waiting;
    DateTime deadline;
    int S(int n)=> (int)Math.Round(n*DeviceDpi/96d);
    static Label LabelOf(string text,float size,Color color,bool bold=false)=>new(){
        Text=text,Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    static Button ActionButton(string text,Color bg,Color fg,Action action,float size=10){
        var b=new Button{Text=text,FlatStyle=FlatStyle.Flat,BackColor=bg,ForeColor=fg,Cursor=Cursors.Hand,
            Font=new Font("Microsoft YaHei UI",size,FontStyle.Bold),UseVisualStyleBackColor=false,UseMnemonic=false};
        b.FlatAppearance.BorderSize=0;
        b.FlatAppearance.MouseOverBackColor=ControlPaint.Light(bg,.18f);
        b.Click+=(_,_)=>action();
        return b;
    }
    void Place(Control c,int x,int y,int w,int h)=>c.SetBounds(S(x),S(y),S(w),S(h));
    public Shell(string inbox,bool testing=false){
        test=testing;
        Feed=new(inbox);
        Text="AI Workspace   ·   原生工作台";
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=new Size(S(910),S(590));
        var area=Screen.PrimaryScreen!.WorkingArea;
        Size=new Size(Math.Min(S(1400),area.Width),Math.Min(S(900),area.Height));
        BackColor=Line;
        Controls.AddRange([nav,bottom,side,stage]);
        stage.Controls.Add(home);
        var brand=ActionButton("◈    Workspace",Ink,Color.White,()=>SelectTab(null),11);
        nav.Controls.Add(brand);
        foreach(var app in Client.All){
            var b=ActionButton(app.Name,Ink,Color.White,()=>Open(app));
            nav.Controls.Add(b);
            tabs[app]=b;
            var panel=new Panel{Visible=false,BackColor=Color.White,Dock=DockStyle.Fill};
            panel.Resize+=(_,_)=>Fit(app);
            if(app.Id=="codex")panel.VisibleChanged+=(_,_)=>Fit(app);
            slots[app]=panel;
            stage.Controls.Add(panel);
        }
        notifications=ActionButton("通知",Ink,Color.White,()=>{side.Visible=!side.Visible;Arrange();DrawFeed();});
        nav.Controls.Add(notifications);
        release=ActionButton("分离当前窗口",Paper,Muted,()=>{if(active!=null)Release(active);},9);
        bottom.Controls.AddRange([status,release]);
        var heading=LabelOf("通知中心",13,Ink,true);
        var read=ActionButton("全部已读",Paper,Teal,()=>{foreach(var item in Feed.Items)item.Unread=false;DrawFeed();},9);
        var connect=ActionButton("接入通知事件",Paper,Teal,Configure,9);
        side.Controls.AddRange([heading,read,rows,connect]);
        var hero=LabelOf("选择一个客户端开始",23,Ink,true);
        var hint=LabelOf("点击标签可接入已打开的窗口，或启动对应的桌面应用。",10,Muted);
        var all=ActionButton("接入已打开的窗口   →",Teal,Color.White,AttachOpen,11);
        var safety=LabelOf("退出工作台时，窗口会回到桌面，客户端继续运行。",9,Muted);
        home.Controls.AddRange([hero,hint,all,safety]);
        home.Dock=DockStyle.Fill;
        void LayoutContent(){
            int w=(int)(ClientSize.Width*96d/DeviceDpi);
            int h=(int)(ClientSize.Height*96d/DeviceDpi);
            Place(brand,8,7,153,42);
            for(int i=0;i<3;i++)Place(tabs[Client.All[i]],171+161*i,7,158,42);
            Place(notifications,w-133,7,119,42);
            Place(status,18,0,w-190,38);
            Place(release,w-151,4,137,30);
            Place(heading,18,12,144,42);
            Place(read,188,17,88,31);
            Place(connect,16,h-147,260,36);
            Place(rows,12,66,273,Math.Max(80,h-224));
            int x=Math.Max(36,(int)(home.Width*96d/DeviceDpi-460)/2);
            int y=Math.Max(24,(int)(home.Height*96d/DeviceDpi-225)/2);
            Place(hero,x,y,460,58);Place(hint,x,y+66,465,36);
            Place(all,x,y+126,236,48);Place(safety,x,y+196,460,30);
        }
        LocationChanged+=(_,_)=>Fit(Client.All[0]);
        Resize+=(_,_)=>{Arrange();LayoutContent();Fit(Client.All[0]);};
        DpiChanged+=(_,_)=>BeginInvoke(()=>{Arrange();LayoutContent();DrawFeed();});
        home.Resize+=(_,_)=>LayoutContent();
        Shown+=(_,_)=>{
            Arrange();LayoutContent();SelectTab(null);DrawFeed();
            if(!test){
                tray.Visible=true;
                tray.Click+=(_,_)=>ShowInbox();
                tray.BalloonTipClicked+=(_,_)=>ShowInbox();
                shellMessage=RegisterWindowMessage("SHELLHOOK");
                RegisterShellHookWindow(Handle);
                timer.Tick+=(_,_)=>Poll();timer.Start();Poll();
            }
        };
        FormClosing+=(_,e)=>{
            timer.Stop();
            foreach(var app in Docks.Keys.ToArray())Release(app);
            if(Docks.Count!=0){
                e.Cancel=true;
                if(!test)timer.Start();
                MessageBox.Show(this,"仍有客户端没有恢复。请在客户端响应后再次点分离或关闭。","AI Workspace");
            }else{
                if(!test)DeregisterShellHookWindow(Handle);
                tray.Dispose();timer.Dispose();
            }
        };
    }
    void Arrange(){
        if(WindowState==FormWindowState.Minimized)return;
        int w=ClientSize.Width,h=ClientSize.Height,sw=side.Visible?S(294):0;
        nav.SetBounds(0,0,w,S(56));bottom.SetBounds(0,h-S(38),w,S(38));
        side.SetBounds(w-sw,S(56),sw,h-S(95));
        stage.SetBounds(0,S(56),w-sw-(sw>0?1:0),h-S(95));
    }
    internal nint Slot(Client app)=>slots[app].Handle;
    internal string StatusText=>status.Text;
    void Fit(Client app){
        try{if(WindowState!=FormWindowState.Minimized&&Docks.TryGetValue(app,out var dock))dock.Fit();}
        catch(Exception ex){status.Text=ex.Message;}
    }
    internal void SelectTab(Client? app){
        active=app;
        home.Visible=app==null;
        foreach(var (a,p) in slots)p.Visible=a==app;
        release.Visible=app!=null;
        if(app!=null){
            slots[app].BringToFront();
            Fit(app);Docks[app].FocusClient();

        }
        status.Text=app==null?"工作台  /  已接入 "+Docks.Count+" 个窗口":app.Name+"  /  原生窗口     ·     已接入 "+Docks.Count+" 个窗口";
        DrawFeed();
    }
    internal bool Attach(Client app,nint win){
        if(Docks.ContainsKey(app))return false;
        try{
            var dock=new Workspace.Dock(win,nativeSurface:app.Id=="codex",alignContent:app.Id=="antigravity");
            Docks.Add(app,dock);
            dock.Attach(slots[app].Handle);
            SelectTab(app);
            return true;
        }catch(Exception e){
            Release(app);status.Text=app.Name+"   "+e.Message;return false;
        }
    }
    internal void Release(Client app){
        if(!Docks.TryGetValue(app,out var dock))return;
        try{dock.Restore();Docks.Remove(app);SelectTab(active==app?null:active);}
        catch(Exception e){status.Text=e.Message;}
    }
    void AttachOpen(){
        waiting=null;
        var list=Windows.Find();
        int multi=0;
        string failure="";
        foreach(var app in Client.All){
            var candidates=list.Where(x=>x.App==app).ToArray();
            if(candidates.Length>1)multi++;
            if(candidates.Length==1&&!Docks.ContainsKey(app)&&!Attach(app,candidates[0].Win))failure=status.Text;
        }
        if(Docks.Count>0)SelectTab(Docks.Keys.First());
        if(failure!="")status.Text=failure;
        else if(multi>0)status.Text="有客户端打开了多个窗口，请点对应标签选择。";
        else if(Docks.Count==0)status.Text="没有找到可接入的窗口。点击上方标签可启动客户端。";
    }
    internal void Open(Client app){
        waiting=null;
        if(Docks.TryGetValue(app,out var dock)){
            if(dock.Alive){SelectTab(app);return;}
            Release(app);
        }
        var wins=Windows.Find().Where(w=>w.App==app).ToList();
        if(wins.Count==1){Attach(app,wins[0].Win);return;}
        if(wins.Count>1){
            var menu=new ContextMenuStrip();
            foreach(var (hwnd,_) in wins){


                var title=Windows.Title(hwnd);
                menu.Items.Add(title.Length>65?title[..65]+"…":title,null,(_,_)=>{
                    if(Windows.Find().Contains((hwnd,app)))Attach(app,hwnd);
                });
            }
            menu.Closed+=(_,_)=>BeginInvoke(()=>menu.Dispose());
            menu.Show(tabs[app],0,tabs[app].Height);return;
        }
        try{
            app.Launch();waiting=app;
            deadline=DateTime.UtcNow.AddSeconds(22);status.Text="正在启动 "+app.Name+" …";
        }catch(Exception ex){status.Text="启动失败，请手动打开客户端。 "+ex.Message;}
    }
    void Poll(){
        Fit(Client.All[0]);
        foreach(var app in Docks.Keys.ToArray())if(!Docks[app].Alive)Release(app);
        if(waiting is Client w){
            if(DateTime.UtcNow>=deadline){waiting=null;status.Text="未找到主窗口，请先在桌面打开 "+w.Name+" 再点标签。";}
            else if(Windows.Find().Any(x=>x.App==w))Open(w);
        }
        try{if(Feed.Read()>0)Notify();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){status.Text="暂时无法读取本地通知。";}
    }
    void Notify(){
        DrawFeed();
        var note=Feed.Items[0];
        if(!test)tray.ShowBalloonTip(3500,note.Client.Name,note.Title,ToolTipIcon.Info);
    }
    void ShowInbox(){
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        side.Visible=true;Arrange();DrawFeed();Activate();
    }
    internal void OpenNote(Note note){
        Open(note.Client);
        if(active!=note.Client)return;
        note.Unread=false;DrawFeed();
    }
    internal void DrawFeed(){
        var unread=Feed.Items.Where(n=>n.Unread).ToList();
        notifications.Text="通知中心"+(unread.Count==0?"":"  "+unread.Count);
        notifications.BackColor=side.Visible?Teal:Ink;
        foreach(var (a,b) in tabs){
            var count=unread.Count(n=>n.Client==a);
            b.Text=(Docks.ContainsKey(a)?"●  ":"")+a.Name+(count==0?"":"  "+count);
            b.BackColor=a==active?Color.White:Ink;
            b.ForeColor=a==active?a.Color:Color.White;
        }
        rows.SuspendLayout();
        while(rows.Controls.Count>0)rows.Controls[0].Dispose();
        if(Feed.Items.Count==0){
            var blank=LabelOf("暂无通知\n\n接入事件后，这里会汇总本轮结束、\n授权请求等提醒。",9,Muted);
            blank.Size=new Size(S(252),S(120));blank.Padding=new Padding(S(6));rows.Controls.Add(blank);
        }
        foreach(var note in Feed.Items){
            var b=ActionButton((note.Unread?"●  ":"")+note.Client.Name+"    "+note.Time.ToString("HH:mm")+"\n"+note.Title,
                note.Unread?Paper:Color.White,note.Unread?note.Client.Color:Muted,()=>OpenNote(note),9);
            b.TextAlign=ContentAlignment.MiddleLeft;b.Padding=new Padding(S(10),0,0,0);
            b.Size=new Size(S(242),S(68));rows.Controls.Add(b);
        }
        rows.ResumeLayout();
    }
    void Configure(){
        var menu=new ContextMenuStrip();
        foreach(var app in Client.All){
            var path=Integration.Target(app);
            bool undo=File.Exists(Integration.Backup(path));
            menu.Items.Add((undo?"撤销接入   ":"启用提醒   ")+app.Name,null,(_,_)=>{
                string title=app.Name+" 通知";
                string msg=undo?"撤销工作台的通知接入并恢复备份？\n如果启用后配置有变化，将停止恢复。":
                    "在现有配置中追加本机通知命令？\n\n这会重写 JSON 格式并在原目录保留 .AIWorkspace.bak 备份。原有处理器保留。同机命令行也可能触发通知。工作台只记录事件类别和会话摘要，不代为授权。移动程序前请先撤销。";
                if(MessageBox.Show(this,msg+"\n\n"+path+"\n\n"+Application.ExecutablePath,title,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                try{
                    var folder=Export();
                    Integration.Change(path,Path.Combine(folder,app.Id+".example.json"),undo);
                    status.Text=undo?"已恢复原配置。":"已写入通知配置，实际接收情况取决于客户端支持。";
                    MessageBox.Show(this,status.Text+"\n请在新会话中检查。Codex 可能需要在 /hooks 中审阅新命令。",title);
                }catch(Exception e){MessageBox.Show(this,"未能更改配置。可选择导出示例手动合并。\n"+e.Message,title);}
            });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("导出示例与手动合并说明",null,(_,_)=>{
            try{Process.Start(new ProcessStartInfo(Export()){UseShellExecute=true});}
            catch(Exception e){status.Text=e.Message;}
        });
        menu.Closed+=(_,_)=>BeginInvoke(()=>menu.Dispose());
        menu.Show(Cursor.Position);
    }
    static string Export(){
        var folder=Path.Combine(Program.Home,"examples",Guid.NewGuid().ToString("N"));
        Alerts.Examples(folder,Application.ExecutablePath);
        return folder;
    }
    uint shellMessage;
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")]static extern bool RegisterShellHookWindow(nint hwnd);
    [DllImport("user32")]static extern bool DeregisterShellHookWindow(nint hwnd);
    protected override void WndProc(ref Message m){
        if(shellMessage!=0 && m.Msg==shellMessage && m.WParam==0x8006){
            nint hwnd=m.LParam;
            BeginInvoke(()=>{
                var app=Docks.FirstOrDefault(x=>x.Value.Window==hwnd).Key;
                if(app!=null&&Feed.Add(app,"attention","",DateTime.Now))Notify();
            });
        }
        base.WndProc(ref m);
    }
}
