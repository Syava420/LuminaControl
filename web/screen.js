import { createScreenViewport } from './screen-view.js';

const DOUBLE_TAP_GAP_MS = 250;
const LONG_PRESS_RIGHT_MS = 380;

export function initScreenView({
  sendWs,
  sendReliable,
  getPrefs,
  ensureAlive,
  haptic,
  onDoubleTap,
  onModeChange,
  onFullscreenClose
}) {
  const modeBtns = document.querySelectorAll('[data-pad-view]');
  const touchModeBtns = document.querySelectorAll('[data-screen-touch]');
  const touchpadEl = document.getElementById('touchpad');
  const screenToolbar = document.getElementById('screenToolbar');
  const screenInlineWrap = document.getElementById('screenInlineWrap');
  const screenMonitorTabs = document.getElementById('screenMonitorTabs');
  const screenFullMonitors = document.getElementById('screenFullMonitors');
  const screenHdBtn = document.getElementById('screenHdBtn');
  const screenFullHdBtn = document.getElementById('screenFullHdBtn');
  const screenFillBtn = document.getElementById('screenFillBtn');
  const screenFullFillBtn = document.getElementById('screenFullFillBtn');

  let isScreenMode = false;
  let touchMode = 'cursor'; // 'cursor' (relative touchpad over screen) | 'tap' (direct coordinate click)
  let hdEnabled = (() => {
    try { return localStorage.getItem('lumina_screen_hd') !== 'false'; } catch { return true; }
  })();
  let fillEnabled = (() => {
    try { return localStorage.getItem('lumina_screen_fill') === 'true'; } catch { return false; }
  })();
  let isInputTabVisible = false;
  let selectedMonitor = 0;
  let displays = [];
  let roiSyncTimer = null;
  let lastSentRoiKey = '';

  let longPressTimer = null;
  let pendingClickTimer = null;

  const activePointers = new Map();
  let startTime = 0;
  let movedDist = 0;
  let hadMultiTouch = false;
  let longPressFired = false;
  let isDoubleTapPending = false;
  let lastTapUpAt = 0;
  let lastTapUpClient = { x: 0, y: 0 };
  let lastTapNorm = null;

  let prevMid = null;
  let prevPinchDist = 0;
  let startPinchDist = 0;
  let accumMoveX = 0;
  let accumMoveY = 0;
  let accumScroll = 0;
  let lastTapMoveSentAt = 0;

  function sendScreenMouseAt(norm, action) {
    if (!norm) return;
    sendReliable(
      { type: 'mouse_at', monitor: selectedMonitor, x: norm.x, y: norm.y, action },
      '/api/input/mouse-at',
      { monitor: selectedMonitor, x: norm.x, y: norm.y, action }
    ).catch(() => {});
  }

  function sendMouseClick(button) {
    sendReliable(
      { type: 'mouse_click', button },
      '/api/input/mouse',
      { kind: 'click', button }
    ).catch(() => {});
  }

  function syncHdUi() {
    for (const btn of [screenHdBtn, screenFullHdBtn]) {
      if (!btn) continue;
      btn.classList.toggle('is-active', hdEnabled);
      btn.setAttribute('aria-pressed', String(hdEnabled));
    }
    for (const btn of [screenFillBtn, screenFullFillBtn]) {
      if (!btn) continue;
      btn.classList.toggle('is-active', fillEnabled);
      btn.setAttribute('aria-pressed', String(fillEnabled));
    }
    viewport?.setFillCover?.(fillEnabled);
  }

  function scheduleRoiSync() {
    if (!shouldStream() || !hdEnabled) return;
    const roi = viewport.getVisibleRoiNorm();
    const key = roi ? `${roi.x},${roi.y},${roi.w},${roi.h}` : '';
    if (key === lastSentRoiKey) return;

    clearTimeout(roiSyncTimer);
    roiSyncTimer = setTimeout(() => {
      if (!shouldStream()) return;
      const latestRoi = hdEnabled ? viewport.getVisibleRoiNorm() : null;
      const latestKey = latestRoi ? `${latestRoi.x},${latestRoi.y},${latestRoi.w},${latestRoi.h}` : '';
      if (latestKey !== lastSentRoiKey) {
        syncStreamState();
      }
    }, roi ? 110 : 30);
  }

  const viewport = createScreenViewport({
    haptic,
    onStreamParamChange: () => syncStreamState(),
    onRoiChange: () => scheduleRoiSync(),
    onQuickMouseClick: (btn) => sendMouseClick(btn),
    onFullscreenClose
  });

  function shouldStream() {
    return isScreenMode &&
      document.visibilityState === 'visible' &&
      (isInputTabVisible || viewport.isFullscreen());
  }

  function syncStreamState() {
    clearTimeout(roiSyncTimer);
    if (!shouldStream()) {
      lastSentRoiKey = '';
      sendWs({ type: 'screen_stream', enabled: false });
      return;
    }
    ensureAlive();
    const roi = hdEnabled ? viewport.getVisibleRoiNorm() : null;
    lastSentRoiKey = roi ? `${roi.x},${roi.y},${roi.w},${roi.h}` : '';
    sendWs({
      type: 'screen_stream',
      enabled: true,
      monitor: selectedMonitor,
      width: hdEnabled ? (viewport.isFullscreen() ? 1920 : 1440) : 960,
      quality: hdEnabled ? 80 : 58,
      hd: hdEnabled,
      roi
    });
  }

  function toggleHdMode() {
    haptic();
    hdEnabled = !hdEnabled;
    try { localStorage.setItem('lumina_screen_hd', String(hdEnabled)); } catch {}
    if (!hdEnabled) viewport.clearRoiOverlay();
    syncHdUi();
    syncStreamState();
  }
  function toggleFillMode() {
    haptic();
    fillEnabled = !fillEnabled;
    try { localStorage.setItem('lumina_screen_fill', String(fillEnabled)); } catch {}
    syncHdUi();
  }
  screenHdBtn?.addEventListener('click', toggleHdMode);
  screenFullHdBtn?.addEventListener('click', toggleHdMode);
  screenFillBtn?.addEventListener('click', toggleFillMode);
  screenFullFillBtn?.addEventListener('click', toggleFillMode);
  syncHdUi();

  function setTouchMode(nextMode) {
    touchMode = nextMode === 'tap' ? 'tap' : 'cursor';
    touchModeBtns.forEach(btn => {
      const active = btn.dataset.screenTouch === touchMode;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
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
          viewport.setHint(`Переключение на ${btn.textContent}...`);
          viewport.resetZoom();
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
      viewport.setHint('Подключение к экрану ПК...');
      viewport.resetZoom();
      requestAnimationFrame(() => viewport.layoutFit());
    }
    syncStreamState();
  }

  function getPointerPairMetrics() {
    const pts = [...activePointers.values()];
    if (pts.length < 2) return null;
    const rotMid = viewport.toRotPoint((pts[0].x + pts[1].x) / 2, (pts[0].y + pts[1].y) / 2);
    return {
      dist: Math.hypot(pts[1].x - pts[0].x, pts[1].y - pts[0].y),
      midX: rotMid.x,
      midY: rotMid.y
    };
  }

  function cancelTimers() {
    clearTimeout(longPressTimer);
    clearTimeout(pendingClickTimer);
    longPressTimer = null;
    pendingClickTimer = null;
    isDoubleTapPending = false;
  }

  const stage = viewport.screenStage;

  stage?.addEventListener('pointerdown', (e) => {
    if (e.target.closest('button')) return;
    ensureAlive();
    stage.setPointerCapture(e.pointerId);
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

    if (activePointers.size === 1) {
      const now = performance.now();
      startTime = now;
      movedDist = 0;
      hadMultiTouch = false;
      longPressFired = false;
      accumMoveX = 0;
      accumMoveY = 0;
      accumScroll = 0;

      const closeToLast = Math.hypot(e.clientX - lastTapUpClient.x, e.clientY - lastTapUpClient.y) < 38;
      if (pendingClickTimer && (now - lastTapUpAt <= DOUBLE_TAP_GAP_MS) && closeToLast) {
        clearTimeout(pendingClickTimer);
        pendingClickTimer = null;
        isDoubleTapPending = true;
      } else {
        isDoubleTapPending = false;
      }

      clearTimeout(longPressTimer);
      longPressTimer = setTimeout(() => {
        if (activePointers.size === 1 && movedDist < 10 && !hadMultiTouch) {
          longPressFired = true;
          clearTimeout(pendingClickTimer);
          pendingClickTimer = null;
          isDoubleTapPending = false;
          haptic();
          viewport.showBadge('ПКМ');
          viewport.showRipple(e.clientX, e.clientY);
          if (touchMode === 'tap') {
            const norm = viewport.resolveNormFromClient(e.clientX, e.clientY);
            if (norm) sendScreenMouseAt(norm, 'right');
          } else {
            sendMouseClick('right');
          }
        }
      }, LONG_PRESS_RIGHT_MS);
    } else {
      hadMultiTouch = true;
      cancelTimers();
      const metrics = getPointerPairMetrics();
      if (metrics) {
        startPinchDist = metrics.dist;
        prevPinchDist = metrics.dist;
        prevMid = { x: metrics.midX, y: metrics.midY };
      }
    }
  });

  stage?.addEventListener('pointermove', (e) => {
    const prev = activePointers.get(e.pointerId);
    if (!prev) return;

    const stepDx = e.clientX - prev.x;
    const stepDy = e.clientY - prev.y;
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

    if (activePointers.size === 1 && !hadMultiTouch) {
      movedDist += Math.hypot(stepDx, stepDy);
      if (movedDist >= 10) clearTimeout(longPressTimer);
      if (longPressFired) return;

      const rotStep = viewport.toRotDelta(stepDx, stepDy);
      if (touchMode === 'tap') {
        if (viewport.getZoom() > 1.05) {
          viewport.panByRotDelta(rotStep.x, rotStep.y);
        } else if (movedDist >= 6) {
          const now = performance.now();
          if (now - lastTapMoveSentAt >= 32) {
            const norm = viewport.resolveNormFromClient(e.clientX, e.clientY);
            if (norm) {
              lastTapMoveSentAt = now;
              sendWs({ type: 'mouse_at', monitor: selectedMonitor, x: norm.x, y: norm.y, action: 'move' });
            }
          }
        }
        return;
      }

      if (movedDist >= 4) {
        const prefs = getPrefs();
        const speed = Math.hypot(rotStep.x, rotStep.y);
        const accel = speed > 10 ? 1.55 : speed > 4 ? 1.2 : 0.95;
        const factor = accel * prefs.sensitivity;
        accumMoveX += rotStep.x * factor;
        accumMoveY += rotStep.y * factor;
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

      if (viewport.getZoom() <= 1.04 && Math.abs(metrics.dist - startPinchDist) < 16 && Math.abs(midDy) > Math.abs(midDx) * 1.3) {
        const direction = getPrefs().invertScroll ? -1 : 1;
        accumScroll += midDy * 4.5 * direction;
        const wheel = Math.trunc(accumScroll);
        if (Math.abs(wheel) >= 40) {
          accumScroll -= wheel;
          sendWs({ type: 'mouse_scroll', delta: wheel });
        }
      } else if (prevPinchDist > 6) {
        const ratio = prevPinchDist > 8 ? metrics.dist / prevPinchDist : 1;
        viewport.applyPinchAndPan(metrics.midX, metrics.midY, midDx, midDy, ratio);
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
      isDoubleTapPending = false;
      return;
    }

    const elapsed = performance.now() - startTime;
    const maxJitter = isDoubleTapPending ? 18 : 12;
    if (elapsed < 280 && movedDist < maxJitter) {
      if (isDoubleTapPending) {
        isDoubleTapPending = false;
        haptic();
        if (onDoubleTap?.()) {
          viewport.showBadge('Pulse');
          viewport.showRipple(e.clientX, e.clientY);
          lastTapNorm = null;
          return;
        }
        viewport.showBadge('2× Клик');
        viewport.showRipple(e.clientX, e.clientY);
        if (touchMode === 'tap') {
          sendScreenMouseAt(lastTapNorm || viewport.resolveNormFromClient(e.clientX, e.clientY), 'double');
        } else {
          sendMouseClick('double');
        }
        lastTapNorm = null;
        return;
      }

      const tapNorm = touchMode === 'tap' ? viewport.resolveNormFromClient(e.clientX, e.clientY) : null;
      if (touchMode === 'tap' && !tapNorm) return;

      lastTapUpAt = performance.now();
      lastTapUpClient = { x: e.clientX, y: e.clientY };
      lastTapNorm = tapNorm;

      clearTimeout(pendingClickTimer);
      pendingClickTimer = setTimeout(() => {
        pendingClickTimer = null;
        haptic();
        viewport.showRipple(lastTapUpClient.x, lastTapUpClient.y);
        if (touchMode === 'tap') {
          sendScreenMouseAt(tapNorm, 'click');
        } else {
          sendMouseClick('left');
        }
      }, DOUBLE_TAP_GAP_MS);
    } else {
      isDoubleTapPending = false;
    }
  }

  stage?.addEventListener('pointerup', finishPointer);
  stage?.addEventListener('pointercancel', finishPointer);

  modeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      setScreenMode(btn.dataset.padView === 'screen');
    });
  });

  touchModeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      setTouchMode(btn.dataset.screenTouch);
    });
  });

  function handleBinaryFrame(buffer) {
    if (!(buffer instanceof ArrayBuffer) || buffer.byteLength <= 8) return;
    const bytes = new Uint8Array(buffer);
    const isV2 = bytes[0] === 0x4C && bytes[1] === 0x53 && bytes[2] === 0x43 && bytes[3] === 0x32;
    const isV1 = bytes[0] === 0x4C && bytes[1] === 0x53 && bytes[2] === 0x43 && bytes[3] === 0x4E;
    if (!isV1 && !isV2) return;
    if (isV2 && bytes.byteLength <= 16) return;

    const frameMonitor = bytes[4];
    const count = bytes[5];
    if (count !== displays.length && selectedMonitor >= count) {
      selectedMonitor = Math.max(0, count - 1);
    }
    if (frameMonitor !== selectedMonitor && count > selectedMonitor) {
      return;
    }

    const mimeType = bytes[7] === 1 ? 'image/png' : 'image/jpeg';
    if (isV1) {
      viewport.enqueueFrameSlice(bytes.subarray(8), mimeType, null);
      return;
    }

    const view = new DataView(buffer);
    const ux = view.getUint16(8, true);
    const uy = view.getUint16(10, true);
    const uw = view.getUint16(12, true);
    const uh = view.getUint16(14, true);
    const isFullFrame = ux === 0 && uy === 0 && uw >= 65530 && uh >= 65530;
    const crop = isFullFrame
      ? null
      : { x: ux / 65535, y: uy / 65535, w: uw / 65535, h: uh / 65535 };
    viewport.enqueueFrameSlice(bytes.subarray(16), mimeType, crop);
  }

  return {
    handleBinaryFrame,
    setDisplays: (nextDisplays) => {
      displays = Array.isArray(nextDisplays) ? nextDisplays : [];
      syncDisplaysUi();
    },
    handleScreenError: (msg) => viewport.handleScreenError(msg),
    setInputTabActive: (active) => {
      isInputTabVisible = Boolean(active);
      if (!isInputTabVisible) cancelTimers();
      syncStreamState();
    },
    handleVisibilityChange: () => {
      if (document.visibilityState !== 'visible') {
        cancelTimers();
        sendWs({ type: 'screen_stream', enabled: false });
      } else {
        syncStreamState();
      }
    },
    onSocketConnected: () => syncStreamState(),
    handleViewportFullscreenChange: () => viewport.handleFullscreenChange?.(),
    isScreenModeActive: () => isScreenMode
  };
}
