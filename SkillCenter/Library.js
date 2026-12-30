'use strict';

const $ = selector => document.querySelector(selector);
const pages = {
    library: { name: '技能库', filter: '全部', query: '', owner: 'all', state: 'all' },
    providers: { name: '外部提供', filter: '全部', query: '', owner: 'all', package: '', origin: '' },
    inbox: { name: '待纳管', filter: '待处理', query: '' },
    agents: { name: '智能体', filter: '全部', query: '' }
};
let data, agents, central, providers, discovered, currentAgent, series;
let page = 'library', selected = '';
let scroll = 0, panelScroll = 0;

// Only trusted literals choose tags, classes and actions. All catalog text is appended as text.
function el(tag, cls, ...children) {
    const node = document.createElement(tag);
    node.className = cls;
    node.append(...children);
    return node;
}
const span = (cls, ...children) => el('span', cls, ...children);
const div = (cls, ...children) => el('div', cls, ...children);

function button(cls, handler, ...children) {
    const b = el('button', cls, ...children);
    b.addEventListener('click', handler);
    return b;
}

function post(action, id = '') {
    try {
        const command = { action, id };
        if (action === 'target' && selected && data.rows.some(r => r.id === selected && !external(r)))
            command.row = selected;
        window.chrome.webview.postMessage(command);
    } catch {
        status('无法连接技能管理中心，请重新打开窗口。');
    }
}

function action(label, name, id = '', cls = 'btn') {
    const b = button(cls, () => post(name, id), label);
    b.dataset.action = name;
    return b;
}

function navState() {
    $('#alerts')?.remove();
    $('#crumb').textContent = pages[page].name;
    const counts = data && {
        library: central.length,
        inbox: discovered.filter(r => !r.hold).length,
        agents: data.agents.filter(a => !a.shared).length
    };
    for (const b of document.querySelectorAll('[data-page]')) {
        const key = b.dataset.page;
        b.disabled = !data;
        b.setAttribute('aria-current', key === (page === 'providers' ? 'library' : page) ? 'page' : 'false');
        b.querySelector('b').textContent = counts ? counts[key] : '';
    }
    $('#version').textContent = data?.version ? 'Skillshare ' + data.version : '';
}

function status(message, loading = false, pending = false) {
    data = null;
    navState();
    $('#panel').hidden = true;
    $('#page').inert = false;
    const block = div('empty', el('h2', '', pending ? '请核对官方操作结果' : loading ? '正在读取技能库…' : '暂时无法读取技能库'),
        el('p', 'muted', message || ''));
    block.setAttribute('role', loading ? 'status' : 'alert');
    if (pending) block.append(div('bar center', action('返回官方页面', 'advanced'),
        action('已确认操作结束，重新读取', 'confirmed', '', 'btn primary')));
    else if (!loading) block.append(div('bar center', action('重试', 'refresh', '', 'btn primary'),
        action('打开官方界面', 'advanced'), action('只读诊断', 'diagnostics')));
    $('#content').replaceChildren(block);
}

function remember() {
    if (!data) return;
    scroll = $('#page').scrollTop;
    panelScroll = $('.panelbody')?.scrollTop || 0;
}

const ownerNames = { central: '中央管理', upstream: '上游维护', plugin: '插件', builtin: '内置', local: '待纳管' };
const external = r => r.owner?.kind === 'plugin' || r.owner?.kind === 'builtin';
const ownerKind = r => external(r) ? r.owner.kind :
    !r.managed ? 'local' : r.owner?.kind === 'upstream' ? 'upstream' : 'central';

// The migration container carries unrelated client settings, not a service for every imported skill.
const migrated = o => o?.kind === 'plugin' && o.package === 'migrated-settings' && o.origin === 'Antigravity';
function displayRow(r) {
    if (!migrated(r.owner)) return r;
    return { ...r, owner: { ...r.owner, packageServers: r.owner.servers, servers: [] }, copies: r.copies.map(c => ({ ...c, servers: [] })) };
}

function providerRank(r) {
    const state = r.owner.state || '';
    if (state.includes('已启用') || r.owner.kind === 'builtin') return 0;
    return /缓存|未核实|未确认/.test(state) ? 2 : 1;
}

window.receive = payload => {
    remember();
    try {
        if (payload?.state === 'loading') return status(payload.message, true);
        if (payload?.state === 'pending') return status('Skillshare 可能正在修改文件。请在官方页面核对结果，操作结束后再读取最新版本。', false, true);
        if (payload?.state !== 'ready' || !payload.data)
            return status(payload?.message || '未收到目录数据。');
        data = { ...payload.data, rows: payload.data.rows.map(displayRow) };
        agents = new Map(data.agents.map(a => [a.id, a]));
        central = data.rows.filter(r => r.managed && !external(r));
        providers = data.rows.filter(external).sort((a, b) => providerRank(a) - providerRank(b));
        if (!providers.length && page === 'providers') page = 'library';
        discovered = data.rows.filter(r => !r.managed && !external(r));
        series = indexSeries(data.rows);
        // Agent IDs belong to one snapshot only.
        currentAgent = data.agents.find(a => currentAgent && a.path === currentAgent.path && a.target === currentAgent.target)
            || data.agents.find(a => !a.shared) || data.agents[0];
        const expanded = $('.diff')?.open;
        render();
        if (expanded && $('.diff')) $('.diff').open = true;
        $('#page').scrollTop = scroll;
        if ($('.panelbody')) $('.panelbody').scrollTop = panelScroll;
    } catch {
        status('目录数据无法显示，请刷新或查看只读诊断。');
    }
};

function navigate(key, id = '') {
    page = key;
    selected = id;
    render();
    $('#page').scrollTop = 0;
}

function showIntake(id = '') {
    const filter = discovered.some(r => !r.hold) ? '待处理' : '处理记录';
    Object.assign(pages.inbox, { filter, query: '', mcpOnly: false });
    navigate('inbox', id);
    if (id) $('.selected')?.scrollIntoView({ block: 'nearest' });
}

function emptyLibrary(content) {
    const open = discovered.filter(r => !r.hold);
    const next = discovered.length
        ? button('btn primary', () => showIntake(), open.length ? '查看待纳管　→' : '查看处理记录　→')
        : action('＋ 安装技能', 'install', '', 'btn primary');
    const banner = div('banner', div('intro',
        el('h2', '', '中央技能库还是空的'),
        el('p', '', open.length ? '本机有 ' + open.length + ' 组技能待纳管。先选一组，核对各端版本。' :
            discovered.length ? '本机技能已全部处理。可以查看记录或安装新技能。' : '安装第一个技能后，就能在这里管理版本和分发范围。'),
        next),
        $('#library-art').content.cloneNode(true));
    content.append(banner);
    if (open.length) {
        content.append(div('bar between section-title', el('h3', '', '本机发现'),
            button('link', () => showIntake(), '查看全部 ' + open.length + ' 组　›')),
            div('box previews', ...sections(open).slice(0, 3).map(section => {
                const { items } = section;
                const r = items[0];
                if (items.length === 1) return button('item', () => showIntake(r.id), ...summary(r));
                return button('item', () => {
                    showIntake();
                    const group = Array.from(document.querySelectorAll('.skill-group')).find(g => g.dataset.first === r.id);
                    if (group) {
                        group.open = true;
                        group.querySelector('summary').focus();
                        group.scrollIntoView({ block: 'start' });
                    }
                }, collectionLabel(section), span('blue', '查看系列　›'));
            })));
    }
    if (!data.rows.length) content.append(div('bar', action('重新读取', 'refresh'), action('管理目标', 'targets')));
    selected = '';
    panel();
}

function render() {
    navState();
    const content = $('#content');
    const config = pages[page];
    const library = page === 'library', supplied = page === 'providers', inbox = page === 'inbox';
    content.classList.toggle('library-page', library);
    const tools = div('bar');
    const heading = el('h1', '', config.name);
    const title = div('bar title', heading);
    content.replaceChildren(div('bar between', title, tools));
    if (library) {
        if (providers.length) {
            const link = button('link secondary', () => {
                Object.assign(pages.providers, { mcpOnly: false, owner: 'all', package: '', origin: '', query: '' });
                navigate('providers');
            }, '外部提供 ', span('', providers.length), '　›');
            link.id = 'open-external';
            link.title = '查看由插件或智能体维护的技能（只读）';
            title.append(link);
        }
        tools.append(action('检查更新', 'updates'), action('核对整批同步', 'sync'));
        if (central.length || discovered.length)
            tools.append(action('＋ 安装技能', 'install', '', central.length ? 'btn primary' : 'btn install'));
        if (central.length)
            content.append(el('p', 'lead', '联接直接跟随中央库，受管副本通过同步更新。搜索和筛选不改变整批同步范围。'));
    } else if (supplied) {
        const back = button('btn', () => navigate('library'), '← 返回技能库');
        back.id = 'back-library';
        tools.append(back);
        content.append(el('p', 'lead', '只读查看插件和智能体内置的技能。版本更新由原提供方负责。'));
    } else if (inbox) {
        content.append(el('p', 'lead', '核对本机副本，选择一份作为收集来源。独立维护与忽略可在处理记录中恢复。'));
    } else {
        tools.append(action('管理目标', 'targets'));
        content.append(el('p', 'lead', '按端查看技能、副本和待新增项。是否已加载，需在对应客户端核实。'));
    }
    if (library && !central.length) emptyLibrary(content);
    if (data.warnings.length) {
        const warnings = data.warnings.map(w => el('p', '', w));
        if (library && central.length) {
            const alerts = el('details', '', el('summary', '', glyph('warning'), data.warnings.length + ' 条提示'),
                div('warning', el('strong', '', '部分本机入口需要核实'), ...warnings, action('详细诊断', 'diagnostics', '', 'link')));
            alerts.id = 'alerts';
            $('header [data-action=refresh]').before(alerts);
        } else content.append(el('details', 'warning', el('summary', '', '部分本机入口需要核实 · 查看 ' + data.warnings.length + ' 条提示'),
            ...warnings, action('详细诊断', 'diagnostics', '', 'link')));
    }
    if (library && !central.length) return;
    if (page === 'agents') agentChooser(content);
    const input = el('input', '');
    input.type = 'search';
    input.placeholder = supplied ? '搜索技能、插件或 MCP' : '搜索技能、来源、目录或 MCP';
    input.setAttribute('aria-label', input.placeholder);
    input.value = config.query;
    input.addEventListener('input', () => {
        config.query = input.value;
        list();
    });
    const tabs = div('bar tabs');
    tabs.id = 'tabs';
    const results = div(library ? 'card-grid' : 'box');
    results.id = 'results';
    const toolbar = div('toolbar bar between', tabs);
    if (library) {
        const select = el('select', '');
        select.id = 'state-filter';
        select.setAttribute('aria-label', '按更新和分发状态筛选');
        for (const [kind, label] of [['all', '全部状态'], ['auto', '自动更新'], ['review', '需核对'], ['pending', '待新增']]) {
            const count = central.filter(r => inState(r, kind)).length;
            select.append(new Option(kind === 'all' ? label : label + '　' + count, kind));
        }
        select.value = config.state;
        select.addEventListener('change', () => {
            config.state = select.value;
            selected = '';
            list();
        });
        toolbar.append(select);
    }
    if (supplied) {
        const select = el('select', '');
        select.id = 'owner-filter';
        select.setAttribute('aria-label', '按归属筛选');
        for (const kind of ['all', 'plugin', 'builtin']) {
            const option = el('option', '', ownerNames[kind] || '全部归属');
            option.value = kind;
            select.append(option);
        }
        select.value = config.owner;
        select.addEventListener('change', () => {
            config.owner = select.value;
            if (supplied) config.package = '';
            selected = '';
            render();
            $('#owner-filter').focus();
        });
        toolbar.append(select);
        if (config.package) {
            const clear = button('link bar', () => {
                config.package = '';
                selected = '';
                render();
            }, span('clip grow', config.package), '×');
            clear.id = 'clear-package';
            clear.title = '取消筛选　' + config.package;
            toolbar.append(clear);
            const shared = providers.find(r => r.owner.package === config.package &&
                r.owner.origin === config.origin)?.owner.packageServers;
            if (shared?.length) content.append(el('p', 'muted',
                '迁移包的公共 MCP 配置　' + shared.join('、') + '。未据此推断单项依赖。'));
        }
    }
    const mcp = button('tab mcp-filter', () => {
        config.mcpOnly = !config.mcpOnly;
        selected = '';
        list();
    }, '仅看 MCP');
    mcp.id = 'mcp-only';
    mcp.title = '筛选随包服务、明确依赖和可选兼容，包括关联的技能系列';
    toolbar.append(mcp, input);
    content.append(toolbar, results);
    list();
}

function agentChooser(content) {
    for (const shared of [false, true]) {
        const choices = data.agents.filter(a => a.shared === shared);
        if (!choices.length) continue;
        if (shared) content.append(el('h3', '', '共享目录'));
        const grid = div('choices');
        for (const a of choices) {
            const state = !a.target ? '仅本机' : a.enabled ? a.mode || '已启用' : '已禁用';
            const b = button('agent', () => {
                currentAgent = a;
                selected = '';
                render();
            }, el('strong', 'clip', a.name), span('muted clip', state));
            b.title = a.path;
            b.setAttribute('aria-pressed', a === currentAgent);
            grid.append(b);
        }
        content.append(grid);
    }
    if (!currentAgent) return;
    const a = currentAgent;
    const line = div('bar', span('path grow', a.path));
    if (a.target) line.append(action('目标详情', 'target', a.id, 'link'));
    content.append(line);
}

function attention(r) {
    if (external(r)) return false;
    if (r.adoption && r.adoption.kind !== 'partial') return r.adoption.kind === 'review';
    return r.warning || r.differences.length || r.copies.some(c => c.attention);
}
const agentName = id => agents.get(id)?.name || '未识别目录';
const version = v => v || '无版本号';
const entryVersion = (r, c) => c.version || (r.versionNote && !c.attention &&
    ['linked', 'distributed'].includes(r.adoption?.kind) ? r.version : '');
const holdName = r => r.hold === 'independent' ? '独立维护' : '已忽略';

function includesQuery(r, query) {
    const owner = r.owner;
    return !query || [r.name, r.key, r.intro?.title, r.intro?.summary,
        maintenanceNames[maintenance(r)], r.autoUpdate ? '自动更新' : '', r.description, r.version, r.source, r.warning, ...r.differences,
        owner?.label, owner?.package, owner?.version, owner?.state, owner?.family, owner?.origin,
        ...(owner?.servers || []), ...(owner?.dependencies || []), ...(owner?.optionalServers || []),
        ...r.pending.map(agentName),
        ...r.copies.flatMap(c => [agentName(c.agentId), c.version, c.path, c.label, c.detail])]
        .some(value => value?.toLowerCase().includes(query));
}

// Grouping is only a way to browse the current view. IDs and commands always refer to one catalog row.
const hasMcp = r => !!(r.owner?.servers?.length || r.owner?.dependencies?.length || r.owner?.optionalServers?.length);

// Index the whole snapshot once. Filtering out the main skill must not break its series.
function indexSeries(rows) {
    const index = new Map(), scopes = new Map();
    const parent = path => path.replace(/\\/g, '/').split('/').slice(0, -1).join('/').toLowerCase();
    const title = stem => stem.charAt(0).toUpperCase() + stem.slice(1);
    for (const r of rows) {
        const o = r.owner;
        if (!o) continue;
        if (external(r) && !migrated(o)) {
            if (o.kind === 'plugin' && o.package && o.origin)
                index.set(r.id, { key: JSON.stringify([o.kind, o.origin, o.package]), name: o.package,
                    origin: '插件 · ' + o.origin, plugin: true });
            continue;
        }
        const paths = r.managed ? [r.key] : r.copies.map(c => c.path);
        const roots = [...new Set(paths.map(parent))].sort();
        const source = o.kind === 'upstream' && r.source?.endsWith('/skills/' + r.key)
            ? r.source.slice(0, -r.key.length) : r.source;
        const scope = JSON.stringify([ownerKind(r), o.origin, o.package, source, roots]);
        if (o.family) {
            index.set(r.id, { key: JSON.stringify([scope, 'author', o.family]),
                name: title(o.family.replace(/-agent-skills$/, '')), origin: '技能系列 · ' + o.family });
            continue;
        }
        if (!paths.length || !/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(r.name) || r.name.length > 128 ||
            !paths.every(path => path.split(/[\\/]/).pop() === r.name)) continue;
        if (!scopes.has(scope)) scopes.set(scope, []);
        scopes.get(scope).push(r);
    }
    for (const [scope, members] of scopes) {
        const names = new Set(members.map(r => r.name));
        const candidates = new Map();
        function add(stem, basis, row, main = false, release = '') {
            const key = JSON.stringify([scope, stem, basis, release]);
            if (!candidates.has(key)) candidates.set(key, { key, stem, basis, main, release, rows: [] });
            candidates.get(key).rows.push(row);
        }
        for (const r of members) {
            const parts = r.name.split('-');
            const stem = parts[0];
            if (parts.length > 1 && r.source?.includes('/' + stem + '-'))
                add(stem, '同源仓库线索', r);
            else if (parts.length > 1 && /^\d+\.\d+\.\d+$/.test(r.version) && r.copies.every(c => c.version === r.version))
                add(stem, '同目录、同前缀和同版本', r, false, r.version);
            // A companion can belong to a multi-part main name.
            while (parts.length) {
                const prefix = parts.join('-');
                if (names.has(prefix)) add(prefix, '按主技能名推断', r, true);
                parts.pop();
            }
        }
        const ordered = [...candidates.values()].sort((a, b) =>
            Number(b.main) - Number(a.main) || b.stem.length - a.stem.length);
        for (const { key, stem, basis, release, rows } of ordered) {
            const group = rows.filter(r => !index.has(r.id));
            if (new Set(group.map(r => r.name)).size < 3) continue;
            if (release) {
                const topic = new RegExp('\\b' + stem + '\\b', 'i');
                if (group.filter(r => topic.test(r.description)).length < 2) continue;
            }
            const source = group[0].owner.package || (group[0].managed ? '中央库' : '');
            const item = { key, name: title(stem), origin: ['技能系列', source, basis].filter(Boolean).join(' · ') };
            for (const r of group) index.set(r.id, item);
        }
    }
    return index;
}

function sections(rows) {
    const byKey = new Map();
    for (const r of rows) {
        const info = series.get(r.id);
        const key = info?.key || r.id;
        if (!byKey.has(key)) byKey.set(key, { info, items: [], linked: false });
        const section = byKey.get(key);
        section.items.push(r);
        section.linked ||= hasMcp(r);
    }
    return [...byKey.values()];
}

const relations = [['servers', '随包 MCP'], ['dependencies', '依赖 MCP'], ['optionalServers', '可选 MCP']];

function connectionText(items) {
    return relations.flatMap(([field, label]) => {
        const sources = new Map();
        for (const r of items) for (const name of r.owner?.[field] || []) {
            if (!sources.has(name)) sources.set(name, []);
            sources.get(name).push(r.name);
        }
        return [...sources].map(([name, skills]) => {
            const by = skills.length === items.length ? '' :
                skills.length === 1 ? '（' + skills[0] + ' 声明）' : '（' + skills.length + ' 项声明）';
            return label + ' · ' + name + by;
        });
    }).join('　');
}

function collectionLabel({ items, info, linked }, count = items.length) {
    const { name, origin, plugin } = info;
    const versions = new Set(items.flatMap(r => plugin ? [r.owner.version] :
        [r.version, ...r.copies.map(c => entryVersion(r, c))]).map(v => v || ''));
    const number = versions.size > 1 ? versions.has('') ? '部分版本未知' : '版本不一' :
        (plugin ? '包版本 ' : '技能版本 ') + ([...versions][0] || '未标注');
    const size = count === items.length ? count : count + ' / ' + items.length;
    const intake = page === 'inbox' && items.every(r => !r.hold && r.adoption)
        ? [['same', '可归并'], ['single', '单份'], ['review', '需核对']].flatMap(([kind, label]) => {
            const total = items.filter(r => r.adoption.kind === kind).length;
            return total ? [label + ' ' + total] : [];
        }) : [];
    return span('grow collection',
        span('bar', el('strong', '', name), span('badge', size + ' 个技能'),
            span('muted', number), ...(intake.length ? [span('muted', intake.join('　'))] : [])),
        span('muted clip', origin), ...(linked ? [span('mcp-line', connectionText(items))] : []));
}

// A client may have an independent copy without another client's declaration.
function forAgent(r, id) {
    const copies = r.copies.filter(c => c.agentId === id);
    if (!copies.length || !r.owner) return r;
    const owner = { ...r.owner };
    for (const [field] of relations) {
        if (copies.some(c => Array.isArray(c[field])))
            owner[field] = [...new Set(copies.flatMap(c => c[field] || []))];
    }
    return { ...r, owner };
}

// Maintenance and delivery are separate. A collected folder does not prove authorship.
function maintenance(r) {
    if (external(r) || !r.managed) return ownerKind(r);
    return ownerKind(r) === 'upstream' ? 'upstream' : r.selfMaintained ? 'self' : 'unknown';
}
const maintenanceNames = { self: '自制', upstream: '第三方仓库', unknown: '来源待确认' };

function badgeFor(r) {
    const kind = maintenance(r);
    if (!maintenanceNames[kind]) return ownerBadge(r);
    const auto = kind === 'upstream' && r.autoUpdate;
    const label = span('origin ' + kind, glyph(auto ? 'sync' : kind), auto ? '仓库 · 自动更新' : maintenanceNames[kind]);
    label.title = auto ? '已订阅自动更新，实际执行结果请以更新记录为准。' : kind === 'unknown'
        ? '尚未确认维护方。收集到中央库的技能也可能来自第三方。' :
        kind === 'self' ? '已确认由本人维护，版本写入技能文件。' : '已关联第三方来源，未确认自动更新。';
    return label;
}

function glyph(name) {
    const paths = {
        design: 'M12 3 2 8l10 5 10-5-10-5ZM2 12l10 5 10-5M2 16l10 5 10-5',
        media: 'M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2Zm5 4 6 4-6 4Z',
        code: 'm7 7-5 5 5 5M17 7l5 5-5 5M14 4l-4 16',
        ops: 'M4 4h16v6H4zM4 14h16v6H4zM7 7h1M7 17h1',
        workflow: 'M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4',
        writing: 'M6 3h8l5 5v13H5V3h1m8 0v6h5M9 13h6m-6 4h4',
        analysis: 'M4 3v17h17M9 15v-3m5 3V6m5 9V9',
        tools: 'M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM17 14v6m-3-3h6',
        self: 'M14 5l5 5M4 20l5-1L21 7 17 3 5 15z',
        upstream: 'M9 15l6-6m-5-2 2-2a5 5 0 0 1 7 7l-2 2m-3 3-2 2a5 5 0 0 1-7-7l2-2',
        sync: 'M21 5v5h-5M3 19v-5h5M4 9a8 8 0 0 1 14-3l3 4m-18 4 3 4a8 8 0 0 0 14-3',
        unknown: 'M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18ZM9 9a3 3 0 1 1 5 2l-2 2v1m0 3h.01',
        series: 'M3 7V5a1 1 0 0 1 1-1h5l3 3h8a1 1 0 0 1 1 1v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Zm0 3h18',
        chevron: 'm9 6 6 6-6 6',
        warning: 'M12 3 2 20h20L12 3Zm0 6v4m0 3h.01'
    };
    const ns = 'http://www.w3.org/2000/svg';
    const icon = document.createElementNS(ns, 'svg');
    icon.setAttribute('viewBox', '0 0 24 24');
    icon.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS(ns, 'path');
    path.setAttribute('d', Object.hasOwn(paths, name) ? paths[name] : paths.tools);
    icon.append(path);
    return icon;
}

function cardTitle(r, group) {
    const kind = group ? 'series' : r.intro?.kind || 'tools';
    const name = group ? group.name + ' 系列' : r.intro?.title || r.name;
    const key = group ? repository(r) || group.origin : r.name;
    const head = span('card-title', span('tile ' + kind, glyph(kind)),
        span('grow', el('strong', '', name), span('skill-id', key)));
    head.title = name + ' · ' + key;
    return head;
}

function repository(r) {
    if (maintenance(r) !== 'upstream') return '';
    return (r.source || '').replace(/^https?:\/\//i, '').replace(/\/skills\/[^/]+$/, '').replace(/\.git$/, '');
}

function card(r) {
    const head = cardTitle(r);
    if (r.version) head.append(span('card-version', 'v' + r.version.replace(/^v(?=\d)/, '')));
    const intro = span('card-copy', r.intro?.summary || '尚未提供中文简介。');
    const labels = [...new Set(r.copies.map(c => agentName(c.agentId)))];
    let status = labels.length > 2 ? labels.length + ' 个分发入口' : labels.join(' · ') || '未分发';
    if (attention(r)) status = '需核对';
    else if (r.pending.length) status = '待新增 ' + r.pending.length;
    const state = span('card-state' + (attention(r) ? ' attention' : ''), status);
    state.title = r.copies.map(c => agentName(c.agentId) + ' · ' + c.label).join('\n');
    const footer = span('card-footer', badgeFor(r), state, glyph('chevron'));
    if (hasMcp(r)) {
        const label = span('mcp-pill', 'MCP');
        label.title = connectionText([r]);
        footer.insertBefore(label, state);
    }
    return [head, intro, footer];
}

function seriesCard({ items, info, linked }, hits) {
    const r = hits[0];
    const head = cardTitle(r, info);
    const count = hits.length === items.length ? items.length : hits.length + ' / ' + items.length;
    head.append(span('card-version', count + ' 项'));
    const topics = hits.slice(0, 4).map(x => {
        const title = x.intro?.title || x.name;
        return title.startsWith(info.name + ' ') ? title.slice(info.name.length + 1) : title;
    });
    const text = '包含' + topics.join('、') + (hits.length > 4 ? '等技能。' : '。');
    const uniform = hits.every(x => maintenance(x) === maintenance(r) && x.autoUpdate === r.autoUpdate);
    const flag = uniform ? badgeFor(r) : span('origin unknown', '多种来源');
    const footer = span('card-footer', flag);
    if (linked) footer.append(span('mcp-pill', 'MCP'));
    if (hits.some(attention)) footer.append(span('attention', '需核对'));
    footer.append(span('card-state expand', '展开系列'), span('card-state collapse', '收起系列'), glyph('chevron'));
    return el('summary', 'skill-card series-card', head, span('card-copy', text), footer);
}

function inState(r, state) {
    return state === 'auto' ? r.autoUpdate : state === 'review' ? attention(r) :
        state === 'pending' ? r.pending.length : true;
}

function list() {
    const state = pages[page];
    const id = currentAgent?.id;
    const source = page === 'library' ? central : page === 'providers' ? providers : null;
    const rows = source ? source.filter(r =>
        (state.owner === 'all' || ownerKind(r) === state.owner) && (!state.package ||
            (r.owner?.package === state.package && (r.owner.origin || '') === state.origin))) :
        page === 'inbox' ? discovered :
        central.concat(providers, discovered).filter(r => r.pending.includes(id) || r.copies.some(c => c.agentId === id))
            .map(r => forAgent(r, id));
    const cards = page === 'library';
    if (cards) {
        const rank = { self: 0, upstream: 1, unknown: 2 };
        rows.sort((a, b) => rank[maintenance(a)] - rank[maintenance(b)]);
    }
    const filters = cards ? { '全部': () => true, '自制': r => maintenance(r) === 'self',
        '第三方仓库': r => maintenance(r) === 'upstream', '来源待确认': r => maintenance(r) === 'unknown' } : page === 'providers' ? { '全部': () => true } : page === 'inbox'
        ? { '待处理': r => !r.hold,
            '可归并': r => !r.hold && r.adoption?.kind === 'same',
            '需核对': r => !r.hold && attention(r), '处理记录': r => r.hold }
        : { '全部': () => true, '需核对': attention, '待新增': r => page === 'agents' ? r.pending.includes(id) : r.pending.length };
    const tabs = $('#tabs');
    tabs.replaceChildren();
    for (const [label, match] of Object.entries(filters)) {
        const b = button('tab', () => {
            state.filter = label;
            selected = '';
            list();
        }, label, span('', rows.filter(match).length));
        b.setAttribute('aria-pressed', state.filter === label);
        tabs.append(b);
    }
    const query = state.query.trim().toLowerCase();
    const groups = sections(rows.filter(filters[state.filter]));
    const toggle = $('#mcp-only');
    toggle.hidden = !state.mcpOnly && !rows.some(hasMcp);
    toggle.setAttribute('aria-pressed', !!state.mcpOnly);
    const matches = [];
    for (const section of groups) {
        if (state.mcpOnly && !section.linked) continue;
        const hits = section.items.filter(r => (!cards || inState(r, state.state)) && includesQuery(r, query));
        if (hits.length) matches.push({ section, hits });
    }
    const visible = matches.flatMap(group => group.hits);
    const results = $('#results');
    results.replaceChildren();
    const active = visible.find(r => r.id === selected);
    if (!active) selected = '';
    if (!visible.length) {
        const msg = query ? '没有匹配的技能' : page === 'inbox' && state.filter === '待处理' ?
            '没有待处理的技能' : '当前范围没有技能';
        results.append(div('empty', msg, div('bar center', action('刷新列表', 'refresh', '', 'link'))));
    } else {
        const columns = source && !cards ? data.agents.filter(a => !a.shared &&
            rows.some(r => r.pending.includes(a.id) || r.copies.some(c => c.agentId === a.id))) : [];
        const matrix = columns.length > 0 && columns.length <= 6;
        if (matrix) results.append(div('matrix head', span('grow', '技能 / 归属'), span('ver', '技能版本'),
            ...columns.map(a => span('agentcol clip', a.name)), span('flag', '状态')));
        function skillButton(r, grouped) {
            const row = button(cards ? 'item skill-card' : matrix ? 'item matrix' : 'item', () => {
                selected = r.id;
                $('.selected')?.classList.remove('selected');
                row.classList.add('selected');
                panel(r);
                row.scrollIntoView({ block: 'nearest' });
            }, ...(cards ? card(r) : summary(r, matrix ? columns : [], grouped)));
            row.dataset.skill = r.name;
            row.dataset.maintenance = maintenance(r);
            row.dataset.owner = ownerKind(r);
            if (r === active) row.classList.add('selected');
            return row;
        }
        for (const { section, hits } of matches) {
            const { items } = section;
            if (items.length === 1) {
                results.append(skillButton(items[0], false));
                continue;
            }
            const members = hits.map(r => skillButton(r, true));
            const group = el('details', section.linked ? 'skill-group mcp-group' : 'skill-group',
                cards ? seriesCard(section, hits) : el('summary', '', collectionLabel(section, hits.length), span('chevron', '›')),
                ...(cards ? [div('card-grid members', ...members)] : members));
            group.dataset.first = items[0].id;
            group.open = !!query || !!state.package || hits.includes(active) || (cards && state.state !== 'all');
            group.addEventListener('toggle', () => {
                if (!group.open && group.isConnected && group.querySelector('.selected')) {
                    closePanel();
                    group.querySelector('summary').focus();
                }
            });
            results.append(group);
        }
    }
    panel(active);
}

function ownerBadge(r) {
    const kind = ownerKind(r);
    const badge = span('owner ' + kind, r.owner?.label || ownerNames[kind]);
    badge.title = badge.textContent;
    return badge;
}

function summary(r, columns = [], grouped = false) {
    const id = page === 'agents' ? currentAgent.id : null;
    const copies = r.copies.filter(c => id === null || id === c.agentId);
    const pending = r.pending.filter(k => id === null || id === k);
    const notes = copies.map(c => [agentName(c.agentId), version(entryVersion(r, c)), c.label].join(' '));
    notes.push(...pending.map(k => agentName(k) + ' 待新增'));
    const shared = copies.filter(c => agents.get(c.agentId)?.shared);
    const title = span('grow', el('strong', 'clip', r.intro?.title || r.name));
    if (r.intro?.title && r.intro.title !== r.name) title.append(span('skill-id', r.name));
    if (ownerKind(r) !== 'local') title.append(badgeFor(r));
    if (r.managed && !external(r) && !id && r.adoption?.following)
        title.append(span('badge following', r.adoption.kind === 'distributed'
            ? r.copies.length + ' 个分发入口' : r.adoption.following + ' 个入口跟随中央库'));
    if (external(r) && !id) title.append(span('muted provider-state', r.owner.state));
    if (hasMcp(r) && (!grouped || !external(r))) title.append(span('mcp-line', connectionText([r])));
    if (page !== 'library' || central.length) title.append(span('muted list-copy', r.intro?.summary || '尚未提供中文简介。'));
    title.append(span('muted versions', notes.join('　')));
    if (columns.length && shared.length)
        title.append(span('muted shared', shared.map(c => agentName(c.agentId) + ' ' + version(entryVersion(r, c)) + ' ' + c.label).join('　')));
    for (const k of pending)
        if (columns.length && agents.get(k)?.shared) title.append(span('blue shared', agentName(k) + ' 待新增'));
    title.title = r.name;
    const cells = [title];
    if (r.managed || external(r)) cells.push(span('ver', version(r.version)));
    for (const a of columns) {
        const matches = copies.filter(c => c.agentId === a.id);
        const cell = span('agentcol');
        for (const c of matches)
            cell.append(span(c.attention ? 'attention' : '', version(entryVersion(r, c))), span('muted', c.label));
        if (pending.includes(a.id)) cell.append(span('blue', '待新增'));
        if (!cell.childNodes.length) cell.append('—');
        cells.push(cell);
    }
    let flag = r.managed ? '已入库' : '待纳管';
    if (external(r)) flag = '只读';
    else if (r.hold) flag = holdName(r);
    else if (id && r.managed && copies.length) flag = copies.some(c => c.attention) ? '需核对' : '有副本';
    else if (page !== 'agents' && r.adoption?.kind === 'same') flag = '可归并';
    else if (page !== 'agents' && r.adoption?.kind === 'distributed') flag = '已分发';
    else if (page !== 'agents' && r.adoption?.kind === 'linked') flag = '已跟随';
    else if (page !== 'agents' && attention(r)) flag = '需核对';
    else if (pending.length) flag = '待新增';
    cells.push(span('flag', span('badge' + (attention(r) ? ' amber' : ''), flag), ' ›'));
    return cells;
}

function closePanel() {
    selected = '';
    panel();
    const row = $('.selected');
    row?.classList.remove('selected');
    row?.focus();
}

function adoptionNote(r) {
    const plan = r.adoption;
    const heading = plan.kind === 'distributed' ? r.copies.length + ' 个分发入口' :
        r.managed ? plan.following + ' / ' + r.copies.length + ' 个入口跟随中央库' :
        plan.kind === 'same' ? '可归并 · ' + r.copies.length + ' 个入口' :
        plan.kind === 'single' ? '单份技能' : '需核对 · ' + plan.distinct + ' 处本机副本';
    const note = div('adoption ' + (plan.kind === 'review' ? 'check' : ''),
        el('strong', '', heading), div('', plan.reason));
    if (!r.managed && plan.sourceId) {
        note.append(div('', '建议收集来源　' + agentName(plan.sourceId)));
        if (plan.uncovered.length)
            note.append(div('', '尚未发现同组副本　' + plan.uncovered.map(agentName).join('、') +
                '。是否会新增以官方同步预览为准。'));
    }
    return note;
}

function panel(r) {
    const pane = $('#panel');
    pane.hidden = !r;
    pane.replaceChildren();
    $('#page').inert = !!r && narrow.matches;
    const target = $('#content [data-action=target]');
    if (target) target.hidden = !!r && external(r);
    if (!r) return;
    const close = button('link', closePanel, '关闭　×');
    close.id = 'close';
    const body = div('panelbody', el('h2', '', r.intro?.title || r.name));
    if (r.intro?.title && r.intro.title !== r.name) body.append(div('path skill-id', r.name));
    body.append(el('p', 'intro-text', r.intro?.summary || '尚未提供中文简介。'));
    const readOnly = external(r);
    pane.append(div('bar between panelbar', readOnly ? '技能详情 · 只读' : r.managed ? '技能详情' : '核对本机副本', close), body);
    body.append(badgeFor(r));
    if (r.managed && !readOnly) {
        const kind = maintenance(r);
        const info = kind === 'self' ? '已确认自维护，中央库记录版本并写入技能文件。'
            : kind === 'upstream' ? (r.autoUpdate ? '已订阅自动更新。检测到本地修改时暂停，避免覆盖。' : '上游提供更新，未确认自动订阅。')
            : '尚未确认作者或上游仓库。入库只代表由中央库统一分发。';
        body.append(div('subtitle maintenance-note', info));
        if (repository(r)) body.append(div('subtitle repo', '上游仓库　', el('strong', '', repository(r))));
    }
    const owner = r.owner;
    if (r.adoption && !readOnly && !r.hold) body.append(adoptionNote(r));
    if (readOnly) {
        body.append(div('subtitle', '技能版本　', el('strong', '', version(r.version))),
            div('subtitle provider-state', owner.state));
        if (owner.package) {
            const show = button('link', () => {
                Object.assign(pages.providers, { mcpOnly: false, owner: owner.kind, package: owner.package, origin: owner.origin || '', filter: '全部', query: '' });
                navigate('providers');
            }, '查看同包技能 →');
            show.id = 'show-package';
            const origin = owner.origin && owner.origin !== owner.package ? ' · ' + owner.origin : '';
            body.append(div('bar', span('subtitle', '提供方　' + owner.package + origin), show));
        }
        if (owner.version) body.append(div('subtitle package-version', '包版本　' + owner.version));
        body.append(div('muted', owner.kind === 'plugin' ? '由插件维护，启用状态以客户端为准。' : '随客户端维护。'));
    }
    if (owner?.family) body.append(div('subtitle', '作者系列　' + owner.family));
    if (owner?.optionalServers?.length) body.append(div('subtitle mcp-optional',
        '可选 MCP　' + owner.optionalServers.join('、'),
        div('muted', '来自技能兼容性说明，未核实服务是否已连接。')));
    if (owner?.servers?.length) body.append(div('subtitle mcp-servers', '随包 MCP　' + owner.servers.join('、')));
    if (owner?.dependencies?.length) body.append(div('subtitle mcp-dependencies', '依赖 MCP　' + owner.dependencies.join('、')));
    if (r.managed) {
        body.append(div('subtitle', '中央版本　', el('strong', '', version(r.version))));
        if (r.key !== r.name) body.append(div('path', r.key));
        if (r.source && r.source !== repository(r)) body.append(div('path', r.source));
    }
    if (r.managed && r.versionNote) {
        const note = div('subtitle', r.versionNote + ' · 内容变化后刷新，自动升补丁号');
        if (r.canSelfVersion) note.append(action('设为自维护', 'self-version', r.id, 'link'));
        body.append(note);
    }
    const reason = !readOnly && !r.hold && r.adoption?.reason;
    const warning = reason && r.warning.startsWith(reason) ? r.warning.slice(reason.length).trim() : r.warning;
    if (warning && !(r.versionNote && warning === '部分版本未知。')) body.append(div('warning', warning));
    if (r.differences.length) {
        body.append(el('details', 'diff', el('summary', '', '查看文件差异'),
            ...r.differences.map(d => div('path', d))));
    }
    if (readOnly) body.append(el('h3', '', '提供端'));
    else if (!r.managed && !r.hold) {
        body.append(el('h3', '', '选择收集来源'),
            div('warning', '进入官方目标页后打开「收集」。清单可能默认全选，请先取消全选，再只选下方核对过的技能。同名内容可能被覆盖。'));
    } else {
        body.append(el('h3', '', '各端副本'));
    }
    for (const c of r.copies) {
        const a = agents.get(c.agentId);
        const same = c.group && r.copies.filter(other => other !== c && other.group === c.group);
        const entry = div('entry', div('bar between', el('strong', '', agentName(c.agentId)),
            span('badge' + (c.attention ? ' amber' : ''), c.label)),
            div('subtitle', version(entryVersion(r, c)) + (c.files >= 0 ? '　·　' + c.files + ' 个文件' : '') + (a?.shared ? '　·　共享目录' : '')),
            div('path', c.path), div('muted', c.detail));
        if (!readOnly && page !== 'agents' && r.copies.length > 1) {
            const info = connectionText([{ owner: c }]);
            if (info) entry.append(div('mcp-line', info));
        }
        if (!readOnly && !r.hold && !r.managed && r.adoption?.sourceId === c.agentId)
            entry.firstChild.append(span('badge following', '建议来源'));
        if (same.length) entry.append(div('blue', '同一目录　' + same.map(o => agentName(o.agentId)).join('、')));
        if (!readOnly && a?.target && !c.pluginDistribution) {
            const collect = !r.managed && !r.hold && a.enabled;
            entry.append(div('bar', span('muted', a.target + (a.enabled ? '' : '（已禁用）')),
                action(collect ? '去此目标收集 →' : '目标详情 →', 'target', a.id, 'link')));
        } else if (!readOnly) entry.append(span('muted', '仅本机发现，未配置官方目标'));
        body.append(entry);
    }
    if (!r.copies.length) body.append(div('muted', '未发现本机副本'));
    if (narrow.matches) close.focus({ preventScroll: true });
    if (readOnly) return;
    for (const id of r.pending) {
        const line = div('entry bar', el('strong', '', agentName(id)), span('badge', '待新增'));
        if (agents.get(id)?.target) line.append(action('目标详情 →', 'target', id, 'link'));
        body.append(line);
    }
    const actions = div('bar actions');
    if (r.managed) {
        actions.append(span('muted', r.copies.some(c => c.pluginDistribution)
            ? '同步会更新受管副本。请先核对整批变更，避免覆盖本地修改。'
            : r.adoption?.kind === 'linked'
            ? '这些入口已使用中央文件。整批同步还会涉及其他技能，请先核对预览。'
            : '同步会核对整批变更，已有独立副本不一定被接管。请在官方页面确认。'),
            action('核对整批同步', 'sync'), action('官方技能详情', 'skill', r.id, 'btn primary'));
    } else {
        actions.append(span('muted', '独立维护与忽略只记录本次发现，不更改文件或官方同步范围。'));
        if (r.hold) actions.append(span('badge', holdName(r)), action('恢复待处理', 'restore', r.id));
        else actions.append(action('忽略', 'ignore', r.id), action('独立维护', 'independent', r.id));
    }
    pane.append(actions);
}

const narrow = matchMedia('(max-width: 1040px)');
narrow.addEventListener('change', () => { $('#page').inert = !!selected && narrow.matches; });
document.addEventListener('click', e => {
    const alerts = $('#alerts');
    if (alerts?.open && !alerts.contains(e.target)) alerts.open = false;
});
document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && $('#alerts')?.open) { $('#alerts').open = false; return; }
    if (e.key === 'Escape' && selected && !e.isComposing) closePanel();
});
for (const b of document.querySelectorAll('[data-page]'))
    b.addEventListener('click', () => navigate(b.dataset.page));
for (const b of document.querySelectorAll('[data-action]'))
    b.addEventListener('click', () => post(b.dataset.action));
window.addEventListener('error', () => status('页面无法显示，请刷新或查看只读诊断。'));
navState();
