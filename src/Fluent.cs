using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class Shell
{
    static readonly Color Ink=Color.FromArgb(25,36,55), Muted=Color.FromArgb(86,101,123),
        Paper=Color.FromArgb(245,247,251), Accent=Color.FromArgb(29,93,191),
        Tint=Color.FromArgb(231,240,255), Line=Color.FromArgb(220,226,235);
    static readonly Font Body=new("Microsoft YaHei UI",9), Strong=new("Microsoft YaHei UI",10,FontStyle.Bold),
        Caption=new("Microsoft YaHei UI",8.5f), ClientFont=new("Segoe UI",10,FontStyle.Bold),
        BrandFont=new("Segoe UI",15,FontStyle.Bold), CardFont=new("Segoe UI",13,FontStyle.Bold),
        HeroFont=new("Microsoft YaHei UI",22,FontStyle.Bold),
        Symbols=new("Segoe Fluent Icons",11), BigSymbols=new("Segoe Fluent Icons",19);
    internal static readonly string VersionLabel="v"+typeof(Shell).Assembly.GetName().Version!.ToString(3);
    const TextFormatFlags Wrap=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl;
    static Color Mix(Color a,Color b,int percent)=>Color.FromArgb(
        a.R+(b.R-a.R)*percent/100,a.G+(b.G-a.G)*percent/100,a.B+(b.B-a.B)*percent/100);
    static GraphicsPath Rounded(RectangleF r,float radius){
        var path=new GraphicsPath();
        float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        path.AddArc(r.Left,r.Top,d,d,180,90);
        path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    static void Box(Graphics g,Rectangle bounds,float radius,Color fill,Color? stroke=null){
        using var path=Rounded(new RectangleF(bounds.X+.5f,bounds.Y+.5f,bounds.Width-1,bounds.Height-1),radius);
        using var brush=new SolidBrush(fill);
        g.FillPath(brush,path);
        if(stroke.HasValue){using var pen=new Pen(stroke.Value);g.DrawPath(pen,path);}
    }
    static void Write(Graphics g,string value,Font font,Color color,Rectangle bounds,TextFormatFlags align=TextFormatFlags.Left)=>
        TextRenderer.DrawText(g,value,font,bounds,color,TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|
            TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|align);

    // Keep the native button role, focus handling and keyboard activation.
    sealed class FluentButton:Button
    {
        internal Action<Graphics,FluentButton>? Content;
        internal string Symbol="";
        internal Color? Border;
        internal int Radius=7;
        internal bool CloseButton;
        bool hover,down;
        internal Color GlyphColor=>CloseButton && hover?Color.White:ForeColor;
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=down=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor??Color.White);
            float scale=DeviceDpi/96f;
            var fill=Enabled && (hover||down)?Mix(BackColor,BackColor==Accent?Ink:Accent,down?17:8):BackColor;
            if(CloseButton && hover)fill=Color.FromArgb(196,43,28);
            Box(g,ClientRectangle,Radius*scale,fill,hover && Border.HasValue?Mix(Border.Value,Accent,42):Border);
            if(Content!=null)Content(g,this);
            else{
                var color=Enabled?ForeColor:Color.FromArgb(146,157,174);
                int ix=Symbol.Length==0?0:(int)(22*scale);
                var rect=ClientRectangle;
                if(ix>0){
                    int width=TextRenderer.MeasureText(g,Text,Font,Size.Empty,TextFormatFlags.NoPadding).Width;
                    int x=Math.Max(0,(Width-ix-width)/2);
                    Write(g,Symbol,Symbols,color,new Rectangle(x,0,ix,Height));
                    rect=new Rectangle(ix,0,Width-ix,Height);
                }
                Write(g,Text,Font,color,rect,TextFormatFlags.HorizontalCenter);
            }
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3));
        }
    }

    static FluentButton ActionButton(string text,Color bg,Color fg,Action action,string symbol="",bool border=false){
        var b=new FluentButton{Text=text,FlatStyle=FlatStyle.Flat,BackColor=bg,ForeColor=fg,Cursor=Cursors.Hand,
            Font=Body,UseVisualStyleBackColor=false,UseMnemonic=false,Symbol=symbol,Border=border?Line:null};
        b.FlatAppearance.BorderSize=0;
        b.Click+=(_,_)=>action();
        return b;
    }

    void Mark(Graphics g,Client app,int x,int y,int size,bool connected=false){
        var state=g.Save();
        g.TranslateTransform(x,y);
        g.ScaleTransform(size/32f,size/32f);
        using var pen=new Pen(Color.White,2.4f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        if(app.Id=="codex"){
            using var path=Rounded(new RectangleF(0,0,32,32),9);
            using var blue=new LinearGradientBrush(new Point(3,0),new Point(31,32),Color.FromArgb(51,156,250),Color.FromArgb(37,76,200));
            g.FillPath(blue,path);
            g.DrawLines(pen,new Point[]{new(8,10),new(14,16),new(8,22)});
            g.DrawLine(pen,17,22,24,22);
        }else if(app.Id=="claude"){
            g.TranslateTransform(16,16);
            using var ray=new SolidBrush(Color.FromArgb(215,99,54));
            for(int i=0;i<13;i++){
                g.FillPolygon(ray,new PointF[]{new(-1.5f,0),new(-2,-14-i%3),new(1.7f,-14-i%3),new(1.6f,0)});
                g.RotateTransform(360f/13);
            }
        }else{
            using var purple=new LinearGradientBrush(new Point(1,28),new Point(30,10),Color.FromArgb(30,161,240),Color.FromArgb(119,65,215));
            using var arc=new Pen(purple,5.6f){StartCap=LineCap.Round,EndCap=LineCap.Round};
            using var path=new GraphicsPath();
            path.AddBezier(3,26,10,26,10,6,16,6);
            path.AddBezier(16,6,22,6,22,26,29,26);
            g.DrawPath(arc,path);
        }
        g.Restore(state);
        if(connected){
            using var green=new SolidBrush(Color.FromArgb(17,145,98));
            g.FillEllipse(Brushes.White,x+size-S(9),y+size-S(9),S(11),S(11));
            g.FillEllipse(green,x+size-S(7),y+size-S(7),S(7),S(7));
        }
    }

    void Tab(Graphics g,FluentButton b,Client? app,int count){
        bool selected=app==null?side.Visible:active==app;
        Color accent=app?.Color??Accent;
        int y=(b.Height-S(20))/2;
        var text=app?.Name??"通知中心";
        var font=app==null?Body:ClientFont;
        int extra=count==0?0:S(32);
        int labelWidth=Math.Min(b.Width-S(42)-extra,TextRenderer.MeasureText(g,text,font,Size.Empty,TextFormatFlags.NoPadding).Width+S(2));
        bool bellOnly=app==null && b.Width<S(100);
        if(bellOnly)labelWidth=0;
        int iconSpace=S(bellOnly?20:28);
        int x=(b.Width-iconSpace-labelWidth-extra)/2;
        if(app==null)Write(g,"\uEA8F",Symbols,Accent,new Rectangle(x,0,S(20),b.Height));
        else Mark(g,app,x,y,S(20),Docks.ContainsKey(app));
        if(!bellOnly)Write(g,text,font,selected?Ink:Muted,new Rectangle(x+iconSpace,0,labelWidth,b.Height));
        if(count>0){
            var badge=new Rectangle(x+iconSpace+S(7)+labelWidth,y,S(25),S(20));
            Box(g,badge,S(10),accent);
            Write(g,count>99?"99+":count.ToString(),Caption,Color.White,badge,TextFormatFlags.HorizontalCenter);
        }
        if(selected && app!=null)Box(g,new Rectangle(b.Width/2-S(15),b.Height-S(4),S(30),S(3)),S(2),accent);
    }

    class Surface:Panel
    {
        internal Surface(){DoubleBuffered=true;ResizeRedraw=true;}
    }
    readonly List<FluentButton> launchers=[];
    void BuildHome(){
        var all=ActionButton("接入已打开的窗口",Accent,Color.White,AttachOpen,"\uE8A7");
        home.Controls.Add(all);
        foreach(var app in Client.All){
            var card=ActionButton(app.Name,Color.White,Ink,()=>Open(app),border:true);
            card.Radius=12;
            card.AccessibleName="打开 "+app.Name;
            card.Content=(g,b)=>{
                bool ready=Docks.ContainsKey(app);
                int pad=S(18);
                Mark(g,app,pad,pad,S(34),ready);
                Write(g,"\uE72A",Symbols,Muted,new Rectangle(b.Width-pad-S(18),pad,S(20),S(20)));
                Write(g,app.Name,CardFont,Ink,new Rectangle(pad,S(62),b.Width-pad*2,S(26)));
                Write(g,ready?"已接入 · 切换窗口":"打开客户端",Body,ready?Color.FromArgb(13,114,84):Muted,
                    new Rectangle(pad,S(91),b.Width-pad*2,S(22)));
            };
            launchers.Add(card);
            home.Controls.Add(card);
        }
        Rectangle banner=default;
        void LayoutHome(){
            int w=Math.Min(S(880),home.Width-S(64));
            if(w<S(300))return;
            int x=(home.Width-w)/2,y=Math.Max(S(10),(home.Height-S(414))/2);
            banner=new Rectangle(x,y,w,S(208));
            all.SetBounds(x+S(30),y+S(134),S(178),S(39));
            int step=(w+S(14))/3;
            for(int i=0;i<3;i++)launchers[i].SetBounds(x+i*step,y+S(226),i==2?w-2*step:step-S(14),S(133));
            home.Invalidate();
        }
        home.Resize+=(_,_)=>LayoutHome();
        home.Paint+=(_,e)=>{
            if(banner.IsEmpty)return;
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Landscape(g,banner);
            int x=banner.Left+S(30),y=banner.Top;
            Write(g,"工作台",HeroFont,Ink,new Rectangle(x,y+S(32),S(285),S(49)));
            Write(g,"选择客户端，或接入正在运行的窗口。",Body,Muted,new Rectangle(x,y+S(84),S(290),S(26)));
            Write(g,"\uE946",Symbols,Muted,new Rectangle(banner.Left+S(3),y+S(379),S(20),S(23)));
            Write(g,"退出工作台后，已接入的窗口将回到桌面。",Body,Muted,new Rectangle(banner.Left+S(26),y+S(379),banner.Width-S(30),S(23)));
        };
        LayoutHome();
    }

    void Landscape(Graphics g,Rectangle r){
        var state=g.Save();
        using var shape=Rounded(r,S(15));
        g.SetClip(shape,CombineMode.Intersect);
        using var sky=new LinearGradientBrush(r,Color.FromArgb(234,242,255),Color.FromArgb(159,197,252),0f);
        g.FillPath(sky,shape);
        g.TranslateTransform(r.Right,r.Bottom);
        g.ScaleTransform(Math.Min(r.Width/800f,DeviceDpi/96f),r.Height/208f);
        using var orbit=new Pen(Color.FromArgb(118,255,255,255),1.2f);
        for(int i=0;i<3;i++)g.DrawEllipse(orbit,-455+i*38, -193+i*29,750-i*70,345-i*44);
        void Facet(int hex,params Point[] points){
            using var brush=new SolidBrush(Color.FromArgb(255,Color.FromArgb(hex)));
            g.FillPolygon(brush,points);
        }
        Facet(0x9ABEF6,new(-590,0),new(-363,-74),new(-276,-32),new(-95,-107),new(0,-81),new(0,0));
        Facet(0x82ABF3,new(-434,0),new(-260,-117),new(-197,-89),new(-94,0));
        Facet(0xD5E8FF,new(-434,0),new(-260,-117),new(-297,-58));
        Facet(0x547FE0,new(-352,0),new(-162,-151),new(0,-23),new(0,0));
        Facet(0xE2F2FF,new(-352,0),new(-162,-151),new(-214,-81),new(-246,-72));
        Facet(0x96B6FC,new(-162,-151),new(-196,-74),new(-245,0),new(-352,0));
        Facet(0x385EC4,new(-285,0),new(-57,-95),new(0,-70),new(0,0));
        Facet(0x6E98F0,new(-285,0),new(-57,-95),new(-121,-35));
        Facet(0x334DA7,new(-161,0),new(0,-65),new(0,0));
        foreach(var (x,y,k) in new[]{(-254,-158,19),(-333,-127,6),(-73,-156,7),(-388,-104,5)}){
            g.FillPolygon(Brushes.White,new Point[]{new(x,y-k),new(x+3,y-2),new(x+k,y),new(x+3,y+2),
                new(x,y+k),new(x-3,y+2),new(x-k,y),new(x-3,y-2)});
        }
        g.Restore(state);
    }
}
