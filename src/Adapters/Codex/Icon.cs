using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class CodexClient
{
    internal override void DrawIcon(Graphics g){
        using var pen=new Pen(Color.White,2.4f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        using var path=Shell.Rounded(new RectangleF(0,0,32,32),9);
        using var blue=new LinearGradientBrush(new Point(3,0),new Point(31,32),Color.FromArgb(51,156,250),Color.FromArgb(37,76,200));
        g.FillPath(blue,path);
        g.DrawLines(pen,new Point[]{new(8,10),new(14,16),new(8,22)});
        g.DrawLine(pen,17,22,24,22);
    }
}
