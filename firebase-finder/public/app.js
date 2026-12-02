import { initializeApp } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-app.js';
import { getDatabase, ref, onValue, set, remove, off } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-database.js';
import { saveMediaItems, listMediaItems, deleteMediaItem, clearRoomMedia } from './evidence-store.js';
import { fileToCompactDataUrl } from './image-utils.js';

const DB_URL = 'https://luminacontrol-find-default-rtdb.firebaseio.com';
const STORAGE_CODE_KEY = 'lumina_finder_access_code_v1';
const STORAGE_DEVICES_KEY = 'lumina_finder_devices_v1';

const app = initializeApp({ databaseURL: DB_URL });
const db = getDatabase(app);

const el = (id) => document.getElementById(id);
const statusGlyph = el('statusGlyph');
const switchDeviceBtn = el('switchDeviceBtn');
const loginCard = el('loginCard');
const consoleView = el('consoleView');
const loginForm = el('loginForm');
const codeInput = el('codeInput');
const toggleCodeVisBtn = el('toggleCodeVisBtn');
const cancelSwitchBtn = el('cancelSwitchBtn');
const loginErr = el('loginErr');
const savedDevicesWrap = el('savedDevicesWrap');
const savedDevicesList = el('savedDevicesList');

const deviceTitle = el('deviceTitle');
const ringBadge = el('ringBadge');
const batteryPill = el('batteryPill');
const updatedPill = el('updatedPill');
const statusErr = el('statusErr');
const cmdToast = el('cmdToast');
const ringStartBtn = el('ringStartBtn');
const ringStopBtn = el('ringStopBtn');
const lockMsgBadge = el('lockMsgBadge');
const lockMsgInput = el('lockMsgInput');
const lockPhoneInput = el('lockPhoneInput');
const lockMsgSendBtn = el('lockMsgSendBtn');
const lockMsgClearBtn = el('lockMsgClearBtn');
const phoneReplyWrap = el('phoneReplyWrap');
const phoneReplyMeta = el('phoneReplyMeta');
const phoneReplyText = el('phoneReplyText');
const phoneReplyImg = el('phoneReplyImg');
const clearReplyBtn = el('clearReplyBtn');
const lockPhotoBtn = el('lockPhotoBtn');
const lockPhotoInput = el('lockPhotoInput');
const lockPhotoPreviewWrap = el('lockPhotoPreviewWrap');
const lockPhotoPreview = el('lockPhotoPreview');
const lockPhotoClearBtn = el('lockPhotoClearBtn');
const wallpaperUploadBtn = el('wallpaperUploadBtn');
const wallpaperUploadInput = el('wallpaperUploadInput');
const audioDurationSelect = el('audioDurationSelect');
const audioBtn = el('audioBtn');
const audioStreamBtn = el('audioStreamBtn');
const autoCaptureBtn = el('autoCaptureBtn');
const autoCaptureTitle = el('autoCaptureTitle');
const stopAllBtn = el('stopAllBtn');
const opAudioPill = el('opAudioPill');
const opCameraPill = el('opCameraPill');
const opAutoPill = el('opAutoPill');
const opLockPill = el('opLockPill');
const permWarnNote = el('permWarnNote');
const evidenceFeed = el('evidenceFeed');
const clearArchiveBtn = el('clearArchiveBtn');

let activeRoomRef = null;
let currentRoomKey = '';
let currentCode = '';
let lastCoordsStr = '';
let isAudioRecording = false;
let isAudioStreaming = false;
let isAutoCaptureEnabled = false;
let pendingLockPhotoDataUrl = '';
const drainedCloudKeys = new Set();

async function computeRoomKey(accessCode) {
  const bytes = new TextEncoder().encode(`lumina-find:${accessCode.trim()}`);
  const hash = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hash))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('')
    .slice(0, 32);
}

function loadSavedDevices() {
  try {
    const raw = localStorage.getItem(STORAGE_DEVICES_KEY);
    const list = raw ? JSON.parse(raw) : [];
    return Array.isArray(list) ? list.filter((d) => d && typeof d.code === 'string' && d.code.length >= 4) : [];
  } catch {
    return [];
  }
}

function saveDeviceEntry(code, name) {
  const clean = (code || '').trim();
  if (clean.length < 4) return;
  const list = loadSavedDevices().filter((d) => d.code !== clean);
  list.unshift({ code: clean, name: (name || 'Привязанный телефон').trim(), lastUsedMs: Date.now() });
  try {
    localStorage.setItem(STORAGE_DEVICES_KEY, JSON.stringify(list.slice(0, 8)));
    localStorage.setItem(STORAGE_CODE_KEY, clean);
  } catch {}
  renderSavedDevices();
}

function removeSavedDevice(code) {
  const next = loadSavedDevices().filter((d) => d.code !== code);
  try {
    localStorage.setItem(STORAGE_DEVICES_KEY, JSON.stringify(next));
    if (localStorage.getItem(STORAGE_CODE_KEY) === code) {
      if (next.length > 0) localStorage.setItem(STORAGE_CODE_KEY, next[0].code);
      else localStorage.removeItem(STORAGE_CODE_KEY);
    }
  } catch {}
  renderSavedDevices();
}

function renderSavedDevices() {
  const list = loadSavedDevices();
  if (!savedDevicesWrap || !savedDevicesList) return;
  if (!list.length) {
    savedDevicesWrap.hidden = true;
    savedDevicesList.replaceChildren();
    return;
  }
  savedDevicesWrap.hidden = false;
  savedDevicesList.replaceChildren(...list.map((dev) => {
    const row = document.createElement('div');
    row.className = 'saved-item';

    const main = document.createElement('div');
    main.className = 'saved-item-main';
    const nm = document.createElement('div');
    nm.className = 'saved-item-name';
    nm.textContent = dev.name || 'Телефон';
    const cd = document.createElement('div');
    cd.className = 'saved-item-code';
    cd.textContent = `Код ••••${dev.code.slice(-2)}`;
    main.append(nm, cd);

    const btns = document.createElement('div');
    btns.className = 'saved-item-btns';

    const openBtn = document.createElement('button');
    openBtn.type = 'button';
    openBtn.className = 'btn btn-accent btn-sm';
    openBtn.textContent = 'Открыть';
    openBtn.addEventListener('click', () => connectWithCode(dev.code));

    const delBtn = document.createElement('button');
    delBtn.type = 'button';
    delBtn.className = 'btn btn-ghost btn-sm';
    delBtn.textContent = '✕';
    delBtn.setAttribute('aria-label', 'Удалить сохранённое устройство');
    delBtn.addEventListener('click', () => removeSavedDevice(dev.code));

    btns.append(openBtn, delBtn);
    row.append(main, btns);
    return row;
  }));
}

function setCmdStatus(text, tone = 'neutral') {
  cmdToast.textContent = text;
  cmdToast.dataset.tone = tone;
}

async function copyTextReliable(text) {
  if (navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {}
  }
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    ta.style.pointerEvents = 'none';
    document.body.appendChild(ta);
    ta.select();
    ta.setSelectionRange(0, text.length);
    const ok = document.execCommand('copy');
    ta.remove();
    return ok;
  } catch {
    return false;
  }
}

function fmtTime(ms) {
  if (!ms) return '—';
  return new Date(ms).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

function fmtDateTime(ms) {
  if (!ms) return '—';
  return new Date(ms).toLocaleString('ru-RU', {
    day: '2-digit',
    month: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit'
  });
}

function reasonLabel(reason) {
  const map = {
    siren: 'Сирена',
    volume: 'Громкость',
    screen: 'Экран',
    reply: 'Ответ',
    stream: 'Поток',
    wallpaper: 'Обои',
    manual: 'Вручную'
  };
  return map[reason] || 'Событие';
}

async function renderEvidenceFeed() {
  if (!currentRoomKey || !evidenceFeed) return;
  try {
    const items = await listMediaItems(currentRoomKey);
    const hasItems = items.length > 0;
    evidenceFeed.hidden = !hasItems;
    el('mediaEmpty').hidden = hasItems;
    if (clearArchiveBtn) clearArchiveBtn.hidden = !hasItems;
    el('mediaMeta').textContent = `${items.length} файл.`;

    if (!hasItems) {
      evidenceFeed.replaceChildren();
      return;
    }

    evidenceFeed.replaceChildren(...items.map((item) => {
      const card = document.createElement('div');
      card.className = 'evidence-item';

      const head = document.createElement('div');
      head.className = 'evidence-head';

      const title = document.createElement('span');
      title.className = 'evidence-title';
      const kindText = item.kind === 'audio'
        ? `Аудио ${item.durationSec || 15} сек`
        : (item.facing === 'front' ? 'Селфи' : 'Основная');
      title.textContent = `${kindText} · ${reasonLabel(item.reason)} · ${fmtDateTime(item.timestampMs)}`;

      const acts = document.createElement('div');
      acts.className = 'evidence-acts';

      const dl = document.createElement('a');
      dl.className = 'media-link';
      dl.href = item.dataUrl;
      dl.download = item.kind === 'audio'
        ? `lumina-audio-${item.timestampMs}.m4a`
        : `lumina-${item.facing || 'cam'}-${item.timestampMs}.jpg`;
      dl.textContent = 'Скачать';

      if (item.kind !== 'audio') {
        const wallBtn = document.createElement('button');
        wallBtn.type = 'button';
        wallBtn.className = 'btn btn-ghost btn-sm';
        wallBtn.textContent = 'На обои';
        wallBtn.addEventListener('click', () => {
          const banner = (lockMsgInput?.value || '').trim();
          sendCommand('wallpaper_set', { dataUrl: item.dataUrl, message: banner }, wallBtn);
        });
        acts.append(wallBtn);
      }

      const del = document.createElement('button');
      del.type = 'button';
      del.className = 'btn btn-ghost btn-sm';
      del.textContent = '✕';
      del.setAttribute('aria-label', 'Удалить файл из локального архива');
      del.addEventListener('click', async () => {
        await deleteMediaItem(item.uid);
        await renderEvidenceFeed();
      });

      acts.append(dl, del);
      head.append(title, acts);
      card.appendChild(head);

      if (item.kind === 'audio') {
        const player = document.createElement('audio');
        player.controls = true;
        player.className = 'audio-player';
        player.src = item.dataUrl;
        card.appendChild(player);
      } else {
        const img = document.createElement('img');
        img.className = 'evidence-img';
        img.loading = 'lazy';
        img.alt = `${kindText} (${reasonLabel(item.reason)})`;
        img.src = item.dataUrl;
        card.appendChild(img);
      }
      return card;
    }));
  } catch (err) {
    setCmdStatus(`Ошибка архива: ${err?.message || err}`, 'err');
  }
}

async function syncIncomingMedia(data) {
  if (!currentRoomKey) return;
  const toSave = [];
  const inbox = data?.inboxMedia;
  if (inbox && typeof inbox === 'object') {
    for (const [key, val] of Object.entries(inbox)) {
      if (!val || !val.dataUrl || drainedCloudKeys.has(`${currentRoomKey}:${key}`)) continue;
      toSave.push({
        id: val.id || key,
        firebaseKey: key,
        kind: val.kind || 'photo',
        facing: val.facing || '',
        reason: val.reason || 'manual',
        durationSec: val.durationSec || 0,
        dataUrl: val.dataUrl,
        timestampMs: val.timestampMs || Date.now()
      });
    }
  }

  // Legacy single photo/audio fallback when inboxMedia wasn't populated yet
  if (data?.photo?.ok && data.photo.dataUrl) {
    toSave.push({
      id: `photo_${data.photo.timestampMs || 0}_${data.photo.facing || ''}`,
      kind: 'photo',
      facing: data.photo.facing || 'back',
      reason: data.photo.reason || 'manual',
      dataUrl: data.photo.dataUrl,
      timestampMs: data.photo.timestampMs || Date.now()
    });
  }
  if (data?.audio?.ok && data.audio.dataUrl) {
    toSave.push({
      id: `audio_${data.audio.timestampMs || 0}`,
      kind: 'audio',
      durationSec: data.audio.durationSec || 15,
      reason: data.audio.reason || 'manual',
      dataUrl: data.audio.dataUrl,
      timestampMs: data.audio.timestampMs || Date.now()
    });
  }

  if (toSave.length > 0) {
    try {
      const savedKeys = await saveMediaItems(currentRoomKey, toSave);
      for (const fbKey of savedKeys) {
        drainedCloudKeys.add(`${currentRoomKey}:${fbKey}`);
        remove(ref(db, `phones/${currentRoomKey}/inboxMedia/${fbKey}`)).catch(() => {});
      }
    } catch {}
  }
  await renderEvidenceFeed();
}

function showPairingScreen(allowBack = false) {
  loginCard.hidden = false;
  consoleView.hidden = true;
  switchDeviceBtn.hidden = true;
  cancelSwitchBtn.hidden = !allowBack;
  renderSavedDevices();
}

function renderSnapshot(data) {
  const info = data?.info || {};
  const status = data?.status || {};
  const loc = data?.location || null;
  const photo = data?.photo || null;
  const audio = data?.audio || null;

  const devName = status.deviceName || info.deviceName || 'Телефон';
  if (currentCode) saveDeviceEntry(currentCode, devName);

  deviceTitle.textContent = devName;

  const ringing = Boolean(status.ringing);
  isAudioRecording = Boolean(status.audioRecording);
  isAudioStreaming = Boolean(status.audioStreaming);
  isAutoCaptureEnabled = Boolean(status.autoCaptureEnabled);
  const camBusy = Boolean(status.cameraBusy);
  const lockMsgActive = Boolean(status.lockMessageActive ?? data?.lockMessage?.active);

  if (statusGlyph) {
    statusGlyph.className = ringing ? 'locator-glyph is-ringing' : (info.online ? 'locator-glyph is-online' : 'locator-glyph');
  }
  const activeParts = [];
  if (ringing) activeParts.push('Сирена');
  if (isAudioRecording) activeParts.push(`Запись ${status.audioDurationSec || 30}с`);
  if (isAudioStreaming) activeParts.push(`Поток #${status.audioStreamChunks || 0}`);
  if (camBusy) activeParts.push('Камера');
  ringBadge.textContent = activeParts.length
    ? `Активно: ${activeParts.join(' · ')}`
    : (info.online ? 'В сети · готов к поиску' : 'Ожидание отклика устройства');

  ringStartBtn.classList.toggle('is-active', ringing);
  ringStopBtn.className = ringing ? 'btn btn-ok btn-lg' : 'btn btn-surface btn-lg';

  if (audioBtn) {
    audioBtn.textContent = isAudioRecording ? 'Стоп запись' : 'Записать звук';
    audioBtn.className = isAudioRecording ? 'btn btn-danger' : 'btn btn-surface';
    audioBtn.disabled = isAudioStreaming;
  }
  if (audioStreamBtn) {
    const chunkLabel = status.audioStreamChunks ? ` (#${status.audioStreamChunks})` : '';
    audioStreamBtn.textContent = isAudioStreaming ? `Стоп поток${chunkLabel}` : 'Поток 15с';
    audioStreamBtn.className = isAudioStreaming ? 'btn btn-danger' : 'btn btn-surface';
    audioStreamBtn.disabled = isAudioRecording;
  }
  if (autoCaptureBtn && autoCaptureTitle) {
    autoCaptureBtn.setAttribute('aria-pressed', isAutoCaptureEnabled ? 'true' : 'false');
    autoCaptureBtn.className = isAutoCaptureEnabled
      ? 'btn btn-tile-primary auto-capture-toggle'
      : 'btn btn-surface auto-capture-toggle';
    autoCaptureTitle.textContent = isAutoCaptureEnabled
      ? 'Авто-фото по кнопкам: ВКЛ'
      : 'Авто-фото по кнопкам: ВЫКЛ';
  }
  if (stopAllBtn) {
    const anyActive = ringing || isAudioRecording || isAudioStreaming || isAutoCaptureEnabled || lockMsgActive;
    stopAllBtn.disabled = !anyActive;
  }

  if (opAudioPill) {
    if (isAudioStreaming) {
      opAudioPill.textContent = `Поток аудио · #${status.audioStreamChunks || 0}`;
      opAudioPill.dataset.state = 'active';
    } else if (isAudioRecording) {
      opAudioPill.textContent = `Запись звука · ${status.audioDurationSec || 30}с`;
      opAudioPill.dataset.state = 'active';
    } else {
      opAudioPill.textContent = 'Аудио: выкл';
      opAudioPill.dataset.state = 'idle';
    }
  }
  if (opCameraPill) {
    opCameraPill.textContent = camBusy ? 'Камера: снимает' : 'Камера: готова';
    opCameraPill.dataset.state = camBusy ? 'active' : 'idle';
  }
  if (opAutoPill) {
    opAutoPill.textContent = isAutoCaptureEnabled ? 'Авто-фото: ВКЛ' : 'Авто-фото: выкл';
    opAutoPill.dataset.state = isAutoCaptureEnabled ? 'warn' : 'idle';
  }
  if (opLockPill) {
    opLockPill.textContent = lockMsgActive ? 'Экран: показан' : 'Экран: скрыт';
    opLockPill.dataset.state = lockMsgActive ? 'ok' : 'idle';
  }
  if (permWarnNote) {
    const missingOverlay = status.overlayPermitted === false;
    permWarnNote.hidden = !missingOverlay;
    if (missingOverlay) {
      permWarnNote.textContent = 'На телефоне не выдано «Поверх других окон» — откройте LuminaMobile → Настройки → Разрешить поверх окон.';
    }
  }

  const batt = status.batteryPct ?? loc?.batteryPct ?? -1;
  batteryPill.textContent = batt >= 0 ? `${batt}%` : '—%';
  updatedPill.textContent = fmtTime(status.updatedAtMs || info.updatedAtMs);

  const errText = status.lastError || '';
  statusErr.hidden = !errText;
  statusErr.textContent = errText;

  if (loc && loc.ok) {
    el('locEmpty').hidden = true;
    el('locBody').hidden = false;
    const provPart = loc.provider ? ` · ${loc.provider}` : '';
    el('locMeta').textContent = `±${Math.round(loc.accuracyM || 0)} м${provPart} · ${fmtTime(loc.timestampMs)}`;
    const lat = Number(loc.lat).toFixed(6);
    const lng = Number(loc.lng).toFixed(6);
    lastCoordsStr = `${lat}, ${lng}`;
    el('coordsText').textContent = lastCoordsStr;
    el('gmapsLink').href = `https://maps.google.com/?q=${lat},${lng}`;
    el('ymapsLink').href = `https://yandex.ru/maps/?pt=${lng},${lat}&z=17&l=map`;
    const d = 0.004;
    const nextMapUrl = `https://www.openstreetmap.org/export/embed.html?bbox=${Number(lng)-d},${Number(lat)-d},${Number(lng)+d},${Number(lat)+d}&layer=mapnik&marker=${lat},${lng}`;
    if (el('osmFrame').src !== nextMapUrl) {
      el('osmFrame').src = nextMapUrl;
    }
  } else if (loc && loc.error) {
    el('locMeta').textContent = fmtTime(loc.timestampMs);
    el('locEmpty').hidden = false;
    el('locEmpty').textContent = loc.error;
    el('locBody').hidden = true;
  }

  syncIncomingMedia(data);

  const lockMsg = data?.lockMessage || null;
  const lockActive = Boolean(lockMsg?.active);
  if (lockMsgBadge) {
    lockMsgBadge.textContent = lockActive ? 'На экране' : 'Скрыто';
    lockMsgBadge.dataset.active = lockActive ? 'true' : 'false';
  }
  if (lockMsgClearBtn) {
    lockMsgClearBtn.className = lockActive ? 'btn btn-ok' : 'btn btn-surface';
  }

  const reply = data?.reply || null;
  const replyTextStr = typeof reply?.text === 'string' ? reply.text.trim() : '';
  const replyImgStr = typeof reply?.imageDataUrl === 'string' ? reply.imageDataUrl.trim() : '';
  const hasReply = Boolean(reply && !reply.cleared && (replyTextStr.length > 0 || replyImgStr.length > 0));
  if (phoneReplyWrap) {
    phoneReplyWrap.hidden = !hasReply;
    if (hasReply) {
      phoneReplyText.textContent = replyTextStr || 'Фото с телефона';
      phoneReplyMeta.textContent = `Ответ с телефона · ${fmtTime(reply.timestampMs)}`;
      if (phoneReplyImg) {
        if (replyImgStr) {
          phoneReplyImg.src = replyImgStr;
          phoneReplyImg.hidden = false;
        } else {
          phoneReplyImg.hidden = true;
          phoneReplyImg.removeAttribute('src');
        }
      }
    }
  }
}

async function connectWithCode(rawCode) {
  const code = (rawCode || '').trim();
  if (code.length < 4) {
    loginErr.hidden = false;
    loginErr.textContent = 'Код должен быть не короче 4 символов.';
    return;
  }
  loginErr.hidden = true;
  currentCode = code;
  saveDeviceEntry(code, 'Телефон');
  currentRoomKey = await computeRoomKey(code);

  if (activeRoomRef) off(activeRoomRef);
  activeRoomRef = ref(db, `phones/${currentRoomKey}`);

  loginCard.hidden = true;
  consoleView.hidden = false;
  switchDeviceBtn.hidden = false;
  setCmdStatus('Готово', 'neutral');
  renderEvidenceFeed();

  onValue(activeRoomRef, (snap) => {
    renderSnapshot(snap.val());
  }, (err) => {
    statusErr.hidden = false;
    statusErr.textContent = `Ошибка Firebase: ${err?.message || err}`;
  });
}

async function sendCommand(type, extra = {}, triggerBtn = null) {
  if (!currentRoomKey) return;
  const cmdId = `web_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`;
  setCmdStatus('Отправка…', 'neutral');
  if (triggerBtn) triggerBtn.disabled = true;
  try {
    await set(ref(db, `phones/${currentRoomKey}/command`), {
      type,
      cmdId,
      createdAtMs: Date.now(),
      ...extra
    });
    setCmdStatus('Команда отправлена', 'ok');
  } catch (err) {
    setCmdStatus(`Ошибка: ${err?.message || err}`, 'err');
  } finally {
    if (triggerBtn) triggerBtn.disabled = false;
  }
}

toggleCodeVisBtn?.addEventListener('click', () => {
  const isPass = codeInput.type === 'password';
  codeInput.type = isPass ? 'text' : 'password';
  toggleCodeVisBtn.textContent = isPass ? 'Скрыть' : 'Показать';
});

loginForm.addEventListener('submit', (e) => {
  e.preventDefault();
  connectWithCode(codeInput.value);
});

switchDeviceBtn.addEventListener('click', () => {
  showPairingScreen(Boolean(currentRoomKey));
});

cancelSwitchBtn.addEventListener('click', () => {
  if (currentRoomKey) {
    loginCard.hidden = true;
    consoleView.hidden = false;
    switchDeviceBtn.hidden = false;
  }
});

el('copyCoordsBtn')?.addEventListener('click', async () => {
  if (!lastCoordsStr) return;
  const ok = await copyTextReliable(lastCoordsStr);
  setCmdStatus(ok ? 'Координаты скопированы' : 'Не удалось скопировать', ok ? 'ok' : 'err');
});

ringStartBtn.addEventListener('click', () => {
  ringStopBtn.className = 'btn btn-ok btn-lg';
  ringBadge.textContent = 'Сирена и вспышка активны';
  sendCommand('ring_start', {}, ringStartBtn);
});
ringStopBtn.addEventListener('click', () => {
  ringStopBtn.className = 'btn btn-surface btn-lg';
  sendCommand('ring_stop', {}, ringStopBtn);
});
el('locateBtn').addEventListener('click', (e) => sendCommand('locate', {}, e.currentTarget));
el('burstDualBtn')?.addEventListener('click', (e) => sendCommand('burst_dual', {}, e.currentTarget));
el('photoBackBtn').addEventListener('click', (e) => sendCommand('photo_back', {}, e.currentTarget));
el('photoFrontBtn').addEventListener('click', (e) => sendCommand('photo_front', {}, e.currentTarget));
el('audioBtn').addEventListener('click', (e) => {
  if (isAudioRecording) {
    sendCommand('audio_stop', {}, e.currentTarget);
    return;
  }
  const sec = Number(audioDurationSelect?.value) || 30;
  sendCommand('audio', { durationSec: sec }, e.currentTarget);
});
audioStreamBtn?.addEventListener('click', (e) => {
  const cmd = isAudioStreaming ? 'audio_stream_stop' : 'audio_stream_start';
  sendCommand(cmd, { durationSec: 15 }, e.currentTarget);
});
autoCaptureBtn?.addEventListener('click', (e) => {
  const cmd = isAutoCaptureEnabled ? 'auto_capture_off' : 'auto_capture_on';
  sendCommand(cmd, {}, e.currentTarget);
});
stopAllBtn?.addEventListener('click', (e) => {
  sendCommand('stop_all', {}, e.currentTarget);
});
el('wallpaperSelfieBtn')?.addEventListener('click', (e) => {
  const message = (lockMsgInput?.value || '').trim();
  sendCommand('wallpaper_selfie', { message }, e.currentTarget);
});
wallpaperUploadBtn?.addEventListener('click', () => wallpaperUploadInput?.click());
wallpaperUploadInput?.addEventListener('change', async (e) => {
  const file = e.target.files?.[0];
  e.target.value = '';
  if (!file) return;
  try {
    setCmdStatus('Подготовка обоев…', 'neutral');
    const dataUrl = await fileToCompactDataUrl(file, 1080, 0.76);
    const message = (lockMsgInput?.value || '').trim();
    await sendCommand('wallpaper_set', { dataUrl, message }, wallpaperUploadBtn);
  } catch (err) {
    setCmdStatus(err?.message || 'Ошибка файла', 'err');
  }
});

lockPhotoBtn?.addEventListener('click', () => lockPhotoInput?.click());
lockPhotoInput?.addEventListener('change', async (e) => {
  const file = e.target.files?.[0];
  e.target.value = '';
  if (!file) return;
  try {
    pendingLockPhotoDataUrl = await fileToCompactDataUrl(file, 960, 0.72);
    if (lockPhotoPreview && lockPhotoPreviewWrap) {
      lockPhotoPreview.src = pendingLockPhotoDataUrl;
      lockPhotoPreviewWrap.hidden = false;
    }
  } catch (err) {
    setCmdStatus(err?.message || 'Ошибка фото', 'err');
  }
});
lockPhotoClearBtn?.addEventListener('click', () => {
  pendingLockPhotoDataUrl = '';
  if (lockPhotoPreviewWrap) lockPhotoPreviewWrap.hidden = true;
  if (lockPhotoPreview) lockPhotoPreview.removeAttribute('src');
});

clearArchiveBtn?.addEventListener('click', async () => {
  if (!currentRoomKey) return;
  await clearRoomMedia(currentRoomKey);
  drainedCloudKeys.clear();
  remove(ref(db, `phones/${currentRoomKey}/inboxMedia`)).catch(() => {});
  sendCommand('gallery_clear', {});
  await renderEvidenceFeed();
  setCmdStatus('Локальный архив очищен', 'ok');
});

lockMsgSendBtn?.addEventListener('click', (e) => {
  const message = (lockMsgInput?.value || '').trim();
  const phone = (lockPhoneInput?.value || '').trim();
  if (!message && !pendingLockPhotoDataUrl) {
    setCmdStatus('Введите текст или прикрепите фото', 'err');
    lockMsgInput?.focus();
    return;
  }
  sendCommand('lock_message', {
    message: message || 'Сообщение от владельца',
    phone,
    dataUrl: pendingLockPhotoDataUrl
  }, e.currentTarget);
});

lockMsgClearBtn?.addEventListener('click', (e) => {
  sendCommand('lock_message_clear', {}, e.currentTarget);
});

clearReplyBtn?.addEventListener('click', (e) => {
  sendCommand('reply_clear', {}, e.currentTarget);
});

// Auto-connect from URL hash `#k=...` or saved device without prompting again.
const hashMatch = location.hash.match(/k=([^&]+)/);
const savedList = loadSavedDevices();
const initialCode = hashMatch
  ? decodeURIComponent(hashMatch[1])
  : (localStorage.getItem(STORAGE_CODE_KEY) || savedList[0]?.code || '');

if (initialCode.length >= 4) {
  connectWithCode(initialCode);
} else {
  showPairingScreen(false);
}
