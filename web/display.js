export function formatBrightnessText(val) {
  const num = Number(val);
  return num < 0 ? `🌙 −${Math.abs(num)}%` : `${num}%`;
}

export function initDisplayControls({ sendReliable, syncSliderVisual, getNightWarmth, haptic, showToast }) {
  const monitorsListEl = document.getElementById('monitorsList');
  const linkedBadgeEl = document.getElementById('linkedBadge');
  const nightModeBtn = document.getElementById('nightModeBtn');
  const displayModeRow = document.getElementById('displayModeRow');
  const displayModeBtns = [...document.querySelectorAll('[data-display-mode]')];
  const powerProfileBtns = [...document.querySelectorAll('[data-power-profile]')];

  const draggingMonitors = new Set();
  let nightEnabled = false;
  let currentWarmth = 55;
  let switchLockTimer = null;

  function applySliderState(slider, valEl, num) {
    slider.value = String(num);
    slider.dataset.night = num < 0 ? 'true' : 'false';
    const ariaText = num < 0 ? `Минус ${Math.abs(num)}% (глубже минимума)` : `${num}%`;
    syncSliderVisual(slider, ariaText);
    valEl.textContent = formatBrightnessText(num);
    valEl.dataset.night = num < 0 ? 'true' : 'false';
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
          applySliderState(slider, badge, Number(m.brightness ?? 50));
        }
      }
      return;
    }

    monitorsListEl.replaceChildren();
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

      meta.append(name, val);

      const slider = document.createElement('input');
      slider.type = 'range';
      slider.min = '-60';
      slider.max = '100';
      slider.step = '1';
      slider.setAttribute('aria-label', `Яркость: ${m.name}`);
      applySliderState(slider, val, Number(m.brightness ?? 50));

      let lastSent = 0;
      let pendingTimer = null;

      const pushBrightness = () => {
        const num = Number(slider.value);
        sendReliable(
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
        const num = Number(slider.value);
        applySliderState(slider, val, num);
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

  function renderNight(night) {
    if (!night) return;
    nightEnabled = Boolean(night.enabled);
    if (Number.isFinite(Number(night.warmth))) {
      currentWarmth = Number(night.warmth);
    }
    nightModeBtn?.setAttribute('aria-pressed', String(nightEnabled));
  }

  function renderDisplayMode(display) {
    if (!display) return;
    const canSwitch = display.canSwitch !== false;
    if (displayModeRow) {
      displayModeRow.classList.toggle('is-single', !canSwitch);
    }
    for (const btn of displayModeBtns) {
      const active = btn.dataset.displayMode === display.mode;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
      btn.disabled = !canSwitch && btn.dataset.displayMode !== display.mode;
    }
  }

  function renderPowerProfile(profile) {
    if (!profile) return;
    for (const btn of powerProfileBtns) {
      const active = btn.dataset.powerProfile === profile;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }
  }

  nightModeBtn?.addEventListener('click', () => {
    haptic();
    const next = !nightEnabled;
    const warmth = getNightWarmth?.() ?? currentWarmth;
    renderNight({ enabled: next, warmth });
    sendReliable(
      { type: 'night_mode', enabled: next, warmth },
      '/api/display/night',
      { enabled: next, warmth }
    ).then(() => {
      showToast(next ? 'Ночной фильтр включён' : 'Ночной фильтр выключен');
    }).catch(() => {});
  });

  displayModeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      const mode = btn.dataset.displayMode;
      renderDisplayMode({ mode, canSwitch: true });
      clearTimeout(switchLockTimer);
      displayModeBtns.forEach(b => { b.disabled = true; });
      switchLockTimer = setTimeout(() => {
        displayModeBtns.forEach(b => { b.disabled = false; });
      }, 1700);
      sendReliable(
        { type: 'display_mode', mode },
        '/api/display/mode',
        { mode }
      ).catch(() => {});
    });
  });

  const PROFILE_LABELS = { quiet: 'Тихий', balanced: 'Баланс', turbo: 'Турбо' };

  powerProfileBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      const profile = btn.dataset.powerProfile;
      renderPowerProfile(profile);
      sendReliable(
        { type: 'power_profile', profile },
        '/api/power/profile',
        { profile }
      ).then((res) => {
        const finalProf = res?.profile || profile;
        renderPowerProfile(finalProf);
        showToast(`Режим ноута: ${PROFILE_LABELS[finalProf] || finalProf}`);
      }).catch(() => {});
    });
  });

  return {
    renderMonitors,
    renderNight,
    renderDisplayMode,
    renderPowerProfile,
    isNightEnabled: () => nightEnabled,
    syncNightWarmth: (warmth) => {
      currentWarmth = warmth;
      if (nightEnabled) {
        sendReliable(
          { type: 'night_mode', enabled: true, warmth },
          '/api/display/night',
          { enabled: true, warmth }
        ).catch(() => {});
      }
    }
  };
}
