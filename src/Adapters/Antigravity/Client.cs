using System.Diagnostics;

namespace Workspace;

internal sealed partial class AntigravityClient():Client(30,"antigravity","Antigravity",Color.FromArgb(101,79,192))
{
    static string Executable=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Programs\antigravity\Antigravity.exe");
    // Cross-process child focus can accept raw keys while losing Chinese composition.
    internal override bool NativeSurface=>true;
    internal override bool AlignContent=>true;
    internal override string RenderLayerClass=>"Intermediate D3D Window";
    internal override bool Matches(string path)=>path.Equals(Executable,StringComparison.OrdinalIgnoreCase);
    internal override void Launch()=>Process.Start(new ProcessStartInfo(Executable){UseShellExecute=true});
}
