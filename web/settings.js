const STORAGE_KEY = 'lumina_prefs_v1';

const DEFAULT_PREFS = {
  sensitivity: 1.4,
  invertScroll: false,
  seekSeconds: 5,
  keepAwake: false
};

export function loadPrefs() {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return { ...DEFAULT_PREFS };
    const parsed = JSON.parse(raw);
    return {
      sensitivity: clampNum(parsed.sensitivity, 0.5, 3.0, DEFAULT_PREFS.sensitivity),
      invertScroll: Boolean(parsed.invertScroll),
      seekSeconds: [5, 10, 15].includes(Number(parsed.seekSeconds)) ? Number(parsed.seekSeconds) : 5,
      keepAwake: Boolean(parsed.keepAwake)
    };
  } catch {
    return { ...DEFAULT_PREFS };
  }
}

export function savePrefs(prefs) {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(prefs));
  } catch {}
}

function clampNum(val, min, max, fallback) {
  const n = Number(val);
  if (!Number.isFinite(n)) return fallback;
  return Math.min(max, Math.max(min, n));
}

export function attachDialogLightDismissFallback(dialog) {
  if (!dialog || 'closedBy' in HTMLDialogElement.prototype) return;
  dialog.addEventListener('click', (event) => {
    if (event.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    const inside =
      rect.top <= event.clientY &&
      event.clientY <= rect.top + rect.height &&
      rect.left <= event.clientX &&
      event.clientX <= rect.left + rect.width;
    if (!inside) dialog.close();
  });
}

export function initSettings({ onSeekChange, syncSliderVisual, showToast, haptic }) {
  const prefs = loadPrefs();
  let wakeLockSentinel = null;

  const settingsBtn = document.getElementById('settingsBtn');
  const settingsDialog = document.getElementById('settingsDialog');
  const sensitivityRange = document.getElementById('sensitivityRange');
  const sensitivityValue = document.getElementById('sensitivityValue');
  const invertScrollToggle = document.getElementById('invertScrollToggle');
  const keepAwakeToggle = document.getElementById('keepAwakeToggle');
  const seekModeBtns = [...document.querySelectorAll('[data-seek-secs]')];

  async function applyWakeLock() {
    if (!prefs.keepAwake) {
      if (wakeLockSentinel) {
        try { await wakeLockSentinel.release(); } catch {}
        wakeLockSentinel = null;
      }
      return;
    }

    if (!('wakeLock' in navigator) || document.visibilityState !== 'visible') {
      return;
    }

    try {
      wakeLockSentinel = await navigator.wakeLock.request('screen');
      wakeLockSentinel.addEventListener('release', () => {
        wakeLockSentinel = null;
      });
    } catch {
      if (keepAwakeToggle.checked) {
        showToast('Wake Lock недоступен по HTTP в этом браузере');
      }
    }
  }

  function renderSettingsUi() {
    sensitivityRange.value = String(prefs.sensitivity);
    sensitivityValue.textContent = `${prefs.sensitivity.toFixed(1)}×`;
    syncSliderVisual(sensitivityRange, `${prefs.sensitivity.toFixed(1)}×`);

    invertScrollToggle.checked = prefs.invertScroll;
    keepAwakeToggle.checked = prefs.keepAwake;

    for (const btn of seekModeBtns) {
      const active = Number(btn.dataset.seekSecs) === prefs.seekSeconds;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }
  }

  settingsBtn.addEventListener('click', () => {
    haptic();
    renderSettingsUi();
    settingsDialog.showModal();
  });

  settingsDialog.addEventListener('close', () => {
    settingsDialog.returnValue = '';
  });
  attachDialogLightDismissFallback(settingsDialog);

  sensitivityRange.addEventListener('input', () => {
    prefs.sensitivity = clampNum(sensitivityRange.value, 0.5, 3.0, 1.4);
    sensitivityValue.textContent = `${prefs.sensitivity.toFixed(1)}×`;
    syncSliderVisual(sensitivityRange, `${prefs.sensitivity.toFixed(1)}×`);
    savePrefs(prefs);
  });

  invertScrollToggle.addEventListener('change', () => {
    haptic();
    prefs.invertScroll = invertScrollToggle.checked;
    savePrefs(prefs);
  });

  keepAwakeToggle.addEventListener('change', () => {
    haptic();
    prefs.keepAwake = keepAwakeToggle.checked;
    savePrefs(prefs);
    applyWakeLock();
  });

  for (const btn of seekModeBtns) {
    btn.addEventListener('click', () => {
      haptic();
      prefs.seekSeconds = Number(btn.dataset.seekSecs) || 5;
      savePrefs(prefs);
      renderSettingsUi();
      onSeekChange(prefs.seekSeconds);
    });
  }

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible' && prefs.keepAwake) {
      applyWakeLock();
    }
  });

  renderSettingsUi();
  onSeekChange(prefs.seekSeconds);
  if (prefs.keepAwake) applyWakeLock();

  return { prefs };
}
