using System.Diagnostics;

namespace Workspace;

internal sealed partial class Shell
{
    FluentButton toolsButton=null!;

    void SetupTools(){
        toolsButton=ActionButton("工具",Paper,Ink,ShowToolMenu);
        toolsButton.Content=(g,b)=>DrawSegment(g,b);
        nav.Controls.Add(toolsButton);
        tips.SetToolTip(toolsButton,"工具 · CC Switch、Antigravity Manager 和技能管理中心");
    }

    void ShowToolMenu(){
        var menu=ToolsMenu();
        SetSegment(toolsButton,true);
        menu.Closed+=(_,_)=>SetSegment(toolsButton,false);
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
        var center=Path.Combine(AppContext.BaseDirectory,"SkillCenter","SkillCenter.exe");
        if(File.Exists(center)){
            MenuItem(menu,"技能管理中心","\uE8F1",()=>{
                try{
                    Process.Start(new ProcessStartInfo(center){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(center)!})?.Dispose();
                }catch(Exception ex){
                    MessageBox.Show(this,ex.Message,"无法打开技能管理中心",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
            });
        }else MenuItem(menu,"技能管理中心","\uE8F1",badge:"未安装");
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
