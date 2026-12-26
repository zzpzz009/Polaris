using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class AntigravityClient
{
    internal override void DrawIcon(Graphics g){
        using var purple=new LinearGradientBrush(new Point(1,28),new Point(30,10),Color.FromArgb(30,161,240),Color.FromArgb(119,65,215));
        using var arc=new Pen(purple,5.6f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        using var path=new GraphicsPath();
        path.AddBezier(3,26,10,26,10,6,16,6);
        path.AddBezier(16,6,22,6,22,26,29,26);
        g.DrawPath(arc,path);
    }
}
