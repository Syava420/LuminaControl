export function initFullscreen({
  buttonEl,
  enterIconEl,
  exitIconEl,
  haptic,
  showToast,
  onFullscreenChange
}) {
  const supported = Boolean(
    document.fullscreenEnabled &&
    typeof document.documentElement?.requestFullscreen === 'function'
  );
  let pendingRequest = null;

  function syncUi() {
    if (!buttonEl) return;
    if (!supported) {
      buttonEl.hidden = true;
      return;
    }
    const active = Boolean(document.fullscreenElement);
    buttonEl.hidden = false;
    buttonEl.setAttribute('aria-pressed', String(active));
    buttonEl.classList.toggle('is-active', active);
    if (enterIconEl) enterIconEl.hidden = active;
    if (exitIconEl) exitIconEl.hidden = !active;
  }

  async function requestOsFullscreen() {
    if (!supported) return false;
    if (document.fullscreenElement) return true;
    if (pendingRequest) return pendingRequest;

    pendingRequest = (async () => {
      try {
        try {
          await document.documentElement.requestFullscreen({ navigationUI: 'hide' });
        } catch {
          await document.documentElement.requestFullscreen();
        }
        return Boolean(document.fullscreenElement);
      } catch {
        return false;
      } finally {
        pendingRequest = null;
        syncUi();
      }
    })();

    return pendingRequest;
  }

  async function exitOsFullscreen() {
    if (!document.fullscreenElement) return;
    try {
      await document.exitFullscreen();
    } catch {}
    syncUi();
  }

  if (supported) {
    // Only enter/exit OS fullscreen on explicit header button click so Chrome does not keep popping its exit banner.
    buttonEl?.addEventListener('click', async () => {
      haptic?.();
      if (document.fullscreenElement) {
        await exitOsFullscreen();
        return;
      }

      const ok = await requestOsFullscreen();
      if (!ok) {
        showToast?.('Полный экран заблокирован браузером');
      }
    });

    document.addEventListener('fullscreenchange', () => {
      const active = Boolean(document.fullscreenElement);
      syncUi();
      onFullscreenChange?.(active);
    });
  }

  syncUi();

  return { syncUi };
}
