using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Workspace;
internal sealed partial class Shell:Form
{
    const int SideWidth=322;
    readonly TitleStrip nav=new(){BackColor=Paper};
    readonly Surface side=new(){BackColor=Paper},
        home=new(){BackColor=Paper},bottom=new(){BackColor=Color.White};
    readonly Panel stage=new(){BackColor=Paper};
    readonly FlowLayoutPanel rows=new(){AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Label status=LabelOf("",9,Muted);
    readonly Dictionary<Client,Panel> slots=[];
    readonly Dictionary<Client,FluentButton> tabs=[];
    internal readonly Dictionary<Client,Workspace.Dock> Docks=[];
    internal readonly Feed Feed;
    readonly System.Windows.Forms.Timer timer=new(){Interval=850};
    readonly FluentButton notifications,release;
    readonly NotifyIcon tray=new();
    readonly bool test;
    Client? active,waiting;
    DateTime deadline;
    int S(int n)=> (int)Math.Round(n*DeviceDpi/96d);
    static Label LabelOf(string text,float size,Color color,bool bold=false)=>new(){
        Text=text,Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),
        ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    void Place(Control c,int x,int y,int w,int h)=>c.SetBounds(S(x),S(y),S(w),S(h));
    public Shell(string inbox,bool testing=false){
        test=testing;
        Feed=new(inbox);
        Text="Polaris 工作台   ·   "+VersionLabel;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??SystemIcons.Application;
        tray.Icon=Icon;
        tray.Text=Text;
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.CenterScreen;
        MinimumSize=new Size(S(910),S(590));
        var area=Screen.PrimaryScreen!.WorkingArea;
        Size=new Size(Math.Min(S(1400),area.Width),Math.Min(S(900),area.Height));
        BackColor=Line;
        Controls.AddRange([nav,bottom,side,stage]);
        stage.Controls.Add(home);
        var brand=ActionButton("Polaris",Paper,Ink,()=>SelectTab(null));
        brand.Content=(g,b)=>{
            g.DrawIcon(Icon!,new Rectangle(S(8),S(7),S(30),S(30)));
            if(b.Width<S(100))return;
            bool stacked=b.Width<S(150);
            Write(g,"Polaris",BrandFont,Ink,new Rectangle(S(46),0,S(72),stacked?S(28):b.Height));
            Write(g,VersionLabel,Caption,Muted,stacked?new Rectangle(S(47),S(25),S(70),S(17)):
                new Rectangle(S(119),S(2),S(55),b.Height));
        };
        tips.SetToolTip(brand,"返回工作台 · "+VersionLabel);
        nav.Controls.Add(brand);
        nav.Paint+=(_,e)=>e.Graphics.DrawLine(Pens.LightGray,brand.Right+S(7),S(12),brand.Right+S(7),S(40));
        foreach(var app in Client.All){
            var b=ActionButton(app.Name,Paper,Ink,()=>Open(app));
            b.Radius=10;
            nav.Controls.Add(b);
            tabs[app]=b;
            var panel=new Panel{Visible=false,BackColor=Color.White,Dock=DockStyle.Fill};
            panel.Resize+=(_,_)=>Fit(app);
            if(app.NativeSurface)panel.VisibleChanged+=(_,_)=>Fit(app);
            slots[app]=panel;
            stage.Controls.Add(panel);
        }
        notifications=ActionButton("通知中心",Paper,Ink,()=>{side.Visible=!side.Visible;Arrange();DrawFeed();});
        // A mouse toggle otherwise leaves keyboard input and IME on the toolbar button.
        // Keep keyboard activation focused on the button for tab navigation.
        notifications.MouseClick+=(_,e)=>{
            if(e.Button==MouseButtons.Left)ReturnClientFocus(notifications);
        };
        nav.Controls.Add(notifications);
        SetupProjects();
        SetupTools();
        SetupHub();
        tips.SetToolTip(notifications,"通知中心");
        SetUpCaption();
        release=ActionButton("分离当前窗口",Color.White,Muted,()=>{if(active!=null)Release(active);},"\uE8A7");
        bottom.Controls.AddRange([status,release]);
        bottom.Paint+=(_,e)=>{
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush=new SolidBrush(Docks.Count>0?Color.FromArgb(21,144,99):Muted);
            e.Graphics.FillEllipse(brush,S(18),S(15),S(8),S(8));
        };
        var heading=LabelOf("通知中心",13,Ink,true);
        var read=ActionButton("全部已读",Paper,Accent,()=>{Feed.MarkAllRead();DrawFeed();},"\uE73E");
        SetUpInbox(heading,read);
        BuildHome();
        home.Dock=DockStyle.Fill;
        void LayoutContent(){
            if(WindowState==FormWindowState.Minimized)return;
            int w=(int)(ClientSize.Width*96d/DeviceDpi);
            int h=(int)(ClientSize.Height*96d/DeviceDpi);
            ArrangeTabs(brand,w);
            ArrangeCaption();
            Place(status,33,0,w-190,38);
            Place(release,w-151,3,137,32);
            Place(heading,18,11,146,40);
            Place(read,SideWidth-116,15,99,32);
            ArrangeInbox(h);
        }
        LocationChanged+=(_,_)=>FitSurfaces();
        Resize+=(_,_)=>{Arrange();LayoutContent();FitSurfaces();};
        DpiChanged+=(_,_)=>BeginInvoke(()=>{Arrange();LayoutContent();DrawFeed();});
        home.Resize+=(_,_)=>LayoutContent();
        Shown+=(_,_)=>{
            Arrange();LayoutContent();SelectTab(null);DrawFeed();
            if(!test){
                tray.Visible=true;
                tray.ContextMenuStrip=NotificationMenu(true);
                tray.MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Left)ShowInbox();};
                tray.BalloonTipClicked+=(_,_)=>{ShowInbox();if(balloonTarget is Note n && Feed.Visible(n) && Feed.Items.Contains(n))OpenNote(n);};
                shellMessage=RegisterWindowMessage("SHELLHOOK");
                RegisterShellHookWindow(Handle);
                timer.Tick+=(_,_)=>Poll();timer.Start();Poll();
                if(File.Exists(HubClient.TargetFile))RefreshHub();
            }
        };
        FormClosing+=(_,e)=>{
            if(e.CloseReason!=CloseReason.WindowsShutDown && projectPage?.Saving==true){
                e.Cancel=true;status.Text="保存反馈期间已取消本次关闭，请核对结果后再次关闭工作台";return;
            }
            CancelNavigation();
            timer.Stop();
            foreach(var app in Docks.Keys.ToArray())Release(app);
            if(Docks.Count!=0){
                e.Cancel=true;
                if(!test)timer.Start();
                MessageBox.Show(this,"仍有客户端没有恢复。请在客户端响应后再次点分离或关闭。","AI Workspace");
            }else{
                if(!test)DeregisterShellHookWindow(Handle);
                hubStop.Cancel();tray.ContextMenuStrip?.Dispose();tray.Dispose();timer.Dispose();tips.Dispose();
            }
        };
    }
    void Arrange(){
        if(WindowState==FormWindowState.Minimized)return;
        int w=ClientSize.Width,h=ClientSize.Height,sw=side.Visible?S(SideWidth):0;
        nav.SetBounds(0,0,w,S(HeaderHeight));bottom.SetBounds(0,h-S(38),w,S(38));
        int top=S(HeaderHeight)+1, height=h-S(38)-top-1;
        side.SetBounds(w-sw,top,sw,height);
        stage.SetBounds(0,top,w-sw-(sw>0?1:0),height);
    }
    internal nint Slot(Client app)=>slots[app].Handle;
    void ReturnClientFocus(Control source){
        if(source.Focused && Windows.GetForegroundWindow()==Handle && active is {} app && slots[app].Visible &&
            Docks.TryGetValue(app,out var dock))dock.FocusClient();
    }
    internal string StatusText=>status.Text;
    void FitSurfaces(){
        foreach(var app in Client.All)if(app.NativeSurface)Fit(app);
    }
    void Fit(Client app){
        try{if(WindowState!=FormWindowState.Minimized&&Docks.TryGetValue(app,out var dock))dock.Fit();}
        catch(Exception ex){status.Text=ex.Message;}
    }
    internal void SelectTab(Client? app){
        if(projectHost!=null)projectHost.Visible=false;
        SetSegment(projectTab,false);
        if(hubHost!=null)hubHost.Visible=false;
        UpdateHubTab(false);
        CancelNavigation();
        waiting=null;pendingNote=null;
        active=app;

        // Correct a displaced renderer while its slot is still hidden.
        if(app?.RenderLayerClass!=null)Docks[app].FitRenderLayer();
        home.Visible=app==null;
        foreach(var (a,p) in slots)p.Visible=a==app;
        release.Visible=app!=null;
        if(app!=null){
            slots[app].BringToFront();
            Fit(app);Docks[app].FocusClient();

        }
        status.Text=(app?.Name??"工作台")+"    ·    已接入 "+Docks.Count+" 个窗口";
        bottom.Invalidate();
        foreach(var launcher in launchers)launcher.Invalidate();
        DrawFeed();
    }
    internal bool Attach(Client app,nint win){
        if(Docks.ContainsKey(app))return false;
        try{
            var dock=new Workspace.Dock(win,nativeSurface:app.NativeSurface,alignContent:app.AlignContent,renderLayerClass:app.RenderLayerClass);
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
        try{
            dock.Restore();Docks.Remove(app);
            if(projectHost?.Visible==true){bottom.Invalidate();DrawFeed();}
            else SelectTab(active==app?null:active);
        }
        catch(Exception e){status.Text=e.Message;}
    }
    void AttachOpen(){
        waiting=null;pendingNote=null;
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
    internal void Open(Client app,Note? note=null){
        CancelNavigation();
        waiting=null;
        pendingNote=null;
        void OpenWindow(nint hwnd){
            if(Attach(app,hwnd) && note!=null)FollowNote(note);
        }
        if(Docks.TryGetValue(app,out var dock)){
            if(dock.Alive){SelectTab(app);if(note!=null)FollowNote(note);return;}
            Release(app);
        }
        var wins=Windows.Find().Where(w=>w.App==app).ToList();
        if(wins.Count==1){OpenWindow(wins[0].Win);return;}
        if(wins.Count>1){
            var menu=PopupMenu();
            foreach(var (hwnd,_) in wins){


                var title=Windows.Title(hwnd);
                MenuItem(menu,title,"\uE8A7",()=>{
                    if(Windows.Find().Contains((hwnd,app)))OpenWindow(hwnd);
                });
            }
            menu.Closed+=(_,_)=>BeginInvoke(()=>menu.Dispose());
            menu.Show(tabs[app],0,tabs[app].Height);return;
        }
        try{
            app.Launch();waiting=app;pendingNote=note;
            deadline=DateTime.UtcNow.AddSeconds(22);status.Text="正在启动 "+app.Name+" …";
        }catch(Exception ex){status.Text="启动失败，请手动打开客户端。 "+ex.Message;}
    }
    void Poll(){
        FitSurfaces();
        foreach(var app in Docks.Keys.ToArray())if(!Docks[app].Alive)Release(app);
        if(WindowState!=FormWindowState.Minimized && active!=null && Docks.TryGetValue(active,out var current))
            current.FitRenderLayer();
        if(waiting is Client w){
            if(DateTime.UtcNow>=deadline){waiting=null;pendingNote=null;status.Text="未找到主窗口，请先在桌面打开 "+w.Name+" 再点标签。";}
            else if(Windows.Find().Any(x=>x.App==w))Open(w,pendingNote);
        }
        PollInbox();
        if(!test && Environment.TickCount64>=nextProjectCheck)RefreshProjects(false);
        if(DateTime.UtcNow>=hubDue && File.Exists(HubClient.TargetFile))RefreshHub();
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
        if(HandleTitleBar(ref m))return;
        if(shellMessage!=0 && m.Msg==shellMessage && m.WParam==0x8006){
            nint hwnd=m.LParam;
            BeginInvoke(()=>{
                var app=Docks.FirstOrDefault(x=>x.Value.Window==hwnd).Key;
                if(app!=null&&Feed.Add(app,"attention","",DateTime.Now))Notify([Feed.Items.First(n=>n.Client==app && n.Kind=="attention")]);
            });
        }
        base.WndProc(ref m);
    }
}
