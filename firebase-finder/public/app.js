import { initializeApp } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-app.js';
import { getDatabase, ref, onValue, set, off } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-database.js';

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
const clearReplyBtn = el('clearReplyBtn');

let activeRoomRef = null;
let currentRoomKey = '';
let currentCode = '';
let lastCoordsStr = '';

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
  if (statusGlyph) {
    statusGlyph.className = ringing ? 'locator-glyph is-ringing' : (info.online ? 'locator-glyph is-online' : 'locator-glyph');
  }
  ringBadge.textContent = ringing ? 'Сирена и вспышка активны' : (info.online ? 'В сети · готов к поиску' : 'Ожидание отклика устройства');
  ringStartBtn.classList.toggle('is-active', ringing);
  ringStopBtn.className = ringing ? 'btn btn-ok btn-lg' : 'btn btn-surface btn-lg';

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

  let hasMedia = false;
  if (photo && photo.ok && photo.dataUrl) {
    hasMedia = true;
    el('photoWrap').hidden = false;
    el('photoLabel').textContent = `Снимок (${photo.facing === 'front' ? 'передняя' : 'задняя'}) · ${fmtTime(photo.timestampMs)}`;
    el('photoPreview').src = photo.dataUrl;
    const pLink = el('photoDownloadLink');
    if (pLink) {
      pLink.href = photo.dataUrl;
      pLink.hidden = false;
    }
  }
  if (audio && audio.ok && audio.dataUrl) {
    hasMedia = true;
    el('audioWrap').hidden = false;
    el('audioTimeLabel').textContent = `Аудио ${audio.durationSec || 5} сек · ${fmtTime(audio.timestampMs)}`;
    const player = el('audioPlayer');
    if (player.src !== audio.dataUrl) player.src = audio.dataUrl;
    const aLink = el('audioDownloadLink');
    if (aLink) {
      aLink.href = audio.dataUrl;
      aLink.hidden = false;
    }
  }
  el('mediaEmpty').hidden = hasMedia;
  if (hasMedia) {
    el('mediaMeta').textContent = fmtTime(Math.max(photo?.timestampMs || 0, audio?.timestampMs || 0));
  }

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
  const hasReply = Boolean(reply && !reply.cleared && typeof reply.text === 'string' && reply.text.trim().length > 0);
  if (phoneReplyWrap) {
    phoneReplyWrap.hidden = !hasReply;
    if (hasReply) {
      phoneReplyText.textContent = reply.text.trim();
      phoneReplyMeta.textContent = `Ответ с телефона · ${fmtTime(reply.timestampMs)}`;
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
el('photoBackBtn').addEventListener('click', (e) => sendCommand('photo_back', {}, e.currentTarget));
el('photoFrontBtn').addEventListener('click', (e) => sendCommand('photo_front', {}, e.currentTarget));
el('audioBtn').addEventListener('click', (e) => sendCommand('audio', { durationSec: 5 }, e.currentTarget));

lockMsgSendBtn?.addEventListener('click', (e) => {
  const message = (lockMsgInput?.value || '').trim();
  const phone = (lockPhoneInput?.value || '').trim();
  if (!message) {
    setCmdStatus('Введите текст сообщения', 'err');
    lockMsgInput?.focus();
    return;
  }
  sendCommand('lock_message', { message, phone }, e.currentTarget);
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
