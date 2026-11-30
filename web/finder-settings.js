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
  const testRingBtn = document.getElementById('finderTestRingBtn');
  const stopRingBtn = document.getElementById('finderStopRingBtn');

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
        p.notifications ? 'Уведомл. ✓' : 'Уведомл. ✕'
      ];
      permsNote.textContent = flags.join(' · ');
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

  copyUrlBtn?.addEventListener('click', async () => {
    haptic?.();
    const st = readState();
    if (!st.finderUrl) return;
    try {
      await navigator.clipboard.writeText(st.finderUrl);
      showToast?.('Ссылка пульта скопирована');
    } catch {
      showToast?.(st.finderUrl);
    }
  });

  permsBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.requestPermissions?.();
  });

  testRingBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.executeCommand?.('ring_start', `local_test_${Date.now()}`, 0);
  });

  stopRingBtn?.addEventListener('click', () => {
    haptic?.();
    window.LuminaFinder.stopAlarm?.();
  });

  window.addEventListener('lumina-finder-update', render);
  render();
}
