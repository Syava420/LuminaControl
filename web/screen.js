import { attachDialogLightDismissFallback } from './settings.js';

const SINGLE_TAP_WINDOW_MS = 180;
const LONG_PRESS_RIGHT_MS = 380;

export function initScreenView({
  sendWs,
  sendReliable,
  getPrefs,
  ensureAlive,
  haptic,
  onModeChange
}) {
  const modeBtns = document.querySelectorAll('[data-pad-view]');
  const touchpadEl = document.getElementById('touchpad');
  const screenToolbar = document.getElementById('screenToolbar');
  const screenInlineWrap = document.getElementById('screenInlineWrap');
  const screenStage = document.getElementById('screenStage');
  const screenCanvasWrap = document.getElementById('screenCanvasWrap');
  const screenCanvas = document.getElementById('screenCanvas');
  const screenBadge = document.getElementById('screenBadge');
  const screenHint = document.getElementById('screenHintOverlay');
  const screenMonitorTabs = document.getElementById('screenMonitorTabs');
  const screenZoomResetBtn = document.getElementById('screenZoomResetBtn');
  const screenExpandBtn = document.getElementById('screenExpandBtn');
  const screenRipple = document.getElementById('screenClickRipple');

  const screenDialog = document.getElementById('screenDialog');
  const screenFullHost = document.getElementById('screenFullHost');
  const screenFullMonitors = document.getElementById('screenFullMonitors');
  const screenFullZoomResetBtn = document.getElementById('screenFullZoomResetBtn');
  const screenFullRightBtn = document.getElementById('screenFullRightBtn');

  const ctx = screenCanvas?.getContext('2d', { alpha: false });

  let isScreenMode = false;
  let isInputTabVisible = false;
  let isFullscreen = false;
  let selectedMonitor = 0;
  let displays = [];

  let imgWidth = 960;
  let imgHeight = 600;
  let fitW = 320;
  let fitH = 200;
  let baseX = 0;
  let baseY = 0;
  let zoom = 1;
  let panX = 0;
  let panY = 0;

  let decoding = false;
  let pendingBlob = null;
  let hasDrawnFrame = false;

  let badgeTimer = null;
  let rippleTimer = null;
  let longPressTimer = null;
  let pendingClickTimer = null;

  const activePointers = new Map();
  let startX = 0;
  let startY = 0;
  let startTime = 0;
  let movedDist = 0;
  let hadMultiTouch = false;
  let longPressFired = false;
  let lastTapAt = 0;
  let lastTapPoint = { x: 0, y: 0 };

  let prevMid = null;
  let prevPinchDist = 0;
  let startPinchDist = 0;
  let accumMoveX = 0;
  let accumMoveY = 0;
  let accumScroll = 0;

  function clamp(val, min, max) {
    return Math.min(max, Math.max(min, val));
  }

  function showBadge(text, sticky = false) {
    if (!screenBadge) return;
    clearTimeout(badgeTimer);
    if (!text) {
      screenBadge.hidden = true;
      return;
    }
    screenBadge.textContent = text;
    screenBadge.hidden = false;
    if (!sticky) {
      badgeTimer = setTimeout(() => {
        screenBadge.hidden = true;
      }, 1050);
    }
  }

  function showRipple(clientX, clientY) {
    if (!screenRipple || !screenStage) return;
    const stRect = screenStage.getBoundingClientRect();
    screenRipple.style.setProperty('--rx', `${clientX - stRect.left}px`);
    screenRipple.style.setProperty('--ry', `${clientY - stRect.top}px`);
    screenRipple.classList.remove('is-pop');
    void screenRipple.offsetWidth;
    screenRipple.classList.add('is-pop');
    clearTimeout(rippleTimer);
    rippleTimer = setTimeout(() => {
      screenRipple.classList.remove('is-pop');
    }, 360);
  }

  function applyTransformVars() {
    if (!screenCanvasWrap) return;
    screenCanvasWrap.style.setProperty('--base-x', `${baseX}px`);
    screenCanvasWrap.style.setProperty('--base-y', `${baseY}px`);
    screenCanvasWrap.style.setProperty('--fit-w', `${fitW}px`);
    screenCanvasWrap.style.setProperty('--fit-h', `${fitH}px`);
    screenCanvasWrap.style.setProperty('--pan-x', `${panX}px`);
    screenCanvasWrap.style.setProperty('--pan-y', `${panY}px`);
    screenCanvasWrap.style.setProperty('--screen-zoom', String(zoom));

    const zoomed = zoom > 1.05;
    if (screenZoomResetBtn) {
      screenZoomResetBtn.hidden = !zoomed || isFullscreen;
      screenZoomResetBtn.textContent = `${zoom.toFixed(1)}×`;
    }
    if (screenFullZoomResetBtn) {
      screenFullZoomResetBtn.hidden = !zoomed;
      screenFullZoomResetBtn.textContent = `1× (${zoom.toFixed(1)}×)`;
    }
  }

  function clampPan() {
    if (!screenStage) return;
    const stageW = screenStage.clientWidth;
    const stageH = screenStage.clientHeight;
    if (stageW <= 0 || stageH <= 0) return;

    const scaledW = fitW * zoom;
    const scaledH = fitH * zoom;

    if (scaledW <= stageW) {
      panX = (stageW - scaledW) / 2 - baseX;
    } else {
      const minPanX = stageW - scaledW - baseX;
      const maxPanX = -baseX;
      panX = clamp(panX, minPanX, maxPanX);
    }

    if (scaledH <= stageH) {
      panY = (stageH - scaledH) / 2 - baseY;
    } else {
      const minPanY = stageH - scaledH - baseY;
      const maxPanY = -baseY;
      panY = clamp(panY, minPanY, maxPanY);
    }
    applyTransformVars();
  }

  function layoutFit() {
    if (!screenStage) return;
    const stageW = screenStage.clientWidth;
    const stageH = screenStage.clientHeight;
    if (stageW <= 0 || stageH <= 0) return;

    const scale = Math.min(stageW / imgWidth, stageH / imgHeight);
    fitW = Math.max(1, imgWidth * scale);
    fitH = Math.max(1, imgHeight * scale);
    baseX = (stageW - fitW) / 2;
    baseY = (stageH - fitH) / 2;
    clampPan();
  }

  function resetZoom() {
    zoom = 1;
    panX = 0;
    panY = 0;
    clampPan();
  }

  function shouldStream() {
    return isScreenMode &&
      document.visibilityState === 'visible' &&
      (isInputTabVisible || isFullscreen);
  }

  function syncStreamState() {
    if (!shouldStream()) {
      sendWs({ type: 'screen_stream', enabled: false });
      return;
    }
    ensureAlive();
    sendWs({
      type: 'screen_stream',
      enabled: true,
      monitor: selectedMonitor,
      width: isFullscreen ? 1280 : 960,
      quality: 62
    });
  }

  function buildMonitorButtons(container) {
    if (!container) return;
    if (!displays || displays.length <= 1) {
      container.replaceChildren();
      container.hidden = true;
      return;
    }

    const buttons = displays.map((d, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      const active = idx === selectedMonitor;
      btn.className = `seg-btn${active ? ' is-active' : ''}`;
      btn.setAttribute('aria-pressed', String(active));
      btn.textContent = d.name || `Экран ${idx + 1}`;
      btn.addEventListener('click', () => {
        haptic();
        if (selectedMonitor !== idx) {
          selectedMonitor = idx;
          hasDrawnFrame = false;
          if (screenHint) {
            screenHint.textContent = `Переключение на ${btn.textContent}...`;
            screenHint.hidden = false;
          }
          resetZoom();
          syncDisplaysUi();
          syncStreamState();
        }
      });
      return btn;
    });

    container.replaceChildren(...buttons);
    container.hidden = false;
  }

  function syncDisplaysUi() {
    if (displays.length > 0 && selectedMonitor >= displays.length) {
      selectedMonitor = 0;
    }
    buildMonitorButtons(screenMonitorTabs);
    buildMonitorButtons(screenFullMonitors);
  }

  function setScreenMode(nextScreenMode) {
    isScreenMode = Boolean(nextScreenMode);
    modeBtns.forEach(btn => {
      const active = (btn.dataset.padView === 'screen') === isScreenMode;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    });

    if (touchpadEl) touchpadEl.hidden = isScreenMode;
    if (screenInlineWrap) screenInlineWrap.hidden = !isScreenMode;
    if (screenToolbar) screenToolbar.hidden = !isScreenMode;

    onModeChange?.(isScreenMode);

    if (isScreenMode) {
      hasDrawnFrame = false;
      if (screenHint) {
        screenHint.textContent = 'Подключение к экрану ПК...';
        screenHint.hidden = false;
      }
      resetZoom();
      requestAnimationFrame(layoutFit);
    }
    syncStreamState();
  }

  function resolveNormFromClient(clientX, clientY) {
    if (!screenCanvas) return null;
    const rect = screenCanvas.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    if (clientX < rect.left - 10 || clientX > rect.right + 10 ||
        clientY < rect.top - 10 || clientY > rect.bottom + 10) {
      return null;
    }
    return {
      x: clamp((clientX - rect.left) / rect.width, 0, 1),
      y: clamp((clientY - rect.top) / rect.height, 0, 1)
    };
  }

  function sendScreenMouseAt(norm, action) {
    if (!norm) return;
    sendReliable(
      { type: 'mouse_at', monitor: selectedMonitor, x: norm.x, y: norm.y, action },
      '/api/input/mouse-at',
      { monitor: selectedMonitor, x: norm.x, y: norm.y, action }
    ).catch(() => {});
  }

  function getPointerPairMetrics() {
    const pts = [...activePointers.values()];
    if (pts.length < 2) return null;
    const dx = pts[1].x - pts[0].x;
    const dy = pts[1].y - pts[0].y;
    const stRect = screenStage.getBoundingClientRect();
    return {
      dist: Math.hypot(dx, dy),
      midX: (pts[0].x + pts[1].x) / 2 - stRect.left,
      midY: (pts[0].y + pts[1].y) / 2 - stRect.top
    };
  }

  function cancelTimers() {
    clearTimeout(longPressTimer);
    clearTimeout(pendingClickTimer);
    longPressTimer = null;
    pendingClickTimer = null;
  }

  screenStage?.addEventListener('pointerdown', (e) => {
    if (e.target.closest('button')) return;
    ensureAlive();
    screenStage.setPointerCapture(e.pointerId);
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

    if (activePointers.size === 1) {
      startX = e.clientX;
      startY = e.clientY;
      startTime = performance.now();
      movedDist = 0;
      hadMultiTouch = false;
      longPressFired = false;
      accumMoveX = 0;
      accumMoveY = 0;
      accumScroll = 0;

      clearTimeout(longPressTimer);
      longPressTimer = setTimeout(() => {
        if (activePointers.size === 1 && movedDist < 8 && !hadMultiTouch) {
          const norm = resolveNormFromClient(e.clientX, e.clientY);
          if (norm) {
            longPressFired = true;
            haptic();
            showBadge('ПКМ');
            showRipple(e.clientX, e.clientY);
            sendScreenMouseAt(norm, 'right');
          }
        }
      }, LONG_PRESS_RIGHT_MS);
    } else {
      hadMultiTouch = true;
      clearTimeout(longPressTimer);
      clearTimeout(pendingClickTimer);
      const metrics = getPointerPairMetrics();
      if (metrics) {
        startPinchDist = metrics.dist;
        prevPinchDist = metrics.dist;
        prevMid = { x: metrics.midX, y: metrics.midY };
      }
    }
  });

  screenStage?.addEventListener('pointermove', (e) => {
    const prev = activePointers.get(e.pointerId);
    if (!prev) return;

    const stepDx = e.clientX - prev.x;
    const stepDy = e.clientY - prev.y;
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

    if (activePointers.size === 1 && !hadMultiTouch) {
      movedDist += Math.hypot(stepDx, stepDy);
      if (movedDist >= 8) {
        clearTimeout(longPressTimer);
      }
      if (longPressFired) return;

      if (zoom > 1.05) {
        panX += stepDx;
        panY += stepDy;
        clampPan();
      } else if (movedDist >= 5) {
        const prefs = getPrefs();
        const factor = 1.05 * prefs.sensitivity;
        accumMoveX += stepDx * factor;
        accumMoveY += stepDy * factor;
        const sendDx = Math.trunc(accumMoveX);
        const sendDy = Math.trunc(accumMoveY);
        if (sendDx !== 0 || sendDy !== 0) {
          accumMoveX -= sendDx;
          accumMoveY -= sendDy;
          sendWs({ type: 'mouse_move', dx: sendDx, dy: sendDy });
        }
      }
      return;
    }

    if (activePointers.size >= 2) {
      const metrics = getPointerPairMetrics();
      if (!metrics || !prevMid) return;

      const midDx = metrics.midX - prevMid.x;
      const midDy = metrics.midY - prevMid.y;

      if (zoom <= 1.04 && Math.abs(metrics.dist - startPinchDist) < 16 && Math.abs(midDy) > Math.abs(midDx) * 1.3) {
        const direction = getPrefs().invertScroll ? -1 : 1;
        accumScroll += midDy * 4.5 * direction;
        const wheel = Math.trunc(accumScroll);
        if (Math.abs(wheel) >= 40) {
          accumScroll -= wheel;
          sendWs({ type: 'mouse_scroll', delta: wheel });
        }
      } else if (prevPinchDist > 8) {
        const nextZoom = clamp(zoom * (metrics.dist / prevPinchDist), 1, 4);
        if (nextZoom <= 1.03) {
          zoom = 1;
          panX = 0;
          panY = 0;
        } else {
          const contentX = (metrics.midX - baseX - panX) / zoom;
          const contentY = (metrics.midY - baseY - panY) / zoom;
          zoom = nextZoom;
          panX = metrics.midX - baseX - contentX * zoom + midDx;
          panY = metrics.midY - baseY - contentY * zoom + midDy;
        }
        clampPan();
      }

      prevPinchDist = metrics.dist;
      prevMid = { x: metrics.midX, y: metrics.midY };
    }
  });

  function finishPointer(e) {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.delete(e.pointerId);

    if (activePointers.size > 0) {
      const metrics = getPointerPairMetrics();
      if (metrics) {
        prevPinchDist = metrics.dist;
        prevMid = { x: metrics.midX, y: metrics.midY };
      }
      return;
    }

    clearTimeout(longPressTimer);
    prevMid = null;

    if (e.type === 'pointercancel' || hadMultiTouch || longPressFired) {
      return;
    }

    const elapsed = performance.now() - startTime;
    if (elapsed < 260 && movedDist < 10) {
      const norm = resolveNormFromClient(e.clientX, e.clientY);
      if (!norm) return;

      const now = performance.now();
      const closeToLast = Math.hypot(e.clientX - lastTapPoint.x, e.clientY - lastTapPoint.y) < 18;
      if (now - lastTapAt <= SINGLE_TAP_WINDOW_MS && closeToLast && pendingClickTimer) {
        clearTimeout(pendingClickTimer);
        pendingClickTimer = null;
        lastTapAt = 0;
        haptic();
        showBadge('2× Клик');
        showRipple(e.clientX, e.clientY);
        sendScreenMouseAt(norm, 'double');
        return;
      }

      lastTapAt = now;
      lastTapPoint = { x: e.clientX, y: e.clientY };
      clearTimeout(pendingClickTimer);
      pendingClickTimer = setTimeout(() => {
        pendingClickTimer = null;
        haptic();
        showRipple(e.clientX, e.clientY);
        sendScreenMouseAt(norm, 'click');
      }, SINGLE_TAP_WINDOW_MS);
    }
  }

  screenStage?.addEventListener('pointerup', finishPointer);
  screenStage?.addEventListener('pointercancel', finishPointer);

  modeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      setScreenMode(btn.dataset.padView === 'screen');
    });
  });

  screenZoomResetBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    haptic();
    resetZoom();
  });

  screenFullZoomResetBtn?.addEventListener('click', () => {
    haptic();
    resetZoom();
  });

  screenFullRightBtn?.addEventListener('click', () => {
    haptic();
    sendReliable({ type: 'mouse_click', button: 'right' }, '/api/input/mouse', { kind: 'click', button: 'right' }).catch(() => {});
  });

  screenExpandBtn?.addEventListener('click', () => {
    if (!screenDialog || !screenFullHost || !screenStage) return;
    haptic();
    isFullscreen = true;
    screenFullHost.appendChild(screenStage);
    screenDialog.showModal();
    resetZoom();
    requestAnimationFrame(layoutFit);
    syncStreamState();
  });

  screenDialog?.addEventListener('close', () => {
    screenDialog.returnValue = '';
    isFullscreen = false;
    if (screenInlineWrap && screenStage && screenStage.parentElement !== screenInlineWrap) {
      screenInlineWrap.appendChild(screenStage);
    }
    resetZoom();
    requestAnimationFrame(layoutFit);
    syncStreamState();
  });
  attachDialogLightDismissFallback(screenDialog);

  if (typeof ResizeObserver === 'function' && screenStage) {
    new ResizeObserver(() => layoutFit()).observe(screenStage);
  }

  async function processDecodeQueue() {
    if (decoding || !pendingBlob || !ctx) return;
    decoding = true;
    const blob = pendingBlob;
    pendingBlob = null;
    try {
      const bitmap = await createImageBitmap(blob);
      if (screenCanvas.width !== bitmap.width || screenCanvas.height !== bitmap.height) {
        screenCanvas.width = bitmap.width;
        screenCanvas.height = bitmap.height;
        imgWidth = bitmap.width;
        imgHeight = bitmap.height;
        screenStage?.style.setProperty('--stage-aspect', `${bitmap.width} / ${bitmap.height}`);
        layoutFit();
      }
      ctx.drawImage(bitmap, 0, 0);
      bitmap.close();
      if (!hasDrawnFrame) {
        hasDrawnFrame = true;
        if (screenHint) screenHint.hidden = true;
      }
    } catch {
      // Ignore malformed/aborted intermediate frames
    } finally {
      decoding = false;
      if (pendingBlob) processDecodeQueue();
    }
  }

  function handleBinaryFrame(buffer) {
    if (!(buffer instanceof ArrayBuffer) || buffer.byteLength <= 8) return;
    const bytes = new Uint8Array(buffer);
    if (bytes[0] !== 0x4C || bytes[1] !== 0x53 || bytes[2] !== 0x43 || bytes[3] !== 0x4E) {
      return;
    }

    const frameMonitor = bytes[4];
    const count = bytes[5];
    if (count !== displays.length) {
      // Wait for screen_displays JSON sync, or keep selectedMonitor bounded
      if (selectedMonitor >= count) selectedMonitor = Math.max(0, count - 1);
    }
    if (frameMonitor !== selectedMonitor && count > selectedMonitor) {
      return;
    }

    pendingBlob = new Blob([bytes.subarray(8)], { type: 'image/jpeg' });
    processDecodeQueue();
  }

  function setDisplays(nextDisplays) {
    displays = Array.isArray(nextDisplays) ? nextDisplays : [];
    syncDisplaysUi();
  }

  function handleScreenError(message) {
    if (!screenHint) return;
    if (!message) {
      if (hasDrawnFrame) screenHint.hidden = true;
      return;
    }
    screenHint.textContent = message;
    screenHint.hidden = false;
  }

  function setInputTabActive(active) {
    isInputTabVisible = Boolean(active);
    if (!isInputTabVisible) cancelTimers();
    syncStreamState();
  }

  function handleVisibilityChange() {
    if (document.visibilityState !== 'visible') {
      cancelTimers();
      sendWs({ type: 'screen_stream', enabled: false });
    } else {
      syncStreamState();
    }
  }

  function onSocketConnected() {
    syncStreamState();
  }

  return {
    handleBinaryFrame,
    setDisplays,
    handleScreenError,
    setInputTabActive,
    handleVisibilityChange,
    onSocketConnected,
    isScreenModeActive: () => isScreenMode
  };
}
