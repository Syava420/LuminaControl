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
  const isStandalone = () =>
    window.matchMedia('(display-mode: standalone)').matches ||
    window.navigator.standalone === true;

  let suppressedThisSession = false;
  let screenOwnerActive = false;
  let enteredByScreenOnly = false;
  let onScreenOsExit = null;
  let pendingRequest = null;
  let wasOsFullscreen = Boolean(document.fullscreenElement);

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

  function handleUserGesture(event) {
    if (!supported || suppressedThisSession || isStandalone()) return;
    if (document.fullscreenElement) return;
    if (event.target instanceof Element && event.target.closest('#fullscreenBtn')) return;
    void requestOsFullscreen();
  }

  if (supported) {
    document.addEventListener('pointerup', handleUserGesture, true);
    document.addEventListener('click', handleUserGesture, true);

    buttonEl?.addEventListener('click', async () => {
      haptic?.();
      if (document.fullscreenElement) {
        suppressedThisSession = true;
        enteredByScreenOnly = false;
        await exitOsFullscreen();
        return;
      }

      suppressedThisSession = false;
      const ok = await requestOsFullscreen();
      if (!ok) {
        showToast?.('Полный экран заблокирован браузером');
      }
    });

    document.addEventListener('fullscreenchange', () => {
      const active = Boolean(document.fullscreenElement);
      if (wasOsFullscreen && !active) {
        if (screenOwnerActive) {
          const forceClose = onScreenOsExit;
          const wasScreenOnly = enteredByScreenOnly;
          screenOwnerActive = false;
          enteredByScreenOnly = false;
          onScreenOsExit = null;
          if (!wasScreenOnly) {
            suppressedThisSession = true;
          }
          forceClose?.();
        } else {
          suppressedThisSession = true;
        }
      }
      wasOsFullscreen = active;
      syncUi();
      onFullscreenChange?.(active);
    });
  }

  syncUi();

  return {
    syncUi,
    enterForScreen: async (onForceClose) => {
      const hadOsFullscreen = Boolean(document.fullscreenElement || (pendingRequest && !suppressedThisSession));
      screenOwnerActive = true;
      onScreenOsExit = onForceClose;
      enteredByScreenOnly = !hadOsFullscreen;
      if (!document.fullscreenElement) {
        const ok = await requestOsFullscreen();
        if (!ok) enteredByScreenOnly = false;
      }
    },
    exitForScreen: async () => {
      const shouldExit = enteredByScreenOnly;
      screenOwnerActive = false;
      enteredByScreenOnly = false;
      onScreenOsExit = null;
      if (shouldExit) {
        await exitOsFullscreen();
      }
    }
  };
}
