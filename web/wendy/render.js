/*
 * DOM rendering for WendyDrop connections list, chat messages, and non-flickering transfer bar.
 */
import {
  attachMessageSwipe,
  createProgressRingEl,
  createSvgIcon,
  getFileExtBadge,
  getFileIconKind,
  isApkFile,
  isImageFile,
  triggerHaptic
} from '/wendy-actions.js';

export function formatBytes(n) {
  const num = Number(n || 0);
  if (!Number.isFinite(num) || num <= 0) return '';
  if (num < 1024) return `${num} Б`;
  if (num < 1024 * 1024) return `${(num / 1024).toFixed(1)} КБ`;
  if (num < 1024 * 1024 * 1024) return `${(num / (1024 * 1024)).toFixed(1)} МБ`;
  return `${(num / (1024 * 1024 * 1024)).toFixed(2)} ГБ`;
}

function formatSpeed(bps) {
  const n = Number(bps || 0);
  if (!Number.isFinite(n) || n < 512) return '';
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(0)} КБ/с`;
  return `${(n / (1024 * 1024)).toFixed(1)} МБ/с`;
}

function formatEta(seconds) {
  const s = Math.ceil(Number(seconds || 0));
  if (!Number.isFinite(s) || s <= 0) return '';
  if (s < 60) return `~${s} сек`;
  const m = Math.floor(s / 60);
  const rem = s % 60;
  return rem > 0 && m < 10 ? `~${m} мин ${rem} с` : `~${m} мин`;
}

function formatTime(ms) {
  const d = new Date(Number(ms || Date.now()));
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}

function formatDatePill(ms) {
  const d = new Date(Number(ms || Date.now()));
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  const target = new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((today - target) / 86400000);
  if (diffDays === 0) return 'Сегодня';
  if (diffDays === 1) return 'Вчера';
  return d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });
}

function dayKey(ms) {
  const d = new Date(Number(ms || Date.now()));
  return `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}`;
}

function wireLongPress(el, msg, ctxMenu) {
  let timer = null;
  const cancel = () => { if (timer) { clearTimeout(timer); timer = null; } };
  el.addEventListener('pointerdown', (e) => {
    if (e.button === 2) return;
    timer = setTimeout(() => { timer = null; ctxMenu.open(msg); }, 460);
  });
  el.addEventListener('pointerup', cancel);
  el.addEventListener('pointermove', cancel);
  el.addEventListener('pointercancel', cancel);
  el.addEventListener('contextmenu', (e) => { e.preventDefault(); ctxMenu.open(msg); });
}

export function createWendyRenderers({ els, adapter, ctxMenu, isMobile, onOpenViewer, onOpenRoom }) {
  let lastRenderSig = '';
  let lastQuickSig = '';
  let activeTransferId = '';
  let searchQuery = '';
  let xferTrack = { id: '', stage: '', lastBytes: 0, lastAt: 0, speedBps: 0 };

  function renderQuickAccess(state, peers, active) {
    if (els.qrBadge) {
      if (peers.length > 0) {
        els.qrBadge.textContent = String(peers.length);
        els.qrBadge.hidden = false;
      } else if (active) {
        els.qrBadge.textContent = '•';
        els.qrBadge.hidden = false;
      } else {
        els.qrBadge.hidden = true;
      }
    }
    if (!els.quickBar) return;

    const items = [];
    if (active) {
      items.push({
        kind: 'active',
        key: `active:${state.targetIp || ''}:${state.targetPort || 0}:${state.targetName || ''}`,
        name: state.targetName || 'WendyDrop'
      });
    }
    for (const p of peers) {
      if (active && p.ip === state.targetIp && Number(p.port || 0) === Number(state.targetPort || 0)) continue;
      items.push({
        kind: 'peer',
        key: `peer:${p.ip}:${p.port}:${p.pin || ''}:${p.name || ''}`,
        name: p.name || `WendyDrop (${p.ip})`,
        peer: p
      });
    }

    const sig = items.map((it) => it.key).join('|');
    if (sig === lastQuickSig) return;
    lastQuickSig = sig;

    if (!items.length) {
      els.quickBar.hidden = true;
      els.quickBar.replaceChildren();
      return;
    }

    const nodes = [];
    const lbl = document.createElement('span');
    lbl.className = 'wendy-quick-label';
    lbl.textContent = 'WendyDrop';
    nodes.push(lbl);

    for (const it of items) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `wendy-quick-chip${it.kind === 'active' ? ' is-active' : ''}`;

      const dot = document.createElement('span');
      dot.className = 'wendy-quick-dot';
      dot.setAttribute('aria-hidden', 'true');

      const nameEl = document.createElement('span');
      nameEl.className = 'wendy-quick-name';
      nameEl.textContent = it.name;

      const goEl = document.createElement('span');
      goEl.className = 'wendy-quick-go';
      goEl.textContent = it.kind === 'active' ? 'Чат' : 'Открыть';

      btn.append(dot, nameEl, goEl);
      btn.addEventListener('click', () => {
        triggerHaptic(8);
        if (it.kind === 'active') onOpenRoom?.();
        else adapter.connectPeer(it.peer);
      });
      nodes.push(btn);
    }

    els.quickBar.replaceChildren(...nodes);
    els.quickBar.hidden = false;
  }

  function renderConnections(state) {
    const peers = Array.isArray(state.peers) ? state.peers : [];
    const active = state.status === 'connected' || state.status === 'connecting' || state.status === 'reconnecting';
    renderQuickAccess(state, peers, active);
    if (els.nickVal) els.nickVal.textContent = state.localName || 'Устройство';
    if (els.myPinBadge && els.myPinVal) {
      els.myPinBadge.hidden = !state.myPin;
      if (state.myPin) els.myPinVal.textContent = state.myPin;
    }
    if (els.errBox) {
      els.errBox.hidden = !(state.error && !els.roomDialog.open);
      if (!els.errBox.hidden) els.errBox.textContent = state.error;
    }
    if (els.reopenBtn) {
      const hasHistory = Array.isArray(state.messages) && state.messages.length > 0;
      els.reopenBtn.hidden = !active && !hasHistory;
      if (els.reopenLabel) {
        els.reopenLabel.textContent = active
          ? `Открыть чат: ${state.targetName || 'WendyDrop'}`
          : 'Открыть историю WendyDrop';
      }
    }
    if (!els.peersList) return;
    if (!peers.length) {
      const empty = document.createElement('div');
      empty.className = 'conn-empty';
      empty.textContent = isMobile
        ? 'Устройств WendyDrop рядом не видно — введи 5-значный PIN или отсканируй QR.'
        : 'Устройств WendyDrop рядом не видно — введи 5-значный PIN.';
      els.peersList.replaceChildren(empty);
      return;
    }

    els.peersList.replaceChildren(...peers.map((p) => {
      const card = document.createElement('div');
      card.className = 'conn-card';
      const av = document.createElement('div');
      av.className = 'conn-avatar';
      av.textContent = String(p.deviceType || '').toLowerCase() === 'windows' ? 'ПК' : 'WD';

      const meta = document.createElement('div');
      meta.className = 'conn-meta';
      const name = document.createElement('div');
      name.className = 'conn-name';
      name.textContent = p.name || `WendyDrop (${p.ip})`;

      const sub = document.createElement('div');
      sub.className = 'conn-sub';
      const dot = document.createElement('span');
      dot.className = 'conn-dot is-online';
      sub.append(dot, document.createTextNode(`${p.ip}:${p.port}${p.pin ? ` · PIN ${p.pin}` : ''}`));
      meta.append(name, sub);

      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'btn btn-accent btn-compact';
      btn.textContent = 'Открыть';
      btn.addEventListener('click', () => adapter.connectPeer(p));
      card.append(av, meta, btn);
      return card;
    }));
  }

  function updateSpeedSample(activeMsg) {
    if (!activeMsg) {
      xferTrack = { id: '', stage: '', lastBytes: 0, lastAt: 0, speedBps: 0 };
      return 0;
    }
    const loaded = Number(activeMsg.loadedBytes || 0);
    const stage = String(activeMsg.stageText || '');
    const now = performance.now();
    if (xferTrack.id !== activeMsg.id || xferTrack.stage !== stage || loaded < xferTrack.lastBytes) {
      xferTrack = { id: activeMsg.id, stage, lastBytes: loaded, lastAt: now, speedBps: 0 };
      return 0;
    }
    const dtMs = now - xferTrack.lastAt;
    if (dtMs >= 250 && loaded > xferTrack.lastBytes) {
      const inst = ((loaded - xferTrack.lastBytes) * 1000) / dtMs;
      xferTrack.speedBps = xferTrack.speedBps > 0 ? (xferTrack.speedBps * 0.6 + inst * 0.4) : inst;
      xferTrack.lastBytes = loaded;
      xferTrack.lastAt = now;
    } else if (dtMs >= 2500 && loaded === xferTrack.lastBytes) {
      xferTrack.speedBps = 0;
    }
    return stage ? 0 : xferTrack.speedBps;
  }

  function updateBusySubText(m, speedBps = 0) {
    const sizeTxt = formatBytes(m.size);
    const loadedTxt = m.loadedBytes > 0 ? formatBytes(m.loadedBytes) : '';
    const progressLine = loadedTxt && sizeTxt ? `${loadedTxt} / ${sizeTxt}` : sizeTxt;
    const stagePrefix = m.stageText ? `${m.stageText} · ` : '';
    const speedTxt = formatSpeed(speedBps);
    const etaSec = speedBps > 1024 && m.size > (m.loadedBytes || 0)
      ? (m.size - (m.loadedBytes || 0)) / speedBps : 0;
    const etaTxt = formatEta(etaSec);
    return `${stagePrefix}${[progressLine, `${m.progress || 0}%`, speedTxt, etaTxt, 'отменить'].filter(Boolean).join(' · ')}`;
  }

  function matchesSearch(m, q) {
    if (!q) return true;
    const hay = `${m.filename || ''}\n${m.text || ''}\n${m.sender || ''}`.toLowerCase();
    return hay.includes(q);
  }

  function renderRoom(state) {
    const soundOn = state.soundEnabled !== false;
    if (els.roomSoundBtn) {
      els.roomSoundBtn.replaceChildren(createSvgIcon(soundOn ? 'bell' : 'bell-off', 16));
      els.roomSoundBtn.title = soundOn
        ? 'Уведомления: со звуком (нажмите, чтобы выключить)'
        : 'Уведомления: без звука (нажмите, чтобы включить)';
      els.roomSoundBtn.setAttribute('aria-pressed', String(soundOn));
      els.roomSoundBtn.classList.toggle('is-accent', soundOn);
    }
    if (els.roomTitle) els.roomTitle.textContent = state.targetName || 'WendyDrop';
    if (els.roomSub) {
      els.roomSub.classList.remove('is-ok', 'is-err');
      if (state.status === 'connected') {
        els.roomSub.classList.add('is-ok');
        els.roomSub.textContent = `в сети · ${state.onlineCount || 2} уч.`;
      } else if (state.status === 'connecting' || state.status === 'reconnecting') {
        els.roomSub.textContent = state.status === 'reconnecting' ? 'переподключение…' : 'подключение…';
      } else {
        els.roomSub.classList.add('is-err');
        els.roomSub.textContent = state.error || 'отключено';
      }
    }
    if (els.roomErrBanner) {
      els.roomErrBanner.hidden = !(state.status === 'error' && state.error);
      if (!els.roomErrBanner.hidden) els.roomErrBanner.textContent = state.error;
    }

    if (!els.roomMsgs) return;
    const rawList = Array.isArray(state.messages) ? state.messages : [];
    const activeMsg = rawList.find((m) => m.status === 'uploading' || m.status === 'downloading') || null;
    activeTransferId = activeMsg?.id || '';
    const liveSpeedBps = updateSpeedSample(activeMsg);
    if (els.xferBar) {
      if (activeMsg) {
        els.xferBar.hidden = false;
        const pct = Math.max(0, Math.min(100, Math.round(Number(activeMsg.progress || 0))));
        const sizeTxt = formatBytes(activeMsg.size);
        const loadedTxt = activeMsg.loadedBytes > 0 ? formatBytes(activeMsg.loadedBytes) : '';
        const spanTxt = loadedTxt && sizeTxt ? `${loadedTxt} / ${sizeTxt}` : sizeTxt;
        const speedTxt = formatSpeed(liveSpeedBps);
        const etaSec = liveSpeedBps > 1024 && activeMsg.size > (activeMsg.loadedBytes || 0)
          ? (activeMsg.size - (activeMsg.loadedBytes || 0)) / liveSpeedBps : 0;
        const etaTxt = formatEta(etaSec);
        if (els.xferName) {
          const actionLabel = activeMsg.stageText || (activeMsg.status === 'uploading' ? 'Отправка' : 'Загрузка');
          els.xferName.textContent = `${actionLabel}: ${activeMsg.filename || 'файл'}`;
        }
        if (els.xferSub) els.xferSub.textContent = [spanTxt, `${pct}%`, speedTxt, etaTxt].filter(Boolean).join(' · ');
        if (els.xferFill) els.xferFill.style.width = `${pct}%`;
      } else {
        els.xferBar.hidden = true;
      }
    }

    const q = searchQuery.trim().toLowerCase();
    const list = q ? rawList.filter((m) => matchesSearch(m, q)) : rawList;
    if (els.roomSearchCount) {
      els.roomSearchCount.textContent = q ? `${list.length} / ${rawList.length}` : '';
    }

    if (!list.length) {
      const emptyKey = q ? `empty:${q}` : 'empty';
      if (lastRenderSig === emptyKey) return;
      lastRenderSig = emptyKey;
      const empty = document.createElement('div');
      empty.className = 'wendy-empty-chat';
      empty.textContent = q
        ? 'Ничего не найдено по этому запросу.'
        : (state.status === 'connecting'
          ? 'Подключаемся к комнате WendyDrop…'
          : 'Комната открыта. Можно писать текст и отправлять файлы любого формата через кнопку скрепки слева.');
      els.roomMsgs.replaceChildren(empty);
      return;
    }

    const sig = `${q}\n` + list.map((m) => `${m.id}|${m.status}|${m.downloaded ? 1 : 0}|${m.filename || ''}|${m.url || ''}|${m.text || ''}`).join('\n');
    if (sig === lastRenderSig) {
      for (const m of list) {
        if (m.status !== 'uploading' && m.status !== 'downloading') continue;
        const rowEl = els.roomMsgs.querySelector(`[data-msg-id="${CSS.escape(m.id)}"]`);
        if (!rowEl) continue;
        const subEl = rowEl.querySelector('.wendy-tg-sub');
        const speedForRow = m.id === activeMsg?.id ? liveSpeedBps : 0;
        if (subEl) subEl.textContent = updateBusySubText(m, speedForRow);
        const circleEl = rowEl.querySelector('.wendy-tg-circle');
        if (circleEl) circleEl.replaceChildren(createProgressRingEl(m.progress, '✕'));
      }
      return;
    }
    lastRenderSig = sig;

    const stick = els.roomMsgs.scrollHeight - els.roomMsgs.scrollTop - els.roomMsgs.clientHeight < 100;
    const nodes = [];
    let lastDay = '';
    let lastSenderKey = '';

    for (const m of list) {
      const dk = dayKey(m.timestamp);
      if (dk !== lastDay) {
        lastDay = dk;
        lastSenderKey = '';
        const pill = document.createElement('div');
        pill.className = 'wendy-date-pill';
        pill.textContent = formatDatePill(m.timestamp);
        nodes.push(pill);
      }

      const senderName = m.sender || (m.isMine ? (state.localName || 'Я') : 'Собеседник');
      const senderKey = m.isMine ? '__mine__' : senderName;
      if (!m.isMine && senderKey !== lastSenderKey) {
        const lbl = document.createElement('div');
        lbl.className = 'wendy-sender-label';
        lbl.textContent = senderName;
        nodes.push(lbl);
      }
      lastSenderKey = senderKey;

      const item = document.createElement('div');
      item.dataset.msgId = m.id;
      item.className = `wendy-msg${m.isMine ? ' is-mine' : ''}${m.type === 'file' ? ' is-file' : ''}`;
      wireLongPress(item, m, ctxMenu);
      attachMessageSwipe(item, () => ctxMenu.open(m));

      if (m.type === 'file') {
        const isImg = isImageFile(m.filename, m.mimeType) && Boolean(m.url);
        if (isImg) {
          const img = document.createElement('img');
          img.className = 'wendy-msg-thumb';
          img.alt = m.filename || 'Изображение';
          img.loading = 'lazy';
          img.src = adapter.resolveImgUrl(m.url);
          img.addEventListener('click', (e) => { e.stopPropagation(); onOpenViewer(m); });
          item.appendChild(img);
        }

        const wrap = document.createElement('div');
        wrap.className = 'wendy-tg-file';

        const isBusyFile = m.status === 'downloading' || m.status === 'uploading';
        const circle = document.createElement('button');
        circle.type = 'button';
        const apk = isApkFile(m.filename);
        circle.className = `wendy-tg-circle${m.downloaded ? (apk ? ' is-apk' : ' is-ready') : ''}`;
        if (isBusyFile) {
          circle.appendChild(createProgressRingEl(m.progress, '✕'));
          circle.title = 'Нажмите, чтобы отменить';
        } else if (m.downloaded) {
          circle.appendChild(createSvgIcon(getFileIconKind(m.filename, m.mimeType), 20));
          circle.title = apk && isMobile ? 'Установить APK' : 'Открыть файл';
        } else {
          circle.appendChild(createSvgIcon('download', 19));
          circle.title = 'Скачать файл';
        }

        const triggerFileAction = () => {
          triggerHaptic(10);
          if (isBusyFile) {
            adapter.cancelTransfer(m.id);
            return;
          }
          if (!m.downloaded && isImageFile(m.filename, m.mimeType)) onOpenViewer(m);
          else adapter.downloadFile(m.id, m.url, m.filename, false);
        };
        circle.addEventListener('click', (e) => { e.stopPropagation(); triggerFileAction(); });
        item.addEventListener('click', triggerFileAction);

        const body = document.createElement('div');
        body.className = 'wendy-tg-file-body';

        const topRow = document.createElement('div');
        topRow.className = 'wendy-tg-file-top';
        const fn = document.createElement('div');
        fn.className = 'wendy-msg-filename';
        fn.textContent = m.filename || 'Файл';
        const dots = document.createElement('button');
        dots.type = 'button';
        dots.className = 'wendy-msg-dots';
        dots.textContent = '⋯';
        dots.setAttribute('aria-label', 'Действия');
        dots.addEventListener('click', (e) => { e.stopPropagation(); ctxMenu.open(m); });
        topRow.append(fn, dots);

        const foot = document.createElement('div');
        foot.className = 'wendy-tg-file-foot';
        const sub = document.createElement('span');
        sub.className = `wendy-tg-sub${m.downloaded ? ' is-ready' : ''}`;
        const extLabel = getFileExtBadge(m.filename);
        const sizeTxt = formatBytes(m.size);
        if (isBusyFile) {
          sub.textContent = updateBusySubText(m);
        } else {
          const stateTxt = m.downloaded ? (apk && isMobile ? 'установить' : 'готово') : extLabel;
          sub.textContent = [sizeTxt, stateTxt].filter(Boolean).join(' · ');
        }
        const tm = document.createElement('span');
        tm.className = 'wendy-msg-time';
        tm.textContent = formatTime(m.timestamp);
        foot.append(sub, tm);

        body.append(topRow, foot);
        wrap.append(circle, body);
        item.appendChild(wrap);
      } else {
        const row = document.createElement('div');
        row.className = 'wendy-msg-text-row';
        const txt = document.createElement('span');
        txt.className = 'wendy-msg-text';
        txt.textContent = m.text || '';
        const tm = document.createElement('span');
        tm.className = 'wendy-msg-time';
        tm.textContent = `${m.status === 'sending' ? 'отправка… ' : ''}${formatTime(m.timestamp)}`;
        row.append(txt, tm);
        item.appendChild(row);
      }
      nodes.push(item);
    }

    els.roomMsgs.replaceChildren(...nodes);
    if (stick) els.roomMsgs.scrollTop = els.roomMsgs.scrollHeight;
  }

  return {
    renderConnections,
    renderRoom,
    setSearchQuery: (q) => { searchQuery = String(q || ''); },
    getActiveTransferId: () => activeTransferId
  };
}
