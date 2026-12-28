using System.Runtime.InteropServices;

namespace Workspace;

internal sealed class Dock
{
    const int Style = -16, ExStyle = -20;
    const uint Child = 0x40000000, Popup = 0x80000000, Visible = 0x10000000;
    const uint Minimized = 0x20000000, Maximized = 0x01000000, Frame = 0x00CF0000;
    const uint ExTopmost = 8, ExFrame = 0x00020301, ExAppWindow = 0x40000;
    const uint NoMoveSize = 3, NoZOrder = 4, NoActivate = 0x10, FrameChanged = 0x20;
    const uint Show = 0x40, Async = 0x4000;
    const uint Parent = 1, Root = 2, Owner = 4;

    readonly uint pid, thread;
    // 顶层窗口保留桌面合成和自己的输入焦点，仅关联外壳并跟随面板。
    readonly bool nativeSurface, alignContent;
    readonly string? renderLayerClass;
    IntPtr host, owner;
    const int CornerPreference=33, SquareCorners=1;
    const int SystemBackdropType=38, NoBackdrop=1;
    int? originalBackdrop;
    const int NcRenderingEnabled=1, NcRenderingPolicy=2, FollowStyle=0, DisableRendering=1;
    bool suppressShadow;
    int originalCorner;
    bool cornerSaved;
    Rectangle? appliedClip;
    uint style, exStyle;
    Placement placement;

    public IntPtr Window { get; }
    public bool Alive => GetWindowThreadProcessId(Window, out uint id) == thread && id == pid;

    public Dock(IntPtr window, bool nativeSurface=false, bool alignContent=false, string? renderLayerClass=null)
    {
        this.nativeSurface = nativeSurface;
        this.alignContent = alignContent;
        this.renderLayerClass = renderLayerClass;
        Window = window;
        thread = GetWindowThreadProcessId(window, out pid);
        if (thread == 0 || pid == Environment.ProcessId || !IsMainWindow())
            throw new InvalidOperationException("请选择外部客户端主窗口。");
    }

    bool IsMainWindow() => GetAncestor(Window, Root) == Window &&
        GetWindow(Window, Owner) == IntPtr.Zero && (Read(Style) & Child) == 0;

    public void Attach(IntPtr panel)
    {
        if (host != IntPtr.Zero || !Alive || !IsMainWindow())
            throw new InvalidOperationException("窗口已失效或已嵌入。");
        if (GetWindowThreadProcessId(panel, out uint id) == 0 || id != Environment.ProcessId)
            throw new InvalidOperationException("承载面板无效。");
        if (SendMessageTimeoutW(Window, 0, 0, 0, 3, 300, out _) == 0 || !Alive)
            throw new InvalidOperationException("客户端暂时无响应或权限不匹配。");

        style = Read(Style);
        exStyle = Read(ExStyle);
        placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(Window, ref placement))
            throw Failed("读取窗口位置");

        host = panel;
        try
        {
            if ((style & (Minimized | Maximized)) != 0)
                ShowWindow(Window, 9); // SW_RESTORE
            if (nativeSurface)
            {
                owner = GetAncestor(panel, Root);
                if (owner == 0) throw Failed("定位工作台");
                SetWindowLongPtrW(Window, -8, owner);
                if (GetWindow(Window, Owner) != owner) throw Failed("关联原生窗口");
                // Keep DWM from painting a shadow when Codex rebuilds its frame on a deep link.
                if(DwmGetWindowAttribute(Window,NcRenderingEnabled,out int enabled,4)==0 && enabled!=0){
                    int policy=DisableRendering;
                    suppressShadow=DwmSetWindowAttribute(Window,NcRenderingPolicy,ref policy,4)==0;
                }
                cornerSaved=DwmGetWindowAttribute(Window,CornerPreference,out originalCorner,4)==0;
                SyncSurface();
                return;
            }
            Write(Style, (style & ~(Popup | Frame | Minimized | Maximized)) | Child | Visible);
            Write(ExStyle, exStyle & ~(ExAppWindow | ExFrame | ExTopmost));
            if (!Alive) throw new InvalidOperationException("客户端窗口已关闭。");
            SetParent(Window, panel);
            if (GetAncestor(Window, Parent) != panel) throw Failed("嵌入窗口");
            Resize(FrameChanged | Show);
        }
        catch (Exception error)
        {
            try { Restore(); }
            catch (Exception recovery)
            {
                throw new InvalidOperationException(error.Message + " 恢复未完成，请重试。" + recovery.Message);
            }
            throw;
        }
    }

    public void Fit()
    {
        if (!IsHosted() || IsHungAppWindow(Window)) return;
        if (nativeSurface) SyncSurface();
        else{
            Resize(Async);
            FitRenderLayer();
        }
    }

    // A renderer can be recreated after the outer window has already been fitted.
    // Re-query the direct child and correct only a displaced, full-client surface.
    internal void FitRenderLayer(){
        if(renderLayerClass==null || !IsHosted())return;
        var layer=FindWindowExW(Window,0,renderLayerClass,null);
        if(layer!=0)AlignRenderLayer(Window,layer);
    }

    internal static void AlignRenderLayer(nint window,nint layer){
        // The GPU may reserve extra pixels until resizing settles. Do not resize its buffer.
        if(!GetClientRect(window,out var area) || area.Right<=0 || area.Bottom<=0 ||
            !GetClientRect(layer,out var size) || size.Right<area.Right || size.Bottom<area.Bottom)return;
        Point offset=default;
        if(MapWindowPoints(layer,window,ref offset,1)==0 || offset.IsEmpty ||
            GetAncestor(layer,Parent)!=window)return;
        const uint NoSize=1;
        SetWindowPos(layer,0,0,0,0,0,Async|NoSize|NoActivate|NoZOrder);
    }

    bool IsHosted() => host != IntPtr.Zero && Alive &&
        (nativeSurface ? owner != 0 && GetWindow(Window, Owner) == owner : GetAncestor(Window, Parent) == host);

    void SyncSurface()
    {
        if (Windows.IsIconic(owner)) return;
        bool shown = Windows.IsWindowVisible(Window);
        if (!Windows.IsWindowVisible(host))
        {
            if (shown) ShowWindow(Window, 0);
            return;
        }
        if (!GetWindowRect(host, out var panel) || panel.Right <= panel.Left || panel.Bottom <= panel.Top) return;
        if (Windows.IsZoomed(Window) || Windows.IsIconic(Window)) ShowWindow(Window, 9);
        // Codex 会在切换状态时重新建立边框，按实际状态补回无投影样式。
        if (cornerSaved && DwmGetWindowAttribute(Window,CornerPreference,out int corner,4)==0 && corner!=SquareCorners)
        {
            int square=SquareCorners;
            DwmSetWindowAttribute(Window,CornerPreference,ref square,4);
        }
        var currentStyle=Read(Style);
        if ((currentStyle & Frame)!=0)
        {
            Write(Style,currentStyle & ~Frame);
            if (!SetWindowPos(Window,0,0,0,0,0,NoMoveSize|NoZOrder|NoActivate|FrameChanged))
                throw Failed("更改原生边框");
        }
        if (!GetWindowRect(Window, out var current)) throw Failed("读取原生窗口");
        var target=panel;
        if(alignContent)ExpandForFrame(ref target,current);
        if (!shown || current.Left!=target.Left || current.Top!=target.Top ||
            current.Right!=target.Right || current.Bottom!=target.Bottom)
        {
            if (!SetWindowPos(Window,0,target.Left,target.Top,target.Right-target.Left,target.Bottom-target.Top,
                NoActivate | NoZOrder | Show)) throw Failed("同步原生窗口");
        }
        if(alignContent){
            var clip=new Rectangle(panel.Left-target.Left,panel.Top-target.Top,panel.Right-panel.Left,panel.Bottom-panel.Top);
            if(clip.Location==Point.Empty && panel.Right==target.Right && panel.Bottom==target.Bottom)ClearClip();
            else ClipContent(clip);
            FitRenderLayer();
        }
    }

    void ExpandForFrame(ref Rect area,Rect bounds){
        Point origin=default;
        if(!GetClientRect(Window,out var client) || !ClientToScreen(Window,ref origin))return;
        area.Left+=bounds.Left-origin.X;
        area.Top+=bounds.Top-origin.Y;
        area.Right+=bounds.Right-origin.X-client.Right;
        area.Bottom+=bounds.Bottom-origin.Y-client.Bottom;
    }

    // Owned windows, unlike child windows, are not clipped to the panel by Windows.
    void ClipContent(Rectangle rect){
        if(appliedClip==rect)return;
        if(appliedClip==null && GetWindowRgnBox(Window,out _)!=0)return;
        var region=CreateRectRgn(rect.Left,rect.Top,rect.Right,rect.Bottom);
        if(region==0)throw Failed("创建内容区域");
        if(SetWindowRgn(Window,region,true)==0){
            DeleteObject(region);
            throw Failed("裁剪原生边框");
        }
        appliedClip=rect; // Windows owns the region after success.
        // Antigravity's system backdrop remains visible outside the clipped content.
        if(originalBackdrop==null && DwmGetWindowAttribute(Window,SystemBackdropType,out int backdrop,4)==0 &&
            backdrop!=NoBackdrop){
            int none=NoBackdrop;
            if(DwmSetWindowAttribute(Window,SystemBackdropType,ref none,4)==0)originalBackdrop=backdrop;
        }
    }

    void ClearClip(){
        if(appliedClip==null)return;
        if(SetWindowRgn(Window,0,true)==0)throw Failed("恢复原生显示区域");
        appliedClip=null;
        if(originalBackdrop is int backdrop){
            DwmSetWindowAttribute(Window,SystemBackdropType,ref backdrop,4);
            originalBackdrop=null;
        }
    }

    void Resize(uint flags)
    {
        // 在面板的 DPI 上下文中读取和设置同一套客户区坐标。
        IntPtr previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(host));
        try
        {
            if (!GetClientRect(host, out Rect area)) throw Failed("读取面板尺寸");
            if (area.Right <= 0 || area.Bottom <= 0 || !Alive) return;
            if (alignContent && (flags & FrameChanged)==0 && !Windows.IsZoomed(Window) &&
                GetWindowRect(Window,out var bounds))ExpandForFrame(ref area,bounds);
            if (!SetWindowPos(Window, 0, area.Left, area.Top, area.Right-area.Left, area.Bottom-area.Top, flags | NoActivate | NoZOrder))
                throw Failed("调整窗口尺寸");
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    public void FocusClient()
    {
        // SetParent 已连接父子窗口的输入队列，无须额外 AttachThreadInput。
        if (!IsHosted() || IsHungAppWindow(Window)) return;
        if (nativeSurface) Windows.SetForegroundWindow(Window);
        else SetFocus(Window);
    }

    public void Restore()
    {
        if (host == IntPtr.Zero) return;
        if (!Alive) { host = IntPtr.Zero; return; }
        if (IsHungAppWindow(Window)) throw new InvalidOperationException("客户端无响应，请稍后重试恢复。");
        if (nativeSurface)
        {
            ClearClip();
            if (cornerSaved) DwmSetWindowAttribute(Window,CornerPreference,ref originalCorner,4);
            Write(Style,style & ~(Maximized|Minimized));
            if(suppressShadow){
                int policy=FollowStyle;
                DwmSetWindowAttribute(Window,NcRenderingPolicy,ref policy,4);
                suppressShadow=false;
            }
            if (!SetWindowPos(Window,0,0,0,0,0,NoMoveSize|NoZOrder|NoActivate|FrameChanged))
                throw Failed("恢复原生边框");
            if (IsHosted()) SetWindowLongPtrW(Window, -8, 0);
            if (GetWindow(Window, Owner) != 0) throw Failed("分离原生窗口");
            var original=placement;
            if (!Alive || !SetWindowPlacement(Window, ref original)) throw Failed("恢复原生窗口");
            host = owner = 0;
            return;
        }
        if (IsHosted())
        {
            SetParent(Window, IntPtr.Zero);
            if (GetAncestor(Window, Root) != Window) throw Failed("分离窗口");
        }
        else if (GetAncestor(Window, Root) != Window)
            throw new InvalidOperationException("窗口已被其他程序接管。");

        // 先恢复普通窗口样式，再由系统恢复最大化、最小化及原显示器位置。
        Write(Style, style & ~(Minimized | Maximized));
        Write(ExStyle, exStyle);
        IntPtr z = (exStyle & ExTopmost) != 0 ? -1 : -2;
        if (!Alive || !SetWindowPos(Window, z, 0, 0, 0, 0, NoMoveSize | NoActivate | FrameChanged))
            throw Failed("恢复窗口边框");
        var saved = placement;
        if (!Alive || !SetWindowPlacement(Window, ref saved)) throw Failed("恢复窗口位置");
        if ((style & Visible) == 0 && Alive) ShowWindow(Window, 0);
        host = IntPtr.Zero;
    }

    uint Read(int index)
    {
        uint result = GetWindowLongW(Window, index);
        if (result == 0 && Marshal.GetLastPInvokeError() != 0) throw Failed("读取窗口样式");
        return result;
    }

    void Write(int index, uint value)
    {
        if (!Alive) throw new InvalidOperationException("客户端窗口已关闭。");
        if (SetWindowLongW(Window, index, value) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw Failed("设置窗口样式");
    }

    static InvalidOperationException Failed(string action) =>
        new($"{action}失败（{Marshal.GetLastPInvokeError()}）。");

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int Length, Flags, ShowCmd, MinX, MinY, MaxX, MaxY;
        public Rect Normal;
    }

    const string User32 = "user32.dll";
    [DllImport(User32)] static extern int GetWindowRgnBox(nint window,out Rect bounds);
    [DllImport(User32,SetLastError=true)] static extern int SetWindowRgn(nint window,nint region,bool redraw);
    [DllImport("gdi32",SetLastError=true)] static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32")] static extern bool DeleteObject(nint handle);
    [DllImport(User32,CharSet=CharSet.Unicode,ExactSpelling=true)]
    internal static extern nint FindWindowExW(nint parent,nint after,string cls,string? text);
    [DllImport(User32)] static extern int MapWindowPoints(nint from,nint to,ref Point point,uint count);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attr,out int value,int bytes);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int bytes);
    [DllImport(User32, SetLastError = true)] static extern IntPtr SetWindowLongPtrW(IntPtr h, int index, IntPtr value);
    [DllImport(User32)] static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
    [DllImport(User32, SetLastError = true)] static extern bool GetWindowRect(IntPtr h, out Rect rect);
    [DllImport(User32)] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport(User32)] static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
    [DllImport(User32)] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport(User32)] static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, nuint w, nint l, uint flags, uint timeout, out nuint result);
    [DllImport(User32)] static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport(User32, SetLastError = true)] static extern uint GetWindowLongW(IntPtr hwnd, int index);
    [DllImport(User32, SetLastError = true)] static extern uint SetWindowLongW(IntPtr hwnd, int index, uint value);
    [DllImport(User32, SetLastError = true)] static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport(User32, SetLastError = true)] static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport(User32, SetLastError = true)] static extern IntPtr SetParent(IntPtr hwnd, IntPtr parent);
    [DllImport(User32, SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport(User32, SetLastError = true)] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport(User32)] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport(User32)] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport(User32)] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport(User32)] static extern IntPtr SetFocus(IntPtr hwnd);
}
