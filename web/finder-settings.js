export function initFinderSettings({ showToast, haptic }) {
  const card = document.getElementById('finderSettingsCard');
  if (!card || !window.LuminaFinder?.getStateJson) return;

  card.hidden = false;
  const enabledToggle = document.getElementById('finderEnabledToggle');
  const codeInput = document.getElementById('finderCodeInput');
  const saveCodeBtn = document.getElementById('finderSaveCodeBtn');
  const copyUrlBtn = document.getElementById('finderCopyUrlBtn');
  const urlNote = document.getElementById('finderUrlNote');
  const permsNote = document.getElementById('finderPermsNote');
  const permsBtn = document.getElementById('finderPermsBtn');
  const overlayBtn = document.getElementById('finderOverlayBtn');
  const testRingBtn = document.getElementById('finderTestRingBtn');
  const stopRingBtn = document.getElementById('finderStopRingBtn');
  const wifiAdbBtn = document.getElementById('finderWifiAdbBtn');
  if (wifiAdbBtn && window.LuminaFinder?.openWifiAdbSettings) {
    wifiAdbBtn.hidden = false;
  }

  function readState() {
    try {
      return JSON.parse(window.LuminaFinder.getStateJson() || '{}');
    } catch {
      return {};
    }
  }

  function render() {
    const st = readState();
    if (enabledToggle) enabledToggle.checked = Boolean(st.enabled);
    if (codeInput && document.activeElement !== codeInput) {
      codeInput.value = st.accessCode || '';
    }
    if (urlNote) {
      urlNote.textContent = st.finderUrl ? `Ссылка пульта: ${st.finderUrl}` : '';
    }
    if (permsNote && st.permissions) {
      const p = st.permissions;
      const flags = [
        p.location ? 'GPS ✓' : 'GPS ✕',
        p.backgroundLocation ? 'Фон-GPS ✓' : 'Фон-GPS ✕',
        p.camera ? 'Камера ✓' : 'Камера ✕',
        p.microphone ? 'Микрофон ✓' : 'Микрофон ✕',
        p.notifications ? 'Уведомл. ✓' : 'Уведомл. ✕',
        p.overlay ? 'Поверх окон ✓' : 'Поверх окон ✕',
        p.fullScreenIntent ? 'Полный экран ✓' : 'Полный экран ✕'
      ];
      permsNote.textContent = flags.join(' · ');
      if (overlayBtn && window.LuminaFinder?.openOverlayPermissionSettings) {
        const needsOverlay = !p.overlay || !p.fullScreenIntent;
        overlayBtn.hidden = !needsOverlay;
        overlayBtn.textContent = !p.overlay ? 'Разрешить поверх окон' : 'Полный экран';
      }
    }
    if (stopRingBtn) stopRingBtn.hidden = !st.ringing;
    if (testRingBtn) testRingBtn.hidden = Boolean(st.ringing);
  }

  enabledToggle?.addEventListener('change', () => {
    haptic?.();
    window.LuminaFinder.setEnabled?.(Boolean(enabledToggle.checked));
    render();
    showToast?.(enabledToggle.checked ? 'Поиск телефона включён' : 'Поиск телефона выключен');
  });

  saveCodeBtn?.addEventListener('click', () => {
    haptic?.();
    const val = (codeInput?.value || '').trim();
    if (!window.LuminaFinder.setAccessCode?.(val)) {
      showToast?.('Код должен быть от 4 символов');
      return;
    }
    render();
    showToast?.('Код доступа сохранён');
  });

  async function copyTextReliable(text) {
    if (window.LuminaNative?.setClipboardText) {
      try {
        window.LuminaNative.setClipboardText(text);
        return true;
      } catch {}
    }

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

  copyUrlBtn?.addEventListener('click', async () => {
    haptic?.();
    const st = readState();
    if (!st.finderUrl) {
      showToast?.('Ссылка ещё не готова');
      return;
    }
    const copied = await copyTextReliable(st.finderUrl);
    showToast?.(copied ? 'Ссылка пульта скопирована' : 'Не удалось скопировать ссылку');
  });

  permsBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.requestPermissions?.();
  });

  overlayBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.openOverlayPermissionSettings?.();
  });

  testRingBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.executeCommand?.('ring_start', `local_test_${Date.now()}`, 0);
  });

  stopRingBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.stopAlarm?.();
  });

  wifiAdbBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.openWifiAdbSettings?.();
  });

  window.addEventListener('lumina-finder-update', render);
  render();
}
