using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class TodayClient
{
    internal override void DrawIcon(Graphics g){
        using var shape=Shell.Rounded(new RectangleF(0,0,32,32),9);
        using var green=new LinearGradientBrush(new Point(0,0),new Point(26,32),Color.FromArgb(32,192,145),Color);
        g.FillPath(green,shape);
        using var pen=new Pen(Color.White,2.5f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        g.DrawLine(pen,10,5,10,8);
        g.DrawLine(pen,22,5,22,8);
        g.DrawLine(pen,8,13,24,13);
        g.DrawLine(pen,16,13,16,25);
    }
}
