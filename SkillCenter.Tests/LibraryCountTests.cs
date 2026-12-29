using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Windows.Interop;

namespace SkillCenter;

internal static class LibraryCountTests
{
    // Use the packaged page and a private, temporary profile. No Skillshare server or real catalog.
    internal static async Task Run(string temp)
    {
        using var host = new HwndSource(new HwndSourceParameters("Library count test") { WindowStyle = 0 });
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(temp, "webview"));
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.BrowserProcessExited += (_, _) => exited.TrySetResult();
        var controller = await env.CreateCoreWebView2ControllerAsync(host.Handle);
        try
        {
            controller.Bounds = new(0, 0, 1100, 600);
            var view = controller.CoreWebView2;
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            view.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            view.NavigateToString(Library.Page());
            if (!await loaded.Task || await view.ExecuteScriptAsync("typeof window.receive") != "\"function\"")
                throw new InvalidOperationException("Library page did not load window.receive");
            await CheckCounts(view);
        }
        finally
        {
            controller.Close();
            // The test runner deletes temp immediately after the suite exits.
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
    }

    static async Task CheckCounts(CoreWebView2 view)
    {
        var agent = new CatalogAgent("a", "Code", "code", "X:/skills", "copy", true, false);
        var plugin = new SkillOwner("plugin", "插件", "tools", "1.0", "已启用", [], [], "sample");
        var builtin = new SkillOwner("builtin", "Codex 内置", "Codex", "", "内置", [], [], "Codex");

        static CatalogRow Row(string name, SkillOwner owner)
        {
            bool managed = owner.Kind is "central" or "upstream";
            return new(name, managed, managed ? name : "", name, "", "1.0", "", "",
                [new("a", "X:/skills/" + name, "1.0", "", "", false, 1, "")], [], []) { Owner = owner };
        }

        string Send(List<CatalogRow> rows)
        {
            var data = new CatalogData("test", [agent], rows, []);
            var json = JsonSerializer.Serialize(new { state = "ready", data }, JsonSerializerOptions.Web);
            return $"window.receive({json});";
        }

        const string externalCount = "get('#open-external span').innerText";
        async Task Check(string scenario, string action, string details, string expected)
        {
            var actual = await view.ExecuteScriptAsync($$"""
                (() => {
                    const get = selector => document.querySelector(selector);
                    {{action}}
                    return [get('[data-page="library"] b').innerText, get('[data-page="inbox"] b').innerText,
                            {{details}}].join('/');
                })()
                """);
            if (actual == "null")
                throw new InvalidOperationException($"Library counts {scenario}: page controls unavailable");
            var fields = details == externalCount ? "external" : "open/members";
            if (actual != JsonSerializer.Serialize(expected))
                throw new InvalidOperationException(
                    $"Library counts {scenario} (library/inbox/{fields}): expected {expected}, actual {actual}");
            Console.WriteLine("OK library counts " + scenario);
        }

        var external = Enumerable.Range(1, 6).Select(i => Row($"tool-{i}", plugin)).ToList();
        await Check("external-only", Send(external), externalCount, "0/0/6");
        await Check("mixed", Send([.. external.Take(5), Row("built-in", builtin),
            Row("first", SkillOwner.Central), Row("second", SkillOwner.Upstream),
            Row("single", SkillOwner.Local), Row("skipped", SkillOwner.Local) with { Hold = "ignored" },
            Row("custom", SkillOwner.Local) with { Hold = "independent" }]), externalCount, "2/1/6");

        // One collapsed local series still contains three distinct skills.
        var series = Send([Row("pack", SkillOwner.Local), Row("pack-one", SkillOwner.Local),
            Row("pack-two", SkillOwner.Local)]);
        const string group = "#results details.skill-group";
        const string members = $"get('{group}').open, get('{group}').querySelectorAll('.item').length";
        const string toggle = $"get('{group} summary').click();";
        await Check("collapsed", series + "get('[data-page=inbox]').click();", members, "0/3/false/3");
        await Check("expanded", toggle, members, "0/3/true/3");
        await Check("refolded", toggle, members, "0/3/false/3");
    }
}
