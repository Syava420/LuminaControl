import { attachDialogLightDismissFallback } from './settings.js';

export function initTouchpad({ sendWs, sendReliable, getPrefs, ensureAlive, haptic }) {
  const touchpad = document.getElementById('touchpad');
  const dragLockBtn = document.getElementById('dragLockBtn');
  const gesturesHelpBtn = document.getElementById('gesturesHelpBtn');
  const gesturesDialog = document.getElementById('gesturesDialog');

  const activePointers = new Map();
  let gestureStartTime = 0;
  let maxPointerCount = 0;
  let movedDistance = 0;
  let prevCentroid = null;
  let accumX = 0;
  let accumY = 0;
  let accumScroll = 0;

  let lastSingleTapTime = 0;
  let potentialTapDrag = false;
  let isTapDragging = false;
  let heldDragLock = false;
  let tapDragHoldTimer = null;

  function updateDragVisuals() {
    const dragging = isTapDragging || heldDragLock;
    touchpad.classList.toggle('is-dragging', dragging);
    dragLockBtn.setAttribute('aria-pressed', String(heldDragLock));
    dragLockBtn.classList.toggle('is-locked', heldDragLock);
  }

  function releaseHeldMouse() {
    clearTimeout(tapDragHoldTimer);
    tapDragHoldTimer = null;
    potentialTapDrag = false;

    const wasHeld = isTapDragging || heldDragLock;
    isTapDragging = false;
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

  function beginTapDrag() {
    if (isTapDragging || heldDragLock) return;
    clearTimeout(tapDragHoldTimer);
    tapDragHoldTimer = null;
    potentialTapDrag = false;
    isTapDragging = true;
    lastSingleTapTime = 0;
    updateDragVisuals();
    haptic();
    sendWs({ type: 'mouse_down', button: 'left' });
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

  touchpad.addEventListener('pointerdown', (e) => {
    ensureAlive();
    touchpad.setPointerCapture(e.pointerId);

    const now = performance.now();
    if (activePointers.size === 0) {
      gestureStartTime = now;
      maxPointerCount = 0;
      movedDistance = 0;
      accumX = 0;
      accumY = 0;
      accumScroll = 0;

      potentialTapDrag = !heldDragLock && (now - lastSingleTapTime <= 320);
      if (potentialTapDrag) {
        tapDragHoldTimer = setTimeout(() => {
          if (potentialTapDrag && activePointers.size === 1) {
            beginTapDrag();
          }
        }, 145);
      }
    } else {
      clearTimeout(tapDragHoldTimer);
      tapDragHoldTimer = null;
      potentialTapDrag = false;
    }

    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    maxPointerCount = Math.max(maxPointerCount, activePointers.size);
    prevCentroid = getCentroid();
    touchpad.classList.add('is-active');
  });

  touchpad.addEventListener('pointermove', (e) => {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    const c = getCentroid();
    if (!prevCentroid) {
      prevCentroid = c;
      return;
    }

    const dxRaw = c.x - prevCentroid.x;
    const dyRaw = c.y - prevCentroid.y;
    prevCentroid = c;
    movedDistance += Math.hypot(dxRaw, dyRaw);

    if (potentialTapDrag && activePointers.size === 1 && movedDistance >= 4) {
      beginTapDrag();
    }

    const prefs = getPrefs();
    if (activePointers.size === 1) {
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
        sendWs({ type: 'mouse_move', dx: sendDx, dy: sendDy });
      }
    } else if (activePointers.size >= 2) {
      const direction = prefs.invertScroll ? -1 : 1;
      accumScroll += dyRaw * 4.5 * direction;
      const wheel = Math.trunc(accumScroll);
      if (Math.abs(wheel) >= 40) {
        accumScroll -= wheel;
        sendWs({ type: 'mouse_scroll', delta: wheel });
      }
    }
  });

  function onPointerFinish(e) {
    if (!activePointers.has(e.pointerId)) return;
    activePointers.delete(e.pointerId);

    if (activePointers.size > 0) {
      prevCentroid = getCentroid();
      return;
    }

    touchpad.classList.remove('is-active');
    prevCentroid = null;
    clearTimeout(tapDragHoldTimer);
    tapDragHoldTimer = null;

    if (e.type === 'pointercancel') {
      releaseHeldMouse();
      return;
    }

    if (isTapDragging) {
      isTapDragging = false;
      updateDragVisuals();
      sendReliable(
        { type: 'mouse_up', button: 'left' },
        '/api/input/mouse',
        { kind: 'up', button: 'left' }
      ).catch(() => {});
      return;
    }

    const now = performance.now();
    const elapsed = now - gestureStartTime;
    const isShortTap = elapsed < 260 && movedDistance < 10;

    if (isShortTap) {
      if (heldDragLock) {
        releaseHeldMouse();
        return;
      }

      haptic();
      if (maxPointerCount >= 2) {
        lastSingleTapTime = 0;
        potentialTapDrag = false;
        sendReliable(
          { type: 'mouse_click', button: 'right' },
          '/api/input/mouse',
          { kind: 'click', button: 'right' }
        ).catch(() => {});
      } else {
        const wasSecondTap = potentialTapDrag;
        potentialTapDrag = false;
        lastSingleTapTime = wasSecondTap ? 0 : now;
        sendReliable(
          { type: 'mouse_click', button: 'left' },
          '/api/input/mouse',
          { kind: 'click', button: 'left' }
        ).catch(() => {});
      }
    } else {
      potentialTapDrag = false;
      lastSingleTapTime = 0;
    }
  }

  touchpad.addEventListener('pointerup', onPointerFinish);
  touchpad.addEventListener('pointercancel', onPointerFinish);

  dragLockBtn.addEventListener('click', () => {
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
      if (heldDragLock) releaseHeldMouse();
      const button = btn.dataset.click;
      sendReliable(
        { type: 'mouse_click', button },
        '/api/input/mouse',
        { kind: 'click', button }
      ).catch(() => {});
    });
  });

  gesturesHelpBtn.addEventListener('click', () => {
    haptic();
    gesturesDialog.showModal();
  });
  gesturesDialog.addEventListener('close', () => {
    gesturesDialog.returnValue = '';
  });
  attachDialogLightDismissFallback(gesturesDialog);

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') releaseHeldMouse();
  });
  window.addEventListener('pagehide', releaseHeldMouse);

  return { releaseHeldMouse };
}
