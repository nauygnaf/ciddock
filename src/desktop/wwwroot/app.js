(() => {
  const I18n = window.CidI18n;
  const t = (key, params) => I18n.t(key, params);
  const VALID_THEMES = ['ikb', 'midnight-ink', 'ink-classic', 'safety-orange'];
  const MB = 1024 * 1024;
  const pending = new Map();
  let reqSeq = 0;

  const state = {
    config: null,
    tasks: new Map(),
    selectedGatewayId: null,
    activeView: 'downloads',
    filter: 'all',
    collapsedDirs: new Set(),
    sparkPoints: new Array(28).fill(0)
  };

  const DEFAULT_RPC_TIMEOUT_MS = 30000;
  const NO_TIMEOUT_ACTIONS = new Set(['dir.pick', 'diagnostics.export']);

  function rpc(action, payload = {}, timeoutMs = DEFAULT_RPC_TIMEOUT_MS) {
    return new Promise((resolve, reject) => {
      const id = 'r' + (++reqSeq);
      const effectiveTimeout = NO_TIMEOUT_ACTIONS.has(action) ? 0 : timeoutMs;
      let timer = null;
      if (effectiveTimeout > 0) {
        timer = setTimeout(() => {
          if (pending.has(id)) {
            pending.delete(id);
            reject(new Error(t('toast.timeout', { action })));
          }
        }, effectiveTimeout);
      }
      pending.set(id, { resolve, reject, timer });
      try {
        window.chrome.webview.postMessage({ id, action, payload });
      } catch (err) {
        if (timer) clearTimeout(timer);
        pending.delete(id);
        reject(err);
      }
    });
  }

  window.chrome.webview.addEventListener('message', (event) => {
    const msg = event.data;
    if (!msg) return;

    if (msg.replyTo && pending.has(msg.replyTo)) {
      const { resolve, reject, timer } = pending.get(msg.replyTo);
      if (timer) clearTimeout(timer);
      pending.delete(msg.replyTo);
      if (msg.ok) resolve(msg.data);
      else {
        const key = msg.errorCode ? `err.${msg.errorCode}` : '';
        const localized = key && I18n.MESSAGES[I18n.getLang()]?.[key] ? t(key) : (msg.error || t('toast.opFailed'));
        const err = new Error(localized);
        err.code = msg.errorCode || '';
        reject(err);
      }
      return;
    }

    if (msg.event === 'taskUpdate') {
      state.tasks.set(msg.data.id, msg.data);
      renderTasks();
    } else if (msg.event === 'configUpdate') {
      state.config = msg.data;
      renderConfig();
    } else if (msg.event === 'windowState') {
      document.body.classList.toggle('is-maximized', Boolean(msg.data?.maximized));
    }
  });

  function fmtBytes(bytes) {
    if (!bytes || bytes <= 0) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let v = bytes;
    let i = 0;
    while (v >= 1024 && i < units.length - 1) {
      v /= 1024;
      i++;
    }
    return i === 0 ? `${Math.round(v)} B` : `${v.toFixed(1)} ${units[i]}`;
  }

  function fmtSpeedParts(bytesPerSec) {
    if (!bytesPerSec || bytesPerSec <= 0) return { val: '0.0', unit: 'B/s' };
    const units = ['B/s', 'KB/s', 'MB/s', 'GB/s'];
    let v = bytesPerSec;
    let i = 0;
    while (v >= 1024 && i < units.length - 1) {
      v /= 1024;
      i++;
    }
    return { val: i === 0 ? String(Math.round(v)) : v.toFixed(1), unit: units[i] };
  }

  function fmtSpeedLimit(bytesPerSec) {
    if (!bytesPerSec || bytesPerSec <= 0) return t('tele.unlimited');
    const mbps = bytesPerSec / MB;
    return `${mbps >= 10 ? mbps.toFixed(0) : mbps.toFixed(1)} MB/s`;
  }

  function fmtEta(sec) {
    if (!sec || !isFinite(sec) || sec <= 0) return '';
    if (sec < 60) return t('task.etaSec', { s: Math.ceil(sec) });
    const m = Math.floor(sec / 60);
    const s = Math.floor(sec % 60);
    return t('task.etaMin', { m, s });
  }

  function shortCid(cid) {
    if (!cid || cid.length <= 18) return cid || '';
    return `${cid.slice(0, 10)}…${cid.slice(-6)}`;
  }

  function shortDirLabel(relativePath) {
    if (!relativePath) return '';
    const idx = relativePath.lastIndexOf('/');
    if (idx <= 0) return '';
    return relativePath
      .slice(0, idx)
      .split('/')
      .map((seg) => (seg.length > 22 ? `${seg.slice(0, 10)}…${seg.slice(-6)}` : seg))
      .join('/');
  }

  function getDirRoot(relativePath) {
    if (!relativePath) return '';
    const idx = relativePath.indexOf('/');
    return idx > 0 ? relativePath.slice(0, idx) : '';
  }

  function extLabel(ext) {
    const e = (ext || '').replace('.', '').toUpperCase();
    return e ? e.slice(0, 4) : 'CID';
  }

  function esc(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function toast(message, isError = false) {
    const host = document.getElementById('toastHost');
    const el = document.createElement('div');
    el.className = 'toast' + (isError ? ' error' : '');
    el.textContent = message;
    host.appendChild(el);
    setTimeout(() => el.remove(), 3200);
  }

  function parseGatewayFullLink(raw) {
    const text = (raw || '').trim();
    if (!text) return null;
    let url;
    try {
      url = new URL(/^https?:\/\//i.test(text) ? text : `https://${text}`);
    } catch {
      return null;
    }
    const baseUrl = `${url.protocol}//${url.host}`;
    const pinataToken = url.searchParams.get('pinataGatewayToken');
    const genericToken = url.searchParams.get('token') || url.searchParams.get('access_token');
    const token = (pinataToken || genericToken || '').trim();
    let authMode = 'None';
    if (pinataToken) authMode = 'PinataHeader';
    else if (genericToken) authMode = 'BearerHeader';
    else if (url.hostname.toLowerCase().includes('mypinata.cloud')) authMode = 'PinataHeader';
    return { baseUrl, token, authMode };
  }

  function switchView(view) {
    state.activeView = view;
    document.querySelectorAll('.top-tab').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.view === view);
    });
    document.querySelectorAll('.view').forEach((sec) => {
      sec.classList.toggle('active', sec.id === `view-${view}`);
    });
  }

  function applyTheme(theme) {
    const t = VALID_THEMES.includes(theme) ? theme : 'ikb';
    document.documentElement.setAttribute('data-theme', t);
    document.querySelectorAll('[data-theme-set]').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.themeSet === t);
    });
  }

  function syncSpeedLimitDisplays(bytesPerSec) {
    const label = fmtSpeedLimit(bytesPerSec);
    const mbVal = String(Math.min(50, bytesPerSec / MB));
    document.getElementById('speedRange').value = mbVal;
    document.getElementById('speedValue').textContent = label;
    document.getElementById('quickSpeedRange').value = mbVal;
    document.getElementById('popLimitVal').textContent = label;
    document.getElementById('statusLimitLabel').textContent = label;

    const pill = document.getElementById('teleLimitPill');
    pill.textContent = bytesPerSec > 0 ? t('tele.limited', { limit: label }) : t('tele.unlimited');
    pill.className = 'mini-pill ' + (bytesPerSec > 0 ? 'warn' : 'ok');
  }

  function renderConfig() {
    const cfg = state.config;
    if (!cfg) return;

    applyTheme(cfg.theme);

    const dirEl = document.getElementById('downloadDirText');
    dirEl.textContent = `📁 ${cfg.downloadDir || '—'}`;
    document.getElementById('pickDirBtn').title = t('status.dirTitle', { dir: cfg.downloadDir || '—' });

    const activeGw = cfg.gateways.find((g) => g.id === cfg.activeGatewayId) || cfg.gateways[0];
    const ready = Boolean(activeGw && activeGw.baseUrl && (activeGw.authMode === 'None' || activeGw.hasToken));

    document.getElementById('headerGatewayDot').classList.toggle('ready', ready);
    const isPublicReady = ready && activeGw.authMode === 'None';
    document.getElementById('headerGatewayText').textContent = ready
      ? (isPublicReady ? t('status.gwReadyPublic', { name: activeGw.name }) : t('status.gwReady', { name: activeGw.name }))
      : (activeGw?.baseUrl ? t('status.gwNeedToken', { name: activeGw.name }) : t('status.gwUnset'));

    document.getElementById('teleGatewayShort').textContent = ready
      ? (isPublicReady ? t('tele.gwPublic', { name: activeGw.name }) : t('tele.gwHeader', { name: activeGw.name }))
      : t('tele.gwUnset');

    document.getElementById('setupBanner').classList.toggle('hidden', ready);

    const hist = cfg.history || [];
    const hb = document.getElementById('historyBadge');
    hb.textContent = String(hist.length);
    hb.classList.toggle('hidden', hist.length === 0);
    renderHistory(hist);

    const workers = cfg.parallelWorkers || 8;
    document.getElementById('workersRange').value = workers;
    document.getElementById('workersValue').textContent = `${workers} THREADS`;

    syncSpeedLimitDisplays(Number(cfg.maxSpeedBytesPerSec || 0));

    if (!state.selectedGatewayId || !cfg.gateways.some((g) => g.id === state.selectedGatewayId)) {
      state.selectedGatewayId = activeGw?.id || null;
    }
    renderGatewayList();
    populateGatewayForm(cfg.gateways.find((g) => g.id === state.selectedGatewayId));
  }

  function isActiveStatus(s) {
    return ['queued', 'probing', 'downloading', 'committing'].includes(s);
  }

  function matchesFilter(t) {
    if (state.filter === 'all') return true;
    if (state.filter === 'active') return isActiveStatus(t.status);
    if (state.filter === 'paused') return t.status === 'paused';
    if (state.filter === 'done') return t.status === 'completed';
    if (state.filter === 'failed') return t.status === 'failed' || t.status === 'cancelled';
    return true;
  }

  function taskView(t) {
    const isRunning = isActiveStatus(t.status);
    const isDone = t.status === 'completed';
    const isPaused = t.status === 'paused';
    const isFailed = t.status === 'failed' || t.status === 'cancelled';
    const canResume = (Boolean(t.canResume) && isFailed) || isPaused;
    const pct = Math.max(0, Math.min(100, t.progressPercent || 0));
    const cardState = isRunning ? 'running' : isDone ? 'done' : isPaused ? 'paused' : isFailed ? 'failed' : '';

    let statusLeft = '';
    let statusRight = '';
    if (t.status === 'queued') statusLeft = I18n.t('task.queued');
    else if (t.status === 'probing') statusLeft = I18n.t('task.probing');
    else if (t.status === 'downloading') {
      statusLeft = t.totalBytes > 0
        ? `${fmtBytes(t.receivedBytes)} / ${fmtBytes(t.totalBytes)} (${pct.toFixed(1)}%)`
        : I18n.t('task.receivedOnly', { received: fmtBytes(t.receivedBytes) });
      const speedStr = t.speedBytesPerSec > 0 ? `${fmtBytes(t.speedBytesPerSec)}/s` : '';
      const etaStr = fmtEta(t.etaSeconds);
      statusRight = [speedStr, etaStr].filter(Boolean).join(' · ');
    } else if (t.status === 'committing') {
      statusLeft = I18n.t('task.committing');
      statusRight = t.totalBytes > 0 ? fmtBytes(t.totalBytes) : '';
    } else if (isDone) {
      statusLeft = I18n.t('task.completed', { total: fmtBytes(t.totalBytes) });
      statusRight = I18n.t('task.verifiedCommit');
    } else if (isPaused) {
      statusLeft = t.totalBytes > 0
        ? I18n.t('task.pausedWithTotal', { received: fmtBytes(t.receivedBytes), total: fmtBytes(t.totalBytes) })
        : I18n.t('task.pausedOnly', { received: fmtBytes(t.receivedBytes) });
      statusRight = I18n.t('task.checkpointSaved');
    } else if (canResume) {
      statusLeft = t.totalBytes > 0
        ? I18n.t('task.resumableWithTotal', { received: fmtBytes(t.receivedBytes), total: fmtBytes(t.totalBytes) })
        : I18n.t('task.resumableOnly', { received: fmtBytes(t.receivedBytes) });
      statusRight = I18n.t('task.partSaved');
    } else {
      statusLeft = t.status === 'cancelled' ? I18n.t('task.cancelled') : I18n.t('task.failed');
    }
    return { isRunning, isDone, isPaused, isFailed, canResume, pct, cardState, statusLeft, statusRight };
  }

  function taskStructureKey(t, inGroup = false) {
    return [
      I18n.getLang(), t.status, t.canResume ? '1' : '0', t.verified ? '1' : '0', t.fileName, t.relativePath || '', t.extension, t.cid, t.source,
      t.activeWorkers > 1 ? t.activeWorkers : 0, t.errorCode || '', t.errorMessage || '', t.filePath || '', inGroup ? 'g' : 's'
    ].join('\u0001');
  }

  function localizedTaskError(task) {
    if (task.errorCode) {
      const key = `err.${task.errorCode}`;
      if (I18n.MESSAGES[I18n.getLang()]?.[key]) {
        return I18n.t(key);
      }
    }
    return task.errorMessage || '';
  }

  function taskCardHtml(t, view, inGroup = false) {
    const { isRunning, isDone, isPaused, isFailed, canResume, pct, cardState, statusLeft, statusRight } = view;
    const dirTag = !inGroup ? shortDirLabel(t.relativePath) : '';
    const subInGroup = inGroup && t.relativePath
      ? t.relativePath.split('/').slice(1, -1).join('/')
      : '';
    const errText = isFailed ? localizedTaskError(t) : '';
    return `
      <div class="task-card ${cardState}" data-id="${esc(t.id)}">
        <div class="task-top">
          <div class="file-badge">${esc(extLabel(t.extension))}</div>
          <div class="task-info">
            <div class="task-name" title="${esc(t.relativePath || t.fileName)}">${esc(t.fileName)}</div>
            <div class="task-sub">
              ${dirTag ? `<span class="folder-tag" title="${esc(t.relativePath)}">📁 ${esc(dirTag)}</span>` : ''}
              ${subInGroup ? `<span class="folder-tag">/${esc(subInGroup)}</span>` : ''}
              <span class="cid-mono" title="${esc(t.cid)}">${esc(shortCid(t.cid))}</span>
              ${t.activeWorkers > 1 && isRunning ? `<span class="worker-tag">${t.activeWorkers}T RANGE</span>` : ''}
              ${t.verified && isDone ? `<span class="verified-tag" title="${esc(I18n.t('task.verifiedTitle'))}">${esc(I18n.t('task.verifiedTag'))}</span>` : ''}
              ${canResume ? `<span class="folder-tag">${esc(I18n.t('task.resumableTag'))}</span>` : ''}
            </div>
          </div>
          <div class="task-actions">
            ${isRunning ? `<button class="btn btn-subtle btn-sm" data-act="pause" data-id="${esc(t.id)}">${esc(I18n.t('task.btnPause'))}</button>` : ''}
            ${isRunning ? `<button class="btn btn-ghost btn-sm" data-act="cancel" data-id="${esc(t.id)}">${esc(I18n.t('task.btnCancel'))}</button>` : ''}
            ${isDone ? `<button class="btn btn-subtle btn-sm" data-act="reveal" data-path="${esc(t.filePath || '')}">${esc(I18n.t('task.btnReveal'))}</button>` : ''}
            ${canResume ? `<button class="btn btn-accent btn-sm" data-act="resume" data-id="${esc(t.id)}">${esc(I18n.t('task.btnResume'))}</button>` : ''}
            ${isFailed && !canResume ? `<button class="btn btn-subtle btn-sm" data-act="retry" data-source="${esc(t.source || t.cid)}" data-name="${esc(t.fileName)}">${esc(I18n.t('task.btnRetry'))}</button>` : ''}
            ${!isRunning ? `<button class="icon-x-btn" data-act="remove" data-id="${esc(t.id)}" title="${esc(I18n.t('task.btnRemoveTitle'))}"><svg viewBox="0 0 14 14"><path d="M3 3l8 8M11 3l-8 8" stroke="currentColor" stroke-width="1.4"/></svg></button>` : ''}
          </div>
        </div>
        <div class="progress-track">
          <div class="progress-fill ${isDone ? 'done' : isPaused ? 'paused' : isFailed ? 'failed' : ''}" style="width: ${isDone ? 100 : pct}%"></div>
        </div>
        <div class="task-metrics">
          <span>${esc(statusLeft)}</span>
          <span>${esc(statusRight)}</span>
        </div>
        ${errText ? `<div class="error-line">${esc(errText)}</div>` : ''}
      </div>
    `;
  }

  function patchTaskCard(container, existingMap, t, inGroup) {
    const view = taskView(t);
    const skey = taskStructureKey(t, inGroup);
    let el = existingMap.get(t.id);
    existingMap.delete(t.id);

    if (!el || el.dataset.skey !== skey) {
      const tpl = document.createElement('template');
      tpl.innerHTML = taskCardHtml(t, view, inGroup).trim();
      const fresh = tpl.content.firstElementChild;
      fresh.dataset.skey = skey;
      if (el) el.replaceWith(fresh);
      el = fresh;
    } else {
      const fill = el.querySelector('.progress-fill');
      if (fill) fill.style.width = `${view.isDone ? 100 : view.pct}%`;
      const spans = el.querySelectorAll('.task-metrics > span');
      if (spans[0]) spans[0].textContent = view.statusLeft;
      if (spans[1]) spans[1].textContent = view.statusRight;
    }
    return el;
  }

  function renderTasks() {
    const all = Array.from(state.tasks.values()).sort(
      (a, b) => new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime()
    );

    const activeCount = all.filter((t) => isActiveStatus(t.status)).length;
    const pausedCount = all.filter((t) => t.status === 'paused').length;
    const doneCount = all.filter((t) => t.status === 'completed').length;
    const failedCount = all.filter((t) => t.status === 'failed' || t.status === 'cancelled').length;

    const badge = document.getElementById('activeTaskBadge');
    badge.textContent = String(activeCount);
    badge.classList.toggle('hidden', activeCount === 0);

    document.getElementById('cntAll').textContent = String(all.length);
    document.getElementById('cntActive').textContent = String(activeCount);
    document.getElementById('cntPaused').textContent = String(pausedCount);
    document.getElementById('cntDone').textContent = String(doneCount);
    document.getElementById('cntFailed').textContent = String(failedCount);
    document.getElementById('filterFailedBtn').classList.toggle('hidden', failedCount === 0 && state.filter !== 'failed');

    document.getElementById('queueToolbar').classList.toggle('hidden', all.length === 0);
    document.getElementById('pauseAllBtn').disabled = activeCount === 0;
    document.getElementById('resumeAllBtn').disabled = pausedCount === 0 && all.filter((t) => t.canResume && !isActiveStatus(t.status)).length === 0;
    document.getElementById('clearDoneBtn').disabled = doneCount === 0;

    const visible = all.filter(matchesFilter);
    document.getElementById('emptyTasksState').classList.toggle('hidden', all.length > 0);

    // 按目录根目录名把同一目录的多个任务自动归组（2 个以上同目录才分组，单文件直接平铺）
    const rootCounts = new Map();
    visible.forEach((t) => {
      const root = getDirRoot(t.relativePath);
      if (root) rootCounts.set(root, (rootCounts.get(root) || 0) + 1);
    });

    const entries = [];
    const groupedMap = new Map();
    visible.forEach((t) => {
      const root = getDirRoot(t.relativePath);
      if (root && (rootCounts.get(root) || 0) >= 2) {
        let g = groupedMap.get(root);
        if (!g) {
          g = { kind: 'dir', key: 'dir:' + root, root, items: [] };
          groupedMap.set(root, g);
          entries.push(g);
        }
        g.items.push(t);
      } else {
        entries.push({ kind: 'file', key: 'task:' + t.id, task: t });
      }
    });

    const container = document.getElementById('taskList');
    const existingTop = new Map();
    Array.from(container.children).forEach((el) => {
      const k = el.dataset.entryKey;
      if (k) existingTop.set(k, el);
    });

    entries.forEach((entry, idx) => {
      let node;
      if (entry.kind === 'file') {
        const subMap = new Map();
        const prev = existingTop.get(entry.key);
        if (prev) {
          subMap.set(entry.task.id, prev);
          existingTop.delete(entry.key);
        }
        node = patchTaskCard(container, subMap, entry.task, false);
        node.dataset.entryKey = entry.key;
      } else {
        const existingGroup = existingTop.get(entry.key);
        existingTop.delete(entry.key);
        const collapsed = state.collapsedDirs.has(entry.root);
        const doneInGroup = entry.items.filter((x) => x.status === 'completed').length;
        const firstFilePath = entry.items.find((x) => x.filePath)?.filePath || '';
        const displayRoot = entry.root.length > 26 ? `${entry.root.slice(0, 12)}…${entry.root.slice(-8)}` : entry.root;

        if (!existingGroup) {
          const tpl = document.createElement('template');
          tpl.innerHTML = `
            <div class="dir-group ${collapsed ? 'collapsed' : ''}" data-entry-key="${esc(entry.key)}" data-dir-root="${esc(entry.root)}">
              <div class="dir-group-head" data-toggle-dir="${esc(entry.root)}">
                <div class="dir-group-left">
                  <span class="dir-chevron">▼</span>
                  <div class="file-badge">DIR</div>
                  <div class="task-info">
                    <div class="task-name" title="${esc(entry.root)}">📁 ${esc(displayRoot)}</div>
                    <div class="task-sub"><span class="folder-tag dir-summary-tag"></span></div>
                  </div>
                </div>
                <button class="btn btn-subtle btn-sm dir-open-btn hidden" data-act="reveal" data-path="">打开目录</button>
              </div>
              <div class="dir-group-body"></div>
            </div>
          `.trim();
          node = tpl.content.firstElementChild;
        } else {
          node = existingGroup;
          node.classList.toggle('collapsed', collapsed);
        }

        const summaryTag = node.querySelector('.dir-summary-tag');
        if (summaryTag) summaryTag.textContent = t('dir.summary', { done: doneInGroup, total: entry.items.length });

        const openBtn = node.querySelector('.dir-open-btn');
        if (openBtn) {
          openBtn.textContent = t('dir.openBtn');
          if (firstFilePath) {
            openBtn.classList.remove('hidden');
            openBtn.dataset.path = firstFilePath;
          } else {
            openBtn.classList.add('hidden');
          }
        }

        const bodyEl = node.querySelector('.dir-group-body');
        const childExisting = new Map();
        Array.from(bodyEl.children).forEach((el) => childExisting.set(el.dataset.id, el));
        entry.items.forEach((childTask, cIdx) => {
          const childEl = patchTaskCard(bodyEl, childExisting, childTask, true);
          if (bodyEl.children[cIdx] !== childEl) {
            bodyEl.insertBefore(childEl, bodyEl.children[cIdx] || null);
          }
        });
        childExisting.forEach((el) => el.remove());
      }

      if (container.children[idx] !== node) {
        container.insertBefore(node, container.children[idx] || null);
      }
    });

    existingTop.forEach((el) => el.remove());
  }

  function renderSparkline() {
    const pts = state.sparkPoints;
    const limitBps = Number(state.config?.maxSpeedBytesPerSec || 0);
    const maxVal = Math.max(256 * 1024, ...pts, limitBps > 0 ? limitBps * 1.25 : 0);
    const w = 240;
    const h = 52;
    const step = w / (pts.length - 1);
    const coords = pts.map((v, i) => [
      (i * step).toFixed(1),
      (h - 4 - (Math.max(0, v) / maxVal) * (h - 10)).toFixed(1)
    ]);
    const lineD = coords.map((p, i) => `${i === 0 ? 'M' : 'L'}${p[0]},${p[1]}`).join(' ');
    const areaD = `${lineD} L${w},${h} L0,${h} Z`;
    document.getElementById('sparkLine').setAttribute('d', lineD);
    document.getElementById('sparkArea').setAttribute('d', areaD);
  }

  function tickTelemetry() {
    let totalSpeed = 0;
    let totalWorkers = 0;
    let activeTasks = 0;
    state.tasks.forEach((t) => {
      if (isActiveStatus(t.status)) activeTasks++;
      if (t.status === 'downloading') {
        totalSpeed += Number(t.speedBytesPerSec || 0);
        totalWorkers += Number(t.activeWorkers || 0);
      }
    });

    state.sparkPoints.push(totalSpeed);
    state.sparkPoints.shift();

    const sp = fmtSpeedParts(totalSpeed);
    document.getElementById('liveSpeedText').innerHTML = `${esc(sp.val)} <small>${esc(sp.unit)}</small>`;
    document.getElementById('teleWorkersText').textContent = activeTasks > 0
      ? t('tele.activeWorkers', { active: activeTasks, workers: totalWorkers })
      : (state.tasks.size > 0 ? t('tele.idle', { total: state.tasks.size }) : t('tele.idleZero'));

    renderSparkline();
  }

  function renderHistory(items) {
    const empty = document.getElementById('emptyHistoryState');
    const container = document.getElementById('historyList');
    empty.classList.toggle('hidden', items.length > 0);
    const locale = I18n.getLang() === 'zh' ? 'zh-CN' : 'en-US';
    container.innerHTML = items.map((h) => {
      const timeStr = new Date(h.completedAt).toLocaleString(locale, { hour12: false });
      return `
        <div class="task-card done">
          <div class="task-top">
            <div class="file-badge">${esc(extLabel(h.extension))}</div>
            <div class="task-info">
              <div class="task-name" title="${esc(h.fileName)}">${esc(h.fileName)}</div>
              <div class="task-sub">
                <span class="cid-mono">${esc(shortCid(h.cid))}</span>
                <span>${esc(fmtBytes(h.sizeBytes))}</span>
                <span>${esc(timeStr)}</span>
              </div>
            </div>
            <div class="task-actions">
              <button class="btn btn-subtle btn-sm" data-act="reveal" data-path="${esc(h.filePath || '')}">${esc(t('task.btnReveal'))}</button>
            </div>
          </div>
        </div>
      `;
    }).join('');
  }

  function renderGatewayList() {
    const cfg = state.config;
    const listEl = document.getElementById('gatewayList');
    listEl.innerHTML = cfg.gateways.map((g) => {
      const isSelected = g.id === state.selectedGatewayId;
      const isActive = g.id === cfg.activeGatewayId;
      let host = t('gw.hostUnset');
      try {
        if (g.baseUrl) host = new URL(g.baseUrl).host;
      } catch {
        host = g.baseUrl;
      }
      return `
        <button class="gw-item ${isSelected ? 'selected' : ''}" data-gwid="${esc(g.id)}">
          <div class="gw-item-head">
            <span class="gw-item-name">${esc(g.name)}</span>
            ${isActive ? '<span class="active-tag">ACTIVE</span>' : ''}
          </div>
          <div class="gw-item-host">${esc(host)}</div>
        </button>
      `;
    }).join('');
  }

  function populateGatewayForm(gw) {
    document.getElementById('testResultBox').classList.add('hidden');
    if (!gw) {
      document.getElementById('gwId').value = '';
      document.getElementById('gwName').value = '';
      document.getElementById('gwUrl').value = '';
      document.getElementById('gwAuthMode').value = 'PinataHeader';
      document.getElementById('gwCustomHeader').value = 'x-pinata-gateway-token';
      document.getElementById('gwToken').value = '';
      document.getElementById('tokenStateBadge').textContent = t('gw.tokenUnset');
      document.getElementById('tokenStateBadge').classList.remove('encrypted');
      document.getElementById('deleteGatewayBtn').classList.add('hidden');
      syncAuthModeUi();
      return;
    }

    document.getElementById('gwId').value = gw.id;
    document.getElementById('gwName').value = gw.name;
    document.getElementById('gwUrl').value = gw.baseUrl;
    document.getElementById('gwAuthMode').value = gw.authMode || 'PinataHeader';
    document.getElementById('gwCustomHeader').value = gw.customHeaderName || 'x-pinata-gateway-token';
    document.getElementById('gwToken').value = '';

    const badge = document.getElementById('tokenStateBadge');
    badge.textContent = gw.hasToken ? t('gw.tokenEncrypted') : t('gw.tokenUnset');
    badge.classList.toggle('encrypted', Boolean(gw.hasToken));

    const canDelete = (state.config?.gateways?.length || 0) > 1;
    document.getElementById('deleteGatewayBtn').classList.toggle('hidden', !canDelete);
    syncAuthModeUi();
  }

  function syncAuthModeUi() {
    const mode = document.getElementById('gwAuthMode').value;
    document.getElementById('customHeaderWrap').classList.toggle('hidden', mode !== 'CustomHeader');
    document.getElementById('tokenRow').classList.toggle('hidden', mode === 'None');
    document.getElementById('queryWarnTip').classList.toggle('hidden', mode !== 'PinataQueryLegacy');
  }

  async function saveSpeedLimitBytes(bytes) {
    try {
      const res = await rpc('prefs.update', { maxSpeedBytesPerSec: bytes });
      state.config = res.config;
      syncSpeedLimitDisplays(bytes);
      toast(bytes > 0 ? t('toast.speedLimited', { limit: fmtSpeedLimit(bytes) }) : t('toast.speedUnlimited'));
    } catch (err) {
      toast(t('toast.speedSaveFail', { msg: err.message }), true);
    }
  }

  async function switchLanguage(nextLang, showNotice = true) {
    const applied = I18n.setLang(nextLang, true);
    renderConfig();
    renderTasks();
    tickTelemetry();
    if (showNotice) toast(t('toast.langSwitched'));
    try {
      const res = await rpc('prefs.update', { language: applied });
      if (res?.config) state.config = res.config;
    } catch {}
  }

  function bindEvents() {
    const titlebar = document.getElementById('titlebar');
    titlebar.addEventListener('mousedown', (e) => {
      if (e.button !== 0 || e.detail >= 2 || e.target.closest('button, .top-tabs')) return;
      e.preventDefault();
      rpc('window.drag').catch(() => {});
    });
    titlebar.addEventListener('dblclick', (e) => {
      if (e.target.closest('button, .top-tabs')) return;
      rpc('window.toggleMaximize').catch(() => {});
    });

    const resizeHandles = document.getElementById('resizeHandles');
    if (resizeHandles) {
      resizeHandles.addEventListener('mousedown', (e) => {
        if (e.button !== 0) return;
        const handle = e.target.closest('[data-resize]');
        if (!handle) return;
        e.preventDefault();
        rpc('window.resize', { edge: handle.dataset.resize }).catch(() => {});
      });
    }

    document.getElementById('winMinBtn').addEventListener('click', () => rpc('window.minimize'));
    document.getElementById('winMaxBtn').addEventListener('click', () => rpc('window.toggleMaximize'));
    document.getElementById('winCloseBtn').addEventListener('click', () => rpc('window.close'));

    document.getElementById('langToggleBtn').addEventListener('click', () => {
      const next = I18n.getLang() === 'zh' ? 'en' : 'zh';
      switchLanguage(next, true);
    });

    document.querySelectorAll('[data-lang-set]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.dataset.langSet !== I18n.getLang()) {
          switchLanguage(btn.dataset.langSet, true);
        }
      });
    });

    document.getElementById('themeSwitcher').addEventListener('click', async (e) => {
      const btn = e.target.closest('[data-theme-set]');
      if (!btn) return;
      const next = btn.dataset.themeSet;
      applyTheme(next);
      const res = await rpc('prefs.update', { theme: next });
      state.config = res.config;
    });

    document.querySelectorAll('.top-tab').forEach((btn) => {
      btn.addEventListener('click', () => switchView(btn.dataset.view));
    });
    document.getElementById('headerGatewayPill').addEventListener('click', () => switchView('gateways'));
    document.getElementById('goSetupBtn').addEventListener('click', () => switchView('gateways'));

    document.getElementById('pickDirBtn').addEventListener('click', async () => {
      const res = await rpc('dir.pick');
      if (res.selected && res.config) {
        state.config = res.config;
        renderConfig();
        toast(t('toast.dirUpdated'));
      }
    });

    // 底部快捷限速弹出层
    const speedPop = document.getElementById('speedPopover');
    document.getElementById('speedPopBtn').addEventListener('click', (e) => {
      e.stopPropagation();
      speedPop.classList.toggle('hidden');
    });
    document.addEventListener('click', (e) => {
      if (!speedPop.contains(e.target) && !e.target.closest('#speedPopBtn')) {
        speedPop.classList.add('hidden');
      }
    });
    document.getElementById('quickSpeedRange').addEventListener('input', (e) => {
      syncSpeedLimitDisplays(Math.round(Number(e.target.value) * MB));
    });
    document.getElementById('quickSpeedRange').addEventListener('change', (e) => {
      saveSpeedLimitBytes(Math.round(Number(e.target.value) * MB));
    });
    speedPop.querySelectorAll('[data-spd]').forEach((btn) => {
      btn.addEventListener('click', () => {
        saveSpeedLimitBytes(Math.round(Number(btn.dataset.spd) * MB));
        speedPop.classList.add('hidden');
      });
    });

    // CID 输入与识别
    const cidInput = document.getElementById('cidInput');
    let parseTimer = null;
    const refreshDetection = () => {
      clearTimeout(parseTimer);
      parseTimer = setTimeout(async () => {
        const text = cidInput.value.trim();
        const pill = document.getElementById('cidDetectPill');
        if (!text) {
          pill.classList.add('hidden');
          return;
        }
        try {
          const res = await rpc('cid.parse', { text });
          const n = res.items?.length || 0;
          if (n > 0) {
            pill.textContent = t('dock.detected', { n });
            pill.classList.remove('hidden');
          } else {
            pill.classList.add('hidden');
          }
        } catch {
          pill.classList.add('hidden');
        }
      }, 140);
    };

    cidInput.addEventListener('input', refreshDetection);
    cidInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && (e.ctrlKey || !e.shiftKey)) {
        e.preventDefault();
        triggerDownload();
      }
    });

    document.getElementById('pasteBtn').addEventListener('click', async () => {
      try {
        const res = await rpc('clipboard.read');
        if (res.text) {
          cidInput.value = res.text;
          cidInput.focus();
          refreshDetection();
        } else {
          toast(t('toast.clipboardEmpty'));
        }
      } catch (err) {
        toast(err.message, true);
      }
    });

    let isEnqueuing = false;
    async function triggerDownload() {
      if (isEnqueuing) return;
      const text = cidInput.value.trim();
      if (!text) {
        toast(t('toast.pasteCidFirst'), true);
        return;
      }

      const startBtn = document.getElementById('startDownloadBtn');
      const pendingBar = document.getElementById('enqueuePendingBar');
      isEnqueuing = true;
      startBtn.disabled = true;
      startBtn.classList.add('is-loading');
      startBtn.innerHTML = `<span class="spinner-ring"></span> ${esc(t('dock.probingBtn'))}`;
      pendingBar.classList.remove('hidden');

      try {
        const res = await rpc('download.enqueue', { text });
        cidInput.value = '';
        document.getElementById('cidDetectPill').classList.add('hidden');
        if (res.directory) {
          const d = res.directory;
          toast(t('toast.dirEnqueued', {
            count: d.fileCount,
            size: fmtBytes(d.totalBytes),
            trunc: d.truncated ? t('toast.dirTruncated') : ''
          }));
        } else {
          toast(t('toast.tasksAdded', { count: res.tasks.length }));
        }
      } catch (err) {
        toast(err.message, true);
      } finally {
        isEnqueuing = false;
        startBtn.disabled = false;
        startBtn.classList.remove('is-loading');
        startBtn.textContent = t('dock.start');
        pendingBar.classList.add('hidden');
      }
    }

    document.getElementById('startDownloadBtn').addEventListener('click', triggerDownload);

    // 队列筛选与批量操作
    document.getElementById('filterPills').addEventListener('click', (e) => {
      const btn = e.target.closest('[data-filter]');
      if (!btn) return;
      state.filter = btn.dataset.filter;
      document.querySelectorAll('.filter-pill').forEach((el) => el.classList.toggle('active', el === btn));
      renderTasks();
    });

    document.getElementById('pauseAllBtn').addEventListener('click', async () => {
      const targets = Array.from(state.tasks.values()).filter((t) => isActiveStatus(t.status));
      await Promise.allSettled(targets.map((t) => rpc('download.pause', { taskId: t.id })));
      if (targets.length) toast(t('toast.pausedCount', { count: targets.length }));
    });

    document.getElementById('resumeAllBtn').addEventListener('click', async () => {
      const targets = Array.from(state.tasks.values()).filter(
        (t) => t.status === 'paused' || (t.canResume && (t.status === 'failed' || t.status === 'cancelled'))
      );
      await Promise.allSettled(targets.map((t) => rpc('download.resume', { taskId: t.id })));
      if (targets.length) toast(t('toast.resumedCount', { count: targets.length }));
    });

    document.getElementById('clearDoneBtn').addEventListener('click', async () => {
      const doneList = Array.from(state.tasks.values()).filter((t) => t.status === 'completed');
      for (const t of doneList) {
        await rpc('download.remove', { taskId: t.id }).catch(() => {});
        state.tasks.delete(t.id);
      }
      renderTasks();
      if (doneList.length) toast(t('toast.clearedDone', { count: doneList.length }));
    });

    // 任务列表事件代理（含目录折叠 + 按钮）
    document.getElementById('taskList').addEventListener('click', async (e) => {
      const btn = e.target.closest('[data-act]');
      if (btn) {
        e.stopPropagation();
        const act = btn.dataset.act;
        if (act === 'cancel') await rpc('download.cancel', { taskId: btn.dataset.id });
        else if (act === 'pause') {
          try {
            await rpc('download.pause', { taskId: btn.dataset.id });
            toast(t('toast.pausedOne'));
          } catch (err) {
            toast(err.message, true);
          }
        } else if (act === 'resume') {
          try {
            await rpc('download.resume', { taskId: btn.dataset.id });
            toast(t('toast.resumedOne'));
          } catch (err) {
            toast(err.message, true);
          }
        } else if (act === 'remove') {
          await rpc('download.remove', { taskId: btn.dataset.id });
          state.tasks.delete(btn.dataset.id);
          renderTasks();
        } else if (act === 'reveal') {
          await rpc('file.reveal', { path: btn.dataset.path });
        } else if (act === 'retry') {
          try {
            await rpc('download.enqueue', { text: btn.dataset.source, fileName: btn.dataset.name });
          } catch (err) {
            toast(err.message, true);
          }
        }
        return;
      }

      const toggleDir = e.target.closest('[data-toggle-dir]');
      if (toggleDir) {
        const root = toggleDir.dataset.toggleDir;
        if (state.collapsedDirs.has(root)) state.collapsedDirs.delete(root);
        else state.collapsedDirs.add(root);
        renderTasks();
      }
    });

    document.getElementById('historyList').addEventListener('click', async (e) => {
      const btn = e.target.closest('[data-act="reveal"]');
      if (btn) await rpc('file.reveal', { path: btn.dataset.path });
    });

    document.getElementById('clearHistoryBtn').addEventListener('click', async () => {
      if (!window.confirm(t('toast.confirmClearHistory'))) return;
      const res = await rpc('history.clear');
      state.config = res.config;
      renderConfig();
      toast(t('toast.historyCleared'));
    });

    document.getElementById('gatewayList').addEventListener('click', async (e) => {
      const item = e.target.closest('[data-gwid]');
      if (!item) return;
      const id = item.dataset.gwid;
      state.selectedGatewayId = id;
      const res = await rpc('gateway.setActive', { id });
      state.config = res.config;
      renderConfig();
    });

    document.getElementById('benchmarkPublicBtn').addEventListener('click', async () => {
      const btn = document.getElementById('benchmarkPublicBtn');
      const box = document.getElementById('benchmarkResults');
      if (btn.disabled) return;
      btn.disabled = true;
      btn.textContent = t('gw.benchmarkBtnBusy');
      try {
        const res = await rpc('gateway.benchmarkPublic');
        if (res.config) {
          state.config = res.config;
          state.selectedGatewayId = res.config.activeGatewayId;
          renderConfig();
        }
        const rows = (res.results || []).map((r) => {
          const isBest = res.fastestId && r.id === res.fastestId;
          const badge = r.ok
            ? `${r.latencyMs} ms`
            : (r.statusCode === 429 ? t('gw.benchmarkRateLimited') : t('gw.benchmarkUnreachable'));
          return `<div class="bench-row ${isBest ? 'best' : ''} ${r.ok ? '' : 'fail'}">
            <span>${esc(r.name)}</span>
            <strong>${esc(badge)}</strong>
          </div>`;
        }).join('');
        box.innerHTML = `<div class="bench-title">${esc(t('gw.benchmarkHeader'))}</div>${rows}`;
        box.classList.remove('hidden');
        if (res.fastestName) {
          toast(t('toast.benchSelected', { name: res.fastestName, ms: res.fastestLatencyMs }));
        } else {
          toast(t('toast.benchNone'), true);
        }
      } catch (err) {
        toast(err.message, true);
      } finally {
        btn.disabled = false;
        btn.textContent = t('gw.benchmarkBtn');
      }
    });

    document.getElementById('exportDiagBtn').addEventListener('click', async () => {
      try {
        const res = await rpc('diagnostics.export');
        if (res.exported && res.path) {
          toast(t('toast.diagExported'));
          await rpc('file.reveal', { path: res.path });
        }
      } catch (err) {
        toast(t('toast.diagFail', { msg: err.message }), true);
      }
    });

    document.getElementById('addGatewayBtn').addEventListener('click', () => {
      state.selectedGatewayId = null;
      renderGatewayList();
      populateGatewayForm(null);
      document.getElementById('gwName').focus();
    });

    document.getElementById('gwAuthMode').addEventListener('change', syncAuthModeUi);

    document.getElementById('toggleImportLinkBtn').addEventListener('click', () => {
      const bar = document.getElementById('importLinkBar');
      bar.classList.toggle('hidden');
      if (!bar.classList.contains('hidden')) document.getElementById('importLinkInput').focus();
    });

    document.getElementById('applyImportLinkBtn').addEventListener('click', () => {
      const input = document.getElementById('importLinkInput');
      const parsed = parseGatewayFullLink(input.value);
      if (!parsed) {
        toast(t('toast.invalidLink'), true);
        return;
      }
      document.getElementById('gwUrl').value = parsed.baseUrl;
      document.getElementById('gwAuthMode').value = parsed.authMode;
      if (parsed.token) document.getElementById('gwToken').value = parsed.token;
      syncAuthModeUi();
      input.value = '';
      document.getElementById('importLinkBar').classList.add('hidden');
      toast(parsed.token ? t('toast.importWithToken') : t('toast.importHostOnly'));
    });

    document.getElementById('workersRange').addEventListener('input', (e) => {
      document.getElementById('workersValue').textContent = `${e.target.value} THREADS`;
    });
    document.getElementById('workersRange').addEventListener('change', async (e) => {
      const res = await rpc('prefs.update', { parallelWorkers: Number(e.target.value) });
      state.config = res.config;
      toast(t('toast.workersUpdated', { n: e.target.value }));
    });

    document.getElementById('speedRange').addEventListener('input', (e) => {
      syncSpeedLimitDisplays(Math.round(Number(e.target.value) * MB));
    });
    document.getElementById('speedRange').addEventListener('change', (e) => {
      saveSpeedLimitBytes(Math.round(Number(e.target.value) * MB));
    });

    document.getElementById('gatewayForm').addEventListener('submit', async (e) => {
      e.preventDefault();
      const authMode = document.getElementById('gwAuthMode').value;
      if (authMode === 'PinataQueryLegacy') {
        const ok = window.confirm(t('toast.confirmLegacyQuery'));
        if (!ok) return;
      }
      try {
        const res = await rpc('gateway.save', {
          id: document.getElementById('gwId').value || null,
          name: document.getElementById('gwName').value.trim(),
          baseUrl: document.getElementById('gwUrl').value.trim(),
          authMode,
          customHeaderName: document.getElementById('gwCustomHeader').value.trim(),
          token: document.getElementById('gwToken').value.trim()
        });
        state.config = res.config;
        const newest = res.config.gateways[res.config.gateways.length - 1];
        if (!state.selectedGatewayId && newest) {
          state.selectedGatewayId = newest.id;
          const actRes = await rpc('gateway.setActive', { id: newest.id });
          state.config = actRes.config;
        }
        renderConfig();
        toast(t('toast.savedDpapi'));
      } catch (err) {
        toast(err.message, true);
      }
    });

    document.getElementById('testGatewayBtn').addEventListener('click', async () => {
      const box = document.getElementById('testResultBox');
      box.className = 'test-result';
      box.textContent = t('toast.testingGateway');
      box.classList.remove('hidden');

      try {
        const res = await rpc('gateway.test', {
          id: document.getElementById('gwId').value || null,
          baseUrl: document.getElementById('gwUrl').value.trim(),
          authMode: document.getElementById('gwAuthMode').value,
          customHeaderName: document.getElementById('gwCustomHeader').value.trim(),
          token: document.getElementById('gwToken').value.trim()
        });
        box.className = 'test-result ' + (res.success ? 'ok' : 'fail');
        box.textContent = res.message;
      } catch (err) {
        box.className = 'test-result fail';
        box.textContent = err.message;
      }
    });

    document.getElementById('deleteGatewayBtn').addEventListener('click', async () => {
      const id = document.getElementById('gwId').value;
      if (!id) return;
      const name = document.getElementById('gwName').value.trim() || t('toast.gwDefaultName');
      if (!window.confirm(t('toast.confirmDeleteGw', { name }))) return;
      const res = await rpc('gateway.delete', { id });
      state.config = res.config;
      state.selectedGatewayId = res.config.activeGatewayId;
      renderConfig();
      toast(t('toast.deletedGw'));
    });
  }

  async function boot() {
    I18n.setLang(I18n.getLang(), false);
    bindEvents();
    setInterval(tickTelemetry, 500);
    try {
      const data = await rpc('init');
      state.config = data.config;
      if (data.config?.language && I18n.VALID_LANGS.includes(data.config.language)) {
        I18n.setLang(data.config.language, true);
      }
      if (data.version) {
        document.getElementById('appVersionPill').textContent = `v${data.version}`;
      }
      document.body.classList.toggle('is-maximized', Boolean(data.maximized));
      (data.tasks || []).forEach((t) => state.tasks.set(t.id, t));
      renderConfig();
      renderTasks();
      tickTelemetry();
    } catch (err) {
      toast(t('toast.initFailed', { msg: err.message }), true);
    }
  }

  boot();
})();
