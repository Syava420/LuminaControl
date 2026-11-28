function clamp(val, min, max) {
  return Math.min(max, Math.max(min, val));
}

export function createScreenViewport({ haptic, onStreamParamChange, onQuickMouseClick }) {
  const screenInlineWrap = document.getElementById('screenInlineWrap');
  const screenStage = document.getElementById('screenStage');
  const screenRotator = document.getElementById('screenRotator');
  const screenCanvasWrap = document.getElementById('screenCanvasWrap');
  const screenCanvas = document.getElementById('screenCanvas');
  const screenBadge = document.getElementById('screenBadge');
  const screenHint = document.getElementById('screenHintOverlay');
  const screenZoomResetBtn = document.getElementById('screenZoomResetBtn');
  const screenExpandBtn = document.getElementById('screenExpandBtn');
  const screenRipple = document.getElementById('screenClickRipple');

  const screenDialog = document.getElementById('screenDialog');
  const screenFullHost = document.getElementById('screenFullHost');
  const screenFullZoomResetBtn = document.getElementById('screenFullZoomResetBtn');
  const screenRotateBtn = document.getElementById('screenRotateBtn');
  const screenFullLeftBtn = document.getElementById('screenFullLeftBtn');
  const screenFullDoubleBtn = document.getElementById('screenFullDoubleBtn');
  const screenFullRightBtn = document.getElementById('screenFullRightBtn');
  const screenCloseBtn = document.getElementById('screenCloseBtn');

  const ctx = screenCanvas?.getContext('2d', { alpha: false });

  let isFullscreen = false;
  let screenEnteredOsFullscreen = false;
  let isRotated90 = false;

  let imgWidth = 960;
  let imgHeight = 600;
  let effW = 320;
  let effH = 200;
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

  function reparentStage(targetParent) {
    if (!targetParent || !screenStage || screenStage.parentElement === targetParent) return;
    if ('moveBefore' in Element.prototype) {
      try {
        targetParent.moveBefore(screenStage, null);
        return;
      } catch {}
    }
    targetParent.appendChild(screenStage);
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
    if (!screenStage || effW <= 0 || effH <= 0) return;
    const scaledW = fitW * zoom;
    const scaledH = fitH * zoom;

    panX = scaledW <= effW
      ? (effW - scaledW) / 2 - baseX
      : clamp(panX, effW - scaledW - baseX, -baseX);

    panY = scaledH <= effH
      ? (effH - scaledH) / 2 - baseY
      : clamp(panY, effH - scaledH - baseY, -baseY);

    applyTransformVars();
  }

  function layoutFit() {
    if (!screenStage) return;
    const rawW = screenStage.clientWidth;
    const rawH = screenStage.clientHeight;
    if (rawW <= 0 || rawH <= 0) return;

    effW = isRotated90 ? rawH : rawW;
    effH = isRotated90 ? rawW : rawH;
    if (screenRotator) {
      screenRotator.style.setProperty('--rot-w', `${effW}px`);
      screenRotator.style.setProperty('--rot-h', `${effH}px`);
    }

    const scale = Math.min(effW / imgWidth, effH / imgHeight);
    fitW = Math.max(1, imgWidth * scale);
    fitH = Math.max(1, imgHeight * scale);
    baseX = (effW - fitW) / 2;
    baseY = (effH - fitH) / 2;
    clampPan();
  }

  function resetZoom() {
    zoom = 1;
    panX = 0;
    panY = 0;
    clampPan();
  }

  function setRotated(nextRotated) {
    const next = Boolean(nextRotated);
    const changed = isRotated90 !== next;
    isRotated90 = next;
    screenStage?.toggleAttribute('data-rotated', isRotated90);
    if (screenRotateBtn) {
      screenRotateBtn.setAttribute('aria-pressed', String(isRotated90));
      screenRotateBtn.classList.toggle('screen-rotate-active', isRotated90);
    }
    if (changed) resetZoom();
    requestAnimationFrame(layoutFit);
  }

  function toRotDelta(dx, dy) {
    return isRotated90 ? { x: dy, y: -dx } : { x: dx, y: dy };
  }

  function toRotPoint(clientX, clientY) {
    const stRect = screenStage.getBoundingClientRect();
    if (!isRotated90) {
      return { x: clientX - stRect.left, y: clientY - stRect.top };
    }
    return { x: clientY - stRect.top, y: stRect.right - clientX };
  }

  function resolveNormFromClient(clientX, clientY) {
    if (!screenCanvas) return null;
    const rect = screenCanvas.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    if (clientX < rect.left - 12 || clientX > rect.right + 12 ||
        clientY < rect.top - 12 || clientY > rect.bottom + 12) {
      return null;
    }
    if (isRotated90) {
      return {
        x: clamp((clientY - rect.top) / rect.height, 0, 1),
        y: clamp(1 - (clientX - rect.left) / rect.width, 0, 1)
      };
    }
    return {
      x: clamp((clientX - rect.left) / rect.width, 0, 1),
      y: clamp((clientY - rect.top) / rect.height, 0, 1)
    };
  }

  function panByRotDelta(rotDx, rotDy) {
    panX += rotDx;
    panY += rotDy;
    clampPan();
  }

  function applyPinchAndPan(midX, midY, midDx, midDy, distRatio) {
    const nextZoom = clamp(zoom * distRatio, 1, 4);
    if (nextZoom <= 1.03) {
      zoom = 1;
      panX = 0;
      panY = 0;
    } else {
      const contentX = (midX - baseX - panX) / zoom;
      const contentY = (midY - baseY - panY) / zoom;
      zoom = nextZoom;
      panX = midX - baseX - contentX * zoom + midDx;
      panY = midY - baseY - contentY * zoom + midDy;
    }
    clampPan();
  }

  function setHint(text) {
    hasDrawnFrame = false;
    if (screenHint) {
      screenHint.textContent = text;
      screenHint.hidden = false;
    }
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
      // Skip malformed/aborted intermediate frames
    } finally {
      decoding = false;
      if (pendingBlob) processDecodeQueue();
    }
  }

  function enqueueJpegSlice(jpegBytes) {
    pendingBlob = new Blob([jpegBytes], { type: 'image/jpeg' });
    processDecodeQueue();
  }

  function closeScreenFullscreen() {
    if (!isFullscreen) return;
    isFullscreen = false;
    const shouldExitOs = screenEnteredOsFullscreen;
    screenEnteredOsFullscreen = false;

    if (screenDialog) screenDialog.hidden = true;
    if (shouldExitOs && document.fullscreenElement && typeof document.exitFullscreen === 'function') {
      document.exitFullscreen().catch(() => {});
    }
    if (typeof screen?.orientation?.unlock === 'function') {
      try { screen.orientation.unlock(); } catch {}
    }
    setRotated(false);
    reparentStage(screenInlineWrap);
    requestAnimationFrame(layoutFit);
    onStreamParamChange?.();
  }

  screenZoomResetBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    haptic();
    resetZoom();
  });
  screenFullZoomResetBtn?.addEventListener('click', () => {
    haptic();
    resetZoom();
  });
  screenRotateBtn?.addEventListener('click', () => {
    haptic();
    setRotated(!isRotated90);
  });
  screenFullLeftBtn?.addEventListener('click', () => {
    haptic();
    onQuickMouseClick?.('left');
  });
  screenFullDoubleBtn?.addEventListener('click', () => {
    haptic();
    onQuickMouseClick?.('double');
  });
  screenFullRightBtn?.addEventListener('click', () => {
    haptic();
    onQuickMouseClick?.('right');
  });
  screenCloseBtn?.addEventListener('click', () => {
    haptic();
    closeScreenFullscreen();
  });

  screenExpandBtn?.addEventListener('click', async () => {
    if (!screenDialog || !screenFullHost || !screenStage) return;
    haptic();
    const hadOsFullscreen = Boolean(document.fullscreenElement);
    screenEnteredOsFullscreen = false;
    isFullscreen = true;
    reparentStage(screenFullHost);
    screenDialog.hidden = false;

    if (!hadOsFullscreen && typeof document.documentElement?.requestFullscreen === 'function') {
      try {
        await document.documentElement.requestFullscreen({ navigationUI: 'hide' });
      } catch {
        try { await document.documentElement.requestFullscreen(); } catch {}
      }
      screenEnteredOsFullscreen = document.fullscreenElement === document.documentElement;
    }

    if (typeof screen?.orientation?.lock === 'function') {
      try { await screen.orientation.lock('landscape'); } catch {}
    }
    setRotated(window.innerHeight > window.innerWidth * 1.1);
    requestAnimationFrame(layoutFit);
    onStreamParamChange?.();
  });

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && isFullscreen) {
      e.preventDefault();
      closeScreenFullscreen();
    }
  });

  document.addEventListener('fullscreenchange', () => {
    const active = Boolean(document.fullscreenElement);
    if (isFullscreen && screenEnteredOsFullscreen && !active) {
      screenEnteredOsFullscreen = false;
      closeScreenFullscreen();
      return;
    }
    if (isFullscreen) {
      if (window.innerWidth > window.innerHeight && isRotated90) {
        setRotated(false);
      } else {
        requestAnimationFrame(layoutFit);
      }
    }
  });

  if (typeof ResizeObserver === 'function' && screenStage) {
    new ResizeObserver(() => layoutFit()).observe(screenStage);
  }

  return {
    screenStage,
    getZoom: () => zoom,
    isFullscreen: () => isFullscreen,
    layoutFit,
    resetZoom,
    showBadge,
    showRipple,
    toRotDelta,
    toRotPoint,
    resolveNormFromClient,
    panByRotDelta,
    applyPinchAndPan,
    setHint,
    handleScreenError,
    enqueueJpegSlice
  };
}
