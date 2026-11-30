// ==UserScript==
// @name         MGG 用户数据抓取（Izanami Lab 辅助）
// @namespace    izanami-lab.local
// @version      1.0.0
// @description  捕获游戏 GET /api/data/user 的原始响应并导出快照，供 Izanami Lab 模拟器导入
// @match        https://*.muvluv-girls-garden.com/*
// @match        https://play.games.dmm.co.jp/*
// @match        https://play.games.dmm.com/*
// @match        https://osapi.dmm.com/*
// @run-at       document-start
// @grant        none
// ==/UserScript==

/**
 * 只在本地使用/私下分发，不要提交到任何仓库。
 *
 * 原理：游戏是 Unity WebGL，业务请求走页面里的 XMLHttpRequest（同源）。
 * 本脚本在 document-start 旁路挂钩 XHR/fetch，只读不写，命中 /api/data/user
 * 时把原始响应字节存下来，导出为 mgg-http-capture v1 JSON：
 *
 *   { "format": "mgg-http-capture", "version": 1, "captured_at": "...",
 *     "request": {"method": "GET", "url": "...", "status": 200},
 *     "headers": {"x-client-version": "77", ...},
 *     "body_b64": "<响应原始字节>", "tool": "mgg-capture/1.0.0" }
 *
 * 模拟器侧的 src/importer 负责解 msgpack + KMS(LZ4) 并写入配置。
 */
(function () {
  'use strict';

  if (window.__MGG_CAPTURE_INSTALLED__) return;
  window.__MGG_CAPTURE_INSTALLED__ = true;

  var TOOL_VERSION = '1.0.0';
  // 兼容可能的路径变化：只要 URL 里出现 /data/user 就算目标
  var TARGET_RE = /\/data\/user(?:[?#]|$)/;
  var API_PREFIX = '/api';
  var MAX_HISTORY = 3;
  var MAX_SEEN = 20;

  // 面板只挂在"游戏帧"：DMM 外层页 / 桥接帧 / about:blank 空白帧 / 隐藏小帧都不画。
  // 判定依据：非空白协议 + 非 DMM 外层宿主 + 帧内有游戏画布（Unity canvas）。
  var WRAPPER_HOST_RE = /(^|\.)(play\.games\.dmm\.(co\.jp|com)|osapi\.dmm\.com)$/i;
  var LEGACY_HIDDEN_KEY = 'mgg-capture-panel-hidden';

  // 旧版把"隐藏面板"记在 sessionStorage 里，导致同一标签页刷新后也不恢复——清掉这个历史标记。
  try { sessionStorage.removeItem(LEGACY_HIDDEN_KEY); } catch (e) { /* ignore */ }

  function frameIsBlank() {
    return !location.hostname ||
      location.protocol === 'about:' ||
      location.protocol === 'blob:' ||
      location.protocol === 'data:';
  }

  function frameIsTiny() {
    return (window.innerWidth > 0 && window.innerWidth < 480) ||
      (window.innerHeight > 0 && window.innerHeight < 360);
  }

  function frameHasGameCanvas() {
    if (document.getElementById('unity-canvas') || document.getElementById('unity-container')) {
      return true;
    }
    var canvases = document.getElementsByTagName('canvas');
    for (var i = 0; i < canvases.length; i++) {
      if (canvases[i].width >= 480 && canvases[i].height >= 270) return true;
    }
    return false;
  }

  var SHOW_PANEL = !frameIsBlank() && !WRAPPER_HOST_RE.test(location.hostname);

  console.log('[MGG] 抓包脚本已注入：' + location.href +
    '（frame=' + (window.top === window ? 'top' : 'child') +
    '，showPanel=' + SHOW_PANEL + '，blank=' + frameIsBlank() + '）');

  var state = {
    latest: null,          // {bytes: Uint8Array, at: Date, url, status, method, headers}
    history: [],           // 最近 MAX_HISTORY 份
    seen: [],              // 最近 MAX_SEEN 条 /api 请求（诊断）
    headers: {},           // 最近一次成功捕获的请求头（供"重新抓取"重放）
    autoSave: true,
    autoSaved: false,
    panel: null,
    panelHidden: false,
    foreignTimer: null,
    log: []
  };

  // ─────────────────────────── 工具 ───────────────────────────

  function nowString() {
    var d = new Date();
    function p(n) { return String(n).padStart(2, '0'); }
    return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' +
      p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds());
  }

  function fileStamp() {
    var d = new Date();
    function p(n) { return String(n).padStart(2, '0'); }
    return '' + d.getFullYear() + p(d.getMonth() + 1) + p(d.getDate()) + '_' +
      p(d.getHours()) + p(d.getMinutes()) + p(d.getSeconds());
  }

  function humanBytes(n) {
    if (n < 1024) return n + ' B';
    if (n < 1024 * 1024) return (n / 1024).toFixed(1) + ' KB';
    return (n / 1024 / 1024).toFixed(2) + ' MB';
  }

  function isTarget(url) {
    return !!url && TARGET_RE.test(String(url));
  }

  function log(message) {
    state.log.push(nowString() + ' ' + message);
    if (state.log.length > 50) state.log.shift();
    render();
  }

  function toUint8(body) {
    if (!body) return null;
    if (body instanceof Uint8Array) return body;
    if (body instanceof ArrayBuffer) return new Uint8Array(body);
    if (ArrayBuffer.isView(body)) return new Uint8Array(body.buffer, body.byteOffset, body.byteLength);
    if (typeof body === 'string') return new TextEncoder().encode(body);
    return null;
  }

  function bytesToBase64(bytes) {
    var chunks = [];
    var STEP = 0x8000;
    for (var i = 0; i < bytes.length; i += STEP) {
      chunks.push(String.fromCharCode.apply(null, bytes.subarray(i, i + STEP)));
    }
    return btoa(chunks.join(''));
  }

  function download(filename, text) {
    try {
      var blob = new Blob([text], { type: 'application/json' });
      var url = URL.createObjectURL(blob);
      var a = document.createElement('a');
      a.href = url;
      a.download = filename;
      a.style.display = 'none';
      (document.body || document.documentElement).appendChild(a);
      a.click();
      setTimeout(function () { URL.revokeObjectURL(url); a.remove(); }, 2000);
      return true;
    } catch (e) {
      log('下载失败：' + e);
      return false;
    }
  }

  // ─────────────────────────── 捕获 ───────────────────────────

  function recordCapture(bytes, info) {
    if (!bytes || !bytes.length) return;
    var entry = {
      bytes: bytes.slice(0),
      at: new Date(),
      url: info.url,
      status: info.status,
      method: info.method || 'GET',
      headers: info.headers || {}
    };
    state.latest = entry;
    state.history.unshift(entry);
    if (state.history.length > MAX_HISTORY) state.history.pop();
    if (info.headers) state.headers = Object.assign({}, info.headers);
    // 非游戏帧只在真的抓到数据时才显示面板（正常情况下不会走到这里）
    ensurePanel();
    console.log('[MGG] 已捕获 ' + bytes.length + ' B：' + info.url);
    log('已捕获 ' + humanBytes(bytes.length) + ' / ' + info.url);
    if (state.autoSave && !state.autoSaved) {
      state.autoSaved = true;
      saveSnapshot(true);
    } else {
      render();
    }
  }

  function recordSeen(url, status, method) {
    var item = { url: String(url), status: status, method: method || 'GET', at: nowString() };
    state.seen.unshift(item);
    if (state.seen.length > MAX_SEEN) state.seen.pop();
  }

  function saveSnapshot(isAuto) {
    var latest = state.latest;
    if (!latest) { log('还没有捕获到数据'); return; }
    var doc = {
      format: 'mgg-http-capture',
      version: 1,
      captured_at: latest.at.toISOString(),
      request: { method: latest.method, url: latest.url, status: latest.status },
      headers: latest.headers || {},
      body_b64: bytesToBase64(latest.bytes),
      tool: 'mgg-capture/' + TOOL_VERSION
    };
    var ok = download('MGG_user_' + fileStamp() + '.mggraw.json', JSON.stringify(doc));
    log(ok ? (isAuto ? '已自动保存快照' : '已保存快照') : '保存失败');
    if (!ok && isAuto) state.autoSaved = false;
  }

  function saveRaw() {
    var latest = state.latest;
    if (!latest) { log('还没有捕获到数据'); return; }
    var blob = new Blob([latest.bytes], { type: 'application/octet-stream' });
    var url = URL.createObjectURL(blob);
    var a = document.createElement('a');
    a.href = url;
    a.download = 'MGG_user_' + fileStamp() + '.bin';
    a.style.display = 'none';
    (document.body || document.documentElement).appendChild(a);
    a.click();
    setTimeout(function () { URL.revokeObjectURL(url); a.remove(); }, 2000);
    log('已保存原始响应');
  }

  function replay() {
    var url = (state.latest && state.latest.url) ||
      (location.origin + '/api/data/user');
    var headers = Object.assign({ accept: 'application/vnd.msgpack' }, state.headers || {});
    delete headers['content-type'];
    log('重新请求 ' + url);
    fetch(url, { method: 'GET', headers: headers, credentials: 'include' })
      .then(function (res) {
        return res.arrayBuffer().then(function (buf) {
          if (!res.ok) { log('重放失败 HTTP ' + res.status); return; }
          recordCapture(new Uint8Array(buf), {
            url: url, status: res.status, method: 'GET',
            headers: headers
          });
        });
      })
      .catch(function (err) { log('重放失败：' + err); });
  }

  // ─────────────────────────── 钩子 ───────────────────────────

  function hookXHR() {
    var proto = XMLHttpRequest.prototype;
    var origOpen = proto.open;
    var origSend = proto.send;
    var origSetHeader = proto.setRequestHeader;

    proto.open = function (method, url) {
      try {
        this.__mgg = {
          method: method,
          url: String(url),
          headers: {}
        };
      } catch (e) { /* ignore */ }
      return origOpen.apply(this, arguments);
    };

    proto.setRequestHeader = function (name, value) {
      try {
        if (this.__mgg) this.__mgg.headers[String(name)] = String(value);
      } catch (e) { /* ignore */ }
      return origSetHeader.apply(this, arguments);
    };

    proto.send = function () {
      var self = this;
      var meta = this.__mgg || {};
      if (meta.url && meta.url.indexOf(API_PREFIX) >= 0) {
        this.addEventListener('loadend', function () {
          try {
            var status = self.status;
            recordSeen(meta.url, status, meta.method);
            // 任意 /api 请求的鉴权头都记下来，供"重新抓取"重放
            if (status === 200 && meta.headers) {
              var key = Object.keys(meta.headers).find(function (name) {
                return name.toLowerCase() === 'authorization';
              });
              if (key) state.headers = Object.assign({}, meta.headers);
            }
            if (!isTarget(meta.url) || status !== 200) return;
            var bytes = null;
            try { bytes = toUint8(self.response); } catch (e) { bytes = null; }
            if (!bytes) {
              try { bytes = toUint8(self.responseText); } catch (e) { bytes = null; }
            }
            if (bytes) {
              recordCapture(bytes, {
                url: meta.url, status: status, method: meta.method, headers: meta.headers
              });
            } else {
              log('命中 /api/data/user 但读不到响应体（responseType=' + self.responseType + '）');
            }
          } catch (e) {
            log('loadend 处理异常：' + e);
          }
        });
      }
      return origSend.apply(this, arguments);
    };
  }

  function hookFetch() {
    if (typeof window.fetch !== 'function') return;
    var origFetch = window.fetch;
    window.fetch = function (input, init) {
      var url = '';
      try {
        url = typeof input === 'string' ? input : (input && input.url) || '';
      } catch (e) { /* ignore */ }
      var promise = origFetch.apply(this, arguments);
      if (url && url.indexOf(API_PREFIX) >= 0) {
        promise.then(function (res) {
          try {
            recordSeen(url, res.status, (init && init.method) || 'GET');
            if (!isTarget(url) || !res.ok) return;
            res.clone().arrayBuffer().then(function (buf) {
              recordCapture(new Uint8Array(buf), {
                url: url, status: res.status, method: (init && init.method) || 'GET',
                headers: headersToObject(init && init.headers)
              });
            }).catch(function (e) { log('fetch 读体失败：' + e); });
          } catch (e) { /* ignore */ }
        }).catch(function () { /* ignore */ });
      }
      return promise;
    };
  }

  function headersToObject(headers) {
    var out = {};
    if (!headers) return out;
    try {
      if (typeof headers.forEach === 'function' && !Array.isArray(headers)) {
        headers.forEach(function (value, key) { out[key] = value; });
      } else if (Array.isArray(headers)) {
        headers.forEach(function (pair) {
          if (pair && pair.length === 2) out[String(pair[0])] = String(pair[1]);
        });
      } else if (typeof headers === 'object') {
        Object.keys(headers).forEach(function (key) { out[key] = String(headers[key]); });
      }
    } catch (e) { /* ignore */ }
    return out;
  }

  // ─────────────────────────── 面板 ───────────────────────────

  var PANEL_CSS = [
    'position:fixed', 'right:16px', 'top:16px', 'z-index:2147483647',
    'font:12px/1.5 "Microsoft YaHei UI","Segoe UI",sans-serif',
    'color:#cdd6f4', 'background:rgba(30,30,46,.96)', 'border:1px solid #45475a',
    'border-radius:8px', 'box-shadow:0 6px 24px rgba(0,0,0,.45)',
    'padding:8px 10px', 'min-width:260px', 'max-width:420px', 'user-select:none'
  ].join(';');

  var BTN_CSS = [
    'display:inline-block', 'margin:3px 4px 3px 0', 'padding:2px 8px',
    'border:1px solid #45475a', 'border-radius:4px', 'background:#313244',
    'color:#cdd6f4', 'cursor:pointer', 'font-size:12px'
  ].join(';');

  function makeButton(label, onClick) {
    var btn = document.createElement('button');
    btn.textContent = label;
    btn.setAttribute('style', BTN_CSS);
    btn.addEventListener('click', function (event) {
      event.stopPropagation();
      try { onClick(); } catch (e) { log('按钮异常：' + e); }
    });
    return btn;
  }

  // ✕ 只隐藏"本次页面加载"（内存标记，刷新即恢复）。
  // 想要长期不显示，请在 Tampermonkey 里停用脚本，而不是点 ✕。
  function ensurePanel() {
    if (state.panel || state.panelHidden) return;
    // 空白帧 / 隐藏小帧一律不画（即便真的捕获到数据，面板也没意义）
    if (frameIsBlank() || frameIsTiny() || WRAPPER_HOST_RE.test(location.hostname)) return;
    if (document.body || document.documentElement) buildPanel();
  }

  function togglePanel() {
    if (state.panel) {
      state.panelHidden = !state.panelHidden;
      state.panel.style.display = state.panelHidden ? 'none' : 'block';
    } else {
      state.panelHidden = false;
      ensurePanel();
      render();
    }
    console.log('[MGG] 面板' + (state.panelHidden ? '已隐藏（刷新后恢复）' : '已显示'));
  }

  function makeDraggable(panel, handle, onClick) {
    var dragging = false;
    var moved = false;
    var startX = 0;
    var startY = 0;
    var startLeft = 0;
    var startTop = 0;

    handle.addEventListener('mousedown', function (event) {
      if (event.button !== 0) return;
      var rect = panel.getBoundingClientRect();
      dragging = true;
      moved = false;
      startX = event.clientX;
      startY = event.clientY;
      startLeft = rect.left;
      startTop = rect.top;
      event.preventDefault();
      event.stopPropagation();
    });

    document.addEventListener('mousemove', function (event) {
      if (!dragging) return;
      var dx = event.clientX - startX;
      var dy = event.clientY - startY;
      if (!moved && Math.abs(dx) + Math.abs(dy) < 4) return;
      moved = true;
      panel.style.left = Math.max(0, startLeft + dx) + 'px';
      panel.style.top = Math.max(0, startTop + dy) + 'px';
      panel.style.right = 'auto';
      panel.style.bottom = 'auto';
    }, true);

    document.addEventListener('mouseup', function () {
      if (!dragging) return;
      dragging = false;
      if (!moved && typeof onClick === 'function') onClick();
      if (moved) {
        // 拖完后的那次 click 不要再触发折叠
        setTimeout(function () { moved = false; }, 0);
      }
    }, true);
  }

  function buildPanel() {
    if (state.panel || state.panelHidden || document.getElementById('mgg-capture-panel')) return;

    var panel = document.createElement('div');
    panel.id = 'mgg-capture-panel';
    panel.setAttribute('style', PANEL_CSS);

    var head = document.createElement('div');
    head.style.cssText = 'font-weight:bold;cursor:move;overflow:hidden;';
    var title = document.createElement('span');
    title.textContent = 'MGG 抓包 v' + TOOL_VERSION + ' ○ 等待中';
    head.appendChild(title);

    var closeBtn = document.createElement('span');
    closeBtn.textContent = '✕';
    closeBtn.title = '隐藏面板（刷新页面或按 Ctrl+Shift+M 恢复）';
    closeBtn.style.cssText = 'float:right;color:#f38ba8;cursor:pointer;padding-left:8px;';
    closeBtn.addEventListener('mousedown', function (event) { event.stopPropagation(); });
    closeBtn.addEventListener('click', function (event) {
      event.stopPropagation();
      state.panelHidden = true;
      panel.style.display = 'none';
      console.log('[MGG] 面板已隐藏：刷新页面或按 Ctrl+Shift+M 可恢复（抓包与自动保存不受影响）');
    });
    head.appendChild(closeBtn);
    panel.appendChild(head);

    var body = document.createElement('div');
    body.className = 'mgg-body';
    body.style.cssText = 'display:none;margin-top:6px;';
    panel.appendChild(body);

    makeDraggable(panel, head, function () {
      body.style.display = body.style.display === 'none' ? 'block' : 'none';
    });

    var status = document.createElement('div');
    status.className = 'mgg-status';
    body.appendChild(status);

    var actions = document.createElement('div');
    actions.style.marginTop = '4px';
    actions.appendChild(makeButton('保存快照', function () { saveSnapshot(false); }));
    actions.appendChild(makeButton('原始 bin', saveRaw));
    actions.appendChild(makeButton('重新抓取', replay));
    actions.appendChild(makeButton('诊断', function () { render(true); }));
    actions.appendChild(makeButton('清空', function () {
      state.latest = null; state.history = []; state.seen = []; state.autoSaved = false;
      log('已清空');
    }));
    body.appendChild(actions);

    var autoLabel = document.createElement('label');
    autoLabel.style.cssText = 'display:block;margin-top:4px;cursor:pointer;';
    var auto = document.createElement('input');
    auto.type = 'checkbox';
    auto.checked = state.autoSave;
    auto.addEventListener('click', function (event) {
      event.stopPropagation();
      state.autoSave = auto.checked;
    });
    autoLabel.appendChild(auto);
    autoLabel.appendChild(document.createTextNode(' 抓到即自动保存到下载目录'));
    body.appendChild(autoLabel);

    var detail = document.createElement('div');
    detail.className = 'mgg-detail';
    detail.style.cssText = 'margin-top:6px;max-height:180px;overflow:auto;color:#a6adc8;';
    body.appendChild(detail);

    state.panel = panel;
    state.statusNode = status;
    state.detailNode = detail;
    state.headNode = head;
    state.titleNode = title;
    (document.body || document.documentElement).appendChild(panel);
    console.log('[MGG] 面板已挂载到 ' + location.href);
    watchForeignPanels();
  }

  // 同一帧里若有旧版脚本也在画面板（同 id），保留我们自己的、删掉多余的。
  function watchForeignPanels() {
    if (state.foreignTimer) return;
    state.foreignTimer = setInterval(function () {
      if (!state.panel || !document.body) return;
      var nodes = document.querySelectorAll('#mgg-capture-panel');
      for (var i = 0; i < nodes.length; i++) {
        if (nodes[i] !== state.panel) {
          nodes[i].remove();
          console.log('[MGG] 移除了一个重复面板（可能是旧版脚本残留）');
        }
      }
    }, 2000);
  }

  var showDetail = false;

  function render(forceDetail) {
    if (forceDetail !== undefined) showDetail = forceDetail;
    if (!state.panel) return;
    var latest = state.latest;
    var head = state.headNode;
    var status = state.statusNode;
    var detail = state.detailNode;

    state.titleNode.textContent = 'MGG 抓包 v' + TOOL_VERSION + (latest ? ' ● 已捕获' : ' ○ 等待中');
    head.style.color = latest ? '#a6e3a1' : '#cdd6f4';

    if (latest) {
      status.textContent = '已捕获 ' + humanBytes(latest.bytes.length) + ' · ' +
        latest.at.toLocaleTimeString() + ' · HTTP ' + latest.status;
    } else {
      status.textContent = '本帧 ' + location.hostname +
        ' 等待 /data/user …（F12 控制台可见 [MGG] 日志）';
    }

    var lines = [];
    if (showDetail) {
      lines.push('页面：' + location.host + location.pathname +
        (window.top === window ? '（顶层）' : '（子帧）'));
      lines.push('最近请求：');
      state.seen.slice(0, 8).forEach(function (item) {
        lines.push('  ' + item.status + ' ' + item.method + ' ' + item.url.replace(/^https?:\/\/[^/]+/, ''));
      });
      if (state.log.length) {
        lines.push('日志：');
        state.log.slice(-8).forEach(function (line) { lines.push('  ' + line); });
      }
    }
    detail.textContent = lines.join('\n');
    detail.style.display = showDetail && lines.length ? 'block' : 'none';
  }

  // ─────────────────────────── 启动 ───────────────────────────

  try { hookXHR(); console.log('[MGG] XHR 钩子已安装'); }
  catch (e) { console.error('[MGG] XHR 钩子安装失败', e); }
  try { hookFetch(); console.log('[MGG] fetch 钩子已安装'); }
  catch (e) { console.error('[MGG] fetch 钩子安装失败', e); }
  window.__MGG_CAPTURE_STATE__ = state;

  // Ctrl+Shift+M：显示/隐藏面板（面板被 ✕ 隐藏后用它叫回来）
  document.addEventListener('keydown', function (event) {
    if (!event.ctrlKey || !event.shiftKey) return;
    if (String(event.key || '').toLowerCase() !== 'm') return;
    event.preventDefault();
    togglePanel();
  }, true);

  function whenBody(callback) {
    function run() {
      if (document.body || document.documentElement) callback();
    }
    if (document.body) { run(); return; }
    document.addEventListener('DOMContentLoaded', run, { once: true });
  }

  // 等游戏画布出现再挂面板：空白帧/桥接帧/隐藏小帧里没有 Unity canvas，
  // 也就不会留下多余的"等待中"浮窗。
  function waitForGameCanvas(callback) {
    var tries = 0;
    (function check() {
      if (frameHasGameCanvas()) { callback(true); return; }
      tries += 1;
      if (tries >= 40) { callback(false); return; }
      setTimeout(check, 500);
    })();
  }

  whenBody(function () {
    if (!SHOW_PANEL) {
      console.log('[MGG] 该帧不显示面板（' +
        (location.hostname || location.protocol) + '）：钩子已装，命中数据时会自动显示');
      return;
    }
    waitForGameCanvas(function (found) {
      if (!found) {
        console.log('[MGG] 20 秒内没检测到游戏画布，先不显示面板；抓到 /data/user 时会自动显示');
        return;
      }
      buildPanel();
      render();
      log('脚本已加载（' + TOOL_VERSION + '），等待 /api/data/user');
    });
  });
})();
