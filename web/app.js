import { initSettings, attachDialogLightDismissFallback } from './settings.js';
import { initAdbControl } from './adb.js';
import { initFullscreen } from './fullscreen.js';
import { initAxiomPad } from './axiom-pad.js';
import { initSites } from './sites.js';
import { initTouchpad } from './touchpad.js';
import { initKeyboard } from './keyboard.js';
import { initDevices } from './devices.js';
import { initDisplayControls } from './display.js';
import { initRgbRemote } from './rgb.js';
import { initScreenView } from './screen.js';
import { initDrop } from './drop.js';

const urlParams = new URLSearchParams(location.search);
const urlToken = urlParams.get('token');
if (urlToken) {
  localStorage.setItem('lumina_token', urlToken);
}
const token = urlToken || localStorage.getItem('lumina_token') || '';
const manifestLink = document.getElementById('manifestLink');
if (manifestLink && token && !manifestLink.getAttribute('href')?.includes('token=')) {
  manifestLink.href = `/manifest.webmanifest?token=${encodeURIComponent(token)}`;
}

const pcNameEl = document.getElementById('pcName');
const fullscreenBtn = document.getElementById('fullscreenBtn');
const fullscreenIconEnter = document.getElementById('fullscreenIconEnter');
const fullscreenIconExit = document.getElementById('fullscreenIconExit');
const statusBtn = document.getElementById('statusBtn');
const statusLabel = document.getElementById('statusLabel');
const volumeSlider = document.getElementById('volumeSlider');
const volumeValueEl = document.getElementById('volumeValue');
const muteBtn = document.getElementById('muteBtn');
const muteIconOn = document.getElementById('muteIconOn');
const muteIconOff = document.getElementById('muteIconOff');
const seekBackLabel = document.getElementById('seekBackLabel');
const seekFwdLabel = document.getElementById('seekFwdLabel');
const skipIntroBtn = document.getElementById('skipIntroBtn');
const skipIntroLabel = document.getElementById('skipIntroLabel');
const toastEl = document.getElementById('toast');
const blockedToast = document.getElementById('blockedToast');
const blockedToastText = document.getElementById('blockedToastText');
const blockedRestartAdminBtn = document.getElementById('blockedRestartAdminBtn');
const blockedToastClose = document.getElementById('blockedToastClose');
const confirmDialog = document.getElementById('confirmDialog');
const confirmTitle = document.getElementById('confirmTitle');
const confirmDesc = document.getElementById('confirmDesc');
const confirmOkBtn = document.getElementById('confirmOkBtn');
const timerBanner = document.getElementById('timerActiveBanner');
const timerCountdownText = document.getElementById('timerCountdownText');
const cancelTimerBtn = document.getElementById('cancelTimerBtn');

let ws = null;
let reconnectTimer = null;
let reconnectDelay = 500;
let heartbeatTimer = null;
let pongTimeout = null;
let wsConnectTimeout = null;
let wsConnectStartedAt = 0;
let lastInboundAt = 0;
let lastConnectionState = 'connecting';
let lastConnectionLabel = 'подключение...';
let toastTimer = null;
let blockedTimer = null;
let blockedPriorFocus = null;
let pendingPowerAction = null;
let pendingConfirmCallback = null;
let selectedTimerMode = 'sleep';
let currentMuted = false;
let isDraggingVolume = false;

let touchpadApi = null;
let devicesApi = null;
let displayApi = null;
let rgbApi = null;
let screenApi = null;
let keyboardApi = null;
let axiomApi = null;
let sitesApi = null;
let settingsApi = null;
let adbApi = null;
let dropApi = null;

function syncSliderVisual(slider, customText) {
  if (!slider) return;
  slider.style.setProperty('--attr-min', slider.min || '0');
  slider.style.setProperty('--attr-max', slider.max || '100');
  slider.style.setProperty('--control-value', slider.value);
  slider.setAttribute('aria-valuetext', customText || `${slider.value}%`);
}

function showToast(msg) {
  toastEl.textContent = msg;
  toastEl.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => {
    toastEl.hidden = true;
  }, 2000);
}

const supportsPopover = Object.hasOwn(HTMLElement.prototype, 'popover');

function hideBlockedNotice(restoreFocus = false) {
  if (!blockedToast) return;
  clearTimeout(blockedTimer);
  blockedTimer = null;
  const focusInside = blockedToast.contains(document.activeElement);
  if (supportsPopover && typeof blockedToast.hidePopover === 'function') {
    try { blockedToast.hidePopover(); } catch {}
  } else {
    blockedToast.classList.remove('is-open');
  }
  if (restoreFocus && focusInside && blockedPriorFocus && document.contains(blockedPriorFocus)) {
    try { blockedPriorFocus.focus(); } catch {}
  }
  blockedPriorFocus = null;
}

function scheduleBlockedAutoHide() {
  clearTimeout(blockedTimer);
  blockedTimer = setTimeout(() => {
    if (blockedToast && !blockedToast.contains(document.activeElement)) {
      hideBlockedNotice(false);
    }
  }, 6500);
}

function showBlockedNotice(msg) {
  if (!blockedToast || document.querySelector('dialog[open]') || !document.getElementById('screenDialog')?.hidden) return;
  blockedToastText.textContent =
    msg || 'Окно защищено Windows (UAC или права администратора) — нажмите на обычное окно или запустите LuminaControl от админа';
  if (!blockedToast.matches(':popover-open') && !blockedToast.classList.contains('is-open')) {
    blockedPriorFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  }
  if (supportsPopover && typeof blockedToast.showPopover === 'function') {
    try { blockedToast.showPopover(); } catch {}
  } else {
    blockedToast.classList.add('is-open');
  }
  scheduleBlockedAutoHide();
}

blockedToast?.addEventListener('focusin', () => clearTimeout(blockedTimer));
blockedToast?.addEventListener('focusout', () => {
  queueMicrotask(() => {
    if (blockedToast && !blockedToast.contains(document.activeElement)) {
      scheduleBlockedAutoHide();
    }
  });
});
blockedToastClose?.addEventListener('click', () => hideBlockedNotice(true));
blockedRestartAdminBtn?.addEventListener('click', () => {
  haptic();
  hideBlockedNotice(true);
  requestAppRestart(true);
});

function haptic() {
  if (navigator.vibrate) {
    navigator.vibrate(12);
  }
}

function setStatus(state, label) {
  lastConnectionState = state;
  lastConnectionLabel = label;
  statusBtn.dataset.state = state;
  statusLabel.textContent = label;
  dropApi?.setConnectionStatus?.(state, label);
}

async function apiPost(path, payload) {
  const res = await fetch(path, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'X-Remote-Token': token
    },
    body: JSON.stringify(payload)
  });
  if (res.status === 401) {
    location.reload();
    throw new Error('Unauthorized');
  }
  return res.json();
}

function isSocketFresh() {
  return ws && ws.readyState === WebSocket.OPEN && (Date.now() - lastInboundAt < 6500);
}

function sendWs(payload) {
  if (ws && ws.readyState === WebSocket.OPEN) {
    try {
      ws.send(JSON.stringify(payload));
      return true;
    } catch {
      return false;
    }
  }
  return false;
}

async function sendReliable(wsPayload, httpPath, httpPayload) {
  if (isSocketFresh() && sendWs(wsPayload)) {
    return;
  }
  ensureAlive();
  const res = await apiPost(httpPath, httpPayload);
  if (res?.blocked) {
    showBlockedNotice();
  }
  return res;
}

function forceReconnect() {
  clearInterval(heartbeatTimer);
  clearTimeout(pongTimeout);
  clearTimeout(wsConnectTimeout);
  clearTimeout(reconnectTimer);
  heartbeatTimer = null;
  pongTimeout = null;
  wsConnectTimeout = null;
  wsConnectStartedAt = 0;

  touchpadApi?.releaseHeldMouse();

  if (ws) {
    const stale = ws;
    ws = null;
    try { stale.close(); } catch {}
  }

  setStatus('connecting', 'Переподключение...');
  scheduleReconnect(100);
}

function scheduleReconnect(delayMs) {
  clearTimeout(reconnectTimer);
  reconnectTimer = setTimeout(() => {
    connectWebSocket();
  }, delayMs);
}

function startHeartbeat() {
  clearInterval(heartbeatTimer);
  clearTimeout(pongTimeout);

  heartbeatTimer = setInterval(() => {
    if (document.visibilityState !== 'visible') return;
    if (!ws || ws.readyState !== WebSocket.OPEN) return;

    if (!sendWs({ type: 'ping', ts: Date.now() })) {
      forceReconnect();
      return;
    }

    clearTimeout(pongTimeout);
    pongTimeout = setTimeout(() => {
      if (Date.now() - lastInboundAt > 2400) {
        forceReconnect();
      }
    }, 2500);
  }, 3000);
}

function ensureAlive() {
  if (document.visibilityState === 'hidden') return;
  if (!ws || ws.readyState === WebSocket.CLOSED || ws.readyState === WebSocket.CLOSING) {
    reconnectDelay = 500;
    connectWebSocket();
    return;
  }

  if (ws.readyState === WebSocket.CONNECTING) {
    if (Date.now() - wsConnectStartedAt < 3800) return;
    forceReconnect();
    return;
  }

  if (Date.now() - lastInboundAt > 3500) {
    sendWs({ type: 'ping', ts: Date.now() });
    clearTimeout(pongTimeout);
    pongTimeout = setTimeout(() => {
      if (Date.now() - lastInboundAt > 3500) {
        forceReconnect();
      }
    }, 900);
  }
}

function connectWebSocket() {
  clearTimeout(reconnectTimer);
  if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
    return;
  }

  setStatus('connecting', 'Подключение...');
  const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
  const wsUrl = `${proto}//${location.host}/ws?token=${encodeURIComponent(token)}`;
  const socket = new WebSocket(wsUrl);
  socket.binaryType = 'arraybuffer';
  ws = socket;
  wsConnectStartedAt = Date.now();
  clearTimeout(wsConnectTimeout);
  wsConnectTimeout = setTimeout(() => {
    if (ws === socket && socket.readyState === WebSocket.CONNECTING) {
      forceReconnect();
    }
  }, 3800);

  socket.addEventListener('open', () => {
    if (ws !== socket) return;
    clearTimeout(wsConnectTimeout);
    wsConnectTimeout = null;
    wsConnectStartedAt = 0;
    lastInboundAt = Date.now();
    reconnectDelay = 500;
    setStatus('connected', 'Подключено');
    startHeartbeat();
    screenApi?.onSocketConnected();
    try {
      if (window.LuminaFinder?.getStateJson) {
        const fst = JSON.parse(window.LuminaFinder.getStateJson() || '{}');
        if (fst.roomKey) {
          sendWs({
            type: 'finder_register',
            roomKey: fst.roomKey,
            accessCode: fst.accessCode || '',
            finderUrl: fst.finderUrl || ''
          });
        }
      }
    } catch {}
  });

  socket.addEventListener('message', (ev) => {
    if (ws !== socket) return;
    lastInboundAt = Date.now();
    clearTimeout(pongTimeout);
    if (ev.data instanceof ArrayBuffer) {
      screenApi?.handleBinaryFrame(ev.data);
      return;
    }
    try {
      const msg = JSON.parse(ev.data);
      if (msg.type === 'state') applyFullState(msg.data);
      else if (msg.type === 'audio') renderAudio(msg.data);
      else if (msg.type === 'timer') renderTimer(msg.data);
      else if (msg.type === 'night') displayApi?.renderNight(msg.data);
      else if (msg.type === 'rgb') rgbApi?.renderRgbState(msg.data);
      else if (msg.type === 'power_profile') displayApi?.renderPowerProfile(msg.data?.profile);
      else if (msg.type === 'screen_displays') screenApi?.setDisplays(msg.data);
      else if (msg.type === 'screen_error') screenApi?.handleScreenError(msg.data?.message);
      else if (msg.type === 'axiom_state') axiomApi?.renderState(msg.data);
      else if (msg.type === 'axiom_ack') axiomApi?.handleAck(msg.data);
      else if (msg.type === 'drop') dropApi?.renderState(msg.data);
      else if (msg.type === 'drop_progress') dropApi?.handleProgress(msg.data);
      else if (msg.type === 'adb') adbApi?.render(msg.data);
      else if (msg.type === 'wendy_update') window.dispatchEvent(new CustomEvent('wendy-server-update', { detail: msg.data }));
      else if (msg.type === 'text_focus') keyboardApi?.handleTextFocus?.(msg.data);
      else if (msg.type === 'find_phone') {
        const execExtras = window.LuminaFinder?.executeCommandWithExtras;
        if (typeof execExtras === 'function') {
          execExtras.call(
            window.LuminaFinder,
            msg.data?.cmd || '',
            msg.data?.cmdId || '',
            Number(msg.data?.durationSec) || 5,
            msg.data?.message || '',
            msg.data?.phone || ''
          );
        } else {
          window.LuminaFinder?.executeCommand?.(
            msg.data?.cmd || '',
            msg.data?.cmdId || '',
            Number(msg.data?.durationSec) || 5
          );
        }
      }
      else if (msg.type === 'clipboard_sync') {
        const clipText = msg.data?.text;
        if (typeof clipText === 'string' && clipText.length > 0) {
          window.LuminaNative?.setClipboardText?.(clipText);
        }
      }
      else if (msg.type === 'input_blocked') showBlockedNotice(msg.data?.message);
    } catch {}
  });

  socket.addEventListener('close', (ev) => {
    if (ws !== socket) return;
    ws = null;
    clearInterval(heartbeatTimer);
    clearTimeout(pongTimeout);
    touchpadApi?.releaseHeldMouse();
    setStatus('disconnected', 'Нет связи');
    if (ev.code === 1000 && ev.reason === 'Token rotated') {
      showToast('Токен обновлён на ПК');
      return;
    }
    const nextDelay = reconnectDelay;
    reconnectDelay = Math.min(2000, reconnectDelay * 2);
    scheduleReconnect(nextDelay);
  });

  socket.addEventListener('error', () => {
    if (ws !== socket) return;
    setStatus('disconnected', 'Ошибка связи');
  });
}

async function refreshHttpState() {
  try {
    const res = await fetch(`/api/state?token=${encodeURIComponent(token)}`, { cache: 'no-store' });
    if (res.status === 401) {
      location.reload();
      return;
    }
    const data = await res.json();
    lastInboundAt = Date.now();
    applyFullState(data);
  } catch {}
}

function formatVolumeBadge(volume, muted) {
  return muted ? `${volume}% · Mute` : `${volume}%`;
}

function renderAudio(audio) {
  if (!audio) return;
  currentMuted = Boolean(audio.muted);
  muteBtn.setAttribute('aria-pressed', String(currentMuted));
  muteBtn.setAttribute('aria-label', currentMuted ? 'Включить звук' : 'Выключить звук');
  muteIconOn.toggleAttribute('hidden', currentMuted);
  muteIconOff.toggleAttribute('hidden', !currentMuted);
  volumeSlider.dataset.muted = currentMuted ? 'true' : 'false';
  volumeValueEl.dataset.muted = currentMuted ? 'true' : 'false';

  if (audio.deviceName) {
    devicesApi?.setAudioDeviceLabel(audio.deviceName);
  }

  if (!isDraggingVolume) {
    volumeSlider.value = String(audio.volume ?? 50);
  }
  syncSliderVisual(
    volumeSlider,
    currentMuted ? `${volumeSlider.value}%, звук выключен` : `${volumeSlider.value}%`
  );
  volumeValueEl.textContent = formatVolumeBadge(volumeSlider.value, currentMuted);
}

function renderTimer(timer) {
  if (!timer || !timer.active) {
    timerBanner.hidden = true;
    return;
  }

  const total = Math.max(0, Number(timer.remainingSeconds || 0));
  const mins = Math.floor(total / 60);
  const secs = total % 60;
  const mmss = `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
  const verb = timer.action === 'shutdown' ? 'выключится' : 'уснёт';
  timerCountdownText.textContent = `ПК ${verb} через ${mmss}`;
  timerBanner.hidden = false;
}

function applyFullState(state) {
  if (!state) return;
  const chatOnly = Boolean(state.chatOnly);
  document.body.classList.toggle('is-chat-only', chatOnly);
  if (pcNameEl) pcNameEl.textContent = state.computerName || 'Компьютер';

  if (chatOnly) {
    activateTab('drop');
    dropApi?.renderState(state.drop, state.computerName, true);
    return;
  }

  settingsApi?.setElevation(Boolean(state.isElevated));
  adbApi?.render(state.adb);
  displayApi?.renderMonitors(state.monitors, Boolean(state.linked));
  displayApi?.renderNight(state.night);
  displayApi?.renderDisplayMode(state.display);
  displayApi?.renderPowerProfile(state.powerProfile);
  rgbApi?.renderRgbState(state.rgb);
  axiomApi?.renderState(state.axiom);
  dropApi?.renderState(state.drop, state.computerName, false);
  renderAudio(state.audio);
  renderTimer(state.timer);
}

async function handleResetInput() {
  touchpadApi?.releaseHeldMouse();
  try {
    const res = await apiPost('/api/system/reset-input', {});
    if (res?.ok) {
      showToast('Кнопки мыши и клавиши сброшены');
    } else if (res?.blocked) {
      showBlockedNotice();
    } else {
      showToast('Не удалось сбросить ввод');
    }
  } catch {
    showToast('Ошибка связи с пультом');
  }
}

async function requestAppRestart(elevated) {
  try {
    const res = await apiPost('/api/system/restart', { elevated: Boolean(elevated) });
    if (res?.ok) {
      showToast(elevated ? 'Подтверди UAC на ПК (перезапуск от админа)...' : 'Перезапуск пульта...');
      setTimeout(() => {
        reconnectDelay = 400;
        forceReconnect();
        window.addEventListener('lumina-clipboard-out', (ev) => {
  const clipText = ev?.detail?.text;
  if (typeof clipText === 'string' && clipText.length > 0) {
    sendWs({ type: 'clipboard_sync', text: clipText });
  }
});

refreshHttpState();
      }, 1500);
    } else {
      showToast(res?.error || 'Не удалось перезапустить пульт');
    }
  } catch {
    showToast('Ошибка запроса перезапуска');
  }
}

function activateTab(target) {
  document.querySelectorAll('.nav-tab').forEach(btn => {
    const active = btn.dataset.tab === target;
    btn.classList.toggle('is-active', active);
    btn.setAttribute('aria-selected', String(active));
  });
  document.getElementById('panel-remote').hidden = target !== 'remote';
  document.getElementById('panel-input').hidden = target !== 'input';
  const sitesPanel = document.getElementById('panel-sites');
  if (sitesPanel) sitesPanel.hidden = target !== 'sites';
  const dropPanel = document.getElementById('panel-drop');
  if (dropPanel) dropPanel.hidden = target !== 'drop';

  if (target === 'drop') {
    dropApi?.onTabActivated?.();
  }

  if (target !== 'input') {
    touchpadApi?.releaseHeldMouse();
    keyboardApi?.closeAll();
  }
  screenApi?.setInputTabActive(target === 'input');
}

settingsApi = initSettings({
  onSeekChange: (secs) => {
    seekBackLabel.textContent = `−${secs}с`;
    seekFwdLabel.textContent = `+${secs}с`;
  },
  onIntroConfigChange: (secs) => {
    if (skipIntroLabel) skipIntroLabel.textContent = `Заставка (+${secs}с)`;
  },
  onWarmthChange: (warmth) => {
    displayApi?.syncNightWarmth(warmth);
  },
  onAxiomPrefsChange: () => {
    axiomApi?.syncControls?.();
    sitesApi?.renderAxiomSettings?.(settingsApi.prefs);
  },
  onResetInput: handleResetInput,
  onRestartApp: requestAppRestart,
  onAdbConnect: () => adbApi?.connect(),
  syncSliderVisual,
  showToast,
  haptic
});
const { prefs } = settingsApi;

adbApi = initAdbControl({
  apiPost,
  showToast,
  haptic,
  onStateChange: (adb) => settingsApi?.setAdbState?.(adb)
});

displayApi = initDisplayControls({
  sendReliable,
  syncSliderVisual,
  getNightWarmth: () => prefs.nightWarmth,
  haptic,
  showToast
});

rgbApi = initRgbRemote({
  sendReliable,
  haptic,
  showToast,
  getToken: () => token
});

skipIntroBtn?.addEventListener('click', () => {
  haptic();
  sendReliable(
    { type: 'skip_intro', seconds: prefs.introSeconds, stepSeconds: prefs.introStepSeconds },
    '/api/media/skip-intro',
    { seconds: prefs.introSeconds, stepSeconds: prefs.introStepSeconds }
  ).then(() => {
    showToast(`Перемотка +${prefs.introSeconds}с`);
  }).catch(() => {});
});

sitesApi = initSites({
  onSiteChange: () => {
    axiomApi?.syncControls?.();
  },
  onOpenTouchpad: () => activateTab('input'),
  onAxiomSettingsChange: (partial) => settingsApi?.updateAxiomPrefs(partial),
  haptic
});
sitesApi.renderAxiomSettings(prefs);

touchpadApi = initTouchpad({
  sendWs,
  sendReliable,
  getPrefs: () => prefs,
  ensureAlive,
  haptic,
  onDoubleTap: () => axiomApi?.handlePadDoubleTap?.() ?? false
});

axiomApi = initAxiomPad({
  sendReliable,
  haptic,
  showToast,
  getPrefs: () => prefs,
  getActiveSite: () => sitesApi?.getActiveSite() || 'none',
  onExitAxiomMode: () => {
    sitesApi?.setActiveSite('none', { openPad: false });
    showToast('Обычный режим тачпада');
  },
  onStatusTextChange: (state, label) => {
    sitesApi?.setExtensionStatus(state, label);
  }
});

initFullscreen({
  buttonEl: fullscreenBtn,
  enterIconEl: fullscreenIconEnter,
  exitIconEl: fullscreenIconExit,
  haptic,
  showToast,
  onFullscreenChange: () => screenApi?.handleViewportFullscreenChange?.()
});

screenApi = initScreenView({
  sendWs,
  sendReliable,
  getPrefs: () => prefs,
  ensureAlive,
  haptic,
  onDoubleTap: () => axiomApi?.handlePadDoubleTap?.() ?? false,
  onModeChange: () => touchpadApi?.releaseHeldMouse(),
  onFullscreenClose: () => keyboardApi?.closeScreenKb()
});

const cardTouchpad = document.getElementById('cardTouchpad');
const padLandscapePill = document.getElementById('padLandscapePill');
if (padLandscapePill && cardTouchpad) {
  const syncPill = () => {
    const open = cardTouchpad.classList.contains('is-landscape-tools-open');
    padLandscapePill.setAttribute('aria-expanded', String(open));
    padLandscapePill.textContent = open ? '✕ Скрыть' : '⚙ Панель';
  };
  padLandscapePill.addEventListener('click', (ev) => {
    ev.stopPropagation();
    haptic();
    cardTouchpad.classList.toggle('is-landscape-tools-open');
    syncPill();
  });
  document.getElementById('touchpad')?.addEventListener('pointerdown', () => {
    if (cardTouchpad.classList.contains('is-landscape-tools-open')) {
      cardTouchpad.classList.remove('is-landscape-tools-open');
      syncPill();
    }
  });
  document.getElementById('screenStage')?.addEventListener('pointerdown', () => {
    if (cardTouchpad.classList.contains('is-landscape-tools-open')) {
      cardTouchpad.classList.remove('is-landscape-tools-open');
      syncPill();
    }
  });
}

keyboardApi = initKeyboard({
  sendReliable,
  haptic,
  showToast,
  onOpenKeyboard: () => {
    const c = document.getElementById('cardTouchpad');
    const p = document.getElementById('padLandscapePill');
    if (c?.classList.contains('is-landscape-tools-open')) {
      c.classList.remove('is-landscape-tools-open');
      if (p) { p.setAttribute('aria-expanded', 'false'); p.textContent = '⚙ Панель'; }
    }
  }
});

devicesApi = initDevices({
  token,
  onAudioState: renderAudio,
  haptic,
  showToast
});

dropApi = initDrop({
  token,
  showToast,
  haptic,
  onBackToRemote: () => activateTab('remote'),
  onRequestConfirm: ({ title, desc, btnText, onConfirm }) => {
    pendingPowerAction = null;
    pendingConfirmCallback = onConfirm;
    confirmTitle.textContent = title || 'Подтвердите действие';
    confirmDesc.textContent = desc || '';
    confirmOkBtn.textContent = btnText || 'Подтвердить';
    confirmDialog.showModal();
  }
});
dropApi?.setConnectionStatus?.(lastConnectionState, lastConnectionLabel);

statusBtn.addEventListener('click', () => {
  haptic();
  touchpadApi?.releaseHeldMouse();
  sendWs({ type: 'reset_input' });
  reconnectDelay = 500;
  forceReconnect();
  window.addEventListener('lumina-clipboard-out', (ev) => {
  const clipText = ev?.detail?.text;
  if (typeof clipText === 'string' && clipText.length > 0) {
    sendWs({ type: 'clipboard_sync', text: clipText });
  }
});

refreshHttpState();
});

// Volume slider
syncSliderVisual(volumeSlider);
let lastVolSent = 0;
let volTimer = null;

const pushVolume = () => {
  const num = Number(volumeSlider.value);
  sendReliable({ type: 'volume', value: num }, '/api/audio/volume', { value: num }).catch(() => {});
};

volumeSlider.addEventListener('pointerdown', () => { isDraggingVolume = true; });
const endVolumeDrag = () => {
  if (isDraggingVolume) {
    isDraggingVolume = false;
    pushVolume();
  }
};
volumeSlider.addEventListener('pointerup', endVolumeDrag);
volumeSlider.addEventListener('pointercancel', endVolumeDrag);

volumeSlider.addEventListener('input', () => {
  syncSliderVisual(
    volumeSlider,
    currentMuted ? `${volumeSlider.value}%, звук выключен` : `${volumeSlider.value}%`
  );
  volumeValueEl.textContent = formatVolumeBadge(volumeSlider.value, currentMuted);
  const now = performance.now();
  clearTimeout(volTimer);
  if (now - lastVolSent >= 45) {
    lastVolSent = now;
    pushVolume();
  } else {
    volTimer = setTimeout(() => {
      lastVolSent = performance.now();
      pushVolume();
    }, 45);
  }
});

muteBtn.addEventListener('click', () => {
  haptic();
  renderAudio({ muted: !currentMuted, volume: Number(volumeSlider.value) });
  sendReliable({ type: 'mute' }, '/api/audio/mute', {}).catch(() => {});
});

// Delegated button actions
document.addEventListener('click', (e) => {
  const seekBtn = e.target.closest('[data-seek-dir]');
  if (seekBtn) {
    haptic();
    const key = seekBtn.dataset.seekDir === 'back' ? 'left' : 'right';
    const steps = Math.max(1, Math.round(prefs.seekSeconds / 5));
    for (let i = 0; i < steps; i++) {
      sendReliable({ type: 'key', key }, '/api/input/key', { key }).catch(() => {});
    }
    return;
  }

  const keyBtn = e.target.closest('[data-key]');
  if (keyBtn) {
    haptic();
    const key = keyBtn.dataset.key;
    sendReliable({ type: 'key', key }, '/api/input/key', { key }).catch(() => {});
    return;
  }

  const powerInstant = e.target.closest('[data-power]');
  if (powerInstant) {
    haptic();
    const action = powerInstant.dataset.power;
    sendReliable({ type: 'power', action }, '/api/power', { action }).then(() => {
      if (action === 'display_off') showToast('Экран погашен');
    }).catch(() => {});
    return;
  }

  const powerConfirm = e.target.closest('[data-power-confirm]');
  if (powerConfirm) {
    haptic();
    pendingPowerAction = powerConfirm.dataset.powerConfirm;
    confirmTitle.textContent = powerConfirm.dataset.confirmTitle || 'Подтвердите действие';
    confirmDesc.textContent = powerConfirm.dataset.confirmDesc || '';
    confirmOkBtn.textContent = powerConfirm.dataset.confirmBtn || 'Подтвердить';
    confirmDialog.showModal();
    return;
  }

  const modeBtn = e.target.closest('[data-timer-mode]');
  if (modeBtn) {
    haptic();
    selectedTimerMode = modeBtn.dataset.timerMode;
    document.querySelectorAll('[data-timer-mode]').forEach(btn => {
      const active = btn === modeBtn;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    });
    return;
  }

  const minsBtn = e.target.closest('[data-timer-mins]');
  if (minsBtn) {
    haptic();
    const minutes = Number(minsBtn.dataset.timerMins);
    sendReliable(
      { type: 'timer', minutes, action: selectedTimerMode },
      '/api/timer',
      { minutes, action: selectedTimerMode }
    ).then(() => {
      showToast(`Таймер на ${minutes} мин запущен`);
    }).catch(() => {});
  }
});

cancelTimerBtn.addEventListener('click', () => {
  haptic();
  sendReliable({ type: 'timer', cancel: true }, '/api/timer', { cancel: true }).catch(() => {});
});

confirmDialog.addEventListener('close', () => {
  const val = confirmDialog.returnValue;
  confirmDialog.returnValue = '';
  if (val === 'confirm') {
    if (pendingPowerAction) {
      const action = pendingPowerAction;
      sendReliable({ type: 'power', action }, '/api/power', { action }).catch(() => {});
    } else if (pendingConfirmCallback) {
      pendingConfirmCallback();
    }
  }
  pendingPowerAction = null;
  pendingConfirmCallback = null;
});
attachDialogLightDismissFallback(confirmDialog);

// Bottom tabs
document.querySelectorAll('.nav-tab').forEach(tab => {
  tab.addEventListener('click', () => {
    haptic();
    activateTab(tab.dataset.tab);
  });
});

// Resume / connectivity recovery triggers
function handleResume() {
  screenApi?.handleVisibilityChange();
  if (document.visibilityState === 'visible') {
    ensureAlive();
    window.addEventListener('lumina-clipboard-out', (ev) => {
  const clipText = ev?.detail?.text;
  if (typeof clipText === 'string' && clipText.length > 0) {
    sendWs({ type: 'clipboard_sync', text: clipText });
  }
});

refreshHttpState();
  }
}

document.addEventListener('visibilitychange', handleResume);
window.addEventListener('pageshow', handleResume);
window.addEventListener('pagehide', () => screenApi?.handleVisibilityChange());
window.addEventListener('focus', handleResume);
window.addEventListener('online', () => {
  reconnectDelay = 500;
  forceReconnect();
  window.addEventListener('lumina-clipboard-out', (ev) => {
  const clipText = ev?.detail?.text;
  if (typeof clipText === 'string' && clipText.length > 0) {
    sendWs({ type: 'clipboard_sync', text: clipText });
  }
});

refreshHttpState();
});

window.addEventListener('lumina-clipboard-out', (ev) => {
  const clipText = ev?.detail?.text;
  if (typeof clipText === 'string' && clipText.length > 0) {
    sendWs({ type: 'clipboard_sync', text: clipText });
  }
});

window.addEventListener('lumina-open-drop-chat', (ev) => {
  activateTab('drop');
  if (ev?.detail?.wendy) {
    const dlg = document.getElementById('wendyRoomDialog');
    if (dlg && !dlg.open) dlg.showModal();
  } else if (ev?.detail?.refresh) {
    refreshHttpState();
  }
});

refreshHttpState();
connectWebSocket();
setTimeout(() => devicesApi?.refreshSilent(), 250);
