/*
 * Isolated UI helpers for WendyDrop bridge: SVG icons, progress ring, swipe gestures, and context menu.
 */
export function isApkFile(name) {
  return /\.apk$/i.test(String(name || '').trim());
}

export function isImageFile(name, mime) {
  if (String(mime || '').toLowerCase().startsWith('image/')) return true;
  return /\.(jpe?g|png|gif|webp|bmp|heic|avif)$/i.test(String(name || '').trim());
}

export function getFileExtBadge(name) {
  const m = String(name || '').trim().match(/\.([a-z0-9]{1,5})$/i);
  return m ? m[1].toUpperCase() : 'FILE';
}

export function triggerHaptic(ms = 12) {
  try {
    if (navigator.vibrate) navigator.vibrate(ms);
  } catch {}
}

export function getFileIconKind(name, mime) {
  const n = String(name || '').trim().toLowerCase();
  const m = String(mime || '').trim().toLowerCase();
  if (/\.apk$/.test(n)) return 'apk';
  if (/\.(zip|rar|7z|tar|gz|bz2|xz)$/.test(n)) return 'archive';
  if (m.startsWith('video/') || /\.(mp4|mkv|mov|webm|avi|3gp)$/.test(n)) return 'video';
  if (m.startsWith('audio/') || /\.(mp3|wav|ogg|flac|m4a|aac|opus)$/.test(n)) return 'audio';
  if (m.startsWith('image/') || /\.(jpe?g|png|gif|webp|bmp|heic|avif|svg)$/.test(n)) return 'image';
  if (/\.(js|ts|jsx|tsx|json|html|css|py|cs|kt|java|xml|yml|yaml|md|txt|log)$/.test(n)) return 'code';
  return 'doc';
}

export function createSvgIcon(kind, size = 18) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', String(size));
  svg.setAttribute('height', String(size));
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '2');
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  svg.setAttribute('aria-hidden', 'true');

  const add = (tag, attrs) => {
    const el = document.createElementNS(ns, tag);
    for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
    svg.appendChild(el);
  };

  switch (kind) {
    case 'download':
      add('path', { d: 'M12 4v11' });
      add('path', { d: 'M7 11l5 5 5-5' });
      add('path', { d: 'M5 19h14' });
      break;
    case 'apk':
      // Classic Android head silhouette
      add('path', { d: 'M5 16a7 7 0 0 1 14 0v2a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1v-2z' });
      add('path', { d: 'M8.5 9.8L6.5 6.5' });
      add('path', { d: 'M15.5 9.8l2-3.3' });
      add('circle', { cx: '9.5', cy: '14', r: '0.8', fill: 'currentColor', stroke: 'none' });
      add('circle', { cx: '14.5', cy: '14', r: '0.8', fill: 'currentColor', stroke: 'none' });
      break;
    case 'archive':
      // File archive with zipper teeth
      add('path', { d: 'M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z' });
      add('path', { d: 'M14 2v6h6' });
      add('path', { d: 'M10 12h1M10 15h1M10 18h1M10 9h1' });
      break;
    case 'folder':
      add('path', { d: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6z' });
      break;
    case 'image':
      add('rect', { x: '3', y: '4', width: '18', height: '16', rx: '2' });
      add('circle', { cx: '8.5', cy: '9.5', r: '1.5' });
      add('path', { d: 'M21 15l-5-5L5 20' });
      break;
    case 'video':
      add('rect', { x: '3', y: '5', width: '18', height: '14', rx: '2' });
      add('polygon', { points: '10 9 16 12 10 15 10 9', fill: 'currentColor', stroke: 'none' });
      break;
    case 'audio':
      add('path', { d: 'M9 18V5l12-2v13' });
      add('circle', { cx: '6', cy: '18', r: '3' });
      add('circle', { cx: '18', cy: '16', r: '3' });
      break;
    case 'code':
      add('path', { d: 'M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z' });
      add('path', { d: 'M10 13l-2 2 2 2M14 13l2 2-2 2' });
      break;
    case 'doc':
      add('path', { d: 'M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z' });
      add('path', { d: 'M14 2v6h6' });
      add('path', { d: 'M8 13h8M8 17h5' });
      break;
    case 'attach':
      add('path', { d: 'M21.44 11.05l-8.49 8.49a5.5 5.5 0 0 1-7.78-7.78l8.49-8.49a3.5 3.5 0 0 1 4.95 4.95l-8.49 8.49a1.5 1.5 0 0 1-2.12-2.12l7.78-7.78' });
      break;
    case 'send':
      add('path', { d: 'M22 2L11 13' });
      add('path', { d: 'M22 2L15 22l-4-9-9-4 20-7z' });
      break;
    case 'trash':
      add('path', { d: 'M3 6h18' });
      add('path', { d: 'M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2' });
      add('path', { d: 'M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6' });
      break;
    case 'edit':
      add('path', { d: 'M12 20h9' });
      add('path', { d: 'M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4z' });
      break;
    case 'back':
      add('path', { d: 'M15 18l-6-6 6-6' });
      break;
    case 'bell':
      add('path', { d: 'M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9' });
      add('path', { d: 'M13.73 21a2 2 0 0 1-3.46 0' });
      break;
    case 'bell-off':
      add('path', { d: 'M13.73 21a2 2 0 0 1-3.46 0' });
      add('path', { d: 'M18.63 13A17.89 17.89 0 0 1 18 8' });
      add('path', { d: 'M6.26 6.26A5.86 5.86 0 0 0 6 8c0 7-3 9-3 9h14' });
      add('path', { d: 'M18 8a6 6 0 0 0-9.33-5' });
      add('line', { x1: '1', y1: '1', x2: '23', y2: '23' });
      break;
    case 'search':
      add('circle', { cx: '11', cy: '11', r: '7' });
      add('path', { d: 'm20 20-3.5-3.5' });
      break;
  }
  return svg;
}

export function attachSwipeDownClose(handleEl, targetEl, onClose) {
  if (!handleEl || !targetEl) return;
  let startY = 0;
  let startX = 0;
  let deltaY = 0;
  let active = false;
  let dragging = false;

  const onStart = (x, y) => {
    startX = x;
    startY = y;
    deltaY = 0;
    active = true;
    dragging = false;
  };

  const onMove = (x, y, prevent) => {
    if (!active) return;
    const dy = y - startY;
    const dx = x - startX;
    if (!dragging) {
      if (dy > 10 && dy > Math.abs(dx)) {
        dragging = true;
        targetEl.style.transition = 'none';
      } else if (Math.abs(dx) > 14 || dy < -12) {
        active = false;
        return;
      }
    }
    if (dragging) {
      prevent?.();
      deltaY = Math.max(0, dy);
      targetEl.style.transform = `translate3d(0, ${Math.min(280, deltaY)}px, 0)`;
    }
  };

  const onEnd = () => {
    if (!active) return;
    active = false;
    if (!dragging) return;
    dragging = false;
    targetEl.style.transition = '';
    targetEl.style.transform = '';
    if (deltaY > 56) {
      triggerHaptic(10);
      onClose();
    }
    deltaY = 0;
  };

  handleEl.addEventListener('touchstart', (e) => {
    if (e.touches.length === 1) onStart(e.touches[0].clientX, e.touches[0].clientY);
  }, { passive: true });
  handleEl.addEventListener('touchmove', (e) => {
    if (e.touches.length === 1) onMove(e.touches[0].clientX, e.touches[0].clientY, () => e.preventDefault());
  }, { passive: false });
  handleEl.addEventListener('touchend', onEnd, { passive: true });
  handleEl.addEventListener('touchcancel', onEnd, { passive: true });

  handleEl.addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'touch' || (e.button && e.button !== 0)) return;
    onStart(e.clientX, e.clientY);
  });
  window.addEventListener('pointermove', (e) => {
    if (e.pointerType !== 'touch') onMove(e.clientX, e.clientY);
  });
  window.addEventListener('pointerup', (e) => { if (e.pointerType !== 'touch') onEnd(); });
  window.addEventListener('pointercancel', (e) => { if (e.pointerType !== 'touch') onEnd(); });
}

export function attachMessageSwipe(msgEl, onTrigger) {
  if (!msgEl || typeof onTrigger !== 'function') return;
  let startX = 0;
  let startY = 0;
  let deltaX = 0;
  let tracking = false;
  let swiping = false;
  let armed = false;

  msgEl.addEventListener('touchstart', (e) => {
    if (e.touches.length !== 1) return;
    startX = e.touches[0].clientX;
    startY = e.touches[0].clientY;
    deltaX = 0;
    tracking = true;
    swiping = false;
    armed = false;
  }, { passive: true });

  msgEl.addEventListener('touchmove', (e) => {
    if (!tracking || e.touches.length !== 1) return;
    const dx = e.touches[0].clientX - startX;
    const dy = e.touches[0].clientY - startY;
    if (!swiping) {
      if (Math.abs(dx) > 12 && Math.abs(dx) > Math.abs(dy) * 1.2) {
        swiping = true;
        msgEl.style.transition = 'none';
      } else if (Math.abs(dy) > 12) {
        tracking = false;
        return;
      }
    }
    if (swiping) {
      e.preventDefault();
      deltaX = Math.max(-54, Math.min(54, dx));
      msgEl.style.transform = `translate3d(${deltaX}px, 0, 0)`;
      if (!armed && Math.abs(deltaX) >= 38) {
        armed = true;
        triggerHaptic(12);
      }
    }
  }, { passive: false });

  const finish = () => {
    if (!tracking) return;
    tracking = false;
    if (!swiping) return;
    swiping = false;
    msgEl.style.transition = 'transform 0.2s cubic-bezier(0.22, 1, 0.36, 1)';
    msgEl.style.transform = '';
    if (armed) onTrigger();
    armed = false;
  };

  msgEl.addEventListener('touchend', finish, { passive: true });
  msgEl.addEventListener('touchcancel', finish, { passive: true });
}

export function attachEdgeBackSwipe(shellEl, onBack) {
  if (!shellEl || typeof onBack !== 'function') return;
  let startX = 0;
  let startY = 0;
  let active = false;

  shellEl.addEventListener('touchstart', (e) => {
    if (e.touches.length !== 1) return;
    const t = e.touches[0];
    if (t.clientX <= 28) {
      startX = t.clientX;
      startY = t.clientY;
      active = true;
    } else {
      active = false;
    }
  }, { passive: true });

  shellEl.addEventListener('touchend', (e) => {
    if (!active || !e.changedTouches.length) return;
    active = false;
    const t = e.changedTouches[0];
    const dx = t.clientX - startX;
    const dy = Math.abs(t.clientY - startY);
    if (dx > 72 && dy < 60) {
      triggerHaptic(10);
      onBack();
    }
  }, { passive: true });
}

export function createProgressRingEl(percent, labelText) {
  const wrap = document.createElement('span');
  wrap.className = 'wendy-prog-badge';
  const pct = Number.isFinite(Number(percent)) ? Math.max(0, Math.min(100, Math.round(Number(percent)))) : 0;
  const r = 8;
  const c = +(2 * Math.PI * r).toFixed(2);
  const dashOffset = pct > 0 ? +(c * (1 - pct / 100)).toFixed(2) : +(c * 0.72).toFixed(2);
  const spinClass = pct > 0 && pct < 100 ? '' : ' is-indet';

  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 22 22');
  svg.setAttribute('width', '18');
  svg.setAttribute('height', '18');
  svg.setAttribute('class', `wendy-ring-svg${spinClass}`);
  svg.setAttribute('aria-hidden', 'true');

  const bg = document.createElementNS(ns, 'circle');
  bg.setAttribute('cx', '11');
  bg.setAttribute('cy', '11');
  bg.setAttribute('r', String(r));
  bg.setAttribute('class', 'wendy-ring-track');

  const fg = document.createElementNS(ns, 'circle');
  fg.setAttribute('cx', '11');
  fg.setAttribute('cy', '11');
  fg.setAttribute('r', String(r));
  fg.setAttribute('stroke-dasharray', String(c));
  fg.setAttribute('stroke-dashoffset', String(dashOffset));
  fg.setAttribute('class', 'wendy-ring-fill');

  svg.append(bg, fg);
  const txt = document.createElement('span');
  txt.className = 'wendy-prog-pct';
  txt.textContent = labelText || (pct > 0 ? `${pct}%` : '…');
  wrap.append(svg, txt);
  return wrap;
}

export function attachMessageContextMenu(shellEl, callbacks) {
  const menu = document.createElement('div');
  menu.id = 'wendyCtxMenu';
  menu.className = 'wendy-ctx-backdrop';
  menu.hidden = true;
  menu.innerHTML = `
    <div class="wendy-ctx-sheet" role="menu" aria-label="Действия с сообщением">
      <div class="wendy-sheet-grab" aria-hidden="true"></div>
      <div id="wendyCtxTitle" class="wendy-ctx-title">Сообщение</div>
      <div id="wendyCtxList" class="wendy-ctx-list"></div>
      <button id="wendyCtxCancel" type="button" class="btn btn-surface btn-compact wendy-ctx-cancel">Отмена</button>
    </div>
  `;
  shellEl.appendChild(menu);

  const sheetEl = menu.querySelector('.wendy-ctx-sheet');
  const titleEl = menu.querySelector('#wendyCtxTitle');
  const listEl = menu.querySelector('#wendyCtxList');
  const cancelBtn = menu.querySelector('#wendyCtxCancel');

  const close = () => { menu.hidden = true; };
  menu.addEventListener('click', (e) => { if (e.target === menu) close(); });
  cancelBtn?.addEventListener('click', close);
  attachSwipeDownClose(sheetEl, sheetEl, close);

  function addItem(label, cls, fn) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = `wendy-ctx-item${cls ? ` ${cls}` : ''}`;
    btn.textContent = label;
    btn.addEventListener('click', () => { triggerHaptic(8); close(); fn(); });
    listEl.appendChild(btn);
  }

  function open(msg) {
    if (!msg || !listEl || !titleEl) return;
    triggerHaptic(14);
    listEl.replaceChildren();
    if (msg.type === 'file') {
      titleEl.textContent = msg.filename || 'Файл';
      const primaryLabel = isApkFile(msg.filename) && callbacks.allowApkInstall ? 'Установить' : 'Открыть';
      if (msg.downloaded) {
        addItem(primaryLabel, '', () => callbacks.onPrimaryFileAction(msg));
      } else if (msg.url) {
        addItem('Скачать', '', () => callbacks.onPrimaryFileAction(msg));
      }
      if (callbacks.onShareFile && (msg.downloaded || msg.url)) {
        addItem('Поделиться', '', () => callbacks.onShareFile(msg));
      }
      if (msg.url) {
        addItem('Скачать заново', '', () => callbacks.onRedownload(msg));
      }
      if (msg.filename) {
        addItem('Копировать имя', '', () => callbacks.onCopyText(msg.filename));
      }
    } else {
      titleEl.textContent = msg.sender || 'Сообщение';
      if (msg.text) {
        addItem('Копировать текст', '', () => callbacks.onCopyText(msg.text));
      }
    }
    addItem('Удалить у себя', 'is-danger', () => callbacks.onDelete(msg));
    menu.hidden = false;
  }

  return { open, close, isOpen: () => !menu.hidden };
}

export function attachDropZone(dialogEl, shellEl, onFiles) {
  if (!dialogEl || typeof onFiles !== 'function') return;
  let dragDepth = 0;
  const setHighlight = (on) => shellEl?.classList.toggle('is-dragover', Boolean(on));

  const readEntryFiles = (entry) => new Promise((resolve) => {
    if (!entry) { resolve([]); return; }
    if (entry.isFile) {
      entry.file((f) => resolve(f ? [f] : []), () => resolve([]));
      return;
    }
    if (entry.isDirectory) {
      const reader = entry.createReader();
      const all = [];
      const next = () => {
        reader.readEntries(async (entries) => {
          if (!entries || !entries.length) { resolve(all); return; }
          for (const child of entries) {
            const nested = await readEntryFiles(child);
            all.push(...nested);
          }
          next();
        }, () => resolve(all));
      };
      next();
      return;
    }
    resolve([]);
  });

  const extractFiles = async (dt) => {
    if (!dt) return [];
    const entries = [];
    const fallbackFiles = [];
    if (dt.items?.length) {
      for (const it of Array.from(dt.items)) {
        if (it.kind !== 'file') continue;
        const entry = it.webkitGetAsEntry?.();
        if (entry) {
          entries.push(entry);
        } else {
          const f = it.getAsFile();
          if (f) fallbackFiles.push(f);
        }
      }
    }
    const collected = [...fallbackFiles];
    for (const entry of entries) {
      if (entry.isDirectory) {
        collected.push(...await readEntryFiles(entry));
      } else {
        collected.push(...await readEntryFiles(entry));
      }
    }
    if (collected.length) return collected;
    return dt.files?.length ? Array.from(dt.files) : [];
  };
  const isFileDrag = (e) => {
    const types = e.dataTransfer?.types;
    return Boolean(types && (Array.from(types).includes('Files') || types.contains?.('Files')));
  };
  let lastEnterNotify = 0;
  const notifyNativeDrag = (e) => {
    if (!dialogEl.open || !isFileDrag(e)) return;
    e.preventDefault();
    e.stopPropagation();
    setHighlight(true);
    const now = Date.now();
    if (now - lastEnterNotify > 180) {
      lastEnterNotify = now;
      try { window.chrome?.webview?.postMessage('wendy-drag-enter'); } catch {}
    }
  };
  dialogEl.addEventListener('dragenter', (e) => {
    if (!isFileDrag(e)) return;
    dragDepth += 1;
    notifyNativeDrag(e);
  });
  dialogEl.addEventListener('dragover', (e) => {
    if (!isFileDrag(e)) return;
    e.preventDefault();
    e.stopPropagation();
    if (e.dataTransfer) e.dataTransfer.dropEffect = 'copy';
  });
  dialogEl.addEventListener('dragleave', (e) => {
    if (!isFileDrag(e)) return;
    e.preventDefault();
    e.stopPropagation();
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) setHighlight(false);
  });
  dialogEl.addEventListener('drop', async (e) => {
    e.preventDefault();
    e.stopPropagation();
    dragDepth = 0;
    setHighlight(false);
    const files = await extractFiles(e.dataTransfer);
    if (files.length) {
      await onFiles(files);
    } else {
      const errBanner = document.getElementById('wendyRoomErrBanner');
      if (errBanner) {
        errBanner.hidden = false;
        errBanner.textContent = 'Папка пуста или не читается здесь — перетащи папку на верхнюю панель LuminaDrop (где «Папка / Найти»).';
      }
    }
  });
  document.addEventListener('dragenter', notifyNativeDrag);
  window.addEventListener('dragover', (e) => { if (dialogEl.open && isFileDrag(e)) e.preventDefault(); });
  window.addEventListener('drop', (e) => { if (dialogEl.open && isFileDrag(e)) e.preventDefault(); });
}
