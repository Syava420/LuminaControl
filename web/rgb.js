export function initRgbRemote({ sendReliable, haptic, showToast, getToken }) {
  const statusBadge = document.getElementById('rgbStatusBadge');
  const toggleBtn = document.getElementById('rgbToggleBtn');
  const detailsEl = document.getElementById('rgbDetails');
  const presetsWrap = document.getElementById('rgbPresetsList');
  const openEditorLink = document.getElementById('rgbOpenEditorLink');

  const RGB_EXPANDED_KEY = 'lumina_rgb_expanded';
  if (detailsEl) {
    try {
      detailsEl.open = localStorage.getItem(RGB_EXPANDED_KEY) === '1';
    } catch {}
    detailsEl.addEventListener('toggle', () => {
      try {
        localStorage.setItem(RGB_EXPANDED_KEY, detailsEl.open ? '1' : '0');
      } catch {}
    });
  }

  let currentRgb = null;

  function resolveBadgeText(rgb) {
    if (!rgb) return 'Нет данных';
    if (!rgb.connected) return 'Не найден';
    if (rgb.effectiveOff) {
      if (rgb.autoOffReason === 'external') return 'Пауза · Внеш. экран';
      if (rgb.autoOffReason === 'monitors') return 'Пауза · Экран выкл';
      return 'Выключена';
    }
    return `Вкл · ${rgb.config?.Brightness ?? 85}%`;
  }

  function renderRgbState(rgb) {
    currentRgb = rgb;
    if (!rgb) return;

    const isOff = Boolean(rgb.effectiveOff || rgb.config?.IsOff);
    if (statusBadge) {
      statusBadge.textContent = resolveBadgeText(rgb);
      statusBadge.dataset.state = !rgb.connected ? 'warn' : (isOff ? 'off' : 'on');
    }

    if (toggleBtn) {
      toggleBtn.textContent = isOff ? 'Включить' : 'Выключить';
      toggleBtn.classList.toggle('is-active', !isOff);
      toggleBtn.setAttribute('aria-pressed', String(!isOff));
    }

    if (openEditorLink) {
      const tok = getToken?.() || '';
      openEditorLink.href = tok ? `/rgb?token=${encodeURIComponent(tok)}` : '/rgb';
    }

    if (presetsWrap) {
      const cfg = rgb.config || {};
      const presets = Array.isArray(cfg.Presets) ? cfg.Presets : [];
      presetsWrap.replaceChildren();

      if (presets.length === 0) {
        const empty = document.createElement('p');
        empty.className = 'muted-note';
        empty.textContent = 'Нет пресетов';
        presetsWrap.appendChild(empty);
        return;
      }

      for (const preset of presets) {
        const btn = document.createElement('button');
        btn.type = 'button';
        const active = !isOff && cfg.ActivePresetId === preset.Id;
        btn.className = active ? 'rgb-preset-pill is-active' : 'rgb-preset-pill';
        btn.setAttribute('aria-pressed', String(active));

        const dot = document.createElement('span');
        dot.className = 'rgb-preset-dot';
        const hex = preset.UnifiedMode
          ? preset.UnifiedColorHex
          : (preset.ZoneColors?.Keyboard || '#00A8FF');
        dot.style.background = hex || '#00A8FF';

        const label = document.createElement('span');
        label.textContent = preset.Name;

        btn.append(dot, label);
        btn.addEventListener('click', () => {
          haptic?.();
          sendReliable(
            { type: 'rgb', action: 'select_preset', id: preset.Id },
            '/api/rgb/presets/select',
            { id: preset.Id }
          ).catch(() => showToast?.('Не удалось переключить пресет RGB'));
        });
        presetsWrap.appendChild(btn);
      }
    }
  }

  toggleBtn?.addEventListener('click', () => {
    haptic?.();
    sendReliable({ type: 'rgb', action: 'toggle' }, '/api/rgb/toggle', {})
      .catch(() => showToast?.('Не удалось переключить подсветку'));
  });

  if (openEditorLink) {
    const tok = getToken?.() || '';
    openEditorLink.href = tok ? `/rgb?token=${encodeURIComponent(tok)}` : '/rgb';
  }

  return {
    renderRgbState,
    getState: () => currentRgb
  };
}
