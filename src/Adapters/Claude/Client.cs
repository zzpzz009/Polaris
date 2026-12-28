namespace Workspace;

internal sealed partial class ClaudeClient():Client(20,"claude","Claude",Color.FromArgb(190,72,17))
{
    const string AppId="Claude_pzs8sxrjxfjjc!Claude";
    internal override bool Matches(string path)=>Path.GetFileName(path).Equals("claude.exe",StringComparison.OrdinalIgnoreCase)
        && InPackage(path,AppId);
    internal override void Launch()=>LaunchPackage(AppId);
}
