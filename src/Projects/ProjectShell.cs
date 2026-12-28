namespace Workspace;

internal sealed partial class Shell
{
    const string ProjectSymbol="\uE8B7";
    FluentButton projectTab=null!;
    System.Windows.Forms.Integration.ElementHost? projectHost;
    ProjectBoard? projectPage;
    internal ProjectBoard? ProjectPage=>projectPage;
    long nextProjectCheck;
    int projectCount;
    string projectNotice="";

    void SetupProjects(){
        projectTab=ActionButton("项目中心",Paper,Muted,ShowProjects);
        projectTab.Content=(g,b)=>DrawSegment(g,b,projectCount);
        nav.Controls.Add(projectTab);
        tips.SetToolTip(projectTab,"项目中心");
    }

    internal void ShowProjects(){
        SelectTab(null);
        side.Visible=false;home.Visible=false;
        SetSegment(notifications,false);
        if(projectHost==null){
            projectPage??=new(UpdateProjectBadge);
            projectHost=new(){Child=projectPage.Frame(),Dock=DockStyle.Fill};
            stage.Controls.Add(projectHost);
        }
        projectHost.Visible=true;projectHost.BringToFront();Arrange();
        SetSegment(projectTab,true);
        status.Text="项目中心";
        if(!test)RefreshProjects(true);
    }

    async void RefreshProjects(bool force){
        nextProjectCheck=Environment.TickCount64+60000;
        try{
            projectPage??=new(UpdateProjectBadge);
            await projectPage.RefreshAsync(force);
        }
        catch(Exception){UpdateProjectBadge(0,"项目数据读取失败");}
    }

    void UpdateProjectBadge(int count,string notice){
        if(IsDisposed || Disposing || (count==projectCount && notice==projectNotice))return;
        projectCount=count;
        projectNotice=notice;
        projectTab.Text=count==0?"项目中心":"项目中心 "+count;
        tips.SetToolTip(projectTab,notice==""?"项目中心":"项目中心 · "+notice);
        projectTab.Invalidate();
        if(side.Visible)DrawFeed();
    }

    void DrawProjectNotice(){
        var b=ActionButton("项目中心 · "+projectNotice,Color.White,Muted,ShowProjects,border:true);
        b.Size=new(S(CardWidth),S(CompactHeight));
        b.Margin=new Padding(0,0,0,S(4));
        b.Content=(g,card)=>{
            Write(g,ProjectSymbol,Symbols,Accent,new(S(9),0,S(20),card.Height));
            Write(g,card.Text,Body,Ink,new(S(33),0,card.Width-S(63),card.Height));
            Write(g,"\uE76C",Symbols,Muted,new(card.Width-S(24),0,S(20),card.Height));
        };
        tips.SetToolTip(b,b.Text);
        rows.Controls.Add(b);
    }
}
