// CNCNet 客户端 · 幽能星港（theme-d）前端动效
// 本地引入（无 CDN）。星粒背景 + 全息地球 + toast。
(function () {
    'use strict';

    const REDUCED = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    /* ── 主题调色板（canvas 跟随 CSS 变量换色） ───────────────── */
    // 读 :root 的 CSS 变量，主题切换后 canvas 星粒/地球自动换色；未变时免重复读取。
    let PAL = { cyan: '#21e6ff', cyanSoft: '#7af3ff', gold: '#ffd34d', text: '#dff6ff' };
    let PAL_THEME = null;
    function refreshPalette() {
        const theme = document.documentElement.dataset.theme || 'menu';
        if (theme === PAL_THEME) return PAL;
        PAL_THEME = theme;
        const cs = getComputedStyle(document.documentElement);
        const v = (n, fb) => (cs.getPropertyValue(n) || '').trim() || fb;
        PAL = { cyan: v('--cyan', '#21e6ff'), cyanSoft: v('--cyan-soft', '#7af3ff'),
                gold: v('--gold', '#ffd34d'), text: v('--text', '#dff6ff') };
        return PAL;
    }

    /* ── 主题（IThemeProvider 桥接） ───────────────────────────── */
    const THEME_KEY = 'cncnet.theme';
    let themeUrls = {}; // 主题 key → 样式表 URL（字符串；插件主题可为 URL 数组，按顺序注入、后者覆盖前者）
    let themeAttrs = {}; // 主题 key → 写到 <html data-theme> 的值
    const BUILTIN_ATTR_THEMES = ['ra', 'console', 'cyberpunk', 'orange'];
    function setThemeUrls(urls) { themeUrls = urls || {}; }
    function themeUrlList(key) {
        const value = themeUrls[key];
        if (!value) return [];
        return Array.isArray(value) ? value.filter(u => typeof u === 'string' && u.length > 0) : [value];
    }
    // 主题样式表统一用 #ext-theme, #ext-theme-2, … 承载；多余的在切换后移除
    function applyThemeCss(key) {
        const urls = themeUrlList(key);
        let used = 0;
        urls.forEach(url => {
            used++;
            const id = used === 1 ? 'ext-theme' : 'ext-theme-' + used;
            let link = document.getElementById(id);
            if (!link) {
                link = document.createElement('link');
                link.id = id;
                link.rel = 'stylesheet';
                document.head.appendChild(link);
            }
            if (link.getAttribute('href') !== url) link.href = url;
            // 样式表生效后再强制重读 CSS 变量，避免 canvas 沿用切换前的调色板
            link.onload = () => { PAL_THEME = null; };
        });
        for (let i = used + 1; ; i++) {
            const stale = document.getElementById(i === 1 ? 'ext-theme' : 'ext-theme-' + i);
            if (!stale) break;
            stale.remove();
        }
        if (used === 0) {
            const first = document.getElementById('ext-theme');
            if (first) first.remove();
        }
    }
    function applyThemeAttr(key) {
        const attr = themeAttrs[key];
        if (attr) document.documentElement.dataset.theme = attr;
        else if (key && BUILTIN_ATTR_THEMES.includes(key)) document.documentElement.dataset.theme = key;
        else document.documentElement.removeAttribute('data-theme');
    }
    function applyTheme(key, animate = true) {
        applyThemeCss(key);
        if (themeUrlList(key).length > 0) {
            // 外部/插件主题：注入 <link> 覆盖设计 tokens，再按映射设置 data-theme。
            applyThemeAttr(key);
        } else {
            if (key && key !== 'menu') document.documentElement.dataset.theme = key;
            else document.documentElement.removeAttribute('data-theme');
            PAL_THEME = null;
        }
        try { localStorage.setItem(THEME_KEY, key); } catch (e) { /* 忽略持久化失败 */ }
        if (!animate) return;
        // 主题过渡：整体淡入一次（仅 opacity，尊重 reduced-motion）
        const b = document.body;
        b.classList.remove('theme-fade');
        void b.offsetWidth; // 强制 reflow 以重置动画
        b.classList.add('theme-fade');
    }
    function getTheme() {
        try { return localStorage.getItem(THEME_KEY) || 'menu'; } catch (e) { return 'menu'; }
    }
    function initializeTheme(key, urls, attrs) {
        setThemeUrls(urls);
        themeAttrs = attrs || {};
        applyTheme(key, false);
        // 多份样式（插件主题）时以最后一份为准：它在层叠中覆盖前面的
        const links = document.querySelectorAll('link[id^="ext-theme"]');
        const link = links.length ? links[links.length - 1] : null;
        if (!link) return Promise.resolve(true);

        return new Promise(resolve => {
            const finish = loaded => {
                clearTimeout(timeout);
                link.removeEventListener('load', onLoad);
                link.removeEventListener('error', onError);
                resolve(loaded);
            };
            const onLoad = () => finish(true);
            const onError = () => finish(false);
            // 主题样式只在本地/内容服务器读取，正常应很快完成；
            // 超时只用于避免损坏的样式表把首帧隐藏过久（兜底 1.5 秒）。
            const timeout = setTimeout(onError, 1500);
            link.addEventListener('load', onLoad);
            link.addEventListener('error', onError);
        });
    }

    function revealApp() {
        document.documentElement.removeAttribute('data-theme-pending');
    }

    // 启动时先跑一次空过渡，预热 WebView 的 View Transition 管线（首次过渡的初始化开销较大），
    // 等真正第一次切页时就不会因为“首次合成快照/分配图层”而卡一下。
    function warmPageTransition() {
        if (typeof document.startViewTransition !== 'function') return;
        try {
            const transition = document.startViewTransition(() => { });
            // 只做快照/管线初始化，不保留动画覆盖层。
            void transition.ready.then(() => transition.skipTransition()).catch(() => { });
            void transition.finished.catch(() => { });
        } catch {
            // 不支持或被禁用时忽略
        }
    }

    // 启动时把遭遇战页要用的图标/地图预览预取并解码，避免第一次进入时
    // 在过渡动画期间集中发生图片下载/解码导致掉帧（第二次进入不卡正是因为有缓存）。
    async function prewarmImages(urls) {
        if (!Array.isArray(urls)) return;
        const unique = [...new Set(urls)].filter(url => typeof url === 'string' && url.length > 0);
        await Promise.all(unique.map(async url => {
            try {
                const img = new Image();
                img.decoding = 'async';
                img.src = url;
                await img.decode();
            } catch {
                // 缺失的图标/预览忽略即可
            }
        }));
    }

    // 遭遇战页较重，挂载到 DOM 时若立即开始滑入，动画会在布局/首绘期间就快跑完，
    // 用户看到的是“直接出现”。这里等首屏绘制完成后再触发滑入，保证动效可见。
    function startPageSlide() {
        const page = document.querySelector('.shell > [data-client-page]');
        if (!page || page.dataset.clientPage !== '/skirmish' || !page.classList.contains('page-slide-pending'))
            return;
        requestAnimationFrame(() => requestAnimationFrame(() => {
            if (!page.isConnected || !page.classList.contains('page-slide-pending'))
                return;
            page.classList.remove('page-slide-pending');
            void page.offsetWidth; // 强制重排，确保新加的动画从头开始
            page.classList.add('page-slide');
        }));
    }

    let skipPageTransition;

    function beginPageTransition(path, backwards) {
        skipPageTransition?.();
        const root = document.documentElement;
        const pageSelector = '.shell > [data-client-page]';
        const outgoing = document.querySelector(pageSelector);
        if (!outgoing || typeof document.startViewTransition !== 'function' ||
            root.hasAttribute('data-theme-pending') || document.hidden ||
            document.querySelector('.msgbox-overlay') ||
            window.matchMedia('(prefers-reduced-motion: reduce)').matches)
            return;

        return new Promise(resumeNavigation => {
            let transition;
            let finishUpdate;
            const updated = new Promise(resolve => { finishUpdate = resolve; });
            const observer = new MutationObserver(() => {
                const incoming = document.querySelector(pageSelector);
                if (incoming === outgoing) return;
                if (incoming?.dataset.clientPage !== path || document.querySelector('.msgbox-overlay')) {
                    skip();
                    return;
                }

                // Capture the new page at full opacity, before its entry animations run.
                incoming.setAttribute('data-entry-captured', '');
                incoming.querySelectorAll('.page-anim').forEach(element => {
                    element.setAttribute('data-entry-captured', '');
                });
                observer.disconnect();
                finishWaiting();
            });
            const timeout = setTimeout(() => skip(), 450);
            const finishWaiting = () => {
                observer.disconnect();
                clearTimeout(timeout);
                finishUpdate();
            };
            const finish = () => {
                finishWaiting();
                resumeNavigation();
                if (skipPageTransition === skip) {
                    delete root.dataset.pageTransition;
                    skipPageTransition = undefined;
                }
            };
            const skip = () => {
                transition?.skipTransition();
                finish();
            };

            try {
                root.dataset.pageTransition = backwards ? 'back' : 'forward';
                skipPageTransition = skip;
                transition = document.startViewTransition(() => {
                    if (skipPageTransition === skip)
                        observer.observe(document.body, { childList: true, subtree: true });
                    // Let Blazor navigate once the outgoing page has been captured.
                    resumeNavigation();
                    return updated;
                });
                void transition.ready.catch(() => {});
                void transition.finished.then(finish, finish);
            } catch {
                finish();
            }
        });
    }

    /* ── 插件资源注入（F4：外部插件目录的 css/js，经 GameContentServer 伺服） ────
       与 applyTheme 的 <link> 注入同款链路；幂等：同 key 重复调用只更新 href，
       插件资源加载失败仅留 console/toast，不影响页面。 */
    const pluginLinks = new Map();
    function injectCss(key, url) {
        if (!key || !url) return;
        let el = pluginLinks.get(key);
        if (!el) {
            el = document.createElement('link');
            el.rel = 'stylesheet';
            el.dataset.plugin = key;
            el.onerror = () => console.warn('[plugin] 样式加载失败：' + key + ' → ' + url);
            document.head.appendChild(el);
            pluginLinks.set(key, el);
        }
        el.href = url;
    }
    function injectJs(url) {
        if (!url) return;
        const s = document.createElement('script');
        s.src = url;
        s.defer = true;
        s.dataset.plugin = '1';
        s.onerror = () => console.warn('[plugin] 脚本加载失败：' + url);
        document.head.appendChild(s);
    }

    /* ── 背景星粒（MainLayout #bg-canvas） ─────────────────────── */
    function initStars(canvasId) {
        const canvas = document.getElementById(canvasId);
        if (!canvas) return;
        const ctx = canvas.getContext('2d');
        let bw, bh, stars, starPalette;

        function resize() {
            starPalette = refreshPalette();
            bw = canvas.width = window.innerWidth;
            bh = canvas.height = window.innerHeight;
            stars = Array.from({ length: Math.min(220, (window.innerWidth / 7) | 0) }, () => ({
                x: Math.random() * bw,
                y: Math.random() * bh,
                z: Math.random() * 1 + .3,
                c: Math.random() < .7 ? PAL.cyan : PAL.cyanSoft,
                s: Math.random() * 1.5 + .4
            }));
        }
        resize();
        window.addEventListener('resize', resize);

        if (REDUCED) return;

        (function loop() {
            const palette = refreshPalette();
            if (palette !== starPalette) {
                starPalette = palette;
                for (const p of stars) p.c = Math.random() < .7 ? palette.cyan : palette.cyanSoft;
            }
            ctx.clearRect(0, 0, bw, bh);
            for (const p of stars) {
                p.y -= p.s * p.z;
                if (p.y < 0) { p.y = bh; p.x = Math.random() * bw; }
                ctx.globalAlpha = .6 * p.z;
                ctx.fillStyle = p.c;
                ctx.beginPath();
                ctx.arc(p.x, p.y, p.s, 0, 7);
                ctx.fill();
            }
            ctx.globalAlpha = 1;
            requestAnimationFrame(loop);
        })();
    }

    /* ── 全息地球（MainMenu #globe） ───────────────────────────── */
    function initGlobe(canvasId) {
        const cv = document.getElementById(canvasId);
        if (!cv) return;
        const cx = cv.getContext('2d');
        let cw, ch, orb = [];

        function resize() {
            const r = cv.getBoundingClientRect();
            cw = cv.width = r.width * devicePixelRatio;
            ch = cv.height = r.height * devicePixelRatio;
            orb = Array.from({ length: 5 }, () => ({
                a: Math.random() * 6.28,
                sp: .3 + Math.random() * .6,
                r: .7 + Math.random() * .25,
                h: (Math.random() - .5) * 1.4
            }));
        }
        resize();
        window.addEventListener('resize', resize);

        if (REDUCED) return;

        function draw(t) {
            if (!cv.isConnected) return; // M4.9：canvas 已移出 DOM（离开主菜单）即停止 rAF，避免空转
            refreshPalette();
            const W = cw, H = ch, cxp = W / 2, cyp = H / 2, R = Math.min(W, H) * .34;
            cx.clearRect(0, 0, W, H);
            // 经纬点云
            for (let lat = -80; lat <= 80; lat += 8) {
                for (let lon = 0; lon < 360; lon += 5) {
                    const phi = lat * Math.PI / 180, th = lon * Math.PI / 180 + t * .4;
                    const x = Math.cos(phi) * Math.sin(th), y = Math.sin(phi), z = Math.cos(phi) * Math.cos(th);
                    const y2 = y * 0.5 - z * 0.86, z2 = y * 0.86 + z * 0.5;
                    const sx = cxp + x * R, sy = cyp - y2 * R, d = (z2 + 1) / 2;
                    cx.globalAlpha = .15 + d * .75;
                    cx.fillStyle = d > .5 ? PAL.cyanSoft : PAL.cyan;
                    cx.beginPath();
                    cx.arc(sx, sy, (.6 + d * 1.6) * devicePixelRatio, 0, 7);
                    cx.fill();
                }
            }
            // 轨道卫星
            for (const o of orb) {
                const a = o.a + t * o.sp;
                const x = Math.cos(a) * o.r * R, y = Math.sin(a) * o.r * R * 0.5 + o.h * R * .3;
                cx.globalAlpha = 1;
                cx.fillStyle = PAL.gold;
                cx.shadowColor = PAL.gold;
                cx.shadowBlur = 10 * devicePixelRatio;
                cx.beginPath();
                cx.arc(cxp + x, cyp + y, 2.2 * devicePixelRatio, 0, 7);
                cx.fill();
                cx.shadowBlur = 0;
            }
            // 中心徽记
            cx.globalAlpha = .9;
            cx.fillStyle = PAL.text;
            cx.font = '800 ' + (R * .55) + 'px Orbitron,sans-serif';
            cx.textAlign = 'center';
            cx.textBaseline = 'middle';
            cx.shadowColor = PAL.cyan;
            cx.shadowBlur = 24 * devicePixelRatio;
            cx.fillText('CN', cxp, cyp);
            cx.shadowBlur = 0;
            requestAnimationFrame(draw);
        }
        requestAnimationFrame(draw);
    }

    /* ── 雷达扫描光效（MainMenu #radar-scan，PixiJS 本地渲染） ──────
       2026-09-12：由 CSS conic-gradient 改为 PixiJS canvas——conic 从中心辐射
       天然呈扇形/三角形，且 CSS 背景旋转难以做成"从中心发出"的扫描线；
       PixiJS 用 Graphics 扇形 + Container 绕 pivot(中心) 旋转，从中心伸出的
       细光束绕中心扫过，即经典雷达扫描。库：本地 lib/pixi.min.js（无 CDN）。 */
    function initRadarScan(canvasId) {
        const cv = document.getElementById(canvasId);
        if (!cv) return;
        if (typeof PIXI === 'undefined') return; // 库缺失时静默跳过，不影响页面

        const ROT_SECONDS = 9;   // 9s 一圈（缓速扫描）
        const BEAM_OVER = 1.05;  // 光束长到容器对角线外（防穿帮，被八边形裁切优雅截断）
        let app = null, sweep = null, beamG, R = 0;
        let ro = null, destroyed = false;
        let radarPalette;

        function hexNum() { return parseInt((PAL.cyan || '#21e6ff').replace('#', ''), 16); }

        // 从中心 (0,0) 伸出的扇形光束（半角 halfDeg 度、长 R），沿**角度方向**渐变：
        // 扫过方向的前缘亮、尾部渐隐（雷达余晖感）。用 M 段楔形近似平滑渐变。
        // alphaFn(u)：u∈[0,1] 从尾部到前缘，返回该处透明度。
        function buildSector(halfDeg, alphaFn) {
            const g = new PIXI.Graphics();
            const a0 = -halfDeg * Math.PI / 180; // 尾部边（后扫侧）
            const a1 = halfDeg * Math.PI / 180;  // 前缘边（前扫侧）
            const M = 16;
            const c = hexNum();
            for (let i = 0; i < M; i++) {
                const u0 = i / M, u1 = (i + 1) / M;
                const al = alphaFn((u0 + u1) / 2);
                if (al <= 0.002) continue;
                const aa = a0 + (a1 - a0) * u0;
                const ab = a0 + (a1 - a0) * u1;
                g.moveTo(0, 0).lineTo(Math.cos(aa) * R, Math.sin(aa) * R)
                    .lineTo(Math.cos(ab) * R, Math.sin(ab) * R).closePath();
                g.fill({ color: c, alpha: al });
            }
            return g;
        }

        function recolor() {
            radarPalette = refreshPalette();
            // 单层光束：尾部微亮 → 前缘最亮（角度方向线性渐亮），无内/外层断层
            beamG = buildSector(7, u => .03 + .21 * u);
            sweep.removeChildren();
            sweep.addChild(beamG);
        }

        function onResize() {
            if (!app || destroyed) return;
            const r = cv.getBoundingClientRect();
            if (r.width < 2 || r.height < 2) return;
            app.renderer.resize(r.width, r.height);
            R = Math.hypot(r.width, r.height) * .5 * BEAM_OVER;
            sweep.position.set(r.width / 2, r.height / 2);
            recolor();
        }

        async function setup() {
            const r = cv.getBoundingClientRect();
            if (r.width < 2 || r.height < 2) return;
            R = Math.hypot(r.width, r.height) * .5 * BEAM_OVER;
            try {
                app = new PIXI.Application();
                await app.init({
                    canvas: cv,
                    width: r.width,
                    height: r.height,
                    backgroundAlpha: 0,
                    antialias: true,
                    resolution: window.devicePixelRatio || 1,
                    autoDensity: true
                });
            } catch (e) {
                app = null;
                return;
            }

            sweep = new PIXI.Container();
            sweep.position.set(r.width / 2, r.height / 2);
            app.stage.addChild(sweep);
            recolor();

            ro = new ResizeObserver(onResize);
            ro.observe(cv);

            if (REDUCED) return; // 静态光束，不旋转（尊重 prefers-reduced-motion）

            app.ticker.add((t) => {
                if (!cv.isConnected) { destroy(); return; } // 离开主菜单即停（同 initGlobe）
                if (refreshPalette() !== radarPalette) recolor();
                sweep.rotation = (sweep.rotation + t.deltaMS / 1000 * (Math.PI * 2 / ROT_SECONDS)) % (Math.PI * 2);
            });
        }

        function destroy() {
            if (destroyed) return;
            destroyed = true;
            ro?.disconnect();
            app?.destroy(true, { children: true });
            app = null;
        }

        setup();
    }

    /* ── 读数模拟（MainMenu #r2/#lat；#r1 在线人数为 r9-1 真实数据，由 setPlayerCount 写入） ── */
    function initReadout() {
        const r2 = document.getElementById('r2');
        const lat = document.getElementById('lat');
        if (!r2 || !lat) return;
        if (REDUCED) return;
        setInterval(() => {
            r2.textContent = (300 + Math.floor(Math.random() * 60));
            lat.textContent = (16 + Math.floor(Math.random() * 20));
        }, 2400);
    }

    /* r9-1：CnCNet 在线人数（真实数据，.NET 订阅 CnCNetPlayerCountTask 后写入） */
    function setPlayerCount(n) {
        const el = document.getElementById('r1');
        if (!el) return;
        el.textContent = n > 0 ? n.toLocaleString() : 'N/A';
    }

    /* ── Toast ─────────────────────────────────────────────────── */
    // kind: 可选 ''(默认青) | 'err'(红) | 'warn'(琥珀)，驱动断线/重连提示样式（M3.10）
    let toastTimer;
    function toast(msg, kind) {
        const t = document.getElementById('toast');
        if (!t) return;
        t.innerHTML = msg;
        t.className = 'toast show' + (kind ? ' ' + kind : '');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => t.classList.remove('show'), 1800);
    }

    /* ── 主菜单键盘导航（ESC 返回首页，实现「可退」） ──────────── */
    let menuKeyHandler;
    function initMenuKeyNav(dotNetRef) {
        disposeMenuKeyNav();
        menuKeyHandler = (e) => {
            if (e.key === 'Escape') dotNetRef.invokeMethodAsync('OnEscKey');
        };
        window.addEventListener('keydown', menuKeyHandler);
    }
    function disposeMenuKeyNav() {
        if (menuKeyHandler) {
            window.removeEventListener('keydown', menuKeyHandler);
            menuKeyHandler = null;
        }
    }

    /* ── 聊天区滚动到底部（在线大厅） ─────────────────────────── */
    function scrollToBottom(el) {
        if (!el) return;
        el.scrollIntoView({ block: 'nearest', behavior: REDUCED ? 'auto' : 'smooth' });
    }

    /* ── 视口尺寸（右键菜单坐标钳制） ────────────────────────── */
    function getViewport() {
        return { width: window.innerWidth, height: window.innerHeight };
    }

    /* ── 大厅键盘导航（ESC 关闭右键菜单/私聊窗，不导航） ────── */
    let lobbyKeyHandler;
    function initLobbyKeyNav(dotNetRef) {
        disposeLobbyKeyNav();
        lobbyKeyHandler = (e) => {
            if (e.key === 'Escape') dotNetRef.invokeMethodAsync('OnLobbyEsc');
        };
        window.addEventListener('keydown', lobbyKeyHandler);
    }
    function disposeLobbyKeyNav() {
        if (lobbyKeyHandler) {
            window.removeEventListener('keydown', lobbyKeyHandler);
            lobbyKeyHandler = null;
        }
    }

    /* ── 房主不活跃检测活动上报（原版 MouseMove → Reset；页面级 mousemove/keydown 节流回调） ── */
    let hostActivityHandler;
    let hostActivityTimer;
    function initHostActivityWatcher(dotNetRef) {
        disposeHostActivityWatcher();
        hostActivityHandler = () => {
            if (hostActivityTimer) return;
            hostActivityTimer = setTimeout(() => {
                hostActivityTimer = null;
                dotNetRef.invokeMethodAsync('OnHostActivity');
            }, 250);
        };
        window.addEventListener('mousemove', hostActivityHandler);
        window.addEventListener('keydown', hostActivityHandler);
    }
    function disposeHostActivityWatcher() {
        if (hostActivityHandler) {
            window.removeEventListener('mousemove', hostActivityHandler);
            window.removeEventListener('keydown', hostActivityHandler);
            hostActivityHandler = null;
        }
        if (hostActivityTimer) {
            clearTimeout(hostActivityTimer);
            hostActivityTimer = null;
        }
    }

    /* ── 复制文本到剪贴板（地图名复制；WebView2 优先 Clipboard API，降级 execCommand） ── */
    function copyText(text) {
        if (navigator.clipboard && window.isSecureContext) {
            navigator.clipboard.writeText(text).catch(() => fallbackCopy(text));
        } else {
            fallbackCopy(text);
        }
    }
    function fallbackCopy(text) {
        try {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.position = 'fixed';
            ta.style.opacity = '0';
            document.body.appendChild(ta);
            ta.select();
            document.execCommand('copy');
            document.body.removeChild(ta);
        } catch (e) { /* 忽略复制失败 */ }
    }

    // 地图预览对齐：出生点覆盖层（.spawn-layer，inset:0）与缩略图必须完全重合。
    // 缩略图以 object-fit:contain 渲染并保留原始宽高比；若容器只固定一个比例（如 802/324）
    // 或仅改 aspect-ratio，一旦容器宽度/高度受父级 max-width/max-height 约束发生截断，
    // contain 就会在容器内留白 → 出生点百分比坐标与图片像素错位。
    // 改为：按图片自然宽高比 + 父容器可用空间（clientWidth/clientHeight）直接算出容器实际宽高，
    // 使图片铺满容器无留白，覆盖层坐标与图片一一对应（多页共用，无 JS 时忽略）。
    // 窗口缩放/布局变化时经 ResizeObserver 重新对齐；首次 onload 若布局未就绪则稍后重试。
    function fitMapPreview(img) {
        try {
            if (!img || !img.isConnected || !img.naturalWidth || !img.naturalHeight) return;
            const box = img.closest('.cfg-map-preview');
            const wrap = box ? box.parentElement : null;
            if (!box || !wrap) return;
            const availW = wrap.clientWidth;
            const availH = wrap.clientHeight;
            if (!availW || !availH) {
                if (!img._fitRetried) {
                    img._fitRetried = true;
                    setTimeout(() => fitMapPreview(img), 80);
                }
                return;
            }
            const r = img.naturalWidth / img.naturalHeight;
            let w, h;
            if (availW / availH > r) { h = availH; w = Math.round(h * r); }
            else { w = availW; h = Math.round(w / r); }
            box.style.width = w + 'px';
            box.style.height = h + 'px';
            box.style.aspectRatio = '';
            if (!box._fitObserved) {
                box._fitObserved = true;
                try { new ResizeObserver(() => fitMapPreview(img)).observe(wrap); }
                catch (e) { /* 旧浏览器无 ResizeObserver：保持初始对齐 */ }
            }
        } catch (e) { /* 忽略 */ }
    }

    /* ── FPS 统计（真实渲染帧率：rAF 由 Chromium 渲染器驱动，计数即实际合成帧）。
        纯本地、零网络。每秒结算一次并做 EMA 平滑，写回所有 [data-fps] 元素。
        窗口最小化时 Chromium 会暂停 rAF，读数停更属正常行为。 */
    let _fpsFrames = 0;
    let _fpsSmooth = 0;
    (function fpsLoop() { _fpsFrames++; requestAnimationFrame(fpsLoop); })();
    setInterval(() => {
        const raw = _fpsFrames;
        _fpsFrames = 0;
        _fpsSmooth = _fpsSmooth === 0 ? raw : _fpsSmooth * 0.75 + raw * 0.25;
        const v = Math.round(_fpsSmooth);
        document.querySelectorAll('[data-fps]').forEach(el => { el.textContent = String(v); });
    }, 1000);

    /* ── 全局悬浮顶栏（原版 TopBar：鼠标移到顶部滑出，移开 1s 收回；F2/F3/F4/F12 快捷键） ── */
    let _topBarHideTimer = null;
    function initTopBar(dotnetRef) {
        const bar = document.getElementById('hud-topbar');
        if (!bar) return;
        const show = () => {
            if (_topBarHideTimer) { clearTimeout(_topBarHideTimer); _topBarHideTimer = null; }
            bar.classList.add('show');
        };
        const hide = () => {
            if (_topBarHideTimer) clearTimeout(_topBarHideTimer);
            _topBarHideTimer = setTimeout(() => bar.classList.remove('show'), 1000);
        };
        // 触发区 56px（顶部滑出判定）；顶栏展开后鼠标悬停在其矩形内则保持显示
        const onMove = (e) => {
            if (e.clientY <= 56) { show(); return; }
            const r = bar.getBoundingClientRect();
            if (r.height > 0 && e.clientY >= r.top && e.clientY <= r.bottom && e.clientX >= r.left && e.clientX <= r.right) { show(); return; }
            hide();
        };
        // 原版 TopBar 键盘监听：F2 遭遇战大厅 / F3 CnCNet 大厅 / F4 私信 / F12 选项
        const onKey = (e) => {
            let k = null;
            if (e.keyCode === 113) k = 2;        // F2
            else if (e.keyCode === 114) k = 3;   // F3
            else if (e.keyCode === 115) k = 4;   // F4
            else if (e.keyCode === 123) k = 12;  // F12
            if (k !== null) {
                e.preventDefault();
                dotnetRef.invokeMethodAsync('OnTopBarHotKey', k);
            }
        };
        window.addEventListener('mousemove', onMove);
        window.addEventListener('keydown', onKey);
        bar._topBarCleanup = () => {
            window.removeEventListener('mousemove', onMove);
            window.removeEventListener('keydown', onKey);
            if (_topBarHideTimer) { clearTimeout(_topBarHideTimer); _topBarHideTimer = null; }
        };
    }
    function disposeTopBar() {
        const bar = document.getElementById('hud-topbar');
        if (bar && bar._topBarCleanup) { bar._topBarCleanup(); delete bar._topBarCleanup; }
    }

    /* ── 主菜单音乐（兼容原版 MainMenuTheme：主题目录 DTACnCNetClient.ini [General] MainMenuTheme，
       原版 .ogg/.wma，web 端由宿主解析为 .mp3/.ogg/.wav 的可播放地址）。
       · 单例 <audio>，循环播放，音量默认取游戏 [Audio] SoundVolume（宿主传入）。
       · Chromium 自动播放策略：无用户手势时 play() 会被拒绝；此时挂一次性交互监听，
         首次点击/按键后再启动，避免主菜单静音到用户手动点播放。
       · 切换主题/进出主菜单用音量渐变，避免突兀。 */
    let _menuMusic = null;
    let _menuMusicFade = null;
    let _menuMusicAwaitingGesture = false;

    function menuMusic() {
        if (!_menuMusic) {
            _menuMusic = new Audio();
            _menuMusic.loop = true;
            _menuMusic.preload = 'auto';
        }
        return _menuMusic;
    }

    function menuMusicFadeTo(target, ms) {
        const el = menuMusic();
        if (_menuMusicFade) { cancelAnimationFrame(_menuMusicFade); _menuMusicFade = null; }
        const from = el.volume;
        const duration = Math.max(ms, 1);
        const start = performance.now();
        const step = (now) => {
            const t = Math.min((now - start) / duration, 1);
            el.volume = Math.max(0, Math.min(1, from + (target - from) * t));
            _menuMusicFade = t < 1 ? requestAnimationFrame(step) : null;
        };
        _menuMusicFade = requestAnimationFrame(step);
    }

    function playMenuMusic(url, volume) {
        if (!url) { stopMenuMusic(0); return; }
        const v = typeof volume === 'number' ? Math.max(0, Math.min(1, volume)) : 0.6;
        const el = menuMusic();

        // 同一首已在播放：只调整音量
        if (el.getAttribute('src') === url && !el.paused) { menuMusicFadeTo(v, 300); return; }

        if (el.getAttribute('src') !== url) {
            el.setAttribute('src', url);
            el.volume = 0;
        }
        el.loop = true;

        const started = () => menuMusicFadeTo(v, 900);
        const blocked = () => {
            if (_menuMusicAwaitingGesture) return;
            _menuMusicAwaitingGesture = true;
            const retry = () => {
                document.removeEventListener('pointerdown', retry, true);
                document.removeEventListener('keydown', retry, true);
                _menuMusicAwaitingGesture = false;
                const p = el.play();
                if (p && p.then) p.then(started).catch(() => {});
            };
            document.addEventListener('pointerdown', retry, true);
            document.addEventListener('keydown', retry, true);
        };

        const p = el.play();
        if (p && p.then) p.then(started).catch(blocked);
    }

    function stopMenuMusic(fadeMs) {
        const el = _menuMusic;
        if (!el || el.paused) return;
        const ms = typeof fadeMs === 'number' ? fadeMs : 300;
        if (ms <= 0) { el.pause(); el.volume = 0; return; }
        menuMusicFadeTo(0, ms);
        setTimeout(() => { if (_menuMusic && !_menuMusicFade) _menuMusic.pause(); }, ms + 80);
    }

    /* ── 自绘下拉（IconSelect）─────────────────────────────────────
       原生 <option> 无法渲染图片，故用按钮 + 列表自绘。列表走 Popover API 进 top layer：
       面板（.gl-panel）的 backdrop-filter 会成为 fixed 子元素的包含块、overflow:hidden 又将其裁剪，
       top layer 里的元素以视口为包含块，定位与裁剪问题一并消失。 */
    let selOpen = null; // { list, trigger }

    function selHide() {
        if (!selOpen) return;
        const state = selOpen;
        selOpen = null;
        document.removeEventListener('pointerdown', selOnPointerDown, true);
        document.removeEventListener('keydown', selOnKeyDown, true);
        window.removeEventListener('resize', selHide);
        try { state.list.hidePopover(); } catch (e) { /* 已关闭则忽略 */ }
    }

    // 点击列表与触发器之外即收起（触发器自身交给 Blazor 的切换逻辑处理，保证再次点击可关闭）
    function selOnPointerDown(e) {
        if (!selOpen) return;
        if (selOpen.list.contains(e.target) || selOpen.trigger.contains(e.target)) return;
        selHide();
    }

    function selOnKeyDown(e) {
        if (e.key === 'Escape') selHide();
    }

    function iconSelectToggle(trigger, list) {
        if (!trigger || !list || typeof list.showPopover !== 'function') return;
        if (selOpen && selOpen.list === list) { selHide(); return; }
        selHide();

        const r = trigger.getBoundingClientRect();
        const up = window.innerHeight - r.bottom < 260 && r.top > 260;
        list.style.left = r.left + 'px';
        list.style.top = (up ? r.top : r.bottom + 2) + 'px';
        list.style.minWidth = r.width + 'px';
        list.style.maxWidth = (window.innerWidth - r.left - 8) + 'px';
        list.style.transform = up ? 'translateY(-100%)' : 'none';
        list.showPopover();
        selOpen = { list, trigger };
        document.addEventListener('pointerdown', selOnPointerDown, true);
        document.addEventListener('keydown', selOnKeyDown, true);
        window.addEventListener('resize', selHide);
    }

    function iconSelectHide() { selHide(); }

    /* 滚轮切换：Blazor 的 @onwheel 注册的是 passive 监听，preventDefault 无效、事件还可能被页面滚动吞掉。
       这里用 { passive: false } 手动绑定在按钮上：滚一格切一项（90ms 限流，避免一次滚动连跳多格），
       并阻止事件冒泡出去导致页面跟着滚动。 */
    function iconSelectWheel(trigger, dotNetRef) {
        if (!trigger || !dotNetRef || typeof trigger.addEventListener !== 'function') return;
        if (trigger.__cnWheel) return; // 同一元素只绑一次（组件重渲染不会重复绑定）
        let last = 0;
        const onWheel = (e) => {
            if (!e.deltaY || trigger.disabled) return;
            e.preventDefault();
            const now = performance.now();
            if (now - last < 90) return;
            last = now;
            try { dotNetRef.invokeMethodAsync('OnWheelAsync', e.deltaY); }
            catch (err) { /* 组件已释放：忽略 */ }
        };
        trigger.__cnWheel = onWheel;
        trigger.addEventListener('wheel', onWheel, { passive: false });
    }

    function iconSelectWheelOff(trigger) {
        if (!trigger || !trigger.__cnWheel) return;
        trigger.removeEventListener('wheel', trigger.__cnWheel, { passive: false });
        trigger.__cnWheel = null;
    }

    // ── 界面音效（对齐上游 XNAUI：XNAButton 悬停/点击、CheckBox、DropDown） ──
    // 音频文件与搜索路径由 .NET 侧传入（Resources/button.wav、checkbox.wav、dropdown.wav）。
    const uiSounds = { urls: {}, volume: 1, hoverVolume: 1, ready: false, lastHover: null, cache: {} };

    function uiSoundVolume(name) {
        return name === 'buttonHover' ? uiSounds.volume * uiSounds.hoverVolume : uiSounds.volume;
    }

    function playUiSound(name) {
        const url = uiSounds.urls[name === 'buttonHover' ? 'button' : name];
        const volume = uiSoundVolume(name);
        if (!url || volume <= 0) return;
        try {
            let audio = uiSounds.cache[name];
            if (!audio) {
                audio = new Audio(url);
                audio.preload = 'auto';
                uiSounds.cache[name] = audio;
            }
            audio.volume = volume;
            audio.currentTime = 0;
            const p = audio.play();
            if (p && p.catch) p.catch(() => { /* 自动播放策略限制：静默忽略 */ });
        } catch { /* 忽略播放失败 */ }
    }

    // 悬停音效只作用于按钮/链接（原版 XNAButton 默认 HoverSoundEffect=button.wav；
    // 下拉框（原生 <select> 与自绘 .icon-sel）不播悬停音，原版 XNAClientDropDown 只有 ClickSoundEffect）。
    const UI_HOVER_SELECTOR = 'button:not([disabled]), a[href]';
    const UI_HOVER_EXCLUDED = '.icon-sel-btn, .icon-sel-item, .set-toggle';

    function uiHoverTarget(target) {
        if (!target || !target.closest) return null;
        const el = target.closest(UI_HOVER_SELECTOR);
        if (!el || el.closest(UI_HOVER_EXCLUDED)) return null;
        return el;
    }

    function uiClickHandler(e) {
        const target = e.target;
        if (!target || !target.closest) return;

        // 下拉框：打开/关闭与选择项都播放 dropdown.wav（原版 XNAClientDropDown）
        if (target.closest('.icon-sel-btn, .icon-sel-item')) {
            playUiSound('dropdown');
            return;
        }
        // 原生下拉框（原版 XNAClientDropDown）：展开时播放 dropdown.wav（AI 难度/地图/队伍/分辨率等）
        if (target.closest('select')) {
            playUiSound('dropdown');
            return;
        }
        // 选项卡（原版 XNAClientTabControl）：切换标签页时播放 button.wav
        if (target.closest('.load-tab, .stats-tab, .pm-tab')) {
            playUiSound('button');
            return;
        }
        // 复选框/开关：checkbox.wav（原版 XNAClientCheckBox）
        if (target.closest('input[type="checkbox"], input[type="radio"], [role="switch"], .set-toggle')) {
            playUiSound('checkbox');
            return;
        }
        // 按钮点击音：原版 XNAButton 默认没有 ClickSoundEffect（仅悬停音效），
        // 为与上游保持一致，只在游戏房间页（.groom，含 LAN 房间）内播放 button.wav；
        // 其余页面的按钮/链接点击不发声。
        const button = target.closest('button:not([disabled]), a[href]');
        if (button && button.closest('.groom')) playUiSound('button');
    }

    function uiHoverHandler(e) {
        if (e.pointerType && e.pointerType !== 'mouse') return;
        const el = uiHoverTarget(e.target);
        if (!el) { uiSounds.lastHover = null; return; }
        if (el === uiSounds.lastHover) return;
        // 在同一个按钮内部移动时 pointerover 也会触发，用相关元素过滤
        if (e.relatedTarget && el.contains(e.relatedTarget)) return;
        uiSounds.lastHover = el;
        playUiSound('buttonHover');
    }

    function initUiSounds(urls, volume, hoverVolume) {
        uiSounds.urls = urls || {};
        setUiSoundVolume(volume);
        setUiHoverVolume(hoverVolume);
        if (uiSounds.ready) return;
        uiSounds.ready = true;
        document.addEventListener('pointerover', uiHoverHandler, true);
        document.addEventListener('pointerout', (e) => {
            if (e.pointerType && e.pointerType !== 'mouse') return;
            const el = uiSounds.lastHover;
            if (el && !el.contains(e.relatedTarget)) uiSounds.lastHover = null;
        }, true);
        document.addEventListener('click', uiClickHandler, true);
        // 原生下拉框选择项：原版 XNADropDown 在选中项时同样播放 dropdown.wav
        document.addEventListener('change', (e) => {
            const el = e.target;
            if (el && el.tagName === 'SELECT' && !el.disabled) playUiSound('dropdown');
        }, true);
    }

    function setUiSoundVolume(volume) {
        uiSounds.volume = typeof volume === 'number' && volume >= 0 ? Math.min(1, volume) : 1;
        for (const key of Object.keys(uiSounds.cache)) uiSounds.cache[key].volume = uiSoundVolume(key);
    }

    function setUiHoverVolume(volume) {
        uiSounds.hoverVolume = typeof volume === 'number' && volume >= 0 ? Math.min(1, volume) : 1;
        const hover = uiSounds.cache.buttonHover;
        if (hover) hover.volume = uiSoundVolume('buttonHover');
    }

    function browserNow() {
        return performance.now();
    }

    // 等待浏览器完成当前帧的布局/绘制后再返回，用于测量首帧到可见的实际延迟。
    function afterPaint() {
        return new Promise(resolve => {
            requestAnimationFrame(() => requestAnimationFrame(() => resolve(performance.now())));
        });
    }

    // 等待目标路由页面挂载到 DOM，再等两帧布局/绘制完成（供启动预热导航使用）。
    function waitForPage(path, timeout) {
        return new Promise(resolve => {
            const selector = `.shell > [data-client-page="${path}"]`;
            const start = performance.now();
            const tick = () => {
                if (document.querySelector(selector)) {
                    requestAnimationFrame(() => requestAnimationFrame(() => resolve(true)));
                    return;
                }
                if (performance.now() - start > (timeout || 1200)) {
                    resolve(false);
                    return;
                }
                requestAnimationFrame(tick);
            };
            tick();
        });
    }

    window.cncnet = { initStars, initGlobe, initRadarScan, initReadout, setPlayerCount, toast, applyTheme, getTheme, setThemeUrls, initializeTheme, revealApp, warmPageTransition, prewarmImages, startPageSlide, beginPageTransition, injectCss, injectJs, initMenuKeyNav, disposeMenuKeyNav, scrollToBottom, getViewport, initLobbyKeyNav, disposeLobbyKeyNav, initHostActivityWatcher, disposeHostActivityWatcher, copyText, fitMapPreview, initTopBar, disposeTopBar, playMenuMusic, stopMenuMusic, initUiSounds, setUiSoundVolume, setUiHoverVolume, playUiSound, iconSelectToggle, iconSelectHide, iconSelectWheel, iconSelectWheelOff, now: browserNow, afterPaint, waitForPage };
})();

// ── 回放文件拖放导入（主菜单）─────────────────────────────────
// WebView 无法拿到本地文件路径，故把文件分块转 Base64 交给 .NET 落盘后走 ReplayManager.Import。
(function () {
    'use strict';
    let ref = null;
    let ext = 'yrrp';

    function hasReplayExtension(name) {
        return name.toLowerCase().endsWith('.' + ext.toLowerCase());
    }

    function onDragOver(e) {
        if (!ref) return;
        e.preventDefault();
        if (e.dataTransfer) e.dataTransfer.dropEffect = 'copy';
    }

    function onDragEnter(e) {
        if (!ref) return;
        e.preventDefault();
        document.body.classList.add('replay-drop');
    }

    function onDragLeave(e) {
        // relatedTarget 为 null 表示真正离开了窗口
        if (e.relatedTarget === null) document.body.classList.remove('replay-drop');
    }

    function readChunk(blob) {
        return new Promise(function (resolve, reject) {
            const reader = new FileReader();
            reader.onload = function () { resolve(String(reader.result)); };
            reader.onerror = function () { reject(reader.error); };
            reader.readAsDataURL(blob);
        });
    }

    async function onDrop(e) {
        document.body.classList.remove('replay-drop');
        if (!ref) return;
        e.preventDefault();

        const files = e.dataTransfer ? Array.from(e.dataTransfer.files) : [];
        if (files.length === 0) return;

        const file = files.find(function (f) { return hasReplayExtension(f.name); });

        if (!file) {
            try { await ref.invokeMethodAsync('ReplayDropInvalid', files[0].name); } catch (_) { }
            return;
        }

        try {
            await ref.invokeMethodAsync('ReplayDropBegin', file.name);

            const CHUNK = 256 * 1024;
            for (let pos = 0; pos < file.size; pos += CHUNK) {
                const dataUrl = await readChunk(file.slice(pos, pos + CHUNK));
                const comma = dataUrl.indexOf(',');
                await ref.invokeMethodAsync('ReplayDropChunk', dataUrl.substring(comma + 1));
            }

            await ref.invokeMethodAsync('ReplayDropEnd');
        } catch (err) {
            try { await ref.invokeMethodAsync('ReplayDropFailed', file.name, String(err)); } catch (_) { }
        }
    }

    window.replayDrop = {
        register: function (dotNetRef, extension) {
            window.replayDrop.unregister();
            ref = dotNetRef;
            ext = extension || 'yrrp';
            document.addEventListener('dragover', onDragOver, true);
            document.addEventListener('dragenter', onDragEnter, true);
            document.addEventListener('dragleave', onDragLeave, true);
            document.addEventListener('drop', onDrop, true);
        },
        unregister: function () {
            document.removeEventListener('dragover', onDragOver, true);
            document.removeEventListener('dragenter', onDragEnter, true);
            document.removeEventListener('dragleave', onDragLeave, true);
            document.removeEventListener('drop', onDrop, true);
            ref = null;
            document.body.classList.remove('replay-drop');
        }
    };
})();
