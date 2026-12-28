using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class Shell
{
    sealed class MenuSurface(Shell shell):ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)=>e.Graphics.Clear(Color.White);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
            var bounds=e.ToolStrip.ClientRectangle;
            if(bounds.Width<2 || bounds.Height<2)return;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using var path=Rounded(new RectangleF(.5f,.5f,bounds.Width-1,bounds.Height-1),shell.S(11));
            using var border=new Pen(Line);
            e.Graphics.DrawPath(border,path);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e){
            using var pen=new Pen(Line);
            int y=e.Item.Height/2;
            e.Graphics.DrawLine(pen,shell.S(12),y,e.Item.Width-shell.S(12),y);
        }
    }

    ContextMenuStrip PopupMenu(){
        var menu=new ContextMenuStrip{
            ShowImageMargin=false,ShowCheckMargin=false,ShowItemToolTips=false,BackColor=Color.White,
            Font=Body,Renderer=new MenuSurface(this),
            MinimumSize=new Size(S(282),0),MaximumSize=new Size(S(282),0)
        };
        menu.SizeChanged+=(_,_)=>{
            if(menu.Width<2 || menu.Height<2)return;
            using var shape=Rounded(menu.ClientRectangle,S(11));
            menu.Region=new Region(shape);
        };
        return menu;
    }

    // Preserve native menu keyboard handling, accessible names and submenu placement.
    sealed class MenuRow(Shell shell,string text,string glyph,Client? client,string badge,bool ready):ToolStripMenuItem(text)
    {
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            int D(int n)=>shell.S(n);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool hover=Enabled && (Selected || Pressed);
            if(hover)Box(g,new(0,D(2),Width,Height-D(4)),D(7),Tint);
            var icon=new Rectangle(D(11),0,D(21),Height);
            if(client!=null)shell.Mark(g,client,D(12),(Height-D(19))/2,D(19));
            else if(Image is {} image)g.DrawImage(image,D(12),(Height-D(19))/2,D(19),D(19));
            else Write(g,glyph,Symbols,hover?Accent:Muted,icon,TextFormatFlags.HorizontalCenter);
            int end=Width-D(11);
            if(HasDropDownItems){
                end-=D(14);
                Write(g,"\uE76C",Symbols,Muted,new(end,0,D(16),Height),TextFormatFlags.HorizontalCenter);
                end-=D(9);
            }
            if(badge!=""){
                int w=TextRenderer.MeasureText(g,badge,Caption,Size.Empty,TextFormatFlags.NoPadding).Width+D(16);
                end-=w;
                var area=new Rectangle(end,(Height-D(22))/2,w,D(22));
                Box(g,area,D(11),ready?Color.FromArgb(229,247,239):Color.FromArgb(238,241,246));
                Write(g,badge,Caption,ready?Color.FromArgb(16,119,81):Muted,area,TextFormatFlags.HorizontalCenter);
                end-=D(6);
            }
            Write(g,Text??"",client!=null?ClientFont:Enabled?Body:Caption,Enabled?hover?Accent:Ink:Muted,
                new(D(41),0,end-D(41),Height));
        }
    }

    ToolStripMenuItem MenuItem(ContextMenuStrip menu,string text,string glyph="",Action? click=null,
        Client? client=null,string badge="",bool ready=false){
        var item=new MenuRow(this,text,glyph,client,badge,ready){
            AutoSize=false,Size=new(S(270),S(client==null?35:39)),Margin=new Padding(S(6),0,S(6),0),
            AccessibleName=badge==""?text:text+" · "+badge,Enabled=click!=null || client!=null
        };
        if(click!=null)item.Click+=(_,_)=>click();
        menu.Items.Add(item);
        return item;
    }

    internal ContextMenuStrip NotificationMenu(bool fromTray){
        var menu=PopupMenu();
        // AboveRight measures the menu before Opening. Only the reusable tray menu
        // needs to rebuild its contents at opening time.
        if(!fromTray){
            RefreshSources();
            PopulateSettings(menu);
            return menu;
        }
        menu.Opening+=(_,e)=>{
            while(menu.Items.Count>0)menu.Items[0].Dispose();
            RefreshSources();
            MenuItem(menu,"打开通知中心","\uEA8F",ShowInbox);
            menu.Items.Add(new ToolStripSeparator());
            PopulateSettings(menu);
            menu.Items.Add(new ToolStripSeparator());
            MenuItem(menu,"退出工作台","\uE7E8",Close);
            e.Cancel=false;
        };
        return menu;
    }
}
