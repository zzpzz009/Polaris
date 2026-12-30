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

        var cards = Send([
            Row("my-drawing", SkillOwner.Central) with { SelfMaintained = true,
                Intro = new("绘制图纸", "将尺寸标记在图纸上。", "design"), Description = "Original English" },
            Row("remote", SkillOwner.Upstream) with { AutoUpdate = true,
                Intro = new("远程工具", "检查上游的更新。", "tools"), Source = "github.com/example/shop/skills/remote" },
            Row("manual", SkillOwner.Upstream), Row("collected", SkillOwner.Central) with { CanSelfVersion = true }
        ]);
        await Check("cards", cards, """
            get('#results.card-grid').querySelectorAll('button.skill-card').length,
            get('[data-skill=my-drawing] .origin').textContent === '自制',
            get('[data-skill=remote] .origin').textContent.includes('自动更新'),
            get('[data-skill=manual] .origin').textContent === '第三方仓库',
            get('[data-skill=collected] .origin').textContent === '来源待确认',
            !get('#results').textContent.includes('Original English')
            """, "4/0/4/true/true/true/true/true");
        await Check("Chinese search and detail", """
            get('input').value = '尺寸';
            get('input').dispatchEvent(new Event('input'));
            get('#results .item').click();
            """, """
            get('#results').querySelectorAll('.item').length,
            get('#panel .intro-text').textContent === '将尺寸标记在图纸上。',
            get('#panel .skill-id').textContent
            """, "4/0/1/true/my-drawing");
        await Check("subscription filter", """
            get('#close').click();
            get('input').value = '';
            get('input').dispatchEvent(new Event('input'));
            get('#state-filter').value = 'auto';
            get('#state-filter').dispatchEvent(new Event('change'));
            get('#results .item').click();
            """, """
            get('#results').querySelectorAll('.item').length,
            get('#panel .repo strong').textContent
            """, "4/0/1/github.com/example/shop");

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
