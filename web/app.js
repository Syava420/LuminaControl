(() => {
  'use strict';

  const urlParams = new URLSearchParams(location.search);
  const urlToken = urlParams.get('token');
  if (urlToken) {
    localStorage.setItem('lumina_token', urlToken);
  }
  const token = urlToken || localStorage.getItem('lumina_token') || '';

  const pcNameEl = document.getElementById('pcName');
  const statusBtn = document.getElementById('statusBtn');
  const statusLabel = document.getElementById('statusLabel');
  const monitorsListEl = document.getElementById('monitorsList');
  const linkedBadgeEl = document.getElementById('linkedBadge');
  const volumeSlider = document.getElementById('volumeSlider');
  const volumeValueEl = document.getElementById('volumeValue');
  const muteBtn = document.getElementById('muteBtn');
  const muteIconOn = document.getElementById('muteIconOn');
  const muteIconOff = document.getElementById('muteIconOff');
  const textInput = document.getElementById('textInput');
  const typeTextBtn = document.getElementById('typeTextBtn');
  const clipboardBtn = document.getElementById('clipboardBtn');
  const openUrlBtn = document.getElementById('openUrlBtn');
  const toastEl = document.getElementById('toast');
  const confirmDialog = document.getElementById('confirmDialog');
  const confirmTitle = document.getElementById('confirmTitle');
  const confirmDesc = document.getElementById('confirmDesc');
  const confirmOkBtn = document.getElementById('confirmOkBtn');
  const timerBanner = document.getElementById('timerActiveBanner');
  const timerCountdownText = document.getElementById('timerCountdownText');
  const cancelTimerBtn = document.getElementById('cancelTimerBtn');

  let ws = null;
  let reconnectTimer = null;
  let toastTimer = null;
  let pendingPowerAction = null;
  let selectedTimerMode = 'sleep';
  let currentMuted = false;
  let isDraggingVolume = false;
  const draggingMonitors = new Set();

  function syncSliderVisual(slider) {
    if (!slider) return;
    slider.style.setProperty('--attr-min', slider.min || '0');
    slider.style.setProperty('--attr-max', slider.max || '100');
    slider.style.setProperty('--control-value', slider.value);
    slider.setAttribute('aria-valuetext', `${slider.value}%`);
  }

  function showToast(msg) {
    toastEl.textContent = msg;
    toastEl.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      toastEl.hidden = true;
    }, 2000);
  }

  function haptic() {
    if (navigator.vibrate) {
      navigator.vibrate(12);
    }
  }

  function setStatus(state, label) {
    statusBtn.dataset.state = state;
    statusLabel.textContent = label;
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

  function sendCommand(payload) {
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify(payload));
      return true;
    }
    return false;
  }

  async function sendWithFallback(wsPayload, httpPath, httpPayload) {
    if (!sendCommand(wsPayload)) {
      await apiPost(httpPath, httpPayload);
    }
  }

  function renderMonitors(monitors, linked) {
    linkedBadgeEl.hidden = !linked;

    if (!Array.isArray(monitors) || monitors.length === 0) {
      monitorsListEl.innerHTML = '<p class="muted-note">Мониторы не найдены</p>';
      return;
    }

    const existingIds = [...monitorsListEl.querySelectorAll('[data-monitor-id]')].map(el => el.dataset.monitorId);
    const incomingIds = monitors.map(m => m.id);
    const sameStructure =
      existingIds.length === incomingIds.length &&
      existingIds.every((id, i) => id === incomingIds[i]);

    if (sameStructure) {
      for (const m of monitors) {
        if (draggingMonitors.has(m.id)) continue;
        const row = monitorsListEl.querySelector(`[data-monitor-id="${CSS.escape(m.id)}"]`);
        if (!row) continue;
        const slider = row.querySelector('input[type="range"]');
        const badge = row.querySelector('.value-badge');
        if (slider && badge) {
          slider.value = m.brightness;
          syncSliderVisual(slider);
          badge.textContent = `${m.brightness}%`;
        }
      }
      return;
    }

    monitorsListEl.innerHTML = '';
    for (const m of monitors) {
      const row = document.createElement('div');
      row.className = 'monitor-row';
      row.dataset.monitorId = m.id;

      const meta = document.createElement('div');
      meta.className = 'monitor-meta';

      const name = document.createElement('span');
      name.className = 'monitor-name';
      name.textContent = m.name;

      const val = document.createElement('span');
      val.className = 'value-badge';
      val.textContent = `${m.brightness}%`;

      meta.append(name, val);

      const slider = document.createElement('input');
      slider.type = 'range';
      slider.min = '0';
      slider.max = '100';
      slider.step = '1';
      slider.value = String(m.brightness);
      slider.setAttribute('aria-label', `Яркость: ${m.name}`);
      syncSliderVisual(slider);

      let lastSent = 0;
      let pendingTimer = null;

      const pushBrightness = () => {
        const num = Number(slider.value);
        sendWithFallback(
          { type: 'brightness', id: m.id, value: num },
          '/api/brightness',
          { id: m.id, value: num }
        ).catch(() => {});
      };

      slider.addEventListener('pointerdown', () => draggingMonitors.add(m.id));
      const endDrag = () => {
        if (draggingMonitors.has(m.id)) {
          draggingMonitors.delete(m.id);
          pushBrightness();
        }
      };
      slider.addEventListener('pointerup', endDrag);
      slider.addEventListener('pointercancel', endDrag);

      slider.addEventListener('input', () => {
        syncSliderVisual(slider);
        val.textContent = `${slider.value}%`;
        const now = performance.now();
        clearTimeout(pendingTimer);
        if (now - lastSent >= 45) {
          lastSent = now;
          pushBrightness();
        } else {
          pendingTimer = setTimeout(() => {
            lastSent = performance.now();
            pushBrightness();
          }, 45);
        }
      });

      row.append(meta, slider);
      monitorsListEl.append(row);
    }
  }

  function renderAudio(audio) {
    if (!audio) return;
    currentMuted = Boolean(audio.muted);
    muteBtn.setAttribute('aria-pressed', String(currentMuted));
    muteIconOn.hidden = currentMuted;
    muteIconOff.hidden = !currentMuted;

    if (!isDraggingVolume) {
      volumeSlider.value = String(audio.volume ?? 50);
      syncSliderVisual(volumeSlider);
      volumeValueEl.textContent = currentMuted ? 'Mute' : `${volumeSlider.value}%`;
    }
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
    pcNameEl.textContent = state.computerName || 'Компьютер';
    renderMonitors(state.monitors, Boolean(state.linked));
    renderAudio(state.audio);
    renderTimer(state.timer);
  }

  function connectWebSocket() {
    clearTimeout(reconnectTimer);
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
      return;
    }

    setStatus('connecting', 'Подключение...');
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = `${proto}//${location.host}/ws?token=${encodeURIComponent(token)}`;
    ws = new WebSocket(wsUrl);

    ws.addEventListener('open', () => {
      setStatus('connected', 'Подключено');
    });

    ws.addEventListener('message', (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'state') applyFullState(msg.data);
        else if (msg.type === 'audio') renderAudio(msg.data);
        else if (msg.type === 'timer') renderTimer(msg.data);
      } catch {}
    });

    ws.addEventListener('close', (ev) => {
      setStatus('disconnected', 'Нет связи');
      if (ev.code === 1000 && ev.reason === 'Token rotated') {
        showToast('Токен обновлён на ПК');
        return;
      }
      reconnectTimer = setTimeout(connectWebSocket, 2000);
    });

    ws.addEventListener('error', () => {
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
      applyFullState(data);
    } catch {}
  }

  statusBtn.addEventListener('click', () => {
    haptic();
    connectWebSocket();
    refreshHttpState();
  });

  // Volume controls
  syncSliderVisual(volumeSlider);
  let lastVolSent = 0;
  let volTimer = null;

  const pushVolume = () => {
    const num = Number(volumeSlider.value);
    sendWithFallback(
      { type: 'volume', value: num },
      '/api/audio/volume',
      { value: num }
    ).catch(() => {});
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
    syncSliderVisual(volumeSlider);
    volumeValueEl.textContent = `${volumeSlider.value}%`;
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
    sendWithFallback({ type: 'mute' }, '/api/audio/mute', {}).catch(() => {});
  });

  // Key buttons
  document.addEventListener('click', (e) => {
    const keyBtn = e.target.closest('[data-key]');
    if (keyBtn) {
      haptic();
      const key = keyBtn.dataset.key;
      sendWithFallback({ type: 'key', key }, '/api/input/key', { key }).catch(() => {});
      return;
    }

    const clickBtn = e.target.closest('[data-click]');
    if (clickBtn) {
      haptic();
      sendCommand({ type: 'mouse_click', button: clickBtn.dataset.click });
      return;
    }

    const powerInstant = e.target.closest('[data-power]');
    if (powerInstant) {
      haptic();
      const action = powerInstant.dataset.power;
      sendWithFallback({ type: 'power', action }, '/api/power', { action }).then(() => {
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
      sendWithFallback(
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
    sendWithFallback({ type: 'timer', cancel: true }, '/api/timer', { cancel: true }).catch(() => {});
  });

  // Confirmation modal close handling (native + closedby fallback)
  confirmDialog.addEventListener('close', () => {
    const val = confirmDialog.returnValue;
    confirmDialog.returnValue = '';
    if (val === 'confirm' && pendingPowerAction) {
      const action = pendingPowerAction;
      sendWithFallback({ type: 'power', action }, '/api/power', { action }).catch(() => {});
    }
    pendingPowerAction = null;
  });

  if (!('closedBy' in HTMLDialogElement.prototype)) {
    confirmDialog.addEventListener('click', (event) => {
      if (event.target !== confirmDialog) return;
      const rect = confirmDialog.getBoundingClientRect();
      const inside =
        rect.top <= event.clientY &&
        event.clientY <= rect.top + rect.height &&
        rect.left <= event.clientX &&
        event.clientX <= rect.left + rect.width;
      if (!inside) confirmDialog.close();
    });
  }

  // Tabs
  document.querySelectorAll('.nav-tab').forEach(tab => {
    tab.addEventListener('click', () => {
      haptic();
      const target = tab.dataset.tab;
      document.querySelectorAll('.nav-tab').forEach(btn => {
        const active = btn === tab;
        btn.classList.toggle('is-active', active);
        btn.setAttribute('aria-selected', String(active));
      });
      document.getElementById('panel-remote').hidden = target !== 'remote';
      document.getElementById('panel-input').hidden = target !== 'input';
    });
  });

  // Text input & URL helper
  const updateUrlBtnState = () => {
    const v = textInput.value.trim();
    openUrlBtn.disabled = !/^https?:\/\/\S+/i.test(v);
  };
  textInput.addEventListener('input', updateUrlBtnState);

  typeTextBtn.addEventListener('click', () => {
    const text = textInput.value;
    if (!text) return;
    haptic();
    sendWithFallback(
      { type: 'text', text, mode: 'type', pressEnter: false },
      '/api/input/text',
      { text, mode: 'type', pressEnter: false }
    ).then(() => {
      textInput.value = '';
      updateUrlBtnState();
      showToast('Напечатано на ПК');
    }).catch(() => {});
  });

  clipboardBtn.addEventListener('click', () => {
    const text = textInput.value;
    if (!text) return;
    haptic();
    sendWithFallback(
      { type: 'text', text, mode: 'clipboard' },
      '/api/input/text',
      { text, mode: 'clipboard' }
    ).then(() => {
      showToast('Скопировано в буфер ПК');
    }).catch(() => {});
  });

  openUrlBtn.addEventListener('click', () => {
    const text = textInput.value.trim();
    if (!/^https?:\/\/\S+/i.test(text)) return;
    haptic();
    sendWithFallback(
      { type: 'text', text, mode: 'open_url' },
      '/api/input/text',
      { text, mode: 'open_url' }
    ).then(() => {
      textInput.value = '';
      updateUrlBtnState();
      showToast('Ссылка открыта на ПК');
    }).catch(() => {});
  });

  // Touchpad gestures (Pointer Events)
  const touchpad = document.getElementById('touchpad');
  const activePointers = new Map();
  let gestureStartTime = 0;
  let maxPointerCount = 0;
  let movedDistance = 0;
  let prevCentroid = null;
  let accumX = 0;
  let accumY = 0;
  let accumScroll = 0;

  function getCentroid() {
    let x = 0;
    let y = 0;
    for (const p of activePointers.values()) {
      x += p.x;
      y += p.y;
    }
    const n = activePointers.size || 1;
    return { x: x / n, y: y / n };
  }

  touchpad.addEventListener('pointerdown', (e) => {
    touchpad.setPointerCapture(e.pointerId);
    if (activePointers.size === 0) {
      gestureStartTime = performance.now();
      maxPointerCount = 0;
      movedDistance = 0;
      accumX = 0;
      accumY = 0;
      accumScroll = 0;
    }
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    maxPointerCount = Math.max(maxPointerCount, activePointers.size);
    prevCentroid = getCentroid();
    touchpad.classList.add('is-active');
  });

  touchpad.addEventListener('pointermove', (e) => {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    const c = getCentroid();
    if (!prevCentroid) {
      prevCentroid = c;
      return;
    }

    const dxRaw = c.x - prevCentroid.x;
    const dyRaw = c.y - prevCentroid.y;
    prevCentroid = c;
    movedDistance += Math.hypot(dxRaw, dyRaw);

    if (activePointers.size === 1) {
      const speed = Math.hypot(dxRaw, dyRaw);
      const gain = speed > 10 ? 2.1 : speed > 4 ? 1.55 : 1.15;
      accumX += dxRaw * gain;
      accumY += dyRaw * gain;
      const sendDx = Math.trunc(accumX);
      const sendDy = Math.trunc(accumY);
      if (sendDx !== 0 || sendDy !== 0) {
        accumX -= sendDx;
        accumY -= sendDy;
        sendCommand({ type: 'mouse_move', dx: sendDx, dy: sendDy });
      }
    } else if (activePointers.size >= 2) {
      accumScroll += dyRaw * 4.5;
      const wheel = Math.trunc(accumScroll);
      if (Math.abs(wheel) >= 12) {
        accumScroll -= wheel;
        sendCommand({ type: 'mouse_scroll', delta: wheel });
      }
    }
  });

  function onPointerFinish(e) {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.delete(e.pointerId);

    if (activePointers.size > 0) {
      prevCentroid = getCentroid();
      return;
    }

    touchpad.classList.remove('is-active');
    prevCentroid = null;
    const elapsed = performance.now() - gestureStartTime;
    if (elapsed < 260 && movedDistance < 10) {
      haptic();
      sendCommand({
        type: 'mouse_click',
        button: maxPointerCount >= 2 ? 'right' : 'left'
      });
    }
  }

  touchpad.addEventListener('pointerup', onPointerFinish);
  touchpad.addEventListener('pointercancel', onPointerFinish);

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      connectWebSocket();
      refreshHttpState();
    }
  });

  refreshHttpState();
  connectWebSocket();
})();
