/*
 * Optional isolated WendyDrop compatibility client UI (Android WebView + PC DropWindow).
 * Safe no-op on external chatOnly browsers without WendyDrop bridge access.
 */
import {
  attachMessageContextMenu,
  attachSwipeDownClose,
  createProgressRingEl,
  getFileExtBadge,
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
        <input id="wendyConnNickInput" class="wendy-pin-input" type="text" maxlength="24" placeholder="Твой ник в WendyDrop">
        <button id="wendyConnNickSaveBtn" type="button" class="btn btn-accent btn-compact">Ок</button>
        <button id="wendyConnNickCancelBtn" type="button" class="btn btn-subtle btn-compact">✕</button>
      </div>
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
          <div class="conn-avatar">WD</div>
          <div style="min-width:0">
            <div id="wendyRoomTitle" class="wendy-room-title">WendyDrop</div>
            <div id="wendyRoomSub" class="wendy-room-sub">подключение…</div>
          </div>
        </div>
        <div class="wendy-room-actions">
          <button id="wendyRoomNickBtn" type="button" class="wendy-head-nick" title="Твой ник">✎</button>
          <button id="wendyRoomClearBtn" type="button" class="btn btn-subtle btn-compact" title="Очистить историю чата">🗑</button>
          <button id="wendyRoomDisconnectBtn" type="button" class="btn btn-danger btn-compact">Выйти</button>
        </div>
      </div>
      <div id="wendyRoomNickBar" class="wendy-nick-bar" hidden>
        <input id="wendyRoomNickInput" class="wendy-pin-input" type="text" maxlength="24" placeholder="Твой ник">
        <button id="wendyRoomNickSaveBtn" type="button" class="btn btn-accent btn-compact">Ок</button>
        <button id="wendyRoomNickCancelBtn" type="button" class="btn btn-subtle btn-compact">✕</button>
      </div>
      <div id="wendyRoomErrBanner" class="conn-error-banner" hidden></div>
      <div id="wendyRoomMessages" class="wendy-room-list"></div>
      <form id="wendyComposeForm" class="wendy-room-compose">
        <button id="wendyAttachBtn" type="button" class="btn btn-surface btn-compact" aria-label="Прикрепить любой файл">📎</button>
        <input id="wendyPcFileInput" type="file" multiple hidden>
        <input id="wendyTextInput" class="wendy-compose-input" type="text" autocomplete="off" placeholder="Сообщение в WendyDrop..." aria-label="Сообщение в WendyDrop">
        <button type="submit" class="btn btn-accent btn-compact">➤</button>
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
  const roomNickBtn = $('wendyRoomNickBtn');
  const roomNickBar = $('wendyRoomNickBar');
  const roomNickInput = $('wendyRoomNickInput');
  const roomNickSave = $('wendyRoomNickSaveBtn');
  const roomNickCancel = $('wendyRoomNickCancelBtn');
  const roomClearBtn = $('wendyRoomClearBtn');
  const disconnectBtn = $('wendyRoomDisconnectBtn');
  const composeForm = $('wendyComposeForm');
  const attachBtn = $('wendyAttachBtn');
  const pcFileInput = $('wendyPcFileInput');
  const textInput = $('wendyTextInput');

  const viewer = $('wendyViewer');
  const viewerTitle = $('wendyViewerTitle');
  const viewerImg = $('wendyViewerImg');
  const viewerSave = $('wendyViewerSaveBtn');
  const viewerClose = $('wendyViewerCloseBtn');

  let prevStatus = 'idle';
  let viewerTarget = null;
  let pollTimer = null;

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
      if (native || !rawUrl || rawUrl.startsWith('/')) return rawUrl;
      return `/api/wendy/proxy-file${authQuery(`url=${encodeURIComponent(rawUrl)}`)}`;
    }
  };

  function copyValue(text) {
    try { navigator.clipboard?.writeText(String(text || '')); } catch {}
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
    if (roomTitle) roomTitle.textContent = state.targetName || 'WendyDrop';
    if (roomNickBtn) roomNickBtn.textContent = `${state.localName || 'Я'} ✎`;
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
    if (!list.length) {
      const empty = document.createElement('div');
      empty.className = 'wendy-empty-chat';
      empty.textContent = state.status === 'connecting'
        ? 'Подключаемся к комнате WendyDrop…'
        : 'Комната открыта. Можно писать текст и отправлять файлы любого формата через 📎.';
      roomMsgs.replaceChildren(empty);
      return;
    }

    const stick = roomMsgs.scrollHeight - roomMsgs.scrollTop - roomMsgs.clientHeight < 100;
    roomMsgs.replaceChildren(...list.map((m) => {
      const item = document.createElement('div');
      item.className = `wendy-msg${m.isMine ? ' is-mine' : ''}`;
      wireLongPress(item, m);

      const top = document.createElement('div');
      top.className = 'wendy-msg-top';
      const sender = document.createElement('div');
      sender.className = 'wendy-msg-sender';
      sender.textContent = m.sender || (m.isMine ? (state.localName || 'Я') : 'Собеседник');
      const dots = document.createElement('button');
      dots.type = 'button';
      dots.className = 'wendy-msg-dots';
      dots.textContent = '⋯';
      dots.setAttribute('aria-label', 'Действия');
      dots.addEventListener('click', (e) => { e.stopPropagation(); ctxMenu.open(m); });
      top.append(sender, dots);
      item.appendChild(top);

      if (m.type === 'file') {
        const box = document.createElement('div');
        box.className = 'wendy-msg-file';

        if (m.url && isImageFile(m.filename, m.mimeType)) {
          const img = document.createElement('img');
          img.className = 'wendy-msg-thumb';
          img.loading = 'lazy';
          img.alt = m.filename || 'Фото';
          img.src = adapter.resolveImgUrl(m.url);
          img.addEventListener('click', () => openViewer(m));
          box.appendChild(img);
        }

        const fileRow = document.createElement('div');
        fileRow.className = 'wendy-file-row';
        if (!isImageFile(m.filename, m.mimeType)) {
          const badge = document.createElement('div');
          badge.className = `wendy-file-badge${isApkFile(m.filename) ? ' is-apk' : ''}`;
          badge.textContent = getFileExtBadge(m.filename);
          fileRow.appendChild(badge);
        }

        const fn = document.createElement('div');
        fn.className = 'wendy-msg-filename';
        fn.textContent = m.filename || (isImageFile(m.filename, m.mimeType) ? 'Фото' : 'Файл');
        fileRow.appendChild(fn);
        box.appendChild(fileRow);

        const meta = document.createElement('div');
        meta.className = 'wendy-msg-meta';
        const info = document.createElement('span');
        const sizeTxt = formatBytes(m.size);
        const dlLabel = m.downloaded ? 'скачано' : '';
        if (m.downloaded) info.className = 'wendy-downloaded-pill';
        info.textContent = [sizeTxt, dlLabel, formatTime(m.timestamp)].filter(Boolean).join(' · ');
        meta.appendChild(info);

        if (m.status === 'downloading' || m.status === 'uploading') {
          meta.appendChild(createProgressRingEl(m.progress, m.status === 'uploading' ? '↑' : '↓'));
        } else if (m.downloaded || m.url) {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = `btn btn-compact ${m.downloaded ? 'btn-accent' : 'btn-surface'}`;
          if (m.downloaded) {
            btn.textContent = isApkFile(m.filename) && isMobile ? 'Установить' : 'Открыть';
          } else {
            btn.textContent = isImageFile(m.filename, m.mimeType) ? 'Смотреть' : 'Скачать';
          }
          btn.addEventListener('click', () => {
            triggerHaptic(10);
            if (!m.downloaded && isImageFile(m.filename, m.mimeType)) openViewer(m);
            else adapter.downloadFile(m.id, m.url, m.filename, false);
          });
          meta.appendChild(btn);
        }
        box.appendChild(meta);
        item.appendChild(box);
      } else {
        const txt = document.createElement('div');
        txt.className = 'wendy-msg-text';
        txt.textContent = m.text || '';
        const meta = document.createElement('div');
        meta.className = 'wendy-msg-meta';
        meta.style.justifyContent = 'flex-end';
        meta.textContent = `${m.status === 'sending' ? 'отправка… · ' : ''}${formatTime(m.timestamp)}`;
        item.append(txt, meta);
      }
      return item;
    }));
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
  }

  function syncPolling() {
    if (native) return;
    const pcConnDlg = document.getElementById('wendyPcConnDialog');
    const needed = Boolean(connDialog?.open || roomDialog.open || pcConnDlg?.open);
    if (needed && !pollTimer) {
      pollTimer = setInterval(() => adapter.refreshState(), 900);
    } else if (!needed && pollTimer) {
      clearInterval(pollTimer);
      pollTimer = null;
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
    for (const file of files) {
      try {
        const res = await fetch(`/api/wendy/upload${authQuery()}`, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/octet-stream',
            'X-Filename': encodeURIComponent(file.name || 'file.bin')
          },
          body: file
        });
        if (!res.ok && roomErrBanner) {
          roomErrBanner.hidden = false;
          roomErrBanner.textContent = `Не удалось отправить ${file.name} (HTTP ${res.status})`;
        }
      } catch (err) {
        if (roomErrBanner) {
          roomErrBanner.hidden = false;
          roomErrBanner.textContent = `Ошибка отправки ${file.name}: ${err?.message || 'сбой сети'}`;
        }
      }
      await adapter.refreshState();
    }
  }

  attachBtn?.addEventListener('click', () => adapter.pickAndSendFiles());
  pcFileInput?.addEventListener('change', async () => {
    const files = Array.from(pcFileInput.files || []);
    pcFileInput.value = '';
    await uploadPcFiles(files);
  });

  roomShell?.addEventListener('dragover', (e) => { e.preventDefault(); });
  roomShell?.addEventListener('drop', async (e) => {
    e.preventDefault();
    if (e.dataTransfer?.files?.length) {
      await uploadPcFiles(e.dataTransfer.files);
    }
  });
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
