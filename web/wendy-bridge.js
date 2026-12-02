/*
 * Optional isolated WendyDrop compatibility client UI (Android WebView + PC DropWindow).
 * Safe no-op on external chatOnly browsers without WendyDrop bridge access.
 */
import {
  attachDropZone,
  attachEdgeBackSwipe,
  attachMessageContextMenu,
  attachSwipeDownClose,
  createSvgIcon,
  triggerHaptic
} from '/wendy-actions.js';
import { copyWendyText, createWendyAdapter } from '/wendy/adapter.js';
import { createWendyRenderers } from '/wendy/render.js';
import { extractClipboardFiles } from '/clipboard.js';

(async function initWendyDropBridge() {
  const native = window.WendyNative || null;
  const qs = new URLSearchParams(location.search);
  const urlToken = qs.get('token') || '';
  const isPcEmbed = qs.get('embed') === 'pc';

  const probeAdapter = createWendyAdapter({ native, urlToken, pcFileInput: null, onStateChange: () => {} });
  let cachedPcState = null;
  if (!native) {
    cachedPcState = await probeAdapter.initPcState();
    if (!cachedPcState?.available) return;
  }

  const connMount = document.getElementById('wendyConnMount');
  const connDialog = document.getElementById('dropConnectionsDialog');
  const refreshBtn = document.getElementById('dropConnRefreshBtn');
  if (!connMount) return;

  const isMobile = Boolean(native);
  const luminaNick = (localStorage.getItem('lumina_device_name') || '').trim();
  if (luminaNick && native) {
    try { native.setNickname?.(luminaNick); } catch {}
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
          <button id="wendyRoomSearchBtn" type="button" class="wendy-circle-btn" title="Поиск по чату (Ctrl+F)" aria-label="Поиск"></button>
          <button id="wendyRoomSoundBtn" type="button" class="wendy-circle-btn" title="Уведомления и звук" aria-label="Звук уведомлений"></button>
          <button id="wendyRoomNickBtn" type="button" class="wendy-circle-btn" title="Сменить свой ник" aria-label="Сменить ник"></button>
          <button id="wendyRoomClearBtn" type="button" class="wendy-circle-btn" title="Очистить историю чата" aria-label="Очистить историю"></button>
          <button id="wendyRoomDisconnectBtn" type="button" class="btn btn-danger wendy-leave-btn">Выйти</button>
        </div>
      </div>
      <div id="wendyRoomSearchBar" class="wendy-nick-bar" hidden>
        <input id="wendyRoomSearchInput" class="wendy-pin-input" type="search" autocomplete="off" placeholder="Поиск по файлам и сообщениям..." aria-label="Поиск в WendyDrop">
        <span id="wendyRoomSearchCount" class="wendy-search-count"></span>
        <button id="wendyRoomSearchClearBtn" type="button" class="btn btn-subtle btn-compact" aria-label="Закрыть поиск">✕</button>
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
  const pcFileInput = $('wendyPcFileInput');
  const els = {
    roomDialog,
    myPinBadge: $('wendyMyPinBadge'),
    myPinVal: $('wendyMyPinVal'),
    errBox: $('wendyConnErr'),
    nickVal: $('wendyConnNickVal'),
    connNickBtn: $('wendyConnNickBtn'),
    connNickBar: $('wendyConnNickBar'),
    connNickInput: $('wendyConnNickInput'),
    connNickSave: $('wendyConnNickSaveBtn'),
    connNickCancel: $('wendyConnNickCancelBtn'),
    quickBar: $('wendyQuickBar'),
    qrBadge: $('dropQrBadge'),
    reopenBtn: $('wendyReopenRoomBtn'),
    reopenLabel: $('wendyReopenLabel'),
    pinForm: $('wendyPinForm'),
    pinInput: $('wendyPinInput'),
    peersList: $('wendyPeersList'),
    roomShell: $('wendyRoomShell'),
    roomTitle: $('wendyRoomTitle'),
    roomSub: $('wendyRoomSub'),
    roomErrBanner: $('wendyRoomErrBanner'),
    roomMsgs: $('wendyRoomMessages'),
    xferBar: $('wendyTransferBar'),
    xferName: $('wendyXferName'),
    xferSub: $('wendyXferSub'),
    xferFill: $('wendyXferFill'),
    xferCancelBtn: $('wendyXferCancelBtn'),
    roomSearchBtn: $('wendyRoomSearchBtn'),
    roomSearchBar: $('wendyRoomSearchBar'),
    roomSearchInput: $('wendyRoomSearchInput'),
    roomSearchCount: $('wendyRoomSearchCount'),
    roomSearchClearBtn: $('wendyRoomSearchClearBtn'),
    roomSoundBtn: $('wendyRoomSoundBtn'),
    roomNickBtn: $('wendyRoomNickBtn'),
    roomNickBar: $('wendyRoomNickBar'),
    roomNickInput: $('wendyRoomNickInput'),
    roomNickSave: $('wendyRoomNickSaveBtn'),
    roomNickCancel: $('wendyRoomNickCancelBtn'),
    roomBackBtn: $('wendyRoomBackBtn'),
    roomClearBtn: $('wendyRoomClearBtn'),
    disconnectBtn: $('wendyRoomDisconnectBtn'),
    composeForm: $('wendyComposeForm'),
    attachBtn: $('wendyAttachBtn'),
    sendBtn: $('wendySendBtn'),
    textInput: $('wendyTextInput'),
    viewer: $('wendyViewer'),
    viewerTitle: $('wendyViewerTitle'),
    viewerImg: $('wendyViewerImg'),
    viewerSave: $('wendyViewerSaveBtn'),
    viewerClose: $('wendyViewerCloseBtn')
  };

  els.roomBackBtn?.replaceChildren(createSvgIcon('back', 18));
  els.roomSearchBtn?.replaceChildren(createSvgIcon('search', 16));
  els.roomSoundBtn?.replaceChildren(createSvgIcon('bell', 16));
  els.roomNickBtn?.replaceChildren(createSvgIcon('edit', 16));
  els.roomClearBtn?.replaceChildren(createSvgIcon('trash', 16));
  els.attachBtn?.replaceChildren(createSvgIcon('attach', 18));
  els.sendBtn?.replaceChildren(createSvgIcon('send', 17));

  let prevStatus = 'idle';
  let viewerTarget = null;
  let pollTimer = null;
  let pollIntervalMs = 0;

  let adapter = null;
  let renderers = null;

  function renderAll() {
    const state = adapter.getState();
    if (!state || !state.available) return;
    renderers.renderConnections(state);
    renderers.renderRoom(state);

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

  adapter = createWendyAdapter({ native, urlToken, pcFileInput, onStateChange: renderAll });
  if (!native && cachedPcState) await adapter.initPcState();

  const ctxMenu = attachMessageContextMenu(els.roomShell, {
    allowApkInstall: isMobile,
    onPrimaryFileAction: (m) => adapter.downloadFile(m.id, m.url, m.filename, false),
    onShareFile: isMobile ? (m) => adapter.shareFile(m.id, m.url, m.filename) : null,
    onRedownload: (m) => adapter.downloadFile(m.id, m.url, m.filename, true),
    onCopyText: async (t) => {
      const ok = await copyWendyText(t, native);
      const toastEl = document.getElementById('toast');
      if (toastEl && !roomDialog.open) {
        toastEl.textContent = ok ? 'Скопировано' : 'Не удалось скопировать';
        toastEl.hidden = false;
        setTimeout(() => { toastEl.hidden = true; }, 1800);
      } else if (els.roomSub) {
        const prev = els.roomSub.textContent;
        els.roomSub.textContent = ok ? 'скопировано в буфер ✓' : 'не удалось скопировать';
        setTimeout(() => { if (els.roomSub && els.roomSub.textContent.includes('буфер')) els.roomSub.textContent = prev; }, 1600);
      }
    },
    onDelete: (m) => adapter.deleteMessage(m.id)
  });

  function openViewer(msg) {
    viewerTarget = msg;
    if (els.viewerTitle) els.viewerTitle.textContent = msg.filename || 'Фото';
    if (els.viewerImg) els.viewerImg.src = adapter.resolveImgUrl(msg.url);
    if (els.viewer) els.viewer.hidden = false;
  }

  renderers = createWendyRenderers({
    els,
    adapter,
    ctxMenu,
    isMobile,
    onOpenViewer: openViewer,
    onOpenRoom: () => {
      if (!roomDialog.open) roomDialog.showModal();
      renderAll();
    }
  });

  attachSwipeDownClose(els.viewer, els.viewer, () => {
    if (els.viewer) els.viewer.hidden = true;
  });

  attachEdgeBackSwipe(els.roomShell, () => {
    if (ctxMenu.isOpen()) { ctxMenu.close(); return; }
    if (els.viewer && !els.viewer.hidden) { els.viewer.hidden = true; return; }
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  const panelDropEl = document.getElementById('panel-drop');

  function syncPolling() {
    if (native) return;
    const state = adapter.getState();
    const pcConnDlg = document.getElementById('wendyPcConnDialog');
    const modalOpen = Boolean(connDialog?.open || roomDialog.open || pcConnDlg?.open);
    const panelOpen = Boolean(panelDropEl && !panelDropEl.hidden && document.visibilityState === 'visible');
    const needed = modalOpen || panelOpen;
    const hasBusy = Array.isArray(state?.messages) &&
      state.messages.some((m) => m.status === 'uploading' || m.status === 'downloading');
    const desiredMs = hasBusy ? 1200 : (modalOpen ? 1800 : 3000);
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

  els.connNickBtn?.addEventListener('click', () => {
    const st = adapter.getState();
    if (els.connNickInput) els.connNickInput.value = st?.localName || '';
    if (els.connNickBar) els.connNickBar.hidden = !els.connNickBar.hidden;
    els.connNickInput?.focus();
  });
  els.connNickSave?.addEventListener('click', () => { saveNickValue(els.connNickInput?.value); if (els.connNickBar) els.connNickBar.hidden = true; });
  els.connNickCancel?.addEventListener('click', () => { if (els.connNickBar) els.connNickBar.hidden = true; });

  els.roomNickBtn?.addEventListener('click', () => {
    const st = adapter.getState();
    if (els.roomNickInput) els.roomNickInput.value = st?.localName || '';
    if (els.roomNickBar) els.roomNickBar.hidden = !els.roomNickBar.hidden;
    els.roomNickInput?.focus();
  });
  els.roomSoundBtn?.addEventListener('click', () => {
    triggerHaptic(8);
    const st = adapter.getState();
    adapter.setSound(st?.soundEnabled === false);
  });
  els.roomNickSave?.addEventListener('click', () => { saveNickValue(els.roomNickInput?.value); if (els.roomNickBar) els.roomNickBar.hidden = true; });
  els.roomNickCancel?.addEventListener('click', () => { if (els.roomNickBar) els.roomNickBar.hidden = true; });

  function toggleRoomSearch(forceOpen) {
    if (!els.roomSearchBar) return;
    const willOpen = typeof forceOpen === 'boolean' ? forceOpen : els.roomSearchBar.hidden;
    els.roomSearchBar.hidden = !willOpen;
    els.roomSearchBtn?.classList.toggle('is-accent', willOpen);
    if (willOpen) {
      if (els.roomNickBar) els.roomNickBar.hidden = true;
      els.roomSearchInput?.focus();
      els.roomSearchInput?.select();
    } else {
      if (els.roomSearchInput) els.roomSearchInput.value = '';
      renderers.setSearchQuery('');
      renderAll();
    }
  }

  els.roomSearchBtn?.addEventListener('click', () => toggleRoomSearch());
  els.roomSearchClearBtn?.addEventListener('click', () => toggleRoomSearch(false));
  els.roomSearchInput?.addEventListener('input', () => {
    renderers.setSearchQuery(els.roomSearchInput.value);
    renderAll();
  });
  els.roomSearchInput?.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      e.stopPropagation();
      toggleRoomSearch(false);
    }
  });
  roomDialog.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
      e.preventDefault();
      toggleRoomSearch(true);
    }
  });

  els.pinForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const pin = (els.pinInput?.value || '').trim();
    if (!/^\d{5}$/.test(pin)) { els.pinInput?.focus(); return; }
    adapter.connectByPin(pin);
  });

  els.reopenBtn?.addEventListener('click', () => {
    if (connDialog?.open) connDialog.close();
    if (!roomDialog.open) roomDialog.showModal();
    renderAll();
  });

  els.roomBackBtn?.addEventListener('click', () => {
    triggerHaptic(8);
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });
  els.xferCancelBtn?.addEventListener('click', () => {
    triggerHaptic(12);
    adapter.cancelTransfer(renderers.getActiveTransferId() || '');
  });
  els.roomClearBtn?.addEventListener('click', () => adapter.clearHistory());
  els.disconnectBtn?.addEventListener('click', () => {
    adapter.disconnect();
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  els.composeForm?.addEventListener('submit', async (e) => {
    e.preventDefault();
    const msg = (els.textInput?.value || '').trim();
    if (!msg) return;
    triggerHaptic(8);
    if (await adapter.sendText(msg)) els.textInput.value = '';
  });

  function sendWendyFileXhr(file, url, onProgress) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', url, true);
      xhr.setRequestHeader('Content-Type', 'application/octet-stream');
      xhr.setRequestHeader('X-Filename', encodeURIComponent(file.name || 'file.bin'));
      xhr.upload.addEventListener('progress', (ev) => {
        if (ev.lengthComputable && ev.total > 0) {
          onProgress(Math.min(99, Math.round((ev.loaded * 100) / ev.total)));
        }
      });
      xhr.addEventListener('load', () => {
        let json = null;
        try { json = JSON.parse(xhr.responseText || '{}'); } catch {}
        resolve({ ok: xhr.status >= 200 && xhr.status < 300, status: xhr.status, json });
      });
      xhr.addEventListener('error', () => reject(new Error('сбой сети')));
      xhr.addEventListener('abort', () => reject(new Error('отменено')));
      xhr.send(file);
    });
  }

  async function uploadPcFiles(fileList) {
    const files = Array.from(fileList || []).filter(Boolean);
    if (!files.length) return;
    if (els.roomErrBanner) {
      els.roomErrBanner.hidden = true;
      els.roomErrBanner.textContent = '';
    }
    const prevSub = els.roomSub?.textContent || '';
    const maxAttempts = 3;
    for (let i = 0; i < files.length; i++) {
      const file = files[i];
      let sentOk = false;
      let lastError = '';
      for (let attempt = 1; attempt <= maxAttempts; attempt++) {
        const setLabel = (pctTxt = '') => {
          if (!els.roomSub) return;
          const retryNote = attempt > 1 ? ` (повтор ${attempt - 1}/2)` : '';
          const prefix = files.length > 1 ? `отправка ${i + 1}/${files.length}: ` : 'отправка: ';
          els.roomSub.textContent = `${prefix}${file.name}${pctTxt}${retryNote}…`;
        };
        setLabel('');
        try {
          const res = await sendWendyFileXhr(file, `/api/wendy/upload${adapter.authQuery()}`, (pct) => {
            setLabel(` · ${pct}%`);
          });
          if (res.ok) {
            sentOk = true;
            break;
          }
          let detail = `HTTP ${res.status}`;
          if (res.json?.error) detail = `${detail} (${res.json.error})`;
          lastError = `Не удалось отправить ${file.name}: ${detail}`;
          const isTransient = res.status === 502 || res.status === 503 || res.status === 504;
          if (!isTransient || attempt === maxAttempts) break;
        } catch (err) {
          lastError = `Ошибка отправки ${file.name}: ${err?.message || 'сбой сети'}`;
          if (attempt === maxAttempts) break;
        }
        await new Promise((r) => setTimeout(r, 1200 * attempt));
      }
      if (!sentOk && els.roomErrBanner && lastError) {
        els.roomErrBanner.hidden = false;
        els.roomErrBanner.textContent = lastError;
      }
      await adapter.refreshState();
    }
    if (els.roomSub && els.roomSub.textContent.startsWith('отправка')) {
      els.roomSub.textContent = prevSub;
    }
  }

  els.attachBtn?.addEventListener('click', () => adapter.pickAndSendFiles());
  pcFileInput?.addEventListener('change', async () => {
    const files = Array.from(pcFileInput.files || []);
    pcFileInput.value = '';
    await uploadPcFiles(files);
  });

  attachDropZone(roomDialog, els.roomShell, uploadPcFiles);
  els.textInput?.addEventListener('paste', async (e) => {
    const files = extractClipboardFiles(e.clipboardData);
    if (files.length > 0) {
      e.preventDefault();
      e.stopPropagation();
      await uploadPcFiles(files);
    }
  });
  roomDialog.addEventListener('paste', async (e) => {
    if (!roomDialog.open || e.target === els.textInput) return;
    const files = extractClipboardFiles(e.clipboardData);
    if (files.length > 0) {
      e.preventDefault();
      e.stopPropagation();
      await uploadPcFiles(files);
    }
  });

  els.viewerClose?.addEventListener('click', () => { if (els.viewer) els.viewer.hidden = true; });
  els.viewerSave?.addEventListener('click', () => {
    if (viewerTarget?.url) adapter.downloadFile(viewerTarget.id, viewerTarget.url, viewerTarget.filename, true);
  });

  roomDialog.addEventListener('cancel', (e) => {
    e.preventDefault();
    if (ctxMenu.isOpen()) { ctxMenu.close(); return; }
    if (els.viewer && !els.viewer.hidden) { els.viewer.hidden = true; return; }
    if (roomDialog.open) roomDialog.close();
    syncPolling();
  });

  new MutationObserver(() => {
    try { window.chrome?.webview?.postMessage(roomDialog.open ? 'wendy-room-open' : 'wendy-room-close'); } catch {}
  }).observe(roomDialog, { attributes: true, attributeFilter: ['open'] });

  roomDialog.addEventListener('close', syncPolling);

  function syncBackgroundDiscovery() {
    const isVisible = document.visibilityState === 'visible';
    const wantActive = Boolean(connDialog?.open) || (isVisible && panelDropEl && !panelDropEl.hidden);
    if (native) {
      if (wantActive || isVisible) adapter.startDiscovery();
      else adapter.stopDiscovery();
    } else if (wantActive) {
      adapter.startDiscovery();
    }
    syncPolling();
  }

  if (connDialog) {
    new MutationObserver(() => {
      if (connDialog.open) {
        adapter.startDiscovery();
        renderAll();
      } else {
        syncBackgroundDiscovery();
      }
      syncPolling();
    }).observe(connDialog, { attributes: true, attributeFilter: ['open'] });
  }
  if (panelDropEl) {
    new MutationObserver(() => syncBackgroundDiscovery())
      .observe(panelDropEl, { attributes: true, attributeFilter: ['hidden'] });
  }
  document.addEventListener('visibilitychange', syncBackgroundDiscovery);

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
  window.addEventListener('wendy-server-update', () => {
    if (!native && (connDialog?.open || roomDialog.open || (panelDropEl && !panelDropEl.hidden))) {
      adapter.refreshState();
    }
  });
  if (isPcEmbed && cachedPcState?.status && cachedPcState.status !== 'idle') {
    roomDialog.showModal();
  }
  syncBackgroundDiscovery();
  renderAll();
})();
