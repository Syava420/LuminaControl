import { bindBubbleGestures } from './drop-overlays.js';
import { createAudioPlayerController, isAudioItem } from './drop-audio.js';

function formatBytes(bytes) {
  const num = Number(bytes || 0);
  if (num < 1024) return `${num} Б`;
  if (num < 1024 * 1024) return `${(num / 1024).toFixed(1)} КБ`;
  if (num < 1024 * 1024 * 1024) return `${(num / (1024 * 1024)).toFixed(1)} МБ`;
  return `${(num / (1024 * 1024 * 1024)).toFixed(2)} ГБ`;
}

function formatSpeed(bps) {
  const n = Number(bps || 0);
  if (n <= 0) return '';
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(0)} КБ/с`;
  return `${(n / (1024 * 1024)).toFixed(1)} МБ/с`;
}

function formatTime(unixMs) {
  if (!unixMs) return '';
  try {
    return new Date(unixMs).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
  } catch {
    return '';
  }
}

function getDayKey(unixMs) {
  const d = new Date(unixMs || Date.now());
  return `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}`;
}

function formatDayLabel(unixMs) {
  const d = new Date(unixMs || Date.now());
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  const target = new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((today - target) / 86400000);
  if (diffDays === 0) return 'Сегодня';
  if (diffDays === 1) return 'Вчера';
  return d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });
}

function isSafeHttpUrl(url) {
  if (!url) return false;
  try {
    const u = new URL(url);
    return u.protocol === 'http:' || u.protocol === 'https:';
  } catch {
    return false;
  }
}

function isImageItem(item) {
  return Boolean(item && (item.kind === 'image' || (item.kind === 'file' && item.previewable)));
}

function isBinaryItem(item) {
  return Boolean(item && (item.kind === 'file' || item.kind === 'image'));
}

function getSenderColorClass(sender) {
  const s = (sender || '').toLowerCase();
  if (s === 'пк') return 'sender-pc';
  if (s.includes('планшет')) return 'sender-tablet';
  return 'sender-phone';
}

function createTicksSvg() {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 18 12');
  svg.setAttribute('width', '15');
  svg.setAttribute('height', '10');
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '1.65');
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  svg.setAttribute('aria-hidden', 'true');
  const p1 = document.createElementNS(ns, 'polyline');
  p1.setAttribute('points', '1.5 6.5 5 10 11.5 2.5');
  const p2 = document.createElementNS(ns, 'polyline');
  p2.setAttribute('points', '6.5 9.5 7.5 10 15.5 2');
  svg.append(p1, p2);
  return svg;
}

function createTimeMeta(unixMs, isOutgoing, className = 'tg-meta-inline') {
  const span = document.createElement('span');
  span.className = className;
  const txt = document.createTextNode(formatTime(unixMs) || '');
  span.appendChild(txt);
  if (isOutgoing) {
    const ticks = document.createElement('span');
    ticks.className = 'tg-ticks';
    ticks.appendChild(createTicksSvg());
    span.appendChild(ticks);
  }
  return span;
}

export function createChatRenderer({
  chatScrollEl,
  chatListEl,
  bottomAnchorEl,
  scrollDownBtn,
  searchCountEl,
  getMyDeviceName,
  overlays,
  onCancelUpload,
  onRetryUpload
}) {
  let isNearBottom = true;
  let hasDoneInitialScroll = false;
  let searchQuery = '';
  const audioController = createAudioPlayerController({
    buildStreamUrl: overlays.buildDownloadUrl,
    formatBytes
  });

  if (chatScrollEl && bottomAnchorEl) {
    chatScrollEl.addEventListener('scroll', () => {
      const gap = chatScrollEl.scrollHeight - chatScrollEl.scrollTop - chatScrollEl.clientHeight;
      isNearBottom = gap < 90;
      if (!CSS.supports('container-type', 'scroll-state')) {
        chatScrollEl.classList.toggle('is-scrolled-up', !isNearBottom);
      }
    }, { passive: true });

    if (!CSS.supports('container-type', 'scroll-state') && 'IntersectionObserver' in window) {
      const obs = new IntersectionObserver((entries) => {
        const entry = entries[0];
        if (!entry) return;
        chatScrollEl.classList.toggle('is-scrolled-up', !entry.isIntersecting);
      }, { root: chatScrollEl, threshold: 0.01 });
      obs.observe(bottomAnchorEl);
    }
  }

  function scrollToBottom(instant = false) {
    if (!chatScrollEl) return;
    chatScrollEl.scrollTo({
      top: chatScrollEl.scrollHeight,
      behavior: instant ? 'auto' : 'smooth'
    });
  }

  scrollDownBtn?.addEventListener('click', () => scrollToBottom(false));

  function buildAuthorLabel(sender, isOutgoing) {
    if (isOutgoing || !sender) return null;
    const label = document.createElement('div');
    label.className = `chat-author-label ${getSenderColorClass(sender)}`;
    label.textContent = sender;
    return label;
  }

  function buildLinkPreviewCard(item) {
    const lp = item.linkPreview;
    if (!lp || (!lp.title && !lp.description && !lp.imageUrl)) return null;
    const card = document.createElement('a');
    card.className = 'chat-link-preview';
    const rawUrl = (item.textContent ?? item.title ?? '').trim();
    if (isSafeHttpUrl(rawUrl)) {
      card.href = rawUrl;
      card.target = '_blank';
      card.rel = 'noopener noreferrer';
    }
    if (lp.siteName) {
      const site = document.createElement('div');
      site.className = 'chat-link-site';
      site.textContent = lp.siteName;
      card.appendChild(site);
    }
    if (lp.title) {
      const title = document.createElement('div');
      title.className = 'chat-link-title';
      title.textContent = lp.title;
      card.appendChild(title);
    }
    if (lp.description) {
      const desc = document.createElement('div');
      desc.className = 'chat-link-desc';
      desc.textContent = lp.description;
      card.appendChild(desc);
    }
    if (lp.imageUrl) {
      const img = document.createElement('img');
      img.className = 'chat-link-img';
      img.src = lp.imageUrl;
      img.alt = '';
      img.loading = 'lazy';
      img.addEventListener('error', () => img.remove());
      card.appendChild(img);
    }
    return card;
  }

  function buildTextOrLinkBubble(item, isOutgoing, showAuthor) {
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble';
    if (showAuthor) {
      const author = buildAuthorLabel(item.sender, isOutgoing);
      if (author) bubble.appendChild(author);
    }

    const rawText = item.textContent ?? item.title ?? '';
    const trimmed = rawText.trim();
    const hasLinkPreview = Boolean(item.linkPreview && (item.linkPreview.title || item.linkPreview.description || item.linkPreview.imageUrl));

    if ((item.isUrl || item.kind === 'link') && isSafeHttpUrl(trimmed)) {
      const flow = document.createElement('div');
      flow.className = 'tg-text-flow';
      const link = document.createElement('a');
      link.className = 'chat-url-text';
      link.href = trimmed;
      link.target = '_blank';
      link.rel = 'noopener noreferrer';
      link.textContent = rawText;
      flow.appendChild(link);
      if (!hasLinkPreview) flow.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing));
      bubble.appendChild(flow);

      if (hasLinkPreview) {
        const lpCard = buildLinkPreviewCard(item);
        if (lpCard) bubble.appendChild(lpCard);
        bubble.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing, 'tg-block-meta'));
      }
    } else {
      const flow = document.createElement('div');
      flow.className = 'tg-text-flow';
      const body = document.createElement('span');
      body.className = 'chat-text';
      body.textContent = rawText;
      flow.appendChild(body);
      flow.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing));
      bubble.appendChild(flow);
    }

    bindBubbleGestures(bubble, {
      allowTapOpen: true,
      onOpenMenu: () => overlays.openContextMenu(item)
    });
    return bubble;
  }

  function buildSinglePhotoBubble(item, isOutgoing, showAuthor) {
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble chat-media-bubble';
    if (showAuthor) {
      const author = buildAuthorLabel(item.sender, isOutgoing);
      if (author) bubble.appendChild(author);
    }

    const wrap = document.createElement('div');
    wrap.className = 'chat-photo-wrap';
    const photoBtn = document.createElement('button');
    photoBtn.type = 'button';
    photoBtn.className = 'chat-photo-btn';
    photoBtn.setAttribute('aria-label', `Открыть фото ${item.fileName || ''}`);

    const img = document.createElement('img');
    img.className = 'chat-media-img';
    img.src = overlays.buildDownloadUrl(item.id, false);
    img.alt = item.fileName || 'Фото';
    img.loading = 'lazy';
    photoBtn.appendChild(img);

    wrap.appendChild(photoBtn);
    wrap.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing, 'tg-media-time-pill'));
    bubble.appendChild(wrap);

    photoBtn.addEventListener('click', (e) => {
      if (bubble.dataset.longPressed === '1') return;
      e.stopPropagation();
      overlays.openLightbox(item.id);
    });

    bindBubbleGestures(bubble, {
      onOpenMenu: () => overlays.openContextMenu(item)
    });
    return bubble;
  }

  function buildAlbumBubble(items, isOutgoing, showAuthor) {
    const first = items[0];
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble chat-media-bubble';
    if (showAuthor) {
      const author = buildAuthorLabel(first.sender, isOutgoing);
      if (author) bubble.appendChild(author);
    }

    const wrap = document.createElement('div');
    wrap.className = 'chat-album-wrap';
    const grid = document.createElement('div');
    grid.className = 'chat-album-grid';
    grid.dataset.count = String(items.length);

    items.forEach((imgItem) => {
      const tile = document.createElement('button');
      tile.type = 'button';
      tile.className = 'chat-album-tile';
      tile.dataset.photoId = imgItem.id;
      tile.setAttribute('aria-label', `Открыть ${imgItem.fileName || 'фото'}`);
      const img = document.createElement('img');
      img.src = overlays.buildDownloadUrl(imgItem.id, false);
      img.alt = imgItem.fileName || 'Фото';
      img.loading = 'lazy';
      tile.appendChild(img);
      tile.addEventListener('click', (e) => {
        if (bubble.dataset.longPressed === '1') return;
        e.stopPropagation();
        overlays.openLightbox(imgItem.id);
      });
      grid.appendChild(tile);
    });

    wrap.appendChild(grid);
    wrap.appendChild(createTimeMeta(first.createdUnixMs, isOutgoing, 'tg-media-time-pill'));
    bubble.appendChild(wrap);

    bindBubbleGestures(bubble, {
      onOpenMenu: () => overlays.openContextMenu(first, items)
    });
    return bubble;
  }

  function buildFileBubble(item, isOutgoing, showAuthor) {
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble chat-file-bubble';
    if (showAuthor) {
      const author = buildAuthorLabel(item.sender, isOutgoing);
      if (author) bubble.appendChild(author);
    }

    const ext = (item.fileName || '').split('.').pop()?.toUpperCase()?.slice(0, 4) || 'FILE';
    const row = document.createElement('div');
    row.className = 'chat-file-row';

    const badge = document.createElement('div');
    badge.className = 'chat-file-badge';
    badge.textContent = ext;

    const info = document.createElement('div');
    info.className = 'chat-file-info';
    const nameEl = document.createElement('div');
    nameEl.className = 'chat-file-name';
    nameEl.textContent = item.fileName || 'Файл';
    const sizeEl = document.createElement('div');
    sizeEl.className = 'chat-file-size';
    sizeEl.textContent = formatBytes(item.sizeBytes);
    info.append(nameEl, sizeEl);

    row.append(badge, info);
    bubble.appendChild(row);
    bubble.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing, 'tg-block-meta'));

    bubble.addEventListener('click', (e) => {
      if (bubble.dataset.longPressed === '1') return;
      if (e.target.closest('a, .chat-upload-action, .tg-audio-control')) return;
      overlays.triggerFileDownload(item);
    });

    bindBubbleGestures(bubble, {
      onOpenMenu: () => overlays.openContextMenu(item)
    });
    return bubble;
  }

  function buildAudioBubble(item, isOutgoing, showAuthor) {
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble chat-file-bubble chat-audio-bubble';
    if (showAuthor) {
      const author = buildAuthorLabel(item.sender, isOutgoing);
      if (author) bubble.appendChild(author);
    }

    bubble.appendChild(audioController.buildAudioContent(item));
    bubble.appendChild(createTimeMeta(item.createdUnixMs, isOutgoing, 'tg-block-meta'));

    bubble.addEventListener('click', (e) => {
      if (bubble.dataset.longPressed === '1') return;
      if (e.target.closest('a, .tg-audio-control')) return;
      overlays.openContextMenu(item);
    });

    bindBubbleGestures(bubble, {
      onOpenMenu: () => overlays.openContextMenu(item)
    });
    return bubble;
  }

  function formatUploadSubText(job) {
    const pct = job.total > 0 ? Math.min(100, Math.round((job.loaded / job.total) * 100)) : 0;
    const speedTxt = job.speedBps > 0 ? ` · ${formatSpeed(job.speedBps)}` : '';
    if (job.status === 'error' || job.status === 'waiting_retry') return job.errorText || 'Ошибка загрузки';
    if (job.status === 'queued') return `В очереди · ${formatBytes(job.total)}`;
    return `${pct}% · ${formatBytes(job.loaded)} / ${formatBytes(job.total)}${speedTxt}`;
  }

  function buildUploadingBubble(job) {
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble chat-file-bubble';
    bubble.dataset.uploadId = job.queueId;

    const ext = (job.file.name || '').split('.').pop()?.toUpperCase()?.slice(0, 4) || 'FILE';
    const row = document.createElement('div');
    row.className = 'chat-file-row';

    const badge = document.createElement('div');
    badge.className = 'chat-file-badge';
    badge.textContent = ext;

    const info = document.createElement('div');
    info.className = 'chat-file-info';
    const nameEl = document.createElement('div');
    nameEl.className = 'chat-file-name';
    nameEl.textContent = job.file.name || 'Файл';

    const pct = job.total > 0 ? Math.min(100, Math.round((job.loaded / job.total) * 100)) : 0;
    const sub = document.createElement('div');
    sub.className = 'chat-file-size';
    sub.textContent = formatUploadSubText(job);

    info.append(nameEl, sub);
    row.append(badge, info);
    bubble.appendChild(row);

    if (job.status !== 'error') {
      const track = document.createElement('div');
      track.className = 'chat-progress-track';
      const fill = document.createElement('div');
      fill.className = 'chat-progress-fill';
      fill.style.width = `${job.status === 'queued' ? 4 : pct}%`;
      track.appendChild(fill);
      bubble.appendChild(track);
    }

    const footer = document.createElement('div');
    footer.className = 'chat-upload-status-row';
    const actBtn = document.createElement('button');
    actBtn.type = 'button';
    actBtn.className = 'chat-upload-action';
    if (job.status === 'error') {
      actBtn.textContent = 'Повторить';
      actBtn.addEventListener('click', () => onRetryUpload?.(job.queueId));
    } else {
      actBtn.textContent = 'Отменить';
      actBtn.addEventListener('click', () => onCancelUpload?.(job.queueId));
    }
    footer.appendChild(actBtn);
    footer.appendChild(createTimeMeta(job.createdUnixMs, true, 'tg-block-meta'));
    bubble.appendChild(footer);
    return bubble;
  }

  function updateUploadProgress(pendingJobs) {
    if (!chatListEl || !Array.isArray(pendingJobs)) return false;
    let updatedAll = true;
    for (const job of pendingJobs) {
      const bubble = chatListEl.querySelector(`[data-upload-id="${CSS.escape(job.queueId)}"]`);
      if (!bubble) {
        updatedAll = false;
        continue;
      }
      const subEl = bubble.querySelector('.chat-file-size');
      if (subEl) subEl.textContent = formatUploadSubText(job);
      const fillEl = bubble.querySelector('.chat-progress-fill');
      if (fillEl) {
        const pct = job.total > 0 ? Math.min(100, Math.round((job.loaded / job.total) * 100)) : 0;
        fillEl.style.width = `${job.status === 'queued' ? 4 : pct}%`;
      }
    }
    return updatedAll;
  }

  function groupTimelineEntries(chronologicalItems) {
    const groups = [];
    for (const item of chronologicalItems) {
      const isPhoto = isImageItem(item) && Boolean(item.batchId);
      const prev = groups[groups.length - 1];
      if (isPhoto && prev && prev.type === 'album' && prev.batchId === item.batchId &&
          prev.sender === item.sender && prev.items.length < 4) {
        prev.items.push(item);
      } else if (isPhoto) {
        groups.push({ type: 'album', batchId: item.batchId, sender: item.sender, items: [item], createdUnixMs: item.createdUnixMs });
      } else {
        groups.push({ type: 'single', sender: item.sender, item, createdUnixMs: item.createdUnixMs });
      }
    }
    return groups.map((g) => (g.type === 'album' && g.items.length === 1)
      ? { type: 'single', sender: g.sender, item: g.items[0], createdUnixMs: g.createdUnixMs }
      : g);
  }

  function matchesQuery(obj, q) {
    if (!q) return true;
    const hay = `${obj?.fileName || obj?.file?.name || ''}\n${obj?.text || ''}\n${obj?.sender || ''}`.toLowerCase();
    return hay.includes(q);
  }

  function render(items, pendingJobs) {
    if (!chatListEl) return;
    const allChronological = Array.isArray(items) ? [...items].reverse() : [];
    const q = searchQuery.trim().toLowerCase();
    const chronological = q ? allChronological.filter((it) => matchesQuery(it, q)) : allChronological;
    overlays.setGallery(chronological.filter(isImageItem));
    audioController.pruneDeleted(allChronological);

    const groups = groupTimelineEntries(chronological);
    const allJobs = pendingJobs || [];
    const filteredJobs = q ? allJobs.filter((j) => matchesQuery(j, q)) : allJobs;
    const uploads = filteredJobs.map((job) => ({
      type: 'upload',
      sender: getMyDeviceName(),
      job,
      createdUnixMs: job.createdUnixMs || Date.now()
    }));
    const entries = [...groups, ...uploads];
    if (searchCountEl) {
      const total = allChronological.length + allJobs.length;
      const found = chronological.length + filteredJobs.length;
      searchCountEl.textContent = q ? `${found} / ${total}` : '';
    }

    if (entries.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'chat-empty-state';
      empty.textContent = q
        ? 'Ничего не найдено по этому запросу.'
        : 'Отправь файл, фото, ссылку или текст — всё сразу появится здесь на всех твоих устройствах.';
      chatListEl.replaceChildren(empty);
      return;
    }

    const myName = (getMyDeviceName() || '').trim().toLowerCase();
    const frag = document.createDocumentFragment();
    let prevDay = '';

    entries.forEach((entry, idx) => {
      const dayKey = getDayKey(entry.createdUnixMs);
      if (dayKey !== prevDay) {
        prevDay = dayKey;
        const div = document.createElement('div');
        div.className = 'chat-date-divider';
        div.textContent = formatDayLabel(entry.createdUnixMs);
        frag.appendChild(div);
      }

      const prevEntry = idx > 0 ? entries[idx - 1] : null;
      const nextEntry = idx + 1 < entries.length ? entries[idx + 1] : null;
      const sameDayPrev = prevEntry && getDayKey(prevEntry.createdUnixMs) === dayKey;
      const sameDayNext = nextEntry && getDayKey(nextEntry.createdUnixMs) === dayKey;
      const groupedWithPrev = Boolean(sameDayPrev && prevEntry.sender === entry.sender &&
        Math.abs((entry.createdUnixMs || 0) - (prevEntry.createdUnixMs || 0)) < 180000);
      const groupedWithNext = Boolean(sameDayNext && nextEntry.sender === entry.sender &&
        Math.abs((nextEntry.createdUnixMs || 0) - (entry.createdUnixMs || 0)) < 180000);

      const isOutgoing = entry.type === 'upload' || ((entry.sender || '').trim().toLowerCase() === myName);
      const row = document.createElement('div');
      row.className = `chat-row ${isOutgoing ? 'is-outgoing' : 'is-incoming'}`;
      if (groupedWithNext) row.classList.add('is-grouped-prev');
      if (groupedWithPrev) row.classList.add('is-grouped-next');
      if (!groupedWithNext) row.classList.add('has-tail');

      const showAuthor = !isOutgoing && !groupedWithPrev;
      let bubble;
      if (entry.type === 'upload') {
        bubble = buildUploadingBubble(entry.job);
      } else if (entry.type === 'album') {
        bubble = buildAlbumBubble(entry.items, isOutgoing, showAuthor);
      } else if (isBinaryItem(entry.item)) {
        if (isImageItem(entry.item)) bubble = buildSinglePhotoBubble(entry.item, isOutgoing, showAuthor);
        else if (isAudioItem(entry.item)) bubble = buildAudioBubble(entry.item, isOutgoing, showAuthor);
        else bubble = buildFileBubble(entry.item, isOutgoing, showAuthor);
      } else {
        bubble = buildTextOrLinkBubble(entry.item, isOutgoing, showAuthor);
      }

      row.appendChild(bubble);
      frag.appendChild(row);
    });

    const shouldStick = isNearBottom || !hasDoneInitialScroll;
    chatListEl.replaceChildren(frag);

    if (shouldStick) {
      hasDoneInitialScroll = true;
      requestAnimationFrame(() => scrollToBottom(true));
    }
  }

  return {
    render,
    updateUploadProgress,
    scrollToBottom,
    setSearchQuery: (q) => { searchQuery = String(q || ''); }
  };
}
