namespace Workspace;

internal sealed partial class ClaudeClient
{
    internal override void DrawIcon(Graphics g){
        g.TranslateTransform(16,16);
        using var ray=new SolidBrush(Color.FromArgb(215,99,54));
        for(int i=0;i<13;i++){
            g.FillPolygon(ray,new PointF[]{new(-1.5f,0),new(-2,-14-i%3),new(1.7f,-14-i%3),new(1.6f,0)});
            g.RotateTransform(360f/13);
        }
    }
}
