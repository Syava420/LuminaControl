import { attachDialogLightDismissFallback } from './settings.js';

function isSafeHttpUrl(url) {
  if (!url) return false;
  try {
    const u = new URL(url);
    return u.protocol === 'http:' || u.protocol === 'https:';
  } catch {
    return false;
  }
}

export function bindBubbleGestures(
  bubbleEl,
  { allowTapOpen = false, ignoreSelector = 'a, .chat-upload-action', onOpenMenu, onPrimaryTap } = {}
) {
  let pressTimer = null;
  let animTimer = null;
  let pointerId = null;
  let startX = 0;
  let startY = 0;
  let longPressFired = false;
  let moved = false;

  const clearTimers = () => {
    clearTimeout(animTimer);
    clearTimeout(pressTimer);
    animTimer = null;
    pressTimer = null;
    bubbleEl.classList.remove('is-pressing');
  };

  const markLongPressed = () => {
    bubbleEl.dataset.longPressed = '1';
    setTimeout(() => { delete bubbleEl.dataset.longPressed; }, 450);
  };

  bubbleEl.addEventListener('pointerdown', (e) => {
    if (e.button === 2) return;
    if (ignoreSelector && e.target.closest(ignoreSelector)) return;
    pointerId = e.pointerId;
    startX = e.clientX;
    startY = e.clientY;
    moved = false;
    longPressFired = false;
    clearTimers();

    animTimer = setTimeout(() => {
      animTimer = null;
      if (!moved && pointerId === e.pointerId) {
        bubbleEl.classList.add('is-pressing');
      }
    }, 80);

    pressTimer = setTimeout(() => {
      pressTimer = null;
      if (!moved) {
        longPressFired = true;
        bubbleEl.classList.remove('is-pressing');
        bubbleEl.classList.remove('is-popped');
        void bubbleEl.offsetWidth;
        bubbleEl.classList.add('is-popped');
        setTimeout(() => bubbleEl.classList.remove('is-popped'), 260);
        markLongPressed();
        onOpenMenu?.(bubbleEl);
      }
    }, 350);
  });

  bubbleEl.addEventListener('pointermove', (e) => {
    if (pointerId !== e.pointerId) return;
    if (Math.hypot(e.clientX - startX, e.clientY - startY) > 8) {
      moved = true;
      clearTimers();
    }
  });

  const endPointer = (e) => {
    if (pointerId !== e.pointerId) return;
    const wasLong = longPressFired;
    const wasMoved = moved;
    pointerId = null;
    clearTimers();
    if (wasLong || wasMoved) return;
    if (ignoreSelector && e.target.closest(ignoreSelector)) return;
    if (typeof onPrimaryTap === 'function') {
      onPrimaryTap(e);
    } else if (allowTapOpen) {
      onOpenMenu?.(bubbleEl);
    }
  };

  bubbleEl.addEventListener('pointerup', endPointer);
  bubbleEl.addEventListener('pointercancel', () => { pointerId = null; clearTimers(); });
  bubbleEl.addEventListener('contextmenu', (e) => {
    if (e.target.closest('a')) return;
    e.preventDefault();
    clearTimers();
    markLongPressed();
    onOpenMenu?.(bubbleEl);
  });
}

export function createChatOverlays({
  token,
  haptic,
  isChatOnlyFn,
  getMyDeviceName,
  onCopyText,
  onCopyToPc,
  onOpenUrlOnPc,
  onShowFileQr,
  onDeleteItem,
  onOpenDeviceDialog,
  onClearChat,
  onBackToRemote
}) {
  const ctxDialog = document.getElementById('dropContextDialog');
  const ctxPreview = document.getElementById('dropContextPreview');
  const ctxActions = document.getElementById('dropContextActions');
  attachDialogLightDismissFallback(ctxDialog);

  const lightboxDialog = document.getElementById('dropLightboxDialog');
  const lightboxStage = document.getElementById('dropLightboxStage');
  const lightboxImg = document.getElementById('dropLightboxImg');
  const lightboxTitle = document.getElementById('dropLightboxTitle');
  const lightboxCounter = document.getElementById('dropLightboxCounter');
  const lightboxDownload = document.getElementById('dropLightboxDownload');
  const lightboxPrev = document.getElementById('dropLightboxPrev');
  const lightboxNext = document.getElementById('dropLightboxNext');
  attachDialogLightDismissFallback(lightboxDialog);

  const menuBtn = document.getElementById('dropMenuBtn');
  const moreMenu = document.getElementById('dropMoreMenu');
  const deviceBadge = document.getElementById('dropDeviceNameBadge');
  const nativeGroup = document.getElementById('dropNativeMenuGroup');
  const backBtn = document.getElementById('dropBackRemoteBtn');

  let galleryImages = [];
  let galleryIndex = 0;

  function buildDownloadUrl(itemId, download) {
    const q = new URLSearchParams({ token });
    if (download) q.set('download', '1');
    return `/api/drop/files/${encodeURIComponent(itemId)}?${q.toString()}`;
  }

  function triggerFileDownload(item) {
    try {
      if (typeof window.LuminaNative?.tryOpenCachedFile === 'function') {
        const opened = window.LuminaNative.tryOpenCachedFile(item.fileName || '', Number(item.sizeBytes || 0));
        if (opened) return;
      }
    } catch {}
    const a = document.createElement('a');
    a.href = buildDownloadUrl(item.id, true);
    a.download = item.fileName || 'file';
    document.body.appendChild(a);
    a.click();
    a.remove();
  }

  function addContextAction(label, isDanger, onSelect) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = `tg-context-action${isDanger ? ' is-danger' : ''}`;
    btn.textContent = label;
    btn.addEventListener('click', () => {
      haptic?.();
      ctxDialog?.close();
      onSelect?.();
    });
    ctxActions?.appendChild(btn);
  }

  function openContextMenu(item, albumItems = null) {
    if (!ctxDialog || !ctxActions) return;
    haptic?.();
    ctxActions.replaceChildren();
    const targets = Array.isArray(albumItems) && albumItems.length ? albumItems : [item];
    const primary = targets[0];

    const isBinary = primary.kind === 'file' || primary.kind === 'image';
    const isPhoto = primary.kind === 'image' || Boolean(primary.previewable);

    if (ctxPreview) {
      if (targets.length > 1) {
        ctxPreview.textContent = `Альбом · ${targets.length} фото`;
      } else if (isBinary) {
        ctxPreview.textContent = primary.fileName || (isPhoto ? 'Фото' : 'Файл');
      } else {
        ctxPreview.textContent = (primary.textContent ?? primary.title ?? '').trim().slice(0, 80) || 'Сообщение';
      }
    }

    if (isBinary) {
      addContextAction('Скачать', false, () => triggerFileDownload(primary));
      if (targets.length === 1 && isPhoto) {
        addContextAction('Открыть фото', false, () => openLightbox(primary.id));
      } else if (targets.length === 1 && !isChatOnlyFn()) {
        addContextAction('Открыть на ПК', false, () => {
          const url = `${location.origin}${buildDownloadUrl(primary.id, false)}`;
          onOpenUrlOnPc?.(url);
        });
      }
      if (targets.length === 1) {
        addContextAction('QR для скачивания', false, () => onShowFileQr?.(primary.id));
      }
    } else {
      const textVal = primary.textContent ?? primary.title ?? '';
      if (textVal) {
        addContextAction('Копировать', false, () => onCopyText?.(textVal));
        if (!isChatOnlyFn()) {
          addContextAction('В буфер ПК', false, () => onCopyToPc?.(textVal));
          if ((primary.isUrl || primary.kind === 'link') && isSafeHttpUrl(textVal.trim())) {
            addContextAction('Открыть в браузере ПК', false, () => onOpenUrlOnPc?.(textVal.trim()));
          }
        }
      }
    }

    addContextAction(targets.length > 1 ? `Удалить (${targets.length})` : 'Удалить', true, async () => {
      for (const t of targets) {
        await onDeleteItem?.(t.id);
      }
    });

    if (!ctxDialog.open) {
      ctxDialog.classList.remove('is-opening');
      ctxDialog.showModal();
      void ctxDialog.offsetWidth;
      ctxDialog.classList.add('is-opening');
    }
  }

  function setGallery(images) {
    galleryImages = Array.isArray(images) ? images : [];
  }

  function renderLightboxCurrent() {
    const item = galleryImages[galleryIndex];
    if (!item || !lightboxImg) return;
    lightboxImg.src = buildDownloadUrl(item.id, false);
    lightboxImg.alt = item.fileName || 'Изображение';
    if (lightboxTitle) lightboxTitle.textContent = item.fileName || 'Фото';
    if (lightboxCounter) {
      lightboxCounter.textContent = galleryImages.length > 1 ? `${galleryIndex + 1} / ${galleryImages.length}` : '';
    }
    if (lightboxDownload) {
      lightboxDownload.href = buildDownloadUrl(item.id, true);
      lightboxDownload.download = item.fileName || 'photo.jpg';
    }
    if (lightboxPrev) lightboxPrev.hidden = galleryImages.length <= 1;
    if (lightboxNext) lightboxNext.hidden = galleryImages.length <= 1;
  }

  function openLightbox(itemId) {
    const idx = galleryImages.findIndex((x) => x.id === itemId);
    if (idx < 0 || !lightboxDialog) return;
    galleryIndex = idx;
    renderLightboxCurrent();
    if (!lightboxDialog.open) lightboxDialog.showModal();
  }

  function stepGallery(delta) {
    if (galleryImages.length <= 1) return;
    galleryIndex = (galleryIndex + delta + galleryImages.length) % galleryImages.length;
    renderLightboxCurrent();
  }

  lightboxPrev?.addEventListener('click', () => stepGallery(-1));
  lightboxNext?.addEventListener('click', () => stepGallery(1));
  if (lightboxStage) {
    let sx = 0;
    lightboxStage.addEventListener('touchstart', (e) => { sx = e.touches[0]?.clientX || 0; }, { passive: true });
    lightboxStage.addEventListener('touchend', (e) => {
      const dx = (e.changedTouches[0]?.clientX || 0) - sx;
      if (Math.abs(dx) > 48) stepGallery(dx < 0 ? 1 : -1);
    }, { passive: true });
  }

  // Dropdown ⋮ Menu & Android Native Bridge
  function getNativeBridgeState() {
    try {
      const api = window.LuminaNative;
      if (!api || typeof api.getStateJson !== 'function') return null;
      return JSON.parse(api.getStateJson() || '{}');
    } catch {
      return null;
    }
  }

  function syncMenuState() {
    if (deviceBadge) deviceBadge.textContent = getMyDeviceName?.() || 'Телефон';
    const nativeState = getNativeBridgeState();
    if (!nativeGroup) return null;
    if (!nativeState) {
      nativeGroup.hidden = true;
      return null;
    }
    nativeGroup.hidden = false;
    nativeGroup.querySelectorAll('[data-native-mode]').forEach((btn) => {
      const active = btn.dataset.nativeMode === nativeState.mode;
      btn.classList.toggle('is-active', active);
    });
    return nativeState;
  }

  function closeMoreMenu() {
    if (!moreMenu || moreMenu.hidden) return;
    moreMenu.hidden = true;
    menuBtn?.setAttribute('aria-expanded', 'false');
  }

  menuBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    haptic?.();
    if (!moreMenu) return;
    const willOpen = moreMenu.hidden;
    if (willOpen) syncMenuState();
    moreMenu.hidden = !willOpen;
    menuBtn.setAttribute('aria-expanded', String(willOpen));
  });

  moreMenu?.addEventListener('click', (e) => {
    const item = e.target.closest('button');
    if (!item) return;
    haptic?.();
    closeMoreMenu();
    const act = item.dataset.menuAction;
    if (act === 'device-name') onOpenDeviceDialog?.();
    else if (act === 'clear-chat') onClearChat?.();

    const mode = item.dataset.nativeMode;
    if (mode && typeof window.LuminaNative?.setMode === 'function') {
      window.LuminaNative.setMode(mode);
    }
    const nativeAct = item.dataset.nativeAction;
    if (nativeAct === 'scan-qr' && typeof window.LuminaNative?.scanPcQr === 'function') {
      window.LuminaNative.scanPcQr();
    } else if (nativeAct === 'setup-pc' && typeof window.LuminaNative?.openPcSetup === 'function') {
      window.LuminaNative.openPcSetup();
    }
  });

  document.addEventListener('pointerdown', (e) => {
    if (!moreMenu || moreMenu.hidden) return;
    if (!moreMenu.contains(e.target) && !menuBtn?.contains(e.target)) {
      closeMoreMenu();
    }
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeMoreMenu();
  });

  backBtn?.addEventListener('click', () => {
    haptic?.();
    onBackToRemote?.();
  });

  return {
    setGallery,
    openLightbox,
    openContextMenu,
    triggerFileDownload,
    buildDownloadUrl,
    syncMenuState,
    getNativeBridgeState
  };
}
