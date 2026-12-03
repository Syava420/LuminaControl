import { attachDialogLightDismissFallback } from './settings.js';

const SINGLE_TAP_WINDOW_MS = 230;
const DOUBLE_TAP_HOLD_MS = 220;
const LONG_PRESS_DRAG_MS = 340;

export function initTouchpad({ sendWs, sendReliable, getPrefs, isAxiomMode, ensureAlive, haptic, onDoubleTap }) {
  const touchpad = document.getElementById('touchpad');
  const gestureBadge = document.getElementById('touchpadBadge');
  const dragLockBtn = document.getElementById('dragLockBtn');
  const gesturesHelpBtn = document.getElementById('gesturesHelpBtn');
  const gesturesDialog = document.getElementById('gesturesDialog');

  const activePointers = new Map();
  let gestureStartTime = 0;
  let maxPointerCount = 0;
  let movedDistance = 0;
  let prevCentroid = null;
  let startCentroid = null;

  let accumX = 0;
  let accumY = 0;
  let accumScroll = 0;
  let accumPinch = 0;
  let prevPinchDist = 0;
  let startPinchDist = 0;
  let pendingMoveDx = 0;
  let pendingMoveDy = 0;
  let moveRafId = 0;
  let startedInBottomZone = false;

  function flushPendingMove() {
    if (moveRafId) {
      cancelAnimationFrame(moveRafId);
      moveRafId = 0;
    }
    if (pendingMoveDx !== 0 || pendingMoveDy !== 0) {
      const dx = pendingMoveDx;
      const dy = pendingMoveDy;
      pendingMoveDx = 0;
      pendingMoveDy = 0;
      sendWs({ type: 'mouse_move', dx, dy });
    }
  }

  function queueMouseMove(dx, dy) {
    pendingMoveDx += dx;
    pendingMoveDy += dy;
    if (!moveRafId) {
      moveRafId = requestAnimationFrame(() => {
        moveRafId = 0;
        flushPendingMove();
      });
    }
  }

  let multiMode = null; // 'scroll' | 'pinch' | 'swipe-x' | 'three'
  let multiSwipeTriggered = false;

  let pendingClickTimer = null;
  let doubleTapHoldTimer = null;
  let longPressTimer = null;
  let badgeHideTimer = null;

  let isDoubleTapCandidate = false;
  let isDragActive = false;
  let heldDragLock = false;
  let rapidTapCount = 0;
  let rapidTapDeadline = 0;

  function showPadBadge(text, sticky = false) {
    clearTimeout(badgeHideTimer);
    if (!text) {
      gestureBadge.hidden = true;
      return;
    }
    gestureBadge.textContent = text;
    gestureBadge.hidden = false;
    if (!sticky) {
      badgeHideTimer = setTimeout(() => {
        if (!isDragActive && !heldDragLock) {
          gestureBadge.hidden = true;
        }
      }, 1100);
    }
  }

  function updateDragVisuals() {
    const dragging = isDragActive || heldDragLock;
    touchpad.classList.toggle('is-dragging', dragging);
    if (dragLockBtn) {
      dragLockBtn.setAttribute('aria-pressed', String(heldDragLock));
      dragLockBtn.classList.toggle('is-locked', heldDragLock);
    }
    if (dragging) {
      showPadBadge('ЛКМ зажата — тащи', true);
    } else {
      showPadBadge('');
    }
  }

  function cancelPendingSingleClick() {
    if (pendingClickTimer) {
      clearTimeout(pendingClickTimer);
      pendingClickTimer = null;
    }
  }

  function cancelHoldTimers() {
    clearTimeout(doubleTapHoldTimer);
    clearTimeout(longPressTimer);
    doubleTapHoldTimer = null;
    longPressTimer = null;
  }

  function releaseHeldMouse() {
    flushPendingMove();
    cancelHoldTimers();
    cancelPendingSingleClick();
    activePointers.clear();
    accumX = 0;
    accumY = 0;
    prevCentroid = null;
    startCentroid = null;
    touchpad.classList.remove('is-active');
    isDoubleTapCandidate = false;

    const wasHeld = isDragActive || heldDragLock;
    isDragActive = false;
    heldDragLock = false;
    updateDragVisuals();

    if (wasHeld) {
      sendReliable(
        { type: 'mouse_up', button: 'left' },
        '/api/input/mouse',
        { kind: 'up', button: 'left' }
      ).catch(() => {});
    }
  }

  function forceUnstickInput(showBadgeLabel = false) {
    releaseHeldMouse();
    ensureAlive();
    sendWs({ type: 'reset_input' });
    if (showBadgeLabel) {
      haptic();
      showPadBadge('Мышь сброшена ✓');
    }
  }

  function activateDrag() {
    if (isDragActive || heldDragLock) return;
    flushPendingMove();
    cancelHoldTimers();
    cancelPendingSingleClick();
    isDoubleTapCandidate = false;
    isDragActive = true;
    updateDragVisuals();
    haptic();
    sendWs({ type: 'mouse_down', button: 'left' });
  }

  function sendKey(key, badgeLabel) {
    haptic();
    if (badgeLabel) showPadBadge(badgeLabel);
    sendReliable({ type: 'key', key }, '/api/input/key', { key }).catch(() => {});
  }

  function getCentroid() {
    let x = 0;
    let y = 0;
    for (const p of activePointers.values()) {
      x += p.x;
      y += p.y;
    }
    const n = activePointers.size || 1;
    return { x: x / n, y: y / n };
  }

  function getTwoFingerDistance() {
    if (activePointers.size < 2) return 0;
    const it = activePointers.values();
    const p1 = it.next().value;
    const p2 = it.next().value;
    return Math.hypot(p2.x - p1.x, p2.y - p1.y);
  }

  // Prevent tapping optional floating button inside touchpad from triggering pointer events
  gesturesHelpBtn?.addEventListener('pointerdown', (e) => {
    e.stopPropagation();
  });

  touchpad.addEventListener('contextmenu', (e) => {
    e.preventDefault();
  });

  touchpad.addEventListener('pointerdown', (e) => {
    ensureAlive();
    try { touchpad.setPointerCapture(e.pointerId); } catch {}
    const now = performance.now();

    for (const [pid, info] of activePointers.entries()) {
      if (now - info.ts > 4000) {
        activePointers.delete(pid);
      }
    }

    if (activePointers.size === 0) {
      gestureStartTime = now;
      maxPointerCount = 0;
      movedDistance = 0;
      accumX = 0;
      accumY = 0;
      accumScroll = 0;
      accumPinch = 0;
      multiMode = null;
      multiSwipeTriggered = false;
      cancelHoldTimers();

      if (!heldDragLock && pendingClickTimer) {
        // Second tap arrived inside double-tap window: cancel Click #1 so titlebar never toggles!
        cancelPendingSingleClick();
        isDoubleTapCandidate = true;
        doubleTapHoldTimer = setTimeout(() => {
          if (isDoubleTapCandidate && activePointers.size === 1) {
            activateDrag();
          }
        }, DOUBLE_TAP_HOLD_MS);
      } else if (!heldDragLock) {
        isDoubleTapCandidate = false;
        longPressTimer = setTimeout(() => {
          if (activePointers.size === 1 && movedDistance < 6 && !isDragActive) {
            activateDrag();
          }
        }, LONG_PRESS_DRAG_MS);
      }
    } else {
      cancelHoldTimers();
      cancelPendingSingleClick();
      isDoubleTapCandidate = false;
    }

    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY, ts: now });
    maxPointerCount = Math.max(maxPointerCount, activePointers.size);
    prevCentroid = getCentroid();
    startCentroid = { ...prevCentroid };

    if (activePointers.size === 2) {
      gestureStartTime = now;
      startPinchDist = getTwoFingerDistance();
      prevPinchDist = startPinchDist;
      const rect = touchpad.getBoundingClientRect();
      const isLandscape = window.innerWidth > window.innerHeight;
      const zoneRatio = isLandscape ? 0.45 : 0.54;
      startedInBottomZone = rect.height > 0 && startCentroid.y >= rect.top + rect.height * zoneRatio;
    } else if (activePointers.size === 1) {
      startedInBottomZone = false;
    }

    touchpad.classList.add('is-active');
  });

  touchpad.addEventListener('pointermove', (e) => {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY, ts: performance.now() });

    const c = getCentroid();
    if (!prevCentroid) {
      prevCentroid = c;
      return;
    }

    const dxRaw = c.x - prevCentroid.x;
    const dyRaw = c.y - prevCentroid.y;
    prevCentroid = c;
    movedDistance += Math.hypot(dxRaw, dyRaw);

    if (movedDistance >= 6 && longPressTimer) {
      clearTimeout(longPressTimer);
      longPressTimer = null;
    }

    if (isDoubleTapCandidate && activePointers.size === 1 && movedDistance >= 4) {
      activateDrag();
    }

    const prefs = getPrefs();

    if (activePointers.size === 1 && maxPointerCount === 1) {
      const speed = Math.hypot(dxRaw, dyRaw);
      const accel = speed > 10 ? 1.65 : speed > 4 ? 1.25 : 0.95;
      const factor = accel * prefs.sensitivity;
      accumX += dxRaw * factor;
      accumY += dyRaw * factor;
      const sendDx = Math.trunc(accumX);
      const sendDy = Math.trunc(accumY);
      if (sendDx !== 0 || sendDy !== 0) {
        accumX -= sendDx;
        accumY -= sendDy;
        queueMouseMove(sendDx, sendDy);
      }
      return;
    }

    if (activePointers.size === 2 && maxPointerCount === 2) {
      flushPendingMove();
      const currDist = getTwoFingerDistance();
      const totalDx = startCentroid ? c.x - startCentroid.x : 0;
      const totalDy = startCentroid ? c.y - startCentroid.y : 0;
      const totalPinchDelta = currDist - startPinchDist;
      const axiomEnabled = Boolean(isAxiomMode?.());
      const gestureMs = performance.now() - gestureStartTime;

      if (!multiMode) {
        const upDominant = totalDy < 0 && Math.abs(totalDy) > Math.abs(totalDx) * 1.15;
        const canAxiomBack = axiomEnabled && upDominant && (startedInBottomZone || gestureMs < 320);

        if (Math.abs(totalPinchDelta) > 18 && Math.abs(totalPinchDelta) > Math.hypot(totalDx, totalDy) * 1.25) {
          multiMode = 'pinch';
        } else if (canAxiomBack && totalDy <= -20) {
          multiMode = 'axiom-back';
        } else if (!axiomEnabled && Math.abs(totalDx) > 28 && Math.abs(totalDx) > Math.abs(totalDy) * 1.5) {
          multiMode = 'swipe-x';
        } else if (Math.abs(totalDy) > 10 && !(canAxiomBack && totalDy > -20)) {
          multiMode = 'scroll';
        }
      }

      if (multiMode === 'pinch') {
        const dPinch = currDist - prevPinchDist;
        accumPinch += dPinch * 3.5;
        const zoomStep = Math.trunc(accumPinch);
        if (Math.abs(zoomStep) >= 60) {
          accumPinch -= zoomStep;
          sendWs({ type: 'mouse_zoom', delta: zoomStep });
          showPadBadge(zoomStep > 0 ? 'Масштаб +' : 'Масштаб −');
        }
      } else if (multiMode === 'axiom-back') {
        if (!multiSwipeTriggered && totalDy <= -42) {
          multiSwipeTriggered = true;
          sendKey('alt_left', '← Назад');
        }
      } else if (multiMode === 'swipe-x') {
        if (!multiSwipeTriggered && Math.abs(totalDx) >= 56) {
          multiSwipeTriggered = true;
          if (totalDx < 0) sendKey('alt_left', '← Назад');
          else sendKey('alt_right', 'Вперёд →');
        }
      } else if (multiMode === 'scroll') {
        const direction = prefs.invertScroll ? -1 : 1;
        accumScroll += dyRaw * 4.8 * direction;
        const wheel = Math.trunc(accumScroll);
        if (Math.abs(wheel) >= 40) {
          accumScroll -= wheel;
          sendWs({ type: 'mouse_scroll', delta: wheel });
        }
      }

      prevPinchDist = currDist;
      return;
    }

    if (activePointers.size >= 3) {
      multiMode = 'three';
      if (!multiSwipeTriggered && startCentroid) {
        const totalDx = c.x - startCentroid.x;
        const totalDy = c.y - startCentroid.y;
        if (totalDy < -52 && Math.abs(totalDy) > Math.abs(totalDx)) {
          multiSwipeTriggered = true;
          sendKey('win_tab', 'Обзор окон');
        } else if (totalDy > 52 && Math.abs(totalDy) > Math.abs(totalDx)) {
          multiSwipeTriggered = true;
          sendKey('win_d', 'Рабочий стол');
        } else if (Math.abs(totalDx) > 56 && Math.abs(totalDx) > Math.abs(totalDy)) {
          multiSwipeTriggered = true;
          sendKey('alt_tab', 'Окно ⇄');
        }
      }
    }
  });

  function onPointerFinish(e) {
    flushPendingMove();
    if (!activePointers.has(e.pointerId)) return;
    activePointers.delete(e.pointerId);

    if (activePointers.size > 0) {
      prevCentroid = getCentroid();
      return;
    }

    touchpad.classList.remove('is-active');
    prevCentroid = null;
    startCentroid = null;
    cancelHoldTimers();

    if (e.type === 'pointercancel') {
      releaseHeldMouse();
      return;
    }

    if (isDragActive) {
      isDragActive = false;
      updateDragVisuals();
      sendReliable(
        { type: 'mouse_up', button: 'left' },
        '/api/input/mouse',
        { kind: 'up', button: 'left' }
      ).catch(() => {});
      return;
    }

    const elapsed = performance.now() - gestureStartTime;
    const isShortTap = elapsed < 250 && movedDistance < 10;

    if (isShortTap) {
      if (heldDragLock) {
        releaseHeldMouse();
        return;
      }

      if (maxPointerCount === 3) {
        sendKey('play_pause', '⏯ Пауза / Плей');
        return;
      }

      if (maxPointerCount === 2) {
        haptic();
        showPadBadge('ПКМ');
        sendReliable(
          { type: 'mouse_click', button: 'right' },
          '/api/input/mouse',
          { kind: 'click', button: 'right' }
        ).catch(() => {});
        return;
      }

      if (maxPointerCount === 1) {
        const nowTap = performance.now();
        if (nowTap <= rapidTapDeadline) rapidTapCount += 1;
        else rapidTapCount = 1;
        rapidTapDeadline = nowTap + 650;

        if (rapidTapCount >= 4) {
          rapidTapCount = 0;
          cancelPendingSingleClick();
          isDoubleTapCandidate = false;
          forceUnstickInput(true);
          return;
        }
      }

      if (isDoubleTapCandidate) {
        isDoubleTapCandidate = false;
        haptic();
        if (onDoubleTap?.()) {
          showPadBadge('Pulse');
          return;
        }
        showPadBadge('2× Клик');
        sendReliable(
          { type: 'mouse_click', button: 'double' },
          '/api/input/mouse',
          { kind: 'click', button: 'double' }
        ).catch(() => {});
        return;
      }

      // Wait briefly before firing single left-click so tap+drag never triggers accidental double-click
      cancelPendingSingleClick();
      pendingClickTimer = setTimeout(() => {
        pendingClickTimer = null;
        haptic();
        sendReliable(
          { type: 'mouse_click', button: 'left' },
          '/api/input/mouse',
          { kind: 'click', button: 'left' }
        ).catch(() => {});
      }, SINGLE_TAP_WINDOW_MS);
    } else {
      isDoubleTapCandidate = false;
    }
  }

  touchpad.addEventListener('pointerup', onPointerFinish);
  touchpad.addEventListener('pointercancel', onPointerFinish);
  touchpad.addEventListener('lostpointercapture', onPointerFinish);

  dragLockBtn?.addEventListener('click', () => {
    haptic();
    if (heldDragLock) {
      releaseHeldMouse();
    } else {
      heldDragLock = true;
      updateDragVisuals();
      sendReliable(
        { type: 'mouse_down', button: 'left' },
        '/api/input/mouse',
        { kind: 'down', button: 'left' }
      ).catch(() => {});
    }
  });

  document.querySelectorAll('[data-click]').forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      forceUnstickInput(false);
      const button = btn.dataset.click;
      sendReliable(
        { type: 'mouse_click', button },
        '/api/input/mouse',
        { kind: 'click', button }
      ).catch(() => {});
    });
  });

  gesturesHelpBtn?.addEventListener('click', () => {
    haptic();
    gesturesDialog?.showModal();
  });
  gesturesDialog?.addEventListener('close', () => {
    gesturesDialog.returnValue = '';
  });
  if (gesturesDialog) attachDialogLightDismissFallback(gesturesDialog);

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') releaseHeldMouse();
  });
  window.addEventListener('pagehide', releaseHeldMouse);

  return { releaseHeldMouse };
}
