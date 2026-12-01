/*
 * Isolated UI helpers for WendyDrop bridge: SVG circular progress ring, gestures, and message context menu.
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

export function attachSwipeDownClose(handleEl, targetEl, onClose) {
  if (!handleEl || !targetEl) return;
  let startY = 0;
  let deltaY = 0;
  let tracking = false;

  handleEl.addEventListener('pointerdown', (e) => {
    if (e.button && e.button !== 0) return;
    startY = e.clientY;
    deltaY = 0;
    tracking = true;
    targetEl.style.transition = 'none';
  });

  window.addEventListener('pointermove', (e) => {
    if (!tracking) return;
    const dy = e.clientY - startY;
    if (dy > 0) {
      deltaY = dy;
      targetEl.style.transform = `translate3d(0, ${Math.min(260, dy)}px, 0)`;
    } else {
      deltaY = 0;
      targetEl.style.transform = '';
    }
  }, { passive: true });

  const endDrag = () => {
    if (!tracking) return;
    tracking = false;
    targetEl.style.transition = '';
    if (deltaY > 72) {
      targetEl.style.transform = '';
      triggerHaptic(10);
      onClose();
    } else {
      targetEl.style.transform = '';
    }
    deltaY = 0;
  };

  window.addEventListener('pointerup', endDrag, { passive: true });
  window.addEventListener('pointercancel', endDrag, { passive: true });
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
  txt.textContent = pct > 0 ? `${pct}%` : (labelText || '…');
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
