import { attachDialogLightDismissFallback } from './settings.js';

export function extractShortAudioName(fullName) {
  if (!fullName) return 'Устройства';
  const match = fullName.match(/^(?:Динамики|Наушники|Speakers|Headphones|Headset|Головной телефон)\s*\((.+)\)$/i);
  if (!match) return fullName;
  return match[1].replace(/^\d+-\s*/, '').trim() || fullName;
}

function createAudioIcon() {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', '18');
  svg.setAttribute('height', '18');
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '2');
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  svg.setAttribute('aria-hidden', 'true');

  const poly = document.createElementNS(ns, 'polygon');
  poly.setAttribute('points', '11 5 6 9 2 9 2 15 6 15 11 19 11 5');
  const p1 = document.createElementNS(ns, 'path');
  p1.setAttribute('d', 'M15.54 8.46a5 5 0 0 1 0 7.07');
  svg.append(poly, p1);
  return svg;
}

export function initDevices({ token, onAudioState, haptic, showToast }) {
  const devicesBtn = document.getElementById('devicesBtn');
  const audioDeviceLabel = document.getElementById('audioDeviceLabel');
  const devicesDialog = document.getElementById('devicesDialog');
  const devicesScroll = devicesDialog.querySelector('.devices-scroll');
  const devicesRefreshBtn = document.getElementById('devicesRefreshBtn');
  const audioDevicesList = document.getElementById('audioDevicesList');
  const btRadioToggle = document.getElementById('btRadioToggle');
  const btStatusNote = document.getElementById('btStatusNote');
  const btDevicesList = document.getElementById('btDevicesList');

  let busy = false;

  async function apiGet(path) {
    const res = await fetch(path, {
      headers: { 'X-Remote-Token': token }
    });
    if (res.status === 401) {
      location.reload();
      throw new Error('Unauthorized');
    }
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.json();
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

  function setAudioDeviceLabel(name) {
    audioDeviceLabel.textContent = extractShortAudioName(name);
    devicesBtn.title = name || 'Устройства звука и Bluetooth';
  }

  function renderAudioList(audio) {
    audioDevicesList.replaceChildren();
    const list = audio?.devices || [];
    if (!list.length) {
      const empty = document.createElement('p');
      empty.className = 'muted-note';
      empty.textContent = 'Активных устройств вывода не найдено';
      audioDevicesList.append(empty);
      return;
    }

    for (const dev of list) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'device-item';
      btn.dataset.audioId = dev.id;
      btn.setAttribute('aria-pressed', String(Boolean(dev.isDefault)));

      const name = document.createElement('span');
      name.className = 'device-name';
      name.textContent = dev.name;

      const badge = document.createElement('span');
      badge.className = 'device-badge';
      badge.textContent = dev.isDefault ? 'Активно' : 'Выбрать';

      btn.append(createAudioIcon(), name, badge);
      audioDevicesList.append(btn);
    }
  }

  function renderBluetooth(bt) {
    btDevicesList.replaceChildren();

    const available = Boolean(bt?.available);
    const enabled = Boolean(bt?.enabled);
    devicesBtn.dataset.bt = enabled ? 'on' : 'off';

    btRadioToggle.disabled = !available || busy;
    btRadioToggle.checked = enabled;

    if (!available) {
      btStatusNote.textContent = 'Bluetooth-адаптер на ПК не найден';
      btStatusNote.hidden = false;
    } else if (!enabled) {
      btStatusNote.textContent = 'Bluetooth выключен — включи тумблер сверху для подключения наушников';
      btStatusNote.hidden = false;
    } else {
      btStatusNote.hidden = true;
    }

    const devices = bt?.devices || [];
    if (!devices.length) {
      const empty = document.createElement('p');
      empty.className = 'muted-note';
      empty.textContent = 'Сопряжённых устройств не найдено';
      btDevicesList.append(empty);
      return;
    }

    for (const dev of devices) {
      const row = document.createElement('div');
      row.className = 'bt-item';
      if (dev.connected) row.classList.add('is-connected');

      const info = document.createElement('div');
      info.className = 'bt-info';

      const name = document.createElement('span');
      name.className = 'device-name';
      name.textContent = dev.name;

      const sub = document.createElement('span');
      sub.className = 'bt-sub';
      sub.textContent = dev.connected ? 'Подключён звук' : 'Не подключено';

      info.append(name, sub);

      const actionBtn = document.createElement('button');
      actionBtn.type = 'button';
      actionBtn.className = dev.connected ? 'btn-mini is-connected' : 'btn-mini';
      actionBtn.dataset.btAddr = dev.address;
      actionBtn.dataset.btConnect = String(!dev.connected);
      actionBtn.disabled = !enabled || busy;
      actionBtn.textContent = dev.connected ? 'Откл.' : 'Подкл.';

      row.append(info, actionBtn);
      btDevicesList.append(row);
    }
  }

  function applySnapshot(snapshot) {
    if (!snapshot) return;
    if (snapshot.audioState) {
      onAudioState(snapshot.audioState);
    } else if (snapshot.audio?.defaultName) {
      setAudioDeviceLabel(snapshot.audio.defaultName);
    }
    renderAudioList(snapshot.audio);
    renderBluetooth(snapshot.bluetooth);
  }

  async function refreshDevices({ announce = false } = {}) {
    devicesRefreshBtn.disabled = true;
    try {
      const data = await apiGet('/api/devices');
      applySnapshot(data);
      if (announce) showToast('Список устройств обновлён');
    } catch {
      if (announce) showToast('Не удалось загрузить устройства');
    } finally {
      devicesRefreshBtn.disabled = false;
    }
  }

  devicesBtn.addEventListener('click', () => {
    haptic();
    devicesDialog.showModal();
    if (devicesScroll) devicesScroll.scrollTop = 0;
    refreshDevices().then(() => {
      if (devicesScroll) devicesScroll.scrollTop = 0;
    });
  });

  devicesRefreshBtn.addEventListener('click', () => {
    haptic();
    refreshDevices({ announce: true });
  });

  devicesDialog.addEventListener('close', () => {
    devicesDialog.returnValue = '';
  });
  attachDialogLightDismissFallback(devicesDialog);

  btRadioToggle.addEventListener('change', async () => {
    if (busy) return;
    haptic();
    const target = btRadioToggle.checked;
    busy = true;
    btRadioToggle.disabled = true;
    try {
      const res = await apiPost('/api/bluetooth/radio', { enabled: target });
      busy = false;
      applySnapshot(res.state);
      if (res.message) showToast(res.message);
    } catch {
      busy = false;
      btRadioToggle.checked = !target;
      btRadioToggle.disabled = false;
      showToast('Не удалось переключить Bluetooth');
    }
  });

  audioDevicesList.addEventListener('click', async (event) => {
    const btn = event.target.closest('[data-audio-id]');
    if (!btn || busy) return;
    haptic();
    const id = btn.dataset.audioId;
    busy = true;
    try {
      const res = await apiPost('/api/audio/device', { id });
      busy = false;
      applySnapshot(res.state);
      if (res.ok) {
        showToast(`Звук: ${extractShortAudioName(res.state?.audio?.defaultName)}`);
      } else if (res.message) {
        showToast(res.message);
      }
    } catch {
      busy = false;
      showToast('Не удалось переключить аудиовыход');
    }
  });

  btDevicesList.addEventListener('click', async (event) => {
    const btn = event.target.closest('[data-bt-addr]');
    if (!btn || busy) return;
    haptic();
    const address = btn.dataset.btAddr;
    const connect = btn.dataset.btConnect === 'true';
    busy = true;
    btn.disabled = true;
    btn.textContent = connect ? 'Вкл...' : 'Откл...';
    try {
      const res = await apiPost('/api/bluetooth/device', { address, connect });
      busy = false;
      applySnapshot(res.state);
      if (res.message) showToast(res.message);
    } catch {
      busy = false;
      refreshDevices();
      showToast('Ошибка управления Bluetooth-устройством');
    }
  });

  return {
    setAudioDeviceLabel,
    refreshSilent: () => refreshDevices()
  };
}
