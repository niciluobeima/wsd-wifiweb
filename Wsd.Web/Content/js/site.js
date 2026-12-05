/* =========================================================
   环境监测系统 · 前端通用脚本
   只依赖原生 fetch，不引 jQuery。所有接口都返回 {code,message,data}。
   ========================================================= */

(function (window, document) {
    'use strict';

    var wsy = {};

    /* ---------------- 提示 ---------------- */

    var toastTimer = null;

    wsy.toast = function (message, type) {
        var el = document.getElementById('wsyToast');
        if (!el) {
            el = document.createElement('div');
            el.id = 'wsyToast';
            el.className = 'wsy-toast';
            document.body.appendChild(el);
        }

        el.textContent = message || '';
        el.className = 'wsy-toast show' + (type ? ' ' + type : '');

        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () {
            el.className = 'wsy-toast';
        }, 2600);
    };

    wsy.ok = function (message) {
        wsy.toast(message || '操作成功', 'success');
    };

    wsy.error = function (message) {
        wsy.toast(message || '操作失败', 'error');
    };

    /* ---------------- 请求 ---------------- */

    function buildQuery(params) {
        if (!params) return '';
        var parts = [];
        for (var key in params) {
            if (!params.hasOwnProperty(key)) continue;
            var value = params[key];
            if (value === null || value === undefined || value === '') continue;
            parts.push(encodeURIComponent(key) + '=' + encodeURIComponent(value));
        }
        return parts.length ? '?' + parts.join('&') : '';
    }

    /**
     * GET 请求，返回 data 部分。
     */
    wsy.get = function (url, params) {
        return fetch(url + buildQuery(params), {
            method: 'GET',
            credentials: 'same-origin',
            headers: { 'Accept': 'application/json', 'X-Requested-With': 'XMLHttpRequest' }
        }).then(handleResponse);
    };

    /**
     * POST 请求。data 是普通对象，按表单编码提交（配合 MVC 的模型绑定）。
     */
    wsy.post = function (url, data) {
        var body = new URLSearchParams();
        if (data) {
            for (var key in data) {
                if (!data.hasOwnProperty(key)) continue;
                var value = data[key];

                // 数组按同名键重复提交（MetricIds=1&MetricIds=2），
                // 这样 MVC 才能绑成 List<int>；拼成 "1,2" 是绑不出来的。
                if (Object.prototype.toString.call(value) === '[object Array]') {
                    for (var i = 0; i < value.length; i++) {
                        body.append(key, value[i] === null || value[i] === undefined ? '' : value[i]);
                    }
                    continue;
                }

                if (value === null || value === undefined) value = '';
                body.append(key, value);
            }
        }

        return fetch(url, {
            method: 'POST',
            credentials: 'same-origin',
            headers: {
                'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8',
                'Accept': 'application/json',
                'X-Requested-With': 'XMLHttpRequest'
            },
            body: body.toString()
        }).then(handleResponse);
    };

    function handleResponse(response) {
        if (response.status === 401) {
            window.location.href = '/Account/Login';
            return Promise.reject(new Error('未登录'));
        }

        if (!response.ok) {
            return Promise.reject(new Error('请求失败：HTTP ' + response.status));
        }

        return response.json().then(function (json) {
            if (json && json.code === 401) {
                window.location.href = '/Account/Login';
                return Promise.reject(new Error('未登录'));
            }
            return json;
        });
    }

    /**
     * 带提示的 POST：成功弹绿字，失败弹红字并返回 null。
     */
    wsy.submit = function (url, data, successMessage) {
        return wsy.post(url, data).then(function (res) {
            if (res.code === 0) {
                wsy.ok(successMessage || res.message);
                return res;
            }
            wsy.error(res.message);
            return null;
        }).catch(function (err) {
            wsy.error(err.message || '网络异常');
            return null;
        });
    };

    /* ---------------- 确认框 ---------------- */

    wsy.confirm = function (message, onConfirm) {
        if (window.confirm(message || '确定执行该操作吗？')) {
            onConfirm();
        }
    };

    /* ---------------- 工具 ---------------- */

    wsy.escape = function (text) {
        if (text === null || text === undefined) return '';
        return String(text)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    };

    /**
     * 从表单元素收集数据成对象。data-name 优先于 name，
     * 这样页面上的 name 可以保持语义，接口字段也能对上。
     */
    wsy.formData = function (container) {
        var result = {};
        if (!container) return result;

        var fields = container.querySelectorAll('input[name], select[name], textarea[name]');
        for (var i = 0; i < fields.length; i++) {
            var el = fields[i];
            if (el.type === 'checkbox') {
                result[el.name] = el.checked;
            } else if (el.type === 'radio') {
                if (el.checked) result[el.name] = el.value;
            } else {
                result[el.name] = el.value;
            }
        }
        return result;
    };

    /** 数字格式化：保留指定位数，空值显示 -- */
    wsy.num = function (value, digits) {
        if (value === null || value === undefined || value === '') return '--';
        var n = Number(value);
        if (isNaN(n)) return '--';
        return n.toFixed(digits === undefined ? 1 : digits);
    };

    /** 时间格式化 */
    wsy.time = function (value) {
        if (!value) return '--';
        return String(value).replace('T', ' ').substring(0, 19);
    };

    /* ---------------- 页面初始化 ---------------- */

    document.addEventListener('DOMContentLoaded', function () {
        // 侧边栏收起状态记忆
        var collapsed = localStorage.getItem('wsy_sidebar_collapsed');
        if (collapsed === '1') document.body.classList.add('sidebar-collapsed');

        var toggle = document.getElementById('sidebarToggle');
        if (toggle) {
            toggle.addEventListener('click', function () {
                if (window.innerWidth <= 992) {
                    document.body.classList.toggle('sidebar-open');
                } else {
                    document.body.classList.toggle('sidebar-collapsed');
                    localStorage.setItem('wsy_sidebar_collapsed',
                        document.body.classList.contains('sidebar-collapsed') ? '1' : '0');
                }
            });
        }

        // 固定布局：给内容区最后一张卡打标记。
        // 不能用 CSS 的 :last-child —— 页面底部常跟着弹窗/脚本，最后一张卡并不是最后一个子元素，
        // 匹配不上会导致列表卡不被拉伸、内容被 body 的 overflow:hidden 裁掉（整页看着像空的）。
        if (document.body.classList.contains('page-fixed-list')) {
            var content = document.querySelector('.wsy-content');
            if (content) {
                var cards = content.querySelectorAll(':scope > .wsy-card');
                if (cards.length) {
                    cards[cards.length - 1].classList.add('is-main-card');
                }
            }
        }

        // 左侧导航分类的展开/收起。
        // 规则：当前页所在分组一定展开（否则看不到自己在哪）；
        //       其他分组按上次记住的状态，从没点过就默认收起。
        (function initNavGroups() {
            // 选全部 .wsy-nav-group：data-nav-key 只用于记住展开状态，
            // 漏写属性不能让整个交互失效（之前就是模板忘了输出这个属性，
            // 结果三个分组点了没反应）。
            var groups = document.querySelectorAll('.wsy-nav-group');
            if (!groups.length) return;

            var KEY = 'wsy_nav_open';
            var saved = {};
            try { saved = JSON.parse(localStorage.getItem(KEY) || '{}') || {}; } catch (e) { saved = {}; }

            function persist() {
                var map = {};
                Array.prototype.forEach.call(groups, function (g, i) {
                    map[g.getAttribute('data-nav-key') || ('#' + i)] = g.classList.contains('open') ? 1 : 0;
                });
                try { localStorage.setItem(KEY, JSON.stringify(map)); } catch (e) { }
            }

            Array.prototype.forEach.call(groups, function (g, i) {
                var key = g.getAttribute('data-nav-key') || ('#' + i);
                var isCurrent = !!g.querySelector('.wsy-nav-item.active');
                g.classList.toggle('open', isCurrent ? true : saved[key] === 1);

                // 分类配了 Url 时渲染成 <a>，展开状态跟着页面走，不需要点击切换
                var head = g.querySelector('.wsy-nav-toggle');
                if (!head) return;

                head.addEventListener('click', function () {
                    // 侧边栏收起时点分类：先把侧边栏展开，否则展开了也看不见内容
                    if (document.body.classList.contains('sidebar-collapsed')) {
                        document.body.classList.remove('sidebar-collapsed');
                        try { localStorage.setItem('wsy_sidebar_collapsed', '0'); } catch (e) { }
                    }
                    g.classList.toggle('open');
                    persist();
                });
            });
        })();

        // 顶部多页签。思路跟 RuoYi 的 tags-view 一样：
        // 访问过的页面排成一排，点一下切过去，× 关掉，状态存 sessionStorage（关浏览器就清空）。
        // 服务端不参与，所以切页签不会触发新的页面渲染逻辑。
        (function initTabs() {
            var wrap = document.getElementById('wsyTabsScroll');
            if (!wrap) return;

            var KEY = 'wsy_tabs';
            var HOME = '/Home/Index';
            var MAX_TABS = 12;

            var curUrl = location.pathname;
            var curTitle = document.body.getAttribute('data-page-title') || document.title || '未命名页面';

            var menuEl = document.getElementById('wsyTabsMenu');
            var moreBtn = document.getElementById('wsyTabsMore');

            var tabs = loadTabs();

            // 当前页入列：同一个地址只保留一个，标题以最新的为准
            var idx = indexOfTab(curUrl);
            if (idx >= 0) {
                tabs[idx].title = curTitle;
            } else {
                tabs.push({ url: curUrl, title: curTitle });
            }

            // 开了太多就把最早的挤掉（当前页永远不挤）
            while (tabs.length > MAX_TABS) {
                var drop = -1;
                for (var i = 0; i < tabs.length; i++) {
                    if (tabs[i].url !== curUrl) { drop = i; break; }
                }
                if (drop < 0) break;
                tabs.splice(drop, 1);
            }

            saveTabs();
            render();

            if (moreBtn && menuEl) {
                moreBtn.addEventListener('click', function (ev) {
                    ev.stopPropagation();
                    menuEl.classList.toggle('show');
                });

                document.addEventListener('click', function () {
                    menuEl.classList.remove('show');
                });

                menuEl.addEventListener('click', function (ev) {
                    var act = ev.target.getAttribute('data-act');
                    if (!act) return;
                    menuEl.classList.remove('show');

                    if (act === 'close-current') {
                        closeTab(curUrl);
                    } else if (act === 'close-others') {
                        var keep = null;
                        for (var i = 0; i < tabs.length; i++) {
                            if (tabs[i].url === curUrl) { keep = tabs[i]; break; }
                        }
                        tabs = keep ? [keep] : [{ url: curUrl, title: curTitle }];
                        saveTabs();
                        render();
                    } else if (act === 'close-all') {
                        tabs = [];
                        saveTabs();
                        location.href = HOME;
                    }
                });
            }

            /* ---------------- 内部函数 ---------------- */

            function loadTabs() {
                try {
                    var arr = JSON.parse(sessionStorage.getItem(KEY) || '[]');
                    return Object.prototype.toString.call(arr) === '[object Array]' ? arr : [];
                } catch (e) {
                    return [];
                }
            }

            function saveTabs() {
                try { sessionStorage.setItem(KEY, JSON.stringify(tabs)); } catch (e) { }
            }

            function indexOfTab(url) {
                for (var i = 0; i < tabs.length; i++) {
                    if (tabs[i].url === url) return i;
                }
                return -1;
            }

            function render() {
                wrap.innerHTML = '';

                tabs.forEach(function (t) {
                    var a = document.createElement('a');
                    a.className = 'wsy-tab' + (t.url === curUrl ? ' active' : '');
                    a.href = t.url;
                    a.title = t.title;

                    var label = document.createElement('span');
                    label.textContent = t.title;
                    a.appendChild(label);

                    var x = document.createElement('i');
                    x.className = 'bi bi-x wsy-tab-close';
                    x.title = '关闭';
                    x.addEventListener('click', function (ev) {
                        ev.preventDefault();
                        ev.stopPropagation();
                        closeTab(t.url);
                    });
                    a.appendChild(x);

                    wrap.appendChild(a);
                });

                // 页签多了要保证当前页在可视范围内，否则不知道自己停在哪
                var act = wrap.querySelector('.wsy-tab.active');
                if (act && act.scrollIntoView) {
                    act.scrollIntoView({ block: 'nearest', inline: 'nearest' });
                }
            }

            function closeTab(url) {
                var i = indexOfTab(url);
                if (i < 0) return;

                tabs.splice(i, 1);
                saveTabs();

                if (url !== curUrl) {
                    render();
                    return;
                }

                // 关掉的正是当前页：先往右找，再往左找，都没有就回首页。
                // 不能留在空白页 —— 最后一个页签关掉也要落到一个真实存在的页面。
                var next = tabs[i] || tabs[i - 1];
                location.href = next ? next.url : HOME;
            }
        })();
    });

    /* =====================================================
       主题切换（深色 / 浅色）
       - 颜色全部由 site.css 的 :root 与 html[data-theme=dark] 两套变量控制
       - 选择存 localStorage，_Layout.cshtml 的 head 里有内联脚本先读一次防闪白
       - 这里只负责点击切换和图标同步
       ===================================================== */
    (function () {
        var root = document.documentElement;
        // 必须和 _Layout.cshtml 里那段"防闪白"脚本用同一个键。
        // 之前这里是 wsy-theme、Layout 读的是 wsd-theme，
        // 结果点了月亮变深色，一刷新又回浅色——设置根本没记住。
        var KEY = 'wsd-theme';

        function syncIcon(theme) {
            var icon = document.getElementById('themeIcon');
            if (!icon) return;
            // 浅色时显示月亮（点了变深色），深色时显示太阳（点了变浅色）
            icon.className = theme === 'dark' ? 'bi bi-sun' : 'bi bi-moon-stars';
        }

        function current() {
            return root.getAttribute('data-theme') === 'dark' ? 'dark' : 'light';
        }

        function apply(theme) {
            if (theme === 'dark') root.setAttribute('data-theme', 'dark');
            else root.removeAttribute('data-theme');
            syncIcon(theme);
        }

        // 首次进入：head 里已经设过属性，这里只同步图标
        apply(current());

        var btn = document.getElementById('themeToggle');
        if (btn) {
            btn.addEventListener('click', function () {
                var next = current() === 'dark' ? 'light' : 'dark';
                apply(next);
                try { localStorage.setItem(KEY, next); } catch (e) { }
            });
        }
    })();

    window.wsy = wsy;

})(window, document);
