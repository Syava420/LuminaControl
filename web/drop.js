import { createChatRenderer } from './drop-chat.js';
import { createChatOverlays } from './drop-overlays.js';
import { attachDialogLightDismissFallback } from './settings.js';
import { copyTextReliable, extractClipboardFiles } from './clipboard.js';

const MAX_CONCURRENT_UPLOADS = 3;
const DEVICE_NAME_KEY = 'lumina_device_name';

function makeAvatarInitials(name) {
  const clean = (name || '').replace(/[^\p{L}\p{N}\s]/gu, ' ').trim();
  if (!clean) return 'ПК';
  const words = clean.split(/\s+/).filter(Boolean);
  if (words.length >= 2) return `${words[0][0]}${words[1][0]}`.toUpperCase();
  return clean.slice(0, 2).toUpperCase();
}

export function initDrop({ token, showToast, haptic, onRequestConfirm, onBackToRemote, onCaptureAdbScreenshot }) {
  const dropFileInput = document.getElementById('dropFileInput');
  const dropPickBtn = document.getElementById('dropPickBtn');
  const dropChatShell = document.getElementById('dropChatShell');
  const dropPeerBtn = document.getElementById('dropPeerBtn');
  const dropAvatarEl = document.getElementById('dropAvatarEl');
  const dropPeerName = document.getElementById('dropPeerName');
  const dropChatSub = document.getElementById('dropChatSub');
  const dropQrBtn = document.getElementById('dropQrBtn');
  const dropSearchBtn = document.getElementById('dropSearchBtn');
  const dropSearchBar = document.getElementById('dropSearchBar');
  const dropSearchInput = document.getElementById('dropSearchInput');
  const dropSearchCount = document.getElementById('dropSearchCount');
  const dropSearchCloseBtn = document.getElementById('dropSearchCloseBtn');
  const dropChatScroll = document.getElementById('dropChatScroll');
  const dropChatList = document.getElementById('dropChatList');
  const dropChatBottomAnchor = document.getElementById('dropChatBottomAnchor');
  const dropScrollDownBtn = document.getElementById('dropScrollDownBtn');
  const dropTextForm = document.getElementById('dropTextForm');
  const dropTextInput = document.getElementById('dropTextInput');
  const dropSendClipboardBtn = document.getElementById('dropSendClipboardBtn');

  // QR dialog controls
  const qrDialog = document.getElementById('dropQrDialog');
  const qrTitle = document.getElementById('dropQrTitle');
  const qrDesc = document.getElementById('dropQrDesc');
  const qrImg = document.getElementById('dropQrImg');
  const qrUrl = document.getElementById('dropQrUrl');
  const qrCopyBtn = document.getElementById('dropQrCopyBtn');
  const qrModeSeg = document.getElementById('dropQrModeSeg');
  const qrModeChat = document.getElementById('dropQrModeChat');
  const qrModeFull = document.getElementById('dropQrModeFull');

  // Device name dialog controls
  const deviceDialog = document.getElementById('dropDeviceDialog');
  const deviceForm = document.getElementById('dropDeviceForm');
  const deviceInput = document.getElementById('dropDeviceInput');

  attachDialogLightDismissFallback(qrDialog);
  attachDialogLightDismissFallback(deviceDialog);

  if (new URLSearchParams(location.search).get('embed') === 'pc') {
    document.body.classList.add('is-pc-embed');
  }

  let serverItems = [];
  let folderPath = '';
  let computerName = '';
  let isChatOnly = false;
  let wsConnState = 'connecting';
  let wsConnLabel = 'подключение...';
  let pendingJobs = [];
  let activeWorkerCount = 0;
  let lastRenderAt = 0;
  let queuedRenderTimer = null;
  let myDeviceName = loadDeviceName();

  function loadDeviceName() {
    try {
      const urlDevice = (new URLSearchParams(location.search).get('device') || '').trim();
      if (urlDevice) {
        const cleanUrlDev = urlDevice.slice(0, 24);
        localStorage.setItem(DEVICE_NAME_KEY, cleanUrlDev);
        return cleanUrlDev;
      }
      const saved = (localStorage.getItem(DEVICE_NAME_KEY) || '').trim();
      return saved ? saved.slice(0, 24) : 'Телефон';
    } catch {
      return 'Телефон';
    }
  }

  function saveDeviceName(name) {
    const clean = (name || '').trim().slice(0, 24) || 'Телефон';
    myDeviceName = clean;
    try { localStorage.setItem(DEVICE_NAME_KEY, clean); } catch {}
    overlays.syncMenuState();
    renderNow();
  }

  function openDeviceDialog() {
    if (!deviceDialog) return;
    if (deviceInput) deviceInput.value = myDeviceName;
    deviceDialog.showModal();
  }

  function requestClearChat() {
    const executeClear = async () => {
      try { await postDropJson('/api/drop/clear', {}); showToast('Переписка очищена'); }
      catch { showToast('Не удалось очистить'); }
    };
    if (onRequestConfirm) {
      onRequestConfirm({
        title: 'Очистить переписку?',
        desc: 'История сообщений в чате будет удалена. Уже сохранённые на диске файлы останутся нетронутыми.',
        btnText: 'Очистить',
        onConfirm: executeClear
      });
    } else {
      executeClear();
    }
  }

  const overlays = createChatOverlays({
    token,
    haptic,
    showToast,
    isChatOnlyFn: () => isChatOnly,
    getMyDeviceName: () => myDeviceName,
    onCopyText: copyToPhoneClipboard,
    onCopyToPc: copyTextToPcClipboard,
    onCopyItemToPc: copyItemToPcClipboard,
    onOpenUrlOnPc: openUrlOnPc,
    onShowFileQr: (fileId) => openQrModal({ fileId }),
    onDeleteItem: deleteItem,
    onOpenDeviceDialog: openDeviceDialog,
    onClearChat: requestClearChat,
    onBackToRemote,
    onCaptureAdbScreenshot
  });
  overlays.syncMenuState();

  const renderer = createChatRenderer({
    chatScrollEl: dropChatScroll,
    chatListEl: dropChatList,
    bottomAnchorEl: dropChatBottomAnchor,
    scrollDownBtn: dropScrollDownBtn,
    searchCountEl: dropSearchCount,
    getMyDeviceName: () => myDeviceName,
    overlays,
    onCancelUpload: cancelUploadJob,
    onRetryUpload: retryUploadJob
  });

  function toggleDropSearch(forceOpen) {
    if (!dropSearchBar) return;
    const willOpen = typeof forceOpen === 'boolean' ? forceOpen : dropSearchBar.hidden;
    dropSearchBar.hidden = !willOpen;
    dropSearchBtn?.classList.toggle('is-active', willOpen);
    if (willOpen) {
      dropSearchInput?.focus();
      dropSearchInput?.select();
    } else {
      if (dropSearchInput) dropSearchInput.value = '';
      renderer.setSearchQuery('');
      renderNow();
    }
  }

  dropSearchBtn?.addEventListener('click', () => { haptic?.(); toggleDropSearch(); });
  dropSearchCloseBtn?.addEventListener('click', () => toggleDropSearch(false));
  dropSearchInput?.addEventListener('input', () => {
    renderer.setSearchQuery(dropSearchInput.value);
    renderNow();
  });
  dropSearchInput?.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') { e.stopPropagation(); toggleDropSearch(false); }
  });
  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
      const panelDrop = document.getElementById('panel-drop');
      const wendyDlg = document.getElementById('wendyRoomDialog');
      if (panelDrop && !panelDrop.hidden && !wendyDlg?.open) {
        e.preventDefault();
        toggleDropSearch(true);
      }
    }
  });

  function renderNow() {
    clearTimeout(queuedRenderTimer);
    queuedRenderTimer = null;
    lastRenderAt = performance.now();
    updateHeader();
    renderer.render(serverItems, pendingJobs);
  }

  function updateProgressNow() {
    clearTimeout(queuedRenderTimer);
    queuedRenderTimer = null;
    lastRenderAt = performance.now();
    updateHeader();
    if (!renderer.updateUploadProgress(pendingJobs)) {
      renderer.render(serverItems, pendingJobs);
    }
  }

  function scheduleProgressRender() {
    const elapsed = performance.now() - lastRenderAt;
    if (elapsed >= 120) updateProgressNow();
    else if (!queuedRenderTimer) queuedRenderTimer = setTimeout(updateProgressNow, 120 - elapsed);
  }

  function updateHeader() {
    const nativeState = overlays.getNativeBridgeState();
    const isLocalHost = nativeState?.mode === 'hotspot' || nativeState?.activeKind === 'local';
    const peerLabel = isLocalHost ? 'LuminaDrop · Телефон' : (nativeState?.activeName || 'LuminaDrop');
    if (dropPeerName) dropPeerName.textContent = peerLabel;
    if (dropAvatarEl) dropAvatarEl.textContent = 'LD';
    if (!dropChatSub) return;

    const active = pendingJobs.filter((j) => j.status === 'uploading' || j.status === 'queued' || j.status === 'waiting_retry');
    if (active.length > 0) {
      const totalSpeed = active.reduce((acc, j) => acc + (j.speedBps || 0), 0);
      const speedText = totalSpeed >= 1024 * 1024
        ? `${(totalSpeed / (1024 * 1024)).toFixed(1)} МБ/с`
        : totalSpeed > 0 ? `${(totalSpeed / 1024).toFixed(0)} КБ/с` : '';
      dropChatSub.dataset.conn = 'connected';
      dropChatSub.textContent = `отправка (${active.length})${speedText ? ` · ${speedText}` : ''}`;
      return;
    }

    dropChatSub.dataset.conn = wsConnState;
    if (wsConnState === 'connected') {
      dropChatSub.textContent = nativeState?.badge ? `${nativeState.badge.toLowerCase()} · онлайн` : 'онлайн';
    } else if (wsConnState === 'disconnected') {
      dropChatSub.textContent = wsConnLabel || 'нет связи';
    } else {
      dropChatSub.textContent = 'подключение...';
    }
    if (folderPath) dropChatSub.title = folderPath;
  }

  async function postDropJson(url, body) {
    const res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Remote-Token': token },
      body: JSON.stringify(body)
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.json();
  }

  async function openQrModal({ mode = 'chat', fileId = '' } = {}) {
    if (!qrDialog) return;
    const isFileQr = Boolean(fileId);
    if (qrModeSeg) qrModeSeg.hidden = isFileQr || isChatOnly;
    if (qrTitle) qrTitle.textContent = isFileQr ? 'QR для скачивания файла' : 'Подключить устройство';
    if (qrDesc) {
      qrDesc.textContent = isFileQr
        ? 'Отсканируй камерой второго телефона или планшета, чтобы сразу скачать этот файл.'
        : (mode === 'full'
          ? 'Полный доступ ко всем вкладкам пульта ПК, тачпаду и переписке.'
          : 'Гостевой вход: открывается только эта переписка и обмен файлами (без пульта ПК).');
    }

    qrModeChat?.classList.toggle('is-active', mode === 'chat');
    qrModeChat?.setAttribute('aria-pressed', String(mode === 'chat'));
    qrModeFull?.classList.toggle('is-active', mode === 'full');
    qrModeFull?.setAttribute('aria-pressed', String(mode === 'full'));

    const params = new URLSearchParams({ token, mode });
    if (fileId) params.set('fileId', fileId);

    if (!qrDialog.open) qrDialog.showModal();
    if (qrUrl) qrUrl.value = 'Генерация...';

    try {
      const res = await fetch(`/api/drop/qr?${params.toString()}`, { cache: 'no-store' });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = await res.json();
      if (qrImg && data.qrDataUrl) qrImg.src = data.qrDataUrl;
      if (qrUrl && data.url) qrUrl.value = data.url;
    } catch {
      if (qrUrl) qrUrl.value = 'Не удалось сформировать QR';
    }
  }

  function mergeConfirmedItem(item) {
    if (!item || !item.id) return;
    if (!serverItems.some((x) => x.id === item.id)) serverItems = [item, ...serverItems];
  }

  function startNextUploads() {
    while (activeWorkerCount < MAX_CONCURRENT_UPLOADS) {
      const next = pendingJobs.find((j) => j.status === 'queued');
      if (!next) break;
      runUploadJob(next);
    }
  }

  function runUploadJob(job) {
    activeWorkerCount++;
    job.status = 'uploading';
    job.loaded = 0;
    job.speedBps = 0;

    let prevLoaded = 0;
    let prevTick = performance.now();

    const xhr = new XMLHttpRequest();
    job.xhr = xhr;
    xhr.open('POST', `/api/drop/upload?token=${encodeURIComponent(token)}`, true);
    xhr.setRequestHeader('X-Remote-Token', token);
    xhr.setRequestHeader('X-Filename', encodeURIComponent(job.file.name || 'file.bin'));
    xhr.setRequestHeader('X-Sender', encodeURIComponent(myDeviceName));
    if (job.batchId) xhr.setRequestHeader('X-Batch-Id', job.batchId);
    xhr.setRequestHeader('Content-Type', 'application/octet-stream');

    xhr.upload.addEventListener('progress', (ev) => {
      if (!ev.lengthComputable) return;
      const now = performance.now();
      const dt = (now - prevTick) / 1000;
      if (dt >= 0.18) {
        const instantSpeed = (ev.loaded - prevLoaded) / dt;
        job.speedBps = job.speedBps > 0 ? (job.speedBps * 0.55 + instantSpeed * 0.45) : instantSpeed;
        prevLoaded = ev.loaded;
        prevTick = now;
      }
      job.loaded = ev.loaded;
      job.total = ev.total || job.total;
      scheduleProgressRender();
    });

    const scheduleRetryOrFail = (reasonText, isTransient) => {
      activeWorkerCount = Math.max(0, activeWorkerCount - 1);
      job.xhr = null;
      job.speedBps = 0;
      if (!job.canceled && isTransient && (job.retryCount || 0) < 2) {
        job.retryCount = (job.retryCount || 0) + 1;
        job.status = 'waiting_retry';
        job.errorText = `Сбой сети · повтор ${job.retryCount}/2…`;
        renderNow();
        job.retryTimer = setTimeout(() => {
          job.retryTimer = null;
          if (job.canceled) return;
          job.status = 'queued';
          renderNow();
          startNextUploads();
        }, 1200 * job.retryCount);
        return;
      }
      job.status = 'error';
      job.errorText = reasonText;
      startNextUploads();
      renderNow();
    };

    const finishWorker = () => {
      activeWorkerCount = Math.max(0, activeWorkerCount - 1);
      job.xhr = null;
      startNextUploads();
    };

    xhr.addEventListener('load', () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        try {
          const parsed = JSON.parse(xhr.responseText || '{}');
          if (parsed?.item) mergeConfirmedItem(parsed.item);
        } catch {}
        pendingJobs = pendingJobs.filter((j) => j.queueId !== job.queueId);
        finishWorker();
        renderNow();
      } else {
        let reason = '';
        try { reason = JSON.parse(xhr.responseText || '{}')?.error || ''; } catch {}
        const msg = xhr.status === 413
          ? 'Файл превышает лимит сервера'
          : (reason ? `Ошибка: ${reason}` : `Ошибка HTTP ${xhr.status}`);
        const isTransient = xhr.status === 502 || xhr.status === 503 || xhr.status === 504;
        scheduleRetryOrFail(msg, isTransient);
      }
    });

    xhr.addEventListener('error', () => {
      scheduleRetryOrFail('Сбой сети при отправке', true);
    });

    xhr.addEventListener('abort', () => {
      pendingJobs = pendingJobs.filter((j) => j.queueId !== job.queueId);
      finishWorker();
      renderNow();
    });

    renderNow();
    xhr.send(job.file);
  }

  function enqueueFiles(fileList) {
    const files = Array.from(fileList || []).filter((f) => f && f.size >= 0);
    if (!files.length) return;
    const batchId = files.length > 1 ? `b_${Date.now().toString(36)}` : null;
    const baseMs = Date.now();
    files.forEach((file, idx) => {
      pendingJobs.push({
        queueId: `q_${baseMs}_${idx}_${Math.random().toString(36).slice(2, 6)}`,
        file, total: file.size || 0, loaded: 0, speedBps: 0, status: 'queued',
        retryCount: 0, retryTimer: null, canceled: false,
        createdUnixMs: baseMs + idx, batchId, xhr: null
      });
    });
    if (dropFileInput) dropFileInput.value = '';
    haptic?.();
    renderNow();
    startNextUploads();
  }

  function cancelUploadJob(queueId) {
    const job = pendingJobs.find((j) => j.queueId === queueId);
    if (!job) return;
    job.canceled = true;
    if (job.retryTimer) {
      clearTimeout(job.retryTimer);
      job.retryTimer = null;
    }
    if (job.xhr) { job.xhr.abort(); return; }
    pendingJobs = pendingJobs.filter((j) => j.queueId !== queueId);
    renderNow();
  }

  function retryUploadJob(queueId) {
    const job = pendingJobs.find((j) => j.queueId === queueId);
    if (!job || job.status !== 'error') return;
    job.canceled = false;
    job.retryCount = 0;
    job.status = 'queued';
    renderNow();
    startNextUploads();
  }

  async function copyToPhoneClipboard(text) {
    if (!text) return;
    const ok = await copyTextReliable(text);
    showToast(ok ? 'Скопировано' : 'Не удалось скопировать');
  }

  async function copyTextToPcClipboard(text) {
    if (!text) return;
    try { await postDropJson('/api/drop/clipboard', { text }); showToast('Отправлено в буфер ПК'); }
    catch { showToast('Ошибка буфера ПК'); }
  }

  async function copyItemToPcClipboard(itemId) {
    if (!itemId) return;
    try { await postDropJson('/api/drop/clipboard', { itemId }); showToast('Изображение в буфере ПК'); }
    catch { showToast('Ошибка буфера ПК'); }
  }

  async function openUrlOnPc(url) {
    if (!url) return;
    try { await postDropJson('/api/drop/open-url', { url }); showToast('Открыто на ПК'); }
    catch { showToast('Не удалось открыть на ПК'); }
  }

  async function deleteItem(id) {
    if (!id) return;
    try { await postDropJson('/api/drop/delete', { id }); }
    catch { showToast('Не удалось удалить'); }
  }

  function updateComposeControls() {
    if (!dropTextInput) return;
    dropTextInput.style.height = 'auto';
    dropTextInput.style.height = `${Math.min(120, Math.max(36, dropTextInput.scrollHeight))}px`;
    if (dropSendClipboardBtn) {
      const hasText = dropTextInput.value.trim().length > 0;
      dropSendClipboardBtn.hidden = isChatOnly || !hasText;
    }
  }

  async function submitTextMessage() {
    const text = (dropTextInput?.value || '').trim();
    if (!text) return;
    haptic?.();
    try {
      const res = await postDropJson('/api/drop/text', { text, sender: myDeviceName });
      dropTextInput.value = '';
      updateComposeControls();
      if (res?.item) { mergeConfirmedItem(res.item); renderNow(); }
    } catch { showToast('Не удалось отправить сообщение'); }
  }

  dropPickBtn?.addEventListener('click', () => { haptic?.(); dropFileInput?.click(); });
  dropFileInput?.addEventListener('change', () => { if (dropFileInput.files?.length) enqueueFiles(dropFileInput.files); });
  dropQrBtn?.addEventListener('click', () => {
    haptic?.();
    if (overlays.getNativeBridgeState()) {
      overlays.openConnections('share');
    } else {
      openQrModal({ mode: 'chat' });
    }
  });
  dropPeerBtn?.addEventListener('click', () => { haptic?.(); openDeviceDialog(); });

  qrModeChat?.addEventListener('click', () => openQrModal({ mode: 'chat' }));
  qrModeFull?.addEventListener('click', () => openQrModal({ mode: 'full' }));
  qrCopyBtn?.addEventListener('click', () => { if (qrUrl?.value) copyToPhoneClipboard(qrUrl.value); });

  deviceDialog?.addEventListener('click', (e) => {
    const preset = e.target.closest('[data-device-preset]')?.dataset.devicePreset;
    if (preset && deviceInput) deviceInput.value = preset;
  });

  deviceForm?.addEventListener('submit', (e) => {
    if (e.submitter?.value === 'cancel') return;
    saveDeviceName(deviceInput?.value || 'Телефон');
  });

  if (dropChatShell) {
    const isLuminaFileDrag = (e) => {
      const wendyDlg = document.getElementById('wendyRoomDialog');
      if (wendyDlg?.open) return false;
      const types = e.dataTransfer?.types;
      return Boolean(types && (Array.from(types).includes('Files') || types.contains?.('Files')));
    };
    let lastLuminaDragNotify = 0;
    dropChatShell.addEventListener('dragenter', (e) => {
      if (!isLuminaFileDrag(e)) return;
      e.preventDefault();
      dropChatShell.classList.add('is-dragover');
      const now = Date.now();
      if (now - lastLuminaDragNotify > 180) {
        lastLuminaDragNotify = now;
        try { window.chrome?.webview?.postMessage('lumina-drag-enter'); } catch {}
      }
    });
    dropChatShell.addEventListener('dragover', (e) => {
      if (!isLuminaFileDrag(e)) return;
      e.preventDefault();
      dropChatShell.classList.add('is-dragover');
    });
    dropChatShell.addEventListener('dragleave', () => dropChatShell.classList.remove('is-dragover'));
    dropChatShell.addEventListener('drop', (e) => {
      e.preventDefault();
      dropChatShell.classList.remove('is-dragover');
      if (e.dataTransfer?.files?.length) enqueueFiles(e.dataTransfer.files);
    });
  }

  dropTextInput?.addEventListener('input', updateComposeControls);
  dropTextInput?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
      const isCoarse = window.matchMedia?.('(pointer: coarse)')?.matches;
      if (!isCoarse || e.ctrlKey) { e.preventDefault(); submitTextMessage(); }
    }
  });
  dropTextInput?.addEventListener('paste', (e) => {
    const files = extractClipboardFiles(e.clipboardData);
    if (files.length > 0) {
      e.preventDefault();
      e.stopPropagation();
      enqueueFiles(files);
    }
  });

  document.addEventListener('paste', (e) => {
    const panelDrop = document.getElementById('panel-drop');
    const wendyDlg = document.getElementById('wendyRoomDialog');
    if (!panelDrop || panelDrop.hidden || wendyDlg?.open) return;
    if (e.target === dropTextInput) return;
    const files = extractClipboardFiles(e.clipboardData);
    if (files.length > 0) {
      e.preventDefault();
      enqueueFiles(files);
    }
  });

  dropTextForm?.addEventListener('submit', (e) => { e.preventDefault(); submitTextMessage(); });

  dropSendClipboardBtn?.addEventListener('click', async () => {
    const text = (dropTextInput?.value || '').trim();
    if (!text) return;
    await copyTextToPcClipboard(text);
  });

  window.addEventListener('lumina-native-update', () => {
    overlays.syncMenuState();
    updateHeader();
  });

  return {
    renderState: (state, pcName, chatOnlyFlag = false) => {
      if (pcName) computerName = pcName;
      isChatOnly = Boolean(chatOnlyFlag);
      if (state) {
        serverItems = Array.isArray(state.items) ? state.items : [];
        folderPath = state.dropFolderPath || folderPath;
      }
      updateComposeControls();
      renderNow();
    },
    setConnectionStatus: (state, label) => {
      wsConnState = state || 'connecting';
      wsConnLabel = (label || '').toLowerCase();
      updateHeader();
    },
    handleProgress: (prog) => {
      if (!prog || !dropChatSub) return;
      const hasLocalUploads = pendingJobs.some((j) => j.status === 'uploading' || j.status === 'queued' || j.status === 'waiting_retry');
      if (hasLocalUploads) return;
      const pct = Number(prog.percent || 0);
      if (pct >= 100) {
        updateHeader();
        return;
      }
      dropChatSub.dataset.conn = 'connected';
      dropChatSub.textContent = `${prog.fileName || 'загрузка'} · ${pct}%`;
    },
    onTabActivated: () => requestAnimationFrame(() => renderer.scrollToBottom(true))
  };
}
