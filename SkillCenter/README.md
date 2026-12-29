# 技能管理中心

独立的 Windows x64 WPF 程序，使用 .NET 9 Desktop Runtime。在工作台的「工具」里打开，或直接启动发布目录下的 `SkillCenter/SkillCenter.exe`。整个 SkillCenter 子目录可单独复制使用。移除这个子目录不会删除技能，工具菜单会标为未安装。

## 0.2.0　日常管理

主窗口打开官方 Skillshare 的同步页，右上角「本机盘点与跨端对比」打开独立的只读诊断窗口。首次使用时，Skillshare 的「Skill」页只统计已纳入来源的技能，和本地各目录中发现的总数可能不同。

1. 先用右上角的本机盘点核对同名版本、脚本和来源。不要把已有插件或其他工具维护的目录一起接管。
2. 要纳入管理时，在「目标」中点一个客户端，查看收集清单。收集可能默认勾选多项。先取消全选，再选需要的版本。收集会复制到官方源，选择冲突项可能覆盖同名内容。
3. 「Skill → 更新」检查有上游的包。「同步」按目标预览，确认后再执行。安装、收集、删除、更新和同步都可能更改真实文件。执行中请勿退出。主窗口关闭会结束它启动的本机服务。

## 官方程序与皮肤

需安装 Microsoft Edge WebView2 Runtime，并从[官方发行页](https://github.com/runkids/skillshare/releases)单独安装 Windows 版到 `%LOCALAPPDATA%/Programs/skillshare/skillshare.exe`。用独立的全局源配置，保持现有数据备份。中心不会代跑 init、收集或分发。官方程序按自身规则加载和迁移配置，已有旧版时升级前先备份。缺少官方程序时仍能打开诊断。

中心以全局模式启动官方前台程序，绑定 127.0.0.1:19427，核对监听进程和健康状态，不接管其他服务。端口占用时检查原窗口和残留进程。退出中心后可从原渠道升级官方程序。首次启动新版本可能需要下载对应的官方 UI 资源。

默认使用简体中文和 [Polaris 主题](Skillshare-Polaris.json)。在「设置 → 外观」可以任意切换，也可以从「自定义 → 分享」导入、导出 JSON。初始偏好只写入用户目录中 PolarisSkillCenter/WebView 的独立浏览器配置，不替换官方网页或其他浏览器的设置。首次预置使用 v0.38.10 的浏览器偏好键，升级后如有变化，优先使用官方导入功能。官方原生 UI、配置和技能目录均独立于本程序。

## 只读诊断窗口

1. **盘点**　从当前用户的共享、Codex、Claude Code、Cursor 和三处 Antigravity 候选目录读取。点「扫描记录」核对位置与异常。可用「添加目录」临时查看项目或插件。没有读取依据的客户端标为未验证。
2. **比较**　按名称、说明、类别或路径搜索。文件清单包含脚本、模板、资源和备份，排除 .git。对同名或同一实际路径的技能，在「跨端对比」选择另一份。相同正文不代表包相同。遇到无法读取的文件或包内链接，提示不完整，避免将缺失内容判成删除。
3. **核实**　「兼容记录」只保存手工验证的客户端版本、依据、入口路径、时间和文件摘要，位置为 `%LOCALAPPDATA%/PolarisSkillCenter/observations.json`。请勿填写凭据。入口或内容变化后需复验。客户端升级后也请手动复验，不将命令行记录当作桌面版证据。
4. **预演**　选择一个含 `SKILL.md` 的本地候选目录。当前、候选和基准的声明名称必须能核实且一致，不能仅凭目录同名判断。若有上次分发给该端的独立副本，可选作基准，区分本地修改和双方冲突。缺少基准时只展示差异，已有文件如有变化或缺失，除技能正文的内容替换提示外均标为保留待核。候选拟删除的现有文件须逐项核实，即使有基准也不按扩展名推断可以删除。目录链接被跳过或文件与目录路径冲突时停止预演。预演是读取时的快照，点「重新核对」时如发现候选或基准已变，请核查后重新选择相应目录。快照包括空目录与所有已扫描入口。任一入口或前置元数据读取失败时，先处理「扫描记录」中的问题再刷新。不会下载、同步、删除、修复或运行技能中的文件。
5. **可选工具**　「Skillshare 检查」只在确认后执行你选定的程序。请仅选可信的官方 Windows 独立版。检查会在临时目录复制程序并准备一个合成技能，运行 `version`、`status --json` 和 `sync --dry-run --json`。它不使用真实 Skillshare 配置；临时目录及参数限制不能替代系统安全沙箱。版本或输出不兼容时，其他功能仍可使用。官方程序按原渠道独立升级，升级后请再次检查。

目录名只为发现提供线索。锁文件只作为来源提示，同名、同路径、同内容和实际加载结果分别呈现。清单不监听文件变化。仅识别常用的 YAML 文本字段，元数据读取上限为 64 KiB，内容摘要覆盖整个普通文件。遇到未知链接或共享目录，先确认所有读取者再在原维护工具中改动。

## 构建和检查

在前端仓库运行 `pwsh -NoProfile -File build.ps1 -Stage` 构建工作台及独立程序，`pwsh -NoProfile -File tests/skill-center.ps1` 运行合成目录及离线界面检查。单独打包可运行 `dotnet publish SkillCenter/SkillCenter.csproj -c Release --no-self-contained -o work/skill-center`。

### 字段读取与离线依赖

只根据 YAML 事件读取文本，不执行标签、别名或对象构造。名称按文本核对，未加引号的 YAML 空值（~、null、Null、NULL）不能用作名称。重复键、SKILL.md 任意位置的非法 UTF-8 和无法解析的名称会阻止预演。人工记录的读取和保存、所选程序与探测临时目录均检查上级路径和盘根，遇到目录链接、替代盘符或技能包内路径时停止对应操作。为兼容历史技能，在解析失败处遇到以字母或数字开头、含冒号空格的未加引号单行 description 时，仅将这一行的说明内容按字符串重读。磁盘文件保持原样。

构建使用 [YamlDotNet 18.1.2](https://www.nuget.org/packages/YamlDotNet/18.1.2) 的 net8.0 程序集。升级依赖时，下载对应 nupkg，运行 `dotnet nuget verify --all` 核验签名，提取 `lib/net8.0/YamlDotNet.dll` 到 vendor，同时复制[对应提交的 MIT 许可证](https://github.com/aaubry/YamlDotNet/blob/96e95091cd4f554fe0e6b5adfdd78032aed87272/LICENSE.txt)，重跑离线构建与专项检查。此次 nupkg 的 SHA256 为 `96EAEBF79675B8A13E6C4ADD85E1FA1E327ADAE950ACEEDCC008FD46D70D33CF`，DLL 的 SHA256 为 `5109F3F730680F50213B9AE20F70C964189D99102AE26A92B5D73FFAEFE8BE49`。

WebView2 使用 [Microsoft.Web.WebView2 1.0.4443.33](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4443.33) 已验证签名的 NuGet 包。包 SHA256 为 A570CB0767DB31C525040C4F889AA32CEDBD71FF92D5FC2E0E98B85F9530D44B。离线引用 lib_manual/netcoreapp3.0 下 Core、Wpf 和 runtimes/win-x64/native 下的 Loader，附带 LICENSE 及 NOTICE。未随包分发官方 Skillshare。
