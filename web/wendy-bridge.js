/*
 * Optional isolated WendyDrop compatibility client UI.
 * Safe no-op in desktop/mobile browsers when window.WendyNative is absent.
 */
(function initWendyDropBridge() {
  const getNative = () => window.WendyNative || null;
  if (!getNative()) return;

  const connMount = document.getElementById('wendyConnMount');
  const connDialog = document.getElementById('dropConnectionsDialog');
  const refreshBtn = document.getElementById('dropConnRefreshBtn');
  if (!connMount) return;

  // Sync Lumina device name cleanly once if set
  const luminaNick = (localStorage.getItem('lumina_device_name') || '').trim();
  if (luminaNick) {
    try { getNative()?.setNickname?.(luminaNick); } catch {}
  }

  connMount.innerHTML = `
    <section class="conn-section wendy-section" aria-label="WendyDrop рядом">
      <div class="conn-sec-head">
        <span>WendyDrop (отдельно)</span>
        <button id="wendyConnNickBtn" type="button" class="wendy-head-nick" title="Сменить свой ник">Ник: <strong id="wendyConnNickVal">Телефон</strong> ✎</button>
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
    <div class="wendy-room-shell">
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
          <button id="wendyRoomClearBtn" type="button" class="btn btn-subtle btn-compact" title="Очистить историю этого чата">🗑</button>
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
  const textInput = $('wendyTextInput');

  const viewer = $('wendyViewer');
  const viewerTitle = $('wendyViewerTitle');
  const viewerImg = $('wendyViewerImg');
  const viewerSave = $('wendyViewerSaveBtn');
  const viewerClose = $('wendyViewerCloseBtn');

  let prevStatus = 'idle';
  let viewerTarget = null;

  function readState() {
    try {
      const raw = getNative()?.getStateJson?.();
      return raw ? JSON.parse(raw) : null;
    } catch {
      return null;
    }
  }

  function isImageFile(name, mime) {
    if (String(mime || '').toLowerCase().startsWith('image/')) return true;
    return /\.(jpe?g|png|gif|webp|bmp|heic|avif)$/i.test(String(name || ''));
  }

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

  function openViewer(url, filename) {
    viewerTarget = { url, filename };
    if (viewerTitle) viewerTitle.textContent = filename || 'Фото';
    if (viewerImg) viewerImg.src = url;
    if (viewer) viewer.hidden = false;
  }

  function renderConnections(state) {
    const peers = Array.isArray(state.peers) ? state.peers : [];
    const active = state.status === 'connected' || state.status === 'connecting' || state.status === 'reconnecting';
    if (nickVal) nickVal.textContent = state.localName || 'Телефон';

    if (errBox) {
      if (state.error && !roomDialog.open) {
        errBox.hidden = false;
        errBox.textContent = state.error;
      } else {
        errBox.hidden = true;
      }
    }
    if (reopenBtn) {
      reopenBtn.hidden = !active;
      if (reopenLabel) reopenLabel.textContent = `Открыть чат: ${state.targetName || 'WendyDrop'}`;
    }
    if (!peersList) return;
    if (!peers.length) {
      const empty = document.createElement('div');
      empty.className = 'conn-empty';
      empty.textContent = 'Устройств WendyDrop рядом не видно — введи 5-значный PIN или отсканируй QR.';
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
      btn.addEventListener('click', () => {
        getNative()?.connectPeer?.(p.ip, Number(p.port || 8080), p.pin || '', p.name || '');
      });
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
      if (state.status === 'error' && state.error) {
        roomErrBanner.hidden = false;
        roomErrBanner.textContent = state.error;
      } else {
        roomErrBanner.hidden = true;
      }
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

      const sender = document.createElement('div');
      sender.className = 'wendy-msg-sender';
      sender.textContent = m.sender || (m.isMine ? (state.localName || 'Я') : 'Собеседник');
      item.appendChild(sender);

      if (m.type === 'file') {
        const box = document.createElement('div');
        box.className = 'wendy-msg-file';

        if (m.url && isImageFile(m.filename, m.mimeType)) {
          const img = document.createElement('img');
          img.className = 'wendy-msg-thumb';
          img.loading = 'lazy';
          img.alt = m.filename || 'Фото';
          img.src = m.url;
          img.addEventListener('click', () => openViewer(m.url, m.filename || 'Фото'));
          box.appendChild(img);
        }

        const fn = document.createElement('div');
        fn.className = 'wendy-msg-filename';
        fn.textContent = isImageFile(m.filename, m.mimeType) ? (m.filename || 'Фото') : `📄 ${m.filename || 'Файл'}`;
        box.appendChild(fn);

        const meta = document.createElement('div');
        meta.className = 'wendy-msg-meta';
        const info = document.createElement('span');
        const st = m.status === 'uploading' ? 'отправка…' : (m.status === 'error' ? 'ошибка' : formatBytes(m.size));
        info.textContent = [st, formatTime(m.timestamp)].filter(Boolean).join(' · ');
        meta.appendChild(info);

        if (m.url) {
          const dl = document.createElement('button');
          dl.type = 'button';
          dl.className = 'btn btn-surface btn-compact';
          dl.textContent = isImageFile(m.filename, m.mimeType) ? 'Открыть' : 'Скачать';
          dl.addEventListener('click', () => {
            if (isImageFile(m.filename, m.mimeType)) openViewer(m.url, m.filename || 'Фото');
            else getNative()?.downloadFile?.(m.url, m.filename || 'file');
          });
          meta.appendChild(dl);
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
        const st = m.status === 'sending' ? 'отправка… · ' : '';
        meta.textContent = `${st}${formatTime(m.timestamp)}`;
        item.append(txt, meta);
      }
      return item;
    }));
    if (stick) roomMsgs.scrollTop = roomMsgs.scrollHeight;
  }

  function renderAll() {
    const state = readState();
    if (!state || !state.available) return;
    renderConnections(state);
    renderRoom(state);

    const isBusy = state.status === 'connecting' || state.status === 'connected' || state.status === 'reconnecting';
    if (isBusy && prevStatus === 'idle' && !roomDialog.open) {
      if (connDialog?.open) connDialog.close();
      roomDialog.showModal();
    }
    prevStatus = state.status;
  }

  function saveNickValue(raw) {
    const clean = String(raw || '').trim().slice(0, 24);
    if (!clean) return;
    getNative()?.setNickname?.(clean);
    try { localStorage.setItem('lumina_device_name', clean); } catch {}
    renderAll();
  }

  connNickBtn?.addEventListener('click', () => {
    const st = readState();
    if (connNickInput) connNickInput.value = st?.localName || '';
    if (connNickBar) connNickBar.hidden = !connNickBar.hidden;
    connNickInput?.focus();
  });
  connNickSave?.addEventListener('click', () => { saveNickValue(connNickInput?.value); if (connNickBar) connNickBar.hidden = true; });
  connNickCancel?.addEventListener('click', () => { if (connNickBar) connNickBar.hidden = true; });

  roomNickBtn?.addEventListener('click', () => {
    const st = readState();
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
    getNative()?.connectByPin?.(pin);
  });

  reopenBtn?.addEventListener('click', () => {
    if (connDialog?.open) connDialog.close();
    if (!roomDialog.open) roomDialog.showModal();
    renderAll();
  });

  roomClearBtn?.addEventListener('click', () => getNative()?.clearHistory?.());
  disconnectBtn?.addEventListener('click', () => {
    getNative()?.disconnect?.();
    if (roomDialog.open) roomDialog.close();
  });

  composeForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const msg = (textInput?.value || '').trim();
    if (!msg) return;
    if (getNative()?.sendText?.(msg)) textInput.value = '';
  });

  attachBtn?.addEventListener('click', () => getNative()?.pickAndSendFiles?.());
  viewerClose?.addEventListener('click', () => { if (viewer) viewer.hidden = true; });
  viewerSave?.addEventListener('click', () => {
    if (viewerTarget?.url) getNative()?.downloadFile?.(viewerTarget.url, viewerTarget.filename || 'photo.jpg');
  });

  roomDialog.addEventListener('cancel', (e) => {
    e.preventDefault();
    if (viewer && !viewer.hidden) { viewer.hidden = true; return; }
    if (roomDialog.open) roomDialog.close();
  });

  if (connDialog) {
    new MutationObserver(() => {
      if (connDialog.open) {
        getNative()?.startDiscovery?.();
        renderAll();
      } else {
        getNative()?.stopDiscovery?.();
      }
    }).observe(connDialog, { attributes: true, attributeFilter: ['open'] });
  }

  refreshBtn?.addEventListener('click', () => getNative()?.startDiscovery?.());
  window.addEventListener('wendy-native-update', renderAll);
  renderAll();
})();
