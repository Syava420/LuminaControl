import { initializeApp } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-app.js';
import { getDatabase, ref, onValue, set, off } from 'https://www.gstatic.com/firebasejs/10.14.1/firebase-database.js';

const DB_URL = 'https://luminacontrol-find-default-rtdb.firebaseio.com';
const STORAGE_CODE_KEY = 'lumina_finder_access_code_v1';

const app = initializeApp({ databaseURL: DB_URL });
const db = getDatabase(app);

const el = (id) => document.getElementById(id);
const statusDot = el('statusDot');
const deviceSub = el('deviceSub');
const logoutBtn = el('logoutBtn');
const loginCard = el('loginCard');
const consoleView = el('consoleView');
const loginForm = el('loginForm');
const codeInput = el('codeInput');
const loginErr = el('loginErr');
const ringBadge = el('ringBadge');
const batteryPill = el('batteryPill');
const updatedPill = el('updatedPill');
const statusErr = el('statusErr');
const cmdToast = el('cmdToast');
const ringStartBtn = el('ringStartBtn');
const ringStopBtn = el('ringStopBtn');

let activeRoomRef = null;
let currentRoomKey = '';

async function computeRoomKey(accessCode) {
  const bytes = new TextEncoder().encode(`lumina-find:${accessCode.trim()}`);
  const hash = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hash))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('')
    .slice(0, 32);
}

function fmtTime(ms) {
  if (!ms) return '—';
  return new Date(ms).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

function disconnectRoom() {
  if (activeRoomRef) {
    off(activeRoomRef);
    activeRoomRef = null;
  }
  currentRoomKey = '';
  localStorage.removeItem(STORAGE_CODE_KEY);
  consoleView.hidden = true;
  loginCard.hidden = false;
  logoutBtn.hidden = true;
  statusDot.className = 'dot';
  deviceSub.textContent = 'Введите код доступа телефона';
}

function renderSnapshot(data) {
  const info = data?.info || {};
  const status = data?.status || {};
  const loc = data?.location || null;
  const photo = data?.photo || null;
  const audio = data?.audio || null;

  const devName = status.deviceName || info.deviceName || 'Телефон';
  deviceSub.textContent = info.online ? `${devName} · в сети` : devName;

  const ringing = Boolean(status.ringing);
  statusDot.className = ringing ? 'dot is-ringing' : (info.online ? 'dot is-online' : 'dot');
  ringBadge.textContent = ringing ? 'Сирена + вспышка активны!' : 'Готов к поиску';
  ringStartBtn.hidden = ringing;
  ringStopBtn.hidden = !ringing;

  const batt = status.batteryPct ?? loc?.batteryPct ?? -1;
  batteryPill.textContent = batt >= 0 ? `🔋 ${batt}%` : '🔋 —';
  updatedPill.textContent = fmtTime(status.updatedAtMs || info.updatedAtMs);

  const errText = status.lastError || '';
  statusErr.hidden = !errText;
  statusErr.textContent = errText;

  if (loc && loc.ok) {
    el('locEmpty').hidden = true;
    el('locBody').hidden = false;
    el('locMeta').textContent = `±${Math.round(loc.accuracyM || 0)} м · ${fmtTime(loc.timestampMs)}`;
    const lat = Number(loc.lat).toFixed(6);
    const lng = Number(loc.lng).toFixed(6);
    el('coordsText').textContent = `${lat}, ${lng}`;
    el('gmapsLink').href = `https://maps.google.com/?q=${lat},${lng}`;
    el('ymapsLink').href = `https://yandex.ru/maps/?pt=${lng},${lat}&z=17&l=map`;
    const d = 0.004;
    el('osmFrame').src = `https://www.openstreetmap.org/export/embed.html?bbox=${Number(lng)-d},${Number(lat)-d},${Number(lng)+d},${Number(lat)+d}&layer=mapnik&marker=${lat},${lng}`;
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
  }
  if (audio && audio.ok && audio.dataUrl) {
    hasMedia = true;
    el('audioWrap').hidden = false;
    el('audioTimeLabel').textContent = `Аудио ${audio.durationSec || 5} сек · ${fmtTime(audio.timestampMs)}`;
    const player = el('audioPlayer');
    if (player.src !== audio.dataUrl) player.src = audio.dataUrl;
  }
  el('mediaEmpty').hidden = hasMedia;
  if (hasMedia) {
    el('mediaMeta').textContent = fmtTime(Math.max(photo?.timestampMs || 0, audio?.timestampMs || 0));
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
  localStorage.setItem(STORAGE_CODE_KEY, code);
  currentRoomKey = await computeRoomKey(code);

  if (activeRoomRef) off(activeRoomRef);
  activeRoomRef = ref(db, `phones/${currentRoomKey}`);

  loginCard.hidden = true;
  consoleView.hidden = false;
  logoutBtn.hidden = false;
  cmdToast.textContent = 'Подключено к комнате устройства.';

  onValue(activeRoomRef, (snap) => {
    renderSnapshot(snap.val());
  }, (err) => {
    statusErr.hidden = false;
    statusErr.textContent = `Ошибка Firebase: ${err?.message || err}`;
  });
}

async function sendCommand(type, extra = {}) {
  if (!currentRoomKey) return;
  const cmdId = `web_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`;
  cmdToast.textContent = `Отправлена команда: ${type}...`;
  try {
    await set(ref(db, `phones/${currentRoomKey}/command`), {
      type,
      cmdId,
      createdAtMs: Date.now(),
      ...extra
    });
    cmdToast.textContent = `Команда «${type}» отправлена.`;
  } catch (err) {
    cmdToast.textContent = `Не удалось отправить: ${err?.message || err}`;
  }
}

loginForm.addEventListener('submit', (e) => {
  e.preventDefault();
  connectWithCode(codeInput.value);
});

logoutBtn.addEventListener('click', disconnectRoom);
ringStartBtn.addEventListener('click', () => sendCommand('ring_start'));
ringStopBtn.addEventListener('click', () => sendCommand('ring_stop'));
el('locateBtn').addEventListener('click', () => sendCommand('locate'));
el('photoBackBtn').addEventListener('click', () => sendCommand('photo_back'));
el('photoFrontBtn').addEventListener('click', () => sendCommand('photo_front'));
el('audioBtn').addEventListener('click', () => sendCommand('audio', { durationSec: 5 }));

// Auto-connect from URL hash `#k=...` or saved code.
const hashMatch = location.hash.match(/k=([^&]+)/);
const initialCode = hashMatch ? decodeURIComponent(hashMatch[1]) : (localStorage.getItem(STORAGE_CODE_KEY) || '');
if (initialCode.length >= 4) {
  connectWithCode(initialCode);
}
