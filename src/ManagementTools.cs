using System.Diagnostics;

namespace Workspace;

internal sealed partial class Shell
{
    FluentButton toolsButton=null!;

    void SetupTools(){
        toolsButton=ActionButton("工具",Paper,Ink,ShowToolMenu);
        toolsButton.Content=(g,b)=>{
            bool compact=b.Width<S(80);
            Write(g,"\uE90F",Symbols,Accent,compact?b.ClientRectangle:new(S(7),0,S(20),b.Height),TextFormatFlags.HorizontalCenter);
            if(compact)return;
            Write(g,"工具",Body,Ink,new(S(31),0,S(34),b.Height),TextFormatFlags.HorizontalCenter);
            Write(g,"\uE70D",CaptionGlyph,Muted,new(S(67),0,S(16),b.Height),TextFormatFlags.HorizontalCenter);
        };
        nav.Controls.Add(toolsButton);
        tips.SetToolTip(toolsButton,"工具 · CC Switch 和 Antigravity Manager");
    }

    void ShowToolMenu(){
        var menu=ToolsMenu();
        menu.Closed+=(_,e)=>BeginInvoke(()=>{
            menu.Dispose();
            if(e.CloseReason==ToolStripDropDownCloseReason.Keyboard)ReturnClientFocus(toolsButton);
        });
        menu.Show(toolsButton,new Point(0,toolsButton.Height+S(6)));
    }

    internal ContextMenuStrip ToolsMenu(){
        var menu=PopupMenu();
        foreach(string name in new[]{"CC Switch","Antigravity Manager"}){
            var link=FindShortcut(name);
            if(link==null){
                MenuItem(menu,name,"\uE8A7",badge:"未找到");
                continue;
            }
            var item=MenuItem(menu,name,"\uE8A7",()=>{
                try{Process.Start(new ProcessStartInfo(link){UseShellExecute=true})?.Dispose();}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"无法打开 "+name,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            });
            try{
                using var icon=Icon.ExtractAssociatedIcon(link);
                if(icon==null)continue;
                var image=icon.ToBitmap();
                item.Image=image;
                item.Disposed+=(_,_)=>image.Dispose();
            }catch(Exception){ /* Keep the launch glyph when a shortcut has no readable icon. */ }
        }
        return menu;
    }

    static string? FindShortcut(string name){
        foreach(var folder in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}){
            string root=Environment.GetFolderPath(folder);
            if(root.Length==0)continue;
            foreach(string dir in new[]{root,Path.Combine(root,name)}){
                var path=Path.Combine(dir,name+".lnk");
                if(File.Exists(path))return path;
            }
        }
        return null;
    }
}
