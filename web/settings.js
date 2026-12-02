const STORAGE_KEY = 'lumina_prefs_v1';
import { initFinderSettings } from './finder-settings.js';

const DEFAULT_PREFS = {
  sensitivity: 1.4,
  invertScroll: false,
  seekSeconds: 5,
  introSeconds: 85,
  introStepSeconds: 5,
  nightWarmth: 55,
  keepAwake: false,
  axiomLayout: 'both',
  axiomSideWidth: 84
};

const VALID_AXIOM_LAYOUTS = new Set(['both', 'single-left', 'single-right']);

export function loadPrefs() {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return { ...DEFAULT_PREFS };
    const parsed = JSON.parse(raw);
    return {
      sensitivity: clampNum(parsed.sensitivity, 0.5, 3.0, DEFAULT_PREFS.sensitivity),
      invertScroll: Boolean(parsed.invertScroll),
      seekSeconds: [5, 10, 15].includes(Number(parsed.seekSeconds)) ? Number(parsed.seekSeconds) : 5,
      introSeconds: [60, 85, 90, 120].includes(Number(parsed.introSeconds)) ? Number(parsed.introSeconds) : 85,
      introStepSeconds: [5, 10].includes(Number(parsed.introStepSeconds)) ? Number(parsed.introStepSeconds) : 5,
      nightWarmth: clampNum(parsed.nightWarmth, 15, 100, DEFAULT_PREFS.nightWarmth),
      keepAwake: Boolean(parsed.keepAwake),
      axiomLayout: VALID_AXIOM_LAYOUTS.has(parsed.axiomLayout) ? parsed.axiomLayout : DEFAULT_PREFS.axiomLayout,
      axiomSideWidth: clampNum(parsed.axiomSideWidth, 64, 150, DEFAULT_PREFS.axiomSideWidth)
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

export function initSettings({
  onSeekChange,
  onIntroConfigChange,
  onWarmthChange,
  onAxiomPrefsChange,
  onResetInput,
  onRestartApp,
  onAdbConnect,
  onAdbScreenshot,
  syncSliderVisual,
  showToast,
  haptic
}) {
  const prefs = loadPrefs();
  let wakeLockSentinel = null;
  let currentElevated = false;
  let currentAdb = null;

  const settingsBtn = document.getElementById('settingsBtn');
  const settingsDialog = document.getElementById('settingsDialog');
  const gesturesDialog = document.getElementById('gesturesDialog');
  const openGesturesBtn = document.getElementById('openGesturesBtn');
  const elevationBadge = document.getElementById('elevationStatusBadge');
  const resetInputBtn = document.getElementById('resetInputBtn');
  const restartSystemBtn = document.getElementById('restartSystemBtn');
  const adbSettingsBadge = document.getElementById('adbSettingsBadge');
  const adbSettingsNote = document.getElementById('adbSettingsNote');
  const adbConnectBtn = document.getElementById('adbConnectBtn');
  const adbScreenshotBtn = document.getElementById('adbScreenshotBtn');
  const adbOpenDevBtn = document.getElementById('adbOpenDevBtn');
  const sensitivityRange = document.getElementById('sensitivityRange');
  const sensitivityValue = document.getElementById('sensitivityValue');
  const warmthRange = document.getElementById('warmthRange');
  const warmthValue = document.getElementById('warmthValue');
  const invertScrollToggle = document.getElementById('invertScrollToggle');
  const keepAwakeToggle = document.getElementById('keepAwakeToggle');
  const seekModeBtns = [...document.querySelectorAll('[data-seek-secs]')];
  const introSecsBtns = [...document.querySelectorAll('[data-intro-secs]')];
  const introStepBtns = [...document.querySelectorAll('[data-intro-step]')];
  const installAppBtn = document.getElementById('installAppBtn');
  const installStatus = document.getElementById('installStatus');
  const installManualHint = document.getElementById('installManualHint');

  const supportsWebInstall = typeof Navigator !== 'undefined' && typeof Navigator.prototype?.install === 'function';
  let deferredInstallPrompt;

  function isStandaloneMode() {
    return window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
  }

  function updateInstallUi() {
    if (!installAppBtn || !installStatus || !installManualHint) return;
    if (isStandaloneMode()) {
      installAppBtn.hidden = true;
      installManualHint.hidden = true;
      installStatus.textContent = 'Открыто как установленное приложение ✓';
      installStatus.hidden = false;
      return;
    }

    const canNativeInstall = supportsWebInstall || Boolean(deferredInstallPrompt);
    installAppBtn.hidden = !canNativeInstall;
    installManualHint.hidden = canNativeInstall;
  }

  window.addEventListener('beforeinstallprompt', (event) => {
    event.preventDefault();
    deferredInstallPrompt = event;
    updateInstallUi();
  });

  window.addEventListener('appinstalled', () => {
    deferredInstallPrompt = undefined;
    installStatus.textContent = 'Приложение установлено на главный экран.';
    installStatus.hidden = false;
    updateInstallUi();
  });

  installAppBtn?.addEventListener('click', async () => {
    if (installAppBtn.getAttribute('aria-disabled') === 'true') return;
    haptic();
    installAppBtn.setAttribute('aria-disabled', 'true');

    try {
      if (supportsWebInstall) {
        await navigator.install();
        installStatus.textContent = 'Приложение установлено или открыто.';
        installStatus.hidden = false;
        installAppBtn.hidden = true;
      } else if (deferredInstallPrompt) {
        const promptEvent = deferredInstallPrompt;
        deferredInstallPrompt = undefined;
        await promptEvent.prompt();
        const { outcome } = await promptEvent.userChoice;
        installStatus.textContent =
          outcome === 'accepted'
            ? 'Приложение добавлено на главный экран.'
            : 'Установка отменена.';
        installStatus.hidden = false;
        if (!deferredInstallPrompt) {
          installAppBtn.hidden = true;
        }
      }
    } catch (error) {
      if (error?.name === 'AbortError') {
        installStatus.textContent = 'Установка отменена или недоступна.';
      } else {
        installStatus.textContent = 'Не удалось запустить установку автоматически — добавь через меню браузера.';
      }
      installStatus.hidden = false;
    } finally {
      installAppBtn.removeAttribute('aria-disabled');
      updateInstallUi();
    }
  });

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

    if (warmthRange && warmthValue) {
      warmthRange.value = String(prefs.nightWarmth);
      warmthValue.textContent = `${prefs.nightWarmth}%`;
      syncSliderVisual(warmthRange, `${prefs.nightWarmth}%`);
    }

    invertScrollToggle.checked = prefs.invertScroll;
    keepAwakeToggle.checked = prefs.keepAwake;

    for (const btn of seekModeBtns) {
      const active = Number(btn.dataset.seekSecs) === prefs.seekSeconds;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }

    for (const btn of introSecsBtns) {
      const active = Number(btn.dataset.introSecs) === prefs.introSeconds;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }

    for (const btn of introStepBtns) {
      const active = Number(btn.dataset.introStep) === prefs.introStepSeconds;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }

    if (elevationBadge) {
      elevationBadge.dataset.state = currentElevated ? 'ready' : 'warn';
      elevationBadge.textContent = currentElevated ? 'Админ ✓' : 'Обычные права';
    }
    if (restartSystemBtn) {
      restartSystemBtn.textContent = currentElevated ? 'Перезапустить' : 'От админа';
    }

    renderAdbUi();
  }

  function renderAdbUi() {
    if (adbOpenDevBtn) {
      adbOpenDevBtn.hidden = !window.LuminaFinder?.openWifiAdbSettings;
    }

    const adb = currentAdb;
    const isScanning = Boolean(adb?.scanning);
    const isConnected = Boolean(adb?.connected);
    const isAvailable = adb?.available !== false;

    if (adbSettingsBadge) {
      adbSettingsBadge.dataset.state = isScanning
        ? 'busy'
        : (isConnected ? 'ready' : 'warn');
      adbSettingsBadge.textContent = isScanning
        ? 'Поиск...'
        : (isConnected ? 'Подключено' : (isAvailable ? 'Отключено' : 'Нет adb.exe'));
    }

    if (adbSettingsNote) {
      if (isConnected && adb?.deviceEndpoint) {
        adbSettingsNote.textContent = `Подключено к ${adb.deviceEndpoint}`;
      } else if (adb?.lastMessage) {
        adbSettingsNote.textContent = adb.lastMessage;
      } else {
        const ipLabel = adb?.targetIp || '192.168.0.101';
        adbSettingsNote.textContent = `Автоподключение к ${ipLabel} (порты 30000–45000).`;
      }
    }

    if (adbConnectBtn) {
      adbConnectBtn.disabled = isScanning;
      adbConnectBtn.textContent = isScanning
        ? 'Поиск порта...'
        : (isConnected ? 'Проверить ADB' : 'Подключить ADB');
    }

    if (adbScreenshotBtn) {
      adbScreenshotBtn.disabled = !isAvailable || isScanning;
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

  for (const btn of introSecsBtns) {
    btn.addEventListener('click', () => {
      haptic();
      prefs.introSeconds = Number(btn.dataset.introSecs) || 85;
      savePrefs(prefs);
      renderSettingsUi();
      onIntroConfigChange?.(prefs.introSeconds, prefs.introStepSeconds);
    });
  }

  for (const btn of introStepBtns) {
    btn.addEventListener('click', () => {
      haptic();
      prefs.introStepSeconds = Number(btn.dataset.introStep) || 5;
      savePrefs(prefs);
      renderSettingsUi();
      onIntroConfigChange?.(prefs.introSeconds, prefs.introStepSeconds);
    });
  }

  let warmthSendTimer = null;
  warmthRange?.addEventListener('input', () => {
    prefs.nightWarmth = clampNum(warmthRange.value, 15, 100, 55);
    warmthValue.textContent = `${prefs.nightWarmth}%`;
    syncSliderVisual(warmthRange, `${prefs.nightWarmth}%`);
    savePrefs(prefs);
    clearTimeout(warmthSendTimer);
    warmthSendTimer = setTimeout(() => onWarmthChange?.(prefs.nightWarmth), 60);
  });

  warmthRange?.addEventListener('change', () => {
    clearTimeout(warmthSendTimer);
    onWarmthChange?.(prefs.nightWarmth);
  });

  openGesturesBtn?.addEventListener('click', () => {
    haptic();
    settingsDialog.close();
    gesturesDialog?.showModal();
  });

  resetInputBtn?.addEventListener('click', () => {
    haptic();
    onResetInput?.();
  });

  restartSystemBtn?.addEventListener('click', () => {
    haptic();
    onRestartApp?.(!currentElevated);
  });

  adbConnectBtn?.addEventListener('click', () => {
    haptic();
    onAdbConnect?.();
  });

  adbScreenshotBtn?.addEventListener('click', () => {
    haptic();
    onAdbScreenshot?.();
  });

  adbOpenDevBtn?.addEventListener('click', () => {
    haptic();
    window.LuminaFinder?.openWifiAdbSettings?.();
  });

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible' && prefs.keepAwake) {
      applyWakeLock();
    }
  });

  renderSettingsUi();
  updateInstallUi();
  initFinderSettings({ showToast, haptic });
  onSeekChange(prefs.seekSeconds);
  onIntroConfigChange?.(prefs.introSeconds, prefs.introStepSeconds);
  if (prefs.keepAwake) applyWakeLock();

  return {
    prefs,
    setElevation: (isElevated) => {
      currentElevated = Boolean(isElevated);
      renderSettingsUi();
    },
    setAdbState: (adb) => {
      currentAdb = adb ? { ...adb } : null;
      renderAdbUi();
    },
    updateAxiomPrefs: (partial) => {
      if (!partial) return;
      if (partial.axiomLayout && VALID_AXIOM_LAYOUTS.has(partial.axiomLayout)) {
        prefs.axiomLayout = partial.axiomLayout;
      }
      if (partial.axiomSideWidth !== undefined) {
        prefs.axiomSideWidth = clampNum(partial.axiomSideWidth, 64, 150, 84);
      }
      savePrefs(prefs);
      onAxiomPrefsChange?.(prefs);
    }
  };
}
