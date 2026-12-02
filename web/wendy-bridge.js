/*
 * Optional isolated WendyDrop compatibility client UI (Android WebView + PC DropWindow).
 * Safe no-op on external chatOnly browsers without WendyDrop bridge access.
 */
import {
  attachDropZone,
  attachEdgeBackSwipe,
  attachMessageContextMenu,
  attachMessageSwipe,
  attachSwipeDownClose,
  createProgressRingEl,
  createSvgIcon,
  getFileExtBadge,
  getFileIconKind,
  isApkFile,
  isImageFile,
  triggerHaptic
} from '/wendy-actions.js';

(async function initWendyDropBridge() {
  const native = window.WendyNative || null;
  const qs = new URLSearchParams(location.search);
  const urlToken = qs.get('token') || '';
  const isPcEmbed = qs.get('embed') === 'pc';

  function authQuery(extra = '') {
    const t = urlToken ? `token=${encodeURIComponent(urlToken)}` : '';
    if (t && extra) return `?${t}&${extra}`;
    if (t) return `?${t}`;
    return extra ? `?${extra}` : '';
  }

  async function apiJson(path, body) {
    const opts = body !== undefined
      ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
      : { method: 'GET' };
    const r = await fetch(`${path}${authQuery()}`, opts);
    if (!r.ok) return null;
    return r.json();
  }

  let pcAvailable = false;
  let cachedPcState = null;
  if (!native) {
    cachedPcState = await apiJson('/api/wendy/state').catch(() => null);
    pcAvailable = Boolean(cachedPcState?.available);
    if (!pcAvailable) return;
  }

  const connMount = document.getElementById('wendyConnMount');
  const connDialog = document.getElementById('dropConnectionsDialog');
  const refreshBtn = document.getElementById('dropConnRefreshBtn');
  if (!connMount) return;

  const isMobile = Boolean(native);
  const luminaNick = (localStorage.getItem('lumina_device_name') || '').trim();
  if (luminaNick) {
    if (native) { try { native.setNickname?.(luminaNick); } catch {} }
  }

  connMount.innerHTML = `
    <section class="conn-section wendy-section" aria-label="WendyDrop рядом">
      <div class="conn-sec-head">
        <span>WendyDrop (отдельно)</span>
        <button id="wendyConnNickBtn" type="button" class="wendy-head-nick" title="Сменить свой ник">Ник: <strong id="wendyConnNickVal">Устройство</strong> ✎</button>
      </div>
      <div id="wendyConnNickBar" class="wendy-nick-bar" hidden>
        <input id="wendyConnNickInput" class="wendy-pin-input" type="text" maxlength="24" placeholder="Твой ник в WendyDrop" aria-label="Твой ник в WendyDrop">
        <button id="wendyConnNickSaveBtn" type="button" class="btn btn-accent btn-compact">Ок</button>
        <button id="wendyConnNickCancelBtn" type="button" class="btn btn-subtle btn-compact">✕</button>
      </div>
      <div id="wendyMyPinBadge" class="wendy-my-pin-pill" hidden>Мой PIN для друзей: <strong id="wendyMyPinVal">-----</strong></div>
      <div id="wendyConnErr" class="conn-error-banner" hidden></div>
      <button id="wendyReopenRoomBtn" type="button" class="btn btn-accent btn-compact wendy-reopen-btn" hidden>
        <span id="wendyReopenLabel">Открыть чат WendyDrop</span>
        <span>→</span>
      </button>
      <form id="wendyPinForm" class="wendy-pin-row">
        <input id="wendyPinInput" class="wendy-pin-input" type="text" inputmode="numeric" maxlength="5" autocomplete="off" placeholder="5-значный PIN WendyDrop" aria-label="PIN-код WendyDrop">
        <button type="submit" class="btn btn-surface btn-compact">Войти по PIN</button>
      </form>
      <div id="wendyPeersList" class="conn-list"></div>
    </section>
  `;

  const roomDialog = document.createElement('dialog');
  roomDialog.id = 'wendyRoomDialog';
  roomDialog.className = 'wendy-room-dialog';
  roomDialog.innerHTML = `
    <div id="wendyRoomShell" class="wendy-room-shell">
      <div class="wendy-room-head">
        <div class="wendy-room-peer">
          <button id="wendyRoomBackBtn" type="button" class="wendy-circle-btn" title="Свернуть в LuminaDrop" aria-label="Назад в LuminaDrop"></button>
          <div class="conn-avatar">WD</div>
          <div style="min-width:0">
            <div id="wendyRoomTitle" class="wendy-room-title">WendyDrop</div>
            <div id="wendyRoomSub" class="wendy-room-sub">подключение…</div>
          </div>
        </div>
        <div class="wendy-room-actions">
          <button id="wendyRoomSoundBtn" type="button" class="wendy-circle-btn" title="Уведомления и звук" aria-label="Звук уведомлений"></button>
          <button id="wendyRoomNickBtn" type="button" class="wendy-circle-btn" title="Сменить свой ник" aria-label="Сменить ник"></button>
          <button id="wendyRoomClearBtn" type="button" class="wendy-circle-btn" title="Очистить историю чата" aria-label="Очистить историю"></button>
          <button id="wendyRoomDisconnectBtn" type="button" class="btn btn-danger wendy-leave-btn">Выйти</button>
        </div>
      </div>
      <div id="wendyRoomNickBar" class="wendy-nick-bar" hidden>
        <input id="wendyRoomNickInput" class="wendy-pin-input" type="text" maxlength="24" placeholder="Твой ник" aria-label="Твой ник в комнате WendyDrop">
        <button id="wendyRoomNickSaveBtn" type="button" class="btn btn-accent btn-compact">Ок</button>
        <button id="wendyRoomNickCancelBtn" type="button" class="btn btn-subtle btn-compact">✕</button>
      </div>
      <div id="wendyRoomErrBanner" class="conn-error-banner" hidden></div>
      <div id="wendyRoomMessages" class="wendy-room-list"></div>
      <div id="wendyTransferBar" class="wendy-xfer-bar" hidden>
        <div class="wendy-xfer-meta">
          <div id="wendyXferName" class="wendy-xfer-name">Отправка…</div>
          <div id="wendyXferSub" class="wendy-xfer-sub">0%</div>
        </div>
        <button id="wendyXferCancelBtn" type="button" class="btn btn-danger btn-compact">Отменить</button>
        <div class="wendy-xfer-track"><div id="wendyXferFill" class="wendy-xfer-fill"></div></div>
      </div>
      <form id="wendyComposeForm" class="wendy-room-compose">
        <button id="wendyAttachBtn" type="button" class="wendy-circle-btn is-compose" aria-label="Прикрепить любой файл"></button>
        <input id="wendyPcFileInput" type="file" multiple hidden>
        <input id="wendyTextInput" class="wendy-compose-input" type="text" autocomplete="off" placeholder="Сообщение в WendyDrop..." aria-label="Сообщение в WendyDrop">
        <button id="wendySendBtn" type="submit" class="wendy-circle-btn is-compose is-accent" aria-label="Отправить"></button>
      </form>
      <div id="wendyViewer" class="wendy-viewer" hidden>
        <div class="wendy-viewer-bar">
          <span id="wendyViewerTitle" class="wendy-viewer-title">Фото</span>
          <div class="wendy-room-actions">
            <button id="wendyViewerSaveBtn" type="button" class="btn btn-accent btn-compact">Скачать</button>
            <button id="wendyViewerCloseBtn" type="button" class="btn btn-subtle btn-compact">✕</button>
          </div>
        </div>
        <div class="wendy-viewer-stage">
          <img id="wendyViewerImg" class="wendy-viewer-img" alt="">
        </div>
      </div>
    </div>
  `;
  document.body.appendChild(roomDialog);

  const $ = (id) => document.getElementById(id);
  const myPinBadge = $('wendyMyPinBadge');
  const myPinVal = $('wendyMyPinVal');
  const errBox = $('wendyConnErr');
  const nickVal = $('wendyConnNickVal');
  const connNickBtn = $('wendyConnNickBtn');
  const connNickBar = $('wendyConnNickBar');
  const connNickInput = $('wendyConnNickInput');
  const connNickSave = $('wendyConnNickSaveBtn');
  const connNickCancel = $('wendyConnNickCancelBtn');
  const reopenBtn = $('wendyReopenRoomBtn');
  const reopenLabel = $('wendyReopenLabel');
  const pinForm = $('wendyPinForm');
  const pinInput = $('wendyPinInput');
  const peersList = $('wendyPeersList');

  const roomShell = $('wendyRoomShell');
  const roomTitle = $('wendyRoomTitle');
  const roomSub = $('wendyRoomSub');
  const roomErrBanner = $('wendyRoomErrBanner');
  const roomMsgs = $('wendyRoomMessages');
  const xferBar = $('wendyTransferBar');
  const xferName = $('wendyXferName');
  const xferSub = $('wendyXferSub');
  const xferFill = $('wendyXferFill');
  const xferCancelBtn = $('wendyXferCancelBtn');
  const roomSoundBtn = $('wendyRoomSoundBtn');
  const roomNickBtn = $('wendyRoomNickBtn');
  const roomNickBar = $('wendyRoomNickBar');
  const roomNickInput = $('wendyRoomNickInput');
  const roomNickSave = $('wendyRoomNickSaveBtn');
  const roomNickCancel = $('wendyRoomNickCancelBtn');
  const roomBackBtn = $('wendyRoomBackBtn');
  const roomClearBtn = $('wendyRoomClearBtn');
  const disconnectBtn = $('wendyRoomDisconnectBtn');
  const composeForm = $('wendyComposeForm');
  const attachBtn = $('wendyAttachBtn');
  const sendBtn = $('wendySendBtn');
  const pcFileInput = $('wendyPcFileInput');
  const textInput = $('wendyTextInput');

  roomBackBtn?.replaceChildren(createSvgIcon('back', 18));
  roomSoundBtn?.replaceChildren(createSvgIcon('bell', 16));
  roomNickBtn?.replaceChildren(createSvgIcon('edit', 16));
  roomClearBtn?.replaceChildren(createSvgIcon('trash', 16));
  attachBtn?.replaceChildren(createSvgIcon('attach', 18));
  sendBtn?.replaceChildren(createSvgIcon('send', 17));

  const viewer = $('wendyViewer');
  const viewerTitle = $('wendyViewerTitle');
  const viewerImg = $('wendyViewerImg');
  const viewerSave = $('wendyViewerSaveBtn');
  const viewerClose = $('wendyViewerCloseBtn');

  let prevStatus = 'idle';
  let viewerTarget = null;
  let pollTimer = null;
  let pollIntervalMs = 0;
  let lastRenderSig = '';
  let activeTransferId = '';

  const adapter = {
    getState() {
      if (native) {
        try { return JSON.parse(native.getStateJson()); } catch { return null; }
      }
      return cachedPcState;
    },
    async refreshState() {
      if (native) { renderAll(); return; }
      const next = await apiJson('/api/wendy/state').catch(() => null);
      if (next) { cachedPcState = next; renderAll(); }
    },
    setNick(val) {
      if (native) return native.setNickname?.(val);
      return apiJson('/api/wendy/nick', { nick: val }).then(() => adapter.refreshState());
    },
    setSound(enabled) {
      if (native) return native.setNotificationSound?.(Boolean(enabled));
      return apiJson('/api/wendy/sound', { enabled: Boolean(enabled) }).then(() => adapter.refreshState());
    },
    startDiscovery() {
      if (native) native.startDiscovery?.();
      else apiJson('/api/wendy/discover', {}).then(() => adapter.refreshState());
    },
    stopDiscovery() { native?.stopDiscovery?.(); },
    connectPeer(p) {
      if (native) native.connectPeer?.(p.ip, Number(p.port || 8080), p.pin || '', p.name || '');
      else apiJson('/api/wendy/connect', { ip: p.ip, port: Number(p.port || 8080), pin: p.pin || '', name: p.name || '' }).then(() => adapter.refreshState());
    },
    connectByPin(pin) {
      if (native) native.connectByPin?.(pin);
      else apiJson('/api/wendy/connect', { pin }).then(() => adapter.refreshState());
    },
    disconnect() {
      if (native) native.disconnect?.();
      else apiJson('/api/wendy/disconnect', {}).then(() => adapter.refreshState());
    },
    clearHistory() {
      if (native) native.clearHistory?.();
      else apiJson('/api/wendy/clear', {}).then(() => adapter.refreshState());
    },
    deleteMessage(id) {
      if (native) native.deleteMessage?.(id);
      else apiJson('/api/wendy/delete', { id }).then(() => adapter.refreshState());
    },
    cancelTransfer(id) {
      if (!native) apiJson('/api/wendy/cancel', { id }).then(() => adapter.refreshState());
      else adapter.deleteMessage(id);
    },
    async sendText(text) {
      if (native) return Boolean(native.sendText?.(text));
      const res = await apiJson('/api/wendy/text', { text });
      await adapter.refreshState();
      return Boolean(res?.ok);
    },
    pickAndSendFiles() {
      if (native) { native.pickAndSendFiles?.(); return; }
      pcFileInput?.click();
    },
    downloadFile(id, url, filename, force = false) {
      if (native) native.downloadFile?.(id || '', url || '', filename || '', Boolean(force));
      else apiJson('/api/wendy/download', { id: id || '', url: url || '', filename: filename || '', force: Boolean(force) }).then(() => adapter.refreshState());
    },
    shareFile(id, url, filename) {
      if (native && typeof native.shareFile === 'function') {
        native.shareFile(id || '', url || '', filename || '');
      } else {
        adapter.downloadFile(id, url, filename, false);
      }
    },
    resolveImgUrl(rawUrl) {
      if (native || !rawUrl) return rawUrl;
      if (rawUrl.startsWith('/') && !rawUrl.startsWith('/files/')) return rawUrl;
      return `/api/wendy/proxy-file${authQuery(`url=${encodeURIComponent(rawUrl)}`)}`;
    }
  };

  function copyValue(text) {
    const val = String(text || '');
    if (!val) return;
    try {
      if (native?.copyText?.(val) || window.LuminaNative?.copyText?.(val)) return;
    } catch {}
    try {
      if (navigator.clipboard?.writeText) {
        navigator.clipboard.writeText(val).catch(() => {});
        return;
      }
    } catch {}
    try {
      const ta = document.createElement('textarea');
      ta.value = val;
      ta.setAttribute('readonly', '');
      ta.style.cssText = 'position:fixed;left:-9999px;top:-9999px;opacity:0;';
      document.body.appendChild(ta);
      ta.select();
      document.execCommand('copy');
      ta.remove();
    } catch {}
  }

  const ctxMenu = attachMessageContextMenu(roomShell, {
    allowApkInstall: isMobile,
    onPrimaryFileAction: (m) => adapter.downloadFile(m.id, m.url, m.filename, false),
    onShareFile: isMobile ? (m) => adapter.shareFile(m.id, m.url, m.filename) : null,
    onRedownload: (m) => adapter.downloadFile(m.id, m.url, m.filename, true),
    onCopyText: copyValue,
    onDelete: (m) => adapter.deleteMessage(m.id)
  });

  attachSwipeDownClose(viewer, viewer, () => {
    if (viewer) viewer.hidden = true;
  });

  attachEdgeBackSwipe(roomShell, () => {
    if (ctxMenu.isOpen()) { ctxMenu.close(); return; }
    if (viewer && !viewer.hidden) { viewer.hidden = true; return; }
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  function formatBytes(n) {
    const num = Number(n || 0);
    if (!Number.isFinite(num) || num <= 0) return '';
    if (num < 1024) return `${num} Б`;
    if (num < 1024 * 1024) return `${(num / 1024).toFixed(1)} КБ`;
    if (num < 1024 * 1024 * 1024) return `${(num / (1024 * 1024)).toFixed(1)} МБ`;
    return `${(num / (1024 * 1024 * 1024)).toFixed(2)} ГБ`;
  }

  function formatTime(ms) {
    const d = new Date(Number(ms || Date.now()));
    return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
  }

  function formatDatePill(ms) {
    const d = new Date(Number(ms || Date.now()));
    const now = new Date();
    const today = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
    const target = new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
    const diffDays = Math.round((today - target) / 86400000);
    if (diffDays === 0) return 'Сегодня';
    if (diffDays === 1) return 'Вчера';
    return d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });
  }

  function dayKey(ms) {
    const d = new Date(Number(ms || Date.now()));
    return `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}`;
  }

  function openViewer(msg) {
    viewerTarget = msg;
    if (viewerTitle) viewerTitle.textContent = msg.filename || 'Фото';
    if (viewerImg) viewerImg.src = adapter.resolveImgUrl(msg.url);
    if (viewer) viewer.hidden = false;
  }

  function wireLongPress(el, msg) {
    let timer = null;
    const cancel = () => { if (timer) { clearTimeout(timer); timer = null; } };
    el.addEventListener('pointerdown', (e) => {
      if (e.button === 2) return;
      timer = setTimeout(() => { timer = null; ctxMenu.open(msg); }, 460);
    });
    el.addEventListener('pointerup', cancel);
    el.addEventListener('pointermove', cancel);
    el.addEventListener('pointercancel', cancel);
    el.addEventListener('contextmenu', (e) => { e.preventDefault(); ctxMenu.open(msg); });
  }

  function renderConnections(state) {
    const peers = Array.isArray(state.peers) ? state.peers : [];
    const active = state.status === 'connected' || state.status === 'connecting' || state.status === 'reconnecting';
    if (nickVal) nickVal.textContent = state.localName || 'Устройство';
    if (myPinBadge && myPinVal) {
      myPinBadge.hidden = !state.myPin;
      if (state.myPin) myPinVal.textContent = state.myPin;
    }
    if (errBox) { errBox.hidden = !(state.error && !roomDialog.open); if (!errBox.hidden) errBox.textContent = state.error; }
    if (reopenBtn) {
      reopenBtn.hidden = !active;
      if (reopenLabel) reopenLabel.textContent = `Открыть чат: ${state.targetName || 'WendyDrop'}`;
    }
    if (!peersList) return;
    if (!peers.length) {
      const empty = document.createElement('div');
      empty.className = 'conn-empty';
      empty.textContent = isMobile
        ? 'Устройств WendyDrop рядом не видно — введи 5-значный PIN или отсканируй QR.'
        : 'Устройств WendyDrop рядом не видно — введи 5-значный PIN.';
      peersList.replaceChildren(empty);
      return;
    }

    peersList.replaceChildren(...peers.map((p) => {
      const card = document.createElement('div');
      card.className = 'conn-card';
      const av = document.createElement('div');
      av.className = 'conn-avatar';
      av.textContent = String(p.deviceType || '').toLowerCase() === 'windows' ? 'ПК' : 'WD';

      const meta = document.createElement('div');
      meta.className = 'conn-meta';
      const name = document.createElement('div');
      name.className = 'conn-name';
      name.textContent = p.name || `WendyDrop (${p.ip})`;

      const sub = document.createElement('div');
      sub.className = 'conn-sub';
      const dot = document.createElement('span');
      dot.className = 'conn-dot is-online';
      sub.append(dot, document.createTextNode(`${p.ip}:${p.port}${p.pin ? ` · PIN ${p.pin}` : ''}`));
      meta.append(name, sub);

      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'btn btn-accent btn-compact';
      btn.textContent = 'Открыть';
      btn.addEventListener('click', () => adapter.connectPeer(p));
      card.append(av, meta, btn);
      return card;
    }));
  }

  function renderRoom(state) {
    const soundOn = state.soundEnabled !== false;
    if (roomSoundBtn) {
      roomSoundBtn.replaceChildren(createSvgIcon(soundOn ? 'bell' : 'bell-off', 16));
      roomSoundBtn.title = soundOn ? 'Уведомления: со звуком (нажмите, чтобы выключить)' : 'Уведомления: без звука (нажмите, чтобы включить)';
      roomSoundBtn.setAttribute('aria-pressed', String(soundOn));
      roomSoundBtn.classList.toggle('is-accent', soundOn);
    }
    if (roomTitle) roomTitle.textContent = state.targetName || 'WendyDrop';
    if (roomNickBtn) roomNickBtn.title = `Мой ник: ${state.localName || 'Я'} (нажми чтобы сменить)`;
    if (roomSub) {
      roomSub.className = 'wendy-room-sub';
      if (state.status === 'connected') {
        roomSub.classList.add('is-ok');
        roomSub.textContent = `в сети · ${state.onlineCount || 2} уч.`;
      } else if (state.status === 'reconnecting' || state.status === 'connecting') {
        roomSub.classList.add('is-warn');
        roomSub.textContent = 'переподключение…';
      } else {
        roomSub.classList.add('is-err');
        roomSub.textContent = state.error || 'отключено';
      }
    }
    if (roomErrBanner) {
      roomErrBanner.hidden = !(state.status === 'error' && state.error);
      if (!roomErrBanner.hidden) roomErrBanner.textContent = state.error;
    }

    if (!roomMsgs) return;
    const list = Array.isArray(state.messages) ? state.messages : [];
    const activeMsg = list.find((m) => m.status === 'uploading' || m.status === 'downloading') || null;
    activeTransferId = activeMsg?.id || '';
    if (xferBar) {
      if (activeMsg) {
        xferBar.hidden = false;
        const pct = Math.max(0, Math.min(100, Math.round(Number(activeMsg.progress || 0))));
        const sizeTxt = formatBytes(activeMsg.size);
        const loadedTxt = activeMsg.loadedBytes > 0 ? formatBytes(activeMsg.loadedBytes) : '';
        const spanTxt = loadedTxt && sizeTxt ? `${loadedTxt} / ${sizeTxt}` : sizeTxt;
        if (xferName) {
          const actionLabel = activeMsg.stageText || (activeMsg.status === 'uploading' ? 'Отправка' : 'Загрузка');
          xferName.textContent = `${actionLabel}: ${activeMsg.filename || 'файл'}`;
        }
        if (xferSub) xferSub.textContent = [spanTxt, `${pct}%`].filter(Boolean).join(' · ');
        if (xferFill) xferFill.style.width = `${pct}%`;
      } else {
        xferBar.hidden = true;
      }
    }

    if (!list.length) {
      lastRenderSig = 'empty';
      const empty = document.createElement('div');
      empty.className = 'wendy-empty-chat';
      empty.textContent = state.status === 'connecting'
        ? 'Подключаемся к комнате WendyDrop…'
        : 'Комната открыта. Можно писать текст и отправлять файлы любого формата через кнопку скрепки слева.';
      roomMsgs.replaceChildren(empty);
      return;
    }

    const sig = list.map((m) => `${m.id}|${m.status}|${m.downloaded ? 1 : 0}|${m.filename || ''}|${m.url || ''}|${m.text || ''}`).join('\n');
    if (sig === lastRenderSig) {
      for (const m of list) {
        if (m.status !== 'uploading' && m.status !== 'downloading') continue;
        const rowEl = roomMsgs.querySelector(`[data-msg-id="${CSS.escape(m.id)}"]`);
        if (!rowEl) continue;
        const subEl = rowEl.querySelector('.wendy-tg-sub');
        if (subEl) {
          const sizeTxt = formatBytes(m.size);
          const loadedTxt = m.loadedBytes > 0 ? formatBytes(m.loadedBytes) : '';
          const progressLine = loadedTxt && sizeTxt ? `${loadedTxt} / ${sizeTxt}` : sizeTxt;
          const stagePrefix = m.stageText ? `${m.stageText} · ` : '';
          subEl.textContent = `${stagePrefix}${[progressLine, `${m.progress || 0}%`, 'отменить'].filter(Boolean).join(' · ')}`;
        }
        const circleEl = rowEl.querySelector('.wendy-tg-circle');
        if (circleEl) circleEl.replaceChildren(createProgressRingEl(m.progress, '✕'));
      }
      return;
    }
    lastRenderSig = sig;

    const stick = roomMsgs.scrollHeight - roomMsgs.scrollTop - roomMsgs.clientHeight < 100;
    const nodes = [];
    let lastDay = '';
    let lastSenderKey = '';

    for (const m of list) {
      const dk = dayKey(m.timestamp);
      if (dk !== lastDay) {
        lastDay = dk;
        lastSenderKey = '';
        const pill = document.createElement('div');
        pill.className = 'wendy-date-pill';
        pill.textContent = formatDatePill(m.timestamp);
        nodes.push(pill);
      }

      const senderName = m.sender || (m.isMine ? (state.localName || 'Я') : 'Собеседник');
      const senderKey = m.isMine ? '__mine__' : senderName;
      if (!m.isMine && senderKey !== lastSenderKey) {
        const lbl = document.createElement('div');
        lbl.className = 'wendy-sender-label';
        lbl.textContent = senderName;
        nodes.push(lbl);
      }
      lastSenderKey = senderKey;

      const item = document.createElement('div');
      item.dataset.msgId = m.id;
      item.className = `wendy-msg${m.isMine ? ' is-mine' : ''}${m.type === 'file' ? ' is-file' : ''}`;
      wireLongPress(item, m);
      attachMessageSwipe(item, () => ctxMenu.open(m));

      if (m.type === 'file') {
        if (m.url && isImageFile(m.filename, m.mimeType)) {
          const img = document.createElement('img');
          img.className = 'wendy-msg-thumb';
          img.loading = 'lazy';
          img.alt = m.filename || 'Фото';
          img.src = adapter.resolveImgUrl(m.url);
          img.addEventListener('click', (e) => { e.stopPropagation(); openViewer(m); });
          item.appendChild(img);
        }

        const wrap = document.createElement('div');
        wrap.className = 'wendy-tg-file';

        const isBusyFile = m.status === 'downloading' || m.status === 'uploading';
        const circle = document.createElement('button');
        circle.type = 'button';
        const apk = isApkFile(m.filename);
        circle.className = `wendy-tg-circle${m.downloaded ? (apk ? ' is-apk' : ' is-ready') : ''}`;
        if (isBusyFile) {
          circle.appendChild(createProgressRingEl(m.progress, '✕'));
          circle.title = 'Нажмите, чтобы отменить';
        } else if (m.downloaded) {
          circle.appendChild(createSvgIcon(getFileIconKind(m.filename, m.mimeType), 20));
          circle.title = apk && isMobile ? 'Установить APK' : 'Открыть файл';
        } else {
          circle.appendChild(createSvgIcon('download', 19));
          circle.title = 'Скачать файл';
        }

        const triggerFileAction = () => {
          triggerHaptic(10);
          if (isBusyFile) {
            adapter.cancelTransfer(m.id);
            return;
          }
          if (!m.downloaded && isImageFile(m.filename, m.mimeType)) openViewer(m);
          else adapter.downloadFile(m.id, m.url, m.filename, false);
        };
        circle.addEventListener('click', (e) => { e.stopPropagation(); triggerFileAction(); });
        item.addEventListener('click', triggerFileAction);

        const body = document.createElement('div');
        body.className = 'wendy-tg-file-body';

        const topRow = document.createElement('div');
        topRow.className = 'wendy-tg-file-top';
        const fn = document.createElement('div');
        fn.className = 'wendy-msg-filename';
        fn.textContent = m.filename || 'Файл';
        const dots = document.createElement('button');
        dots.type = 'button';
        dots.className = 'wendy-msg-dots';
        dots.textContent = '⋯';
        dots.setAttribute('aria-label', 'Действия');
        dots.addEventListener('click', (e) => { e.stopPropagation(); ctxMenu.open(m); });
        topRow.append(fn, dots);

        const foot = document.createElement('div');
        foot.className = 'wendy-tg-file-foot';
        const sub = document.createElement('span');
        sub.className = `wendy-tg-sub${m.downloaded ? ' is-ready' : ''}`;
        const extLabel = getFileExtBadge(m.filename);
        const sizeTxt = formatBytes(m.size);
        let metaLine = '';
        if (isBusyFile) {
          const loadedTxt = m.loadedBytes > 0 ? formatBytes(m.loadedBytes) : '';
          const progressLine = loadedTxt && sizeTxt ? `${loadedTxt} / ${sizeTxt}` : sizeTxt;
          const stagePrefix = m.stageText ? `${m.stageText} · ` : '';
          metaLine = `${stagePrefix}${[progressLine, `${m.progress || 0}%`, 'отменить'].filter(Boolean).join(' · ')}`;
        } else {
          const stateTxt = m.downloaded ? (apk && isMobile ? 'установить' : 'готово') : extLabel;
          metaLine = [sizeTxt, stateTxt].filter(Boolean).join(' · ');
        }
        sub.textContent = metaLine;
        const tm = document.createElement('span');
        tm.className = 'wendy-msg-time';
        tm.textContent = formatTime(m.timestamp);
        foot.append(sub, tm);

        body.append(topRow, foot);
        wrap.append(circle, body);
        item.appendChild(wrap);
      } else {
        const row = document.createElement('div');
        row.className = 'wendy-msg-text-row';
        const txt = document.createElement('span');
        txt.className = 'wendy-msg-text';
        txt.textContent = m.text || '';
        const tm = document.createElement('span');
        tm.className = 'wendy-msg-time';
        tm.textContent = `${m.status === 'sending' ? 'отправка… ' : ''}${formatTime(m.timestamp)}`;
        row.append(txt, tm);
        item.appendChild(row);
      }
      nodes.push(item);
    }

    roomMsgs.replaceChildren(...nodes);
    if (stick) roomMsgs.scrollTop = roomMsgs.scrollHeight;
  }

  function renderAll() {
    const state = adapter.getState();
    if (!state || !state.available) return;
    renderConnections(state);
    renderRoom(state);

    const isBusy = state.status === 'connecting' || state.status === 'connected' || state.status === 'reconnecting';
    if (isBusy && (prevStatus === 'idle' || prevStatus === 'error') && !roomDialog.open) {
      if (connDialog?.open) connDialog.close();
      const pcConnDlg = document.getElementById('wendyPcConnDialog');
      if (pcConnDlg?.open) pcConnDlg.close();
      roomDialog.showModal();
    }
    prevStatus = state.status;
    syncPolling();
  }

  function syncPolling() {
    if (native) return;
    const pcConnDlg = document.getElementById('wendyPcConnDialog');
    const needed = Boolean(connDialog?.open || roomDialog.open || pcConnDlg?.open);
    const hasBusy = Array.isArray(cachedPcState?.messages) &&
      cachedPcState.messages.some((m) => m.status === 'uploading' || m.status === 'downloading');
    const desiredMs = hasBusy ? 350 : 900;
    if (needed && (!pollTimer || pollIntervalMs !== desiredMs)) {
      if (pollTimer) clearInterval(pollTimer);
      pollIntervalMs = desiredMs;
      pollTimer = setInterval(() => adapter.refreshState(), desiredMs);
    } else if (!needed && pollTimer) {
      clearInterval(pollTimer);
      pollTimer = null;
      pollIntervalMs = 0;
    }
  }

  function saveNickValue(raw) {
    const clean = String(raw || '').trim().slice(0, 24);
    if (!clean) return;
    adapter.setNick(clean);
    try { localStorage.setItem('lumina_device_name', clean); } catch {}
    if (native) renderAll();
  }

  connNickBtn?.addEventListener('click', () => {
    const st = adapter.getState();
    if (connNickInput) connNickInput.value = st?.localName || '';
    if (connNickBar) connNickBar.hidden = !connNickBar.hidden;
    connNickInput?.focus();
  });
  connNickSave?.addEventListener('click', () => { saveNickValue(connNickInput?.value); if (connNickBar) connNickBar.hidden = true; });
  connNickCancel?.addEventListener('click', () => { if (connNickBar) connNickBar.hidden = true; });

  roomNickBtn?.addEventListener('click', () => {
    const st = adapter.getState();
    if (roomNickInput) roomNickInput.value = st?.localName || '';
    if (roomNickBar) roomNickBar.hidden = !roomNickBar.hidden;
    roomNickInput?.focus();
  });
  roomSoundBtn?.addEventListener('click', () => {
    triggerHaptic(8);
    const st = adapter.getState();
    const next = st?.soundEnabled === false;
    adapter.setSound(next);
  });
  roomNickSave?.addEventListener('click', () => { saveNickValue(roomNickInput?.value); if (roomNickBar) roomNickBar.hidden = true; });
  roomNickCancel?.addEventListener('click', () => { if (roomNickBar) roomNickBar.hidden = true; });

  pinForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const pin = (pinInput?.value || '').trim();
    if (!/^\d{5}$/.test(pin)) { pinInput?.focus(); return; }
    adapter.connectByPin(pin);
  });

  reopenBtn?.addEventListener('click', () => {
    if (connDialog?.open) connDialog.close();
    if (!roomDialog.open) roomDialog.showModal();
    renderAll();
    syncPolling();
  });

  roomBackBtn?.addEventListener('click', () => {
    triggerHaptic(8);
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });
  xferCancelBtn?.addEventListener('click', () => {
    triggerHaptic(12);
    adapter.cancelTransfer(activeTransferId || '');
  });
  roomClearBtn?.addEventListener('click', () => adapter.clearHistory());
  disconnectBtn?.addEventListener('click', () => {
    adapter.disconnect();
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  composeForm?.addEventListener('submit', async (e) => {
    e.preventDefault();
    const msg = (textInput?.value || '').trim();
    if (!msg) return;
    triggerHaptic(8);
    if (await adapter.sendText(msg)) textInput.value = '';
  });

  async function uploadPcFiles(fileList) {
    const files = Array.from(fileList || []).filter(Boolean);
    if (!files.length) return;
    if (roomErrBanner) {
      roomErrBanner.hidden = true;
      roomErrBanner.textContent = '';
    }
    const prevSub = roomSub?.textContent || '';
    for (let i = 0; i < files.length; i++) {
      const file = files[i];
      if (roomSub) {
        roomSub.textContent = files.length > 1
          ? `отправка ${i + 1}/${files.length}: ${file.name}…`
          : `отправка: ${file.name}…`;
      }
      try {
        const res = await fetch(`/api/wendy/upload${authQuery()}`, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/octet-stream',
            'X-Filename': encodeURIComponent(file.name || 'file.bin')
          },
          body: file
        });
        if (!res.ok) {
          let detail = `HTTP ${res.status}`;
          try {
            const j = await res.json();
            if (j?.error) detail = `${detail} (${j.error})`;
          } catch {}
          if (roomErrBanner) {
            roomErrBanner.hidden = false;
            roomErrBanner.textContent = `Не удалось отправить ${file.name}: ${detail}`;
          }
        }
      } catch (err) {
        if (roomErrBanner) {
          roomErrBanner.hidden = false;
          roomErrBanner.textContent = `Ошибка отправки ${file.name}: ${err?.message || 'сбой сети'}`;
        }
      }
      await adapter.refreshState();
    }
    if (roomSub && roomSub.textContent.startsWith('отправка')) {
      roomSub.textContent = prevSub;
    }
  }

  attachBtn?.addEventListener('click', () => adapter.pickAndSendFiles());
  pcFileInput?.addEventListener('change', async () => {
    const files = Array.from(pcFileInput.files || []);
    pcFileInput.value = '';
    await uploadPcFiles(files);
  });

  attachDropZone(roomDialog, roomShell, uploadPcFiles);
  textInput?.addEventListener('paste', async (e) => {
    const files = e.clipboardData?.files;
    if (files && files.length > 0) {
      e.preventDefault();
      await uploadPcFiles(files);
    }
  });

  viewerClose?.addEventListener('click', () => { if (viewer) viewer.hidden = true; });
  viewerSave?.addEventListener('click', () => {
    if (viewerTarget?.url) adapter.downloadFile(viewerTarget.id, viewerTarget.url, viewerTarget.filename, true);
  });

  roomDialog.addEventListener('cancel', (e) => {
    e.preventDefault();
    if (ctxMenu.isOpen()) { ctxMenu.close(); return; }
    if (viewer && !viewer.hidden) { viewer.hidden = true; return; }
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  new MutationObserver(() => {
    try { window.chrome?.webview?.postMessage(roomDialog.open ? 'wendy-room-open' : 'wendy-room-close'); } catch {}
  }).observe(roomDialog, { attributes: true, attributeFilter: ['open'] });

  roomDialog.addEventListener('close', syncPolling);

  if (connDialog) {
    new MutationObserver(() => {
      if (connDialog.open) {
        adapter.startDiscovery();
        renderAll();
      } else {
        adapter.stopDiscovery();
      }
      syncPolling();
    }).observe(connDialog, { attributes: true, attributeFilter: ['open'] });
  }

  window.addEventListener('wendy-open-panel', () => {
    if (native) {
      window.dispatchEvent(new CustomEvent('lumina-open-connections', { detail: { tab: 'connect' } }));
      return;
    }
    let pcConnDlg = document.getElementById('wendyPcConnDialog');
    if (!pcConnDlg) {
      pcConnDlg = document.createElement('dialog');
      pcConnDlg.id = 'wendyPcConnDialog';
      pcConnDlg.className = 'conn-dialog';
      pcConnDlg.innerHTML = `
        <div class="dialog-sheet conn-sheet">
          <div class="dialog-head">
            <h2>WendyDrop (к другу)</h2>
            <button id="wendyPcConnCloseBtn" type="button" class="btn btn-subtle btn-compact" aria-label="Закрыть">✕</button>
          </div>
          <div id="wendyPcConnSlot"></div>
        </div>
      `;
      document.body.appendChild(pcConnDlg);
      document.getElementById('wendyPcConnCloseBtn')?.addEventListener('click', () => pcConnDlg.close());
      pcConnDlg.addEventListener('close', () => syncPolling());
    }
    const slot = document.getElementById('wendyPcConnSlot');
    const sec = connMount.querySelector('.wendy-section');
    if (slot && sec && sec.parentElement !== slot) slot.appendChild(sec);
    adapter.startDiscovery();
    if (!pcConnDlg.open) pcConnDlg.showModal();
    renderAll();
    syncPolling();
  });
  refreshBtn?.addEventListener('click', () => adapter.startDiscovery());
  window.addEventListener('wendy-native-update', renderAll);
  if (isPcEmbed && cachedPcState?.status && cachedPcState.status !== 'idle') {
    roomDialog.showModal();
  }
  renderAll();
})();
