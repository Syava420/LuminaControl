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

  connMount.innerHTML = `
    <section class="conn-section wendy-section" aria-label="WendyDrop рядом">
      <div class="conn-sec-head">
        <span>WendyDrop (отдельно)</span>
        <span id="wendyConnHint" class="conn-sec-hint">UDP 45678</span>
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
        <button id="wendyRoomDisconnectBtn" type="button" class="btn btn-danger btn-compact">Отключиться</button>
      </div>
      <div id="wendyRoomMessages" class="wendy-room-list"></div>
      <form id="wendyComposeForm" class="wendy-room-compose">
        <button id="wendyAttachBtn" type="button" class="btn btn-surface btn-compact" aria-label="Прикрепить файл">📎</button>
        <input id="wendyTextInput" class="wendy-compose-input" type="text" autocomplete="off" placeholder="Сообщение в WendyDrop..." aria-label="Сообщение в WendyDrop">
        <button type="submit" class="btn btn-accent btn-compact">➤</button>
      </form>
    </div>
  `;
  document.body.appendChild(roomDialog);

  const errBox = document.getElementById('wendyConnErr');
  const hintBox = document.getElementById('wendyConnHint');
  const reopenBtn = document.getElementById('wendyReopenRoomBtn');
  const reopenLabel = document.getElementById('wendyReopenLabel');
  const pinForm = document.getElementById('wendyPinForm');
  const pinInput = document.getElementById('wendyPinInput');
  const peersList = document.getElementById('wendyPeersList');
  const roomTitle = document.getElementById('wendyRoomTitle');
  const roomSub = document.getElementById('wendyRoomSub');
  const roomMsgs = document.getElementById('wendyRoomMessages');
  const disconnectBtn = document.getElementById('wendyRoomDisconnectBtn');
  const composeForm = document.getElementById('wendyComposeForm');
  const attachBtn = document.getElementById('wendyAttachBtn');
  const textInput = document.getElementById('wendyTextInput');

  let prevStatus = 'idle';

  function readState() {
    try {
      const raw = getNative()?.getStateJson?.();
      return raw ? JSON.parse(raw) : null;
    } catch {
      return null;
    }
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

  function renderConnections(state) {
    const peers = Array.isArray(state.peers) ? state.peers : [];
    const active = state.status === 'connected' || state.status === 'connecting';

    if (hintBox) hintBox.textContent = peers.length ? `${peers.length} найдено` : 'UDP 45678';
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
      empty.textContent = 'Устройств WendyDrop рядом не видно — можно ввести 5-значный PIN или отсканировать QR.';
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
      const pinNote = p.pin ? ` · PIN ${p.pin}` : '';
      sub.append(dot, document.createTextNode(`${p.ip}:${p.port}${pinNote}`));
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
    if (roomSub) {
      roomSub.className = 'wendy-room-sub';
      if (state.status === 'connected') {
        roomSub.classList.add('is-ok');
        roomSub.textContent = `в сети · ${state.onlineCount || 2} уч.`;
      } else if (state.status === 'connecting') {
        roomSub.textContent = 'подключение…';
      } else {
        roomSub.classList.add('is-err');
        roomSub.textContent = state.error || 'отключено';
      }
    }

    if (!roomMsgs) return;
    const list = Array.isArray(state.messages) ? state.messages : [];
    if (!list.length) {
      const empty = document.createElement('div');
      empty.className = 'wendy-empty-chat';
      empty.textContent = state.status === 'connecting'
        ? 'Подключаемся к комнате WendyDrop…'
        : 'Комната WendyDrop открыта. Напиши сообщение или отправь файл через 📎.';
      roomMsgs.replaceChildren(empty);
      return;
    }

    const stickToBottom = roomMsgs.scrollHeight - roomMsgs.scrollTop - roomMsgs.clientHeight < 90;
    roomMsgs.replaceChildren(...list.map((m) => {
      const item = document.createElement('div');
      item.className = `wendy-msg${m.isMine ? ' is-mine' : ''}`;

      const sender = document.createElement('div');
      sender.className = 'wendy-msg-sender';
      sender.textContent = m.sender || 'Собеседник';
      item.appendChild(sender);

      if (m.type === 'file') {
        const box = document.createElement('div');
        box.className = 'wendy-msg-file';

        const fn = document.createElement('div');
        fn.className = 'wendy-msg-filename';
        fn.textContent = `📄 ${m.filename || 'Файл'}`;
        box.appendChild(fn);

        const meta = document.createElement('div');
        meta.className = 'wendy-msg-meta';
        const info = document.createElement('span');
        const sizeLabel = formatBytes(m.size);
        const st = m.status === 'uploading' ? 'отправка…' : (m.status === 'error' ? 'ошибка' : sizeLabel);
        info.textContent = [st, formatTime(m.timestamp)].filter(Boolean).join(' · ');
        meta.appendChild(info);

        if (m.url) {
          const dl = document.createElement('button');
          dl.type = 'button';
          dl.className = 'btn btn-surface btn-compact';
          dl.textContent = 'Скачать';
          dl.addEventListener('click', () => {
            getNative()?.downloadFile?.(m.url, m.filename || 'file');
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
        meta.textContent = formatTime(m.timestamp);
        item.append(txt, meta);
      }
      return item;
    }));
    if (stickToBottom) roomMsgs.scrollTop = roomMsgs.scrollHeight;
  }

  function renderAll() {
    const state = readState();
    if (!state || !state.available) return;
    renderConnections(state);
    renderRoom(state);

    const isBusy = state.status === 'connecting' || state.status === 'connected';
    if (isBusy && prevStatus === 'idle' && !roomDialog.open) {
      if (connDialog?.open) connDialog.close();
      roomDialog.showModal();
    }
    prevStatus = state.status;
  }

  pinForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const pin = (pinInput?.value || '').trim();
    if (!/^\d{5}$/.test(pin)) {
      pinInput?.focus();
      return;
    }
    getNative()?.connectByPin?.(pin);
  });

  reopenBtn?.addEventListener('click', () => {
    if (connDialog?.open) connDialog.close();
    if (!roomDialog.open) roomDialog.showModal();
    renderAll();
  });

  disconnectBtn?.addEventListener('click', () => {
    getNative()?.disconnect?.();
    if (roomDialog.open) roomDialog.close();
  });

  composeForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const msg = (textInput?.value || '').trim();
    if (!msg) return;
    if (getNative()?.sendText?.(msg)) {
      textInput.value = '';
    }
  });

  attachBtn?.addEventListener('click', () => {
    getNative()?.pickAndSendFiles?.();
  });

  roomDialog.addEventListener('cancel', (e) => {
    e.preventDefault();
    if (roomDialog.open) roomDialog.close();
  });

  if (connDialog) {
    const obs = new MutationObserver(() => {
      if (connDialog.open) {
        getNative()?.startDiscovery?.();
        renderAll();
      } else {
        getNative()?.stopDiscovery?.();
      }
    });
    obs.observe(connDialog, { attributes: true, attributeFilter: ['open'] });
  }

  refreshBtn?.addEventListener('click', () => getNative()?.startDiscovery?.());
  window.addEventListener('wendy-native-update', renderAll);
  renderAll();
})();
