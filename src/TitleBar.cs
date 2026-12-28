using System.Runtime.InteropServices;

namespace Workspace;

internal sealed partial class Shell
{
    const int HeaderHeight=52, CaptionWidth=46;
    const int WM_NCCALCSIZE=0x83, WM_NCHITTEST=0x84, WM_PRINT=0x317, PRF_NONCLIENT=2;
    const int HTTRANSPARENT=-1, HTCLIENT=1, HTCAPTION=2, HTTOP=12, HTTOPLEFT=13, HTTOPRIGHT=14;
    static readonly Font CaptionGlyph=new("Segoe Fluent Icons",8);
    FluentButton minimize=null!,maximize=null!,close=null!;

    // Let Windows handle dragging, double-click and the system menu on empty space.
    sealed class TitleStrip:Surface
    {
        protected override void WndProc(ref Message m){
            if(m.Msg==WM_NCHITTEST){m.Result=HTTRANSPARENT;return;}
            base.WndProc(ref m);
        }
    }

    void SetUpCaption(){
        FluentButton ControlButton(string name,string symbol,Action action){
            var button=ActionButton(name,Paper,Ink,action,symbol);
            button.Cursor=Cursors.Default;
            button.Radius=1;
            button.Content=(g,b)=>Write(g,b.Symbol,CaptionGlyph,b.GlyphColor,
                b.ClientRectangle,TextFormatFlags.HorizontalCenter);
            nav.Controls.Add(button);
            tips.SetToolTip(button,name);
            return button;
        }
        minimize=ControlButton("最小化","\uE921",()=>WindowState=FormWindowState.Minimized);
        maximize=ControlButton("最大化","\uE922",()=>WindowState=WindowState==FormWindowState.Maximized
            ?FormWindowState.Normal:FormWindowState.Maximized);
        close=ControlButton("关闭","\uE8BB",Close);
        close.CloseButton=true;
    }

    void ArrangeTabs(FluentButton brand,int width){
        const int step=147;
        bool logoOnly=width<1000;
        int drag=logoOnly?22:36;
        int right=width-3*CaptionWidth-12;
        int hubWidth=width>=1100?104:62;
        int toolsWidth=width>=1100?94:44;
        int bell=right-207-drag-hubWidth-toolsWidth>=tabs.Count*step+132?132:68;
        Place(notifications,right-bell,7,bell,38);
        Place(hubTab,right-bell-hubWidth,7,hubWidth-4,38);
        Place(toolsButton,right-bell-hubWidth-toolsWidth,7,toolsWidth-4,38);
        bool compact=right-bell-hubWidth-toolsWidth-207-drag<tabs.Count*135;
        Place(brand,8,4,logoOnly?46:compact?119:177,44);
        if(tabs.Count==0)return;
        int x=S(logoOnly?68:compact?142:207),space=toolsButton.Left-x-S(drag);
        // Keep equal tab widths when possible. In narrow windows distribute the
        // spare room evenly after reserving the measured name of each client.
        int[]? names=null;
        int padding=0;
        if(space<S(step)*tabs.Count){
            using var g=nav.CreateGraphics();
            names=Client.All.Select(a=>TextRenderer.MeasureText(g,a.Name,ClientFont,Size.Empty,TextFormatFlags.NoPadding).Width).ToArray();
            padding=(space-names.Sum())/tabs.Count;
        }
        for(int i=0;i<Client.All.Length;i++){
            int advance=names==null?S(step):names[i]+padding;
            tabs[Client.All[i]].SetBounds(x,S(8),advance-S(4),S(36));
            x+=advance;
        }
    }

    void ArrangeCaption(){
        int right=ClientSize.Width;
        void PlaceRight(FluentButton b,int index)=>b.SetBounds(right-S(index*CaptionWidth),0,
            S(index*CaptionWidth)-S((index-1)*CaptionWidth),S(HeaderHeight));
        PlaceRight(close,1);PlaceRight(maximize,2);PlaceRight(minimize,3);
        bool full=WindowState==FormWindowState.Maximized;
        string title=full?"还原":"最大化";
        if(maximize.Text!=title){
            maximize.Symbol=full?"\uE923":"\uE922";
            maximize.Text=title;
            tips.SetToolTip(maximize,title);
        }
    }

    bool HandleTitleBar(ref Message m){
        // Do not let PrintWindow / DrawToBitmap draw a legacy caption over the strip.
        if(m.Msg==WM_PRINT)m.LParam&=~PRF_NONCLIENT;
        if(m.Msg==WM_NCCALCSIZE && m.WParam!=0){
            // Preserve the system resize frame on the other edges. When maximized
            // the invisible frame lies outside the monitor on all four sides.
            int left=Marshal.ReadInt32(m.LParam),top=Marshal.ReadInt32(m.LParam,4);
            base.WndProc(ref m);
            int inset=Windows.IsZoomed(m.HWnd)?Marshal.ReadInt32(m.LParam)-left:0;
            Marshal.WriteInt32(m.LParam,4,top+inset);
            m.Result=0;
            return true;
        }
        if(m.Msg!=WM_NCHITTEST)return false;
        var p=PointToClient(new Point(unchecked((int)m.LParam)));
        if(p.Y<0 || p.Y>=nav.Height || p.X<0 || p.X>=ClientSize.Width)return false;
        if(p.Y<S(5) && !Windows.IsZoomed(m.HWnd))
            m.Result=p.X<S(8)?HTTOPLEFT:p.X>=ClientSize.Width-S(8)?HTTOPRIGHT:HTTOP;
        else m.Result=nav.GetChildAtPoint(p)==null?HTCAPTION:HTCLIENT;
        return true;
    }
}
