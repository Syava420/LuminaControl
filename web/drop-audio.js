const AUDIO_EXT_RE = /\.(mp3|wav|ogg|flac|m4a|aac|opus|amr|wma|3ga|mka|weba|mid|aiff|alac)$/i;

export function isAudioItem(item) {
  if (!item || (item.kind !== 'file' && item.kind !== 'image')) return false;
  if (item.mimeType && item.mimeType.toLowerCase().startsWith('audio/')) return true;
  return AUDIO_EXT_RE.test(item.fileName || '');
}

function formatAudioClock(sec) {
  const s = Math.max(0, Math.floor(Number(sec) || 0));
  const m = Math.floor(s / 60);
  const rem = s % 60;
  return `${m}:${String(rem).padStart(2, '0')}`;
}

function createPlayIconSvg(paused) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', '18');
  svg.setAttribute('height', '18');
  svg.setAttribute('fill', 'currentColor');
  svg.setAttribute('aria-hidden', 'true');
  if (paused) {
    const poly = document.createElementNS(ns, 'polygon');
    poly.setAttribute('points', '7 5 19 12 7 19 7 5');
    svg.appendChild(poly);
  } else {
    const r1 = document.createElementNS(ns, 'rect');
    r1.setAttribute('x', '6');
    r1.setAttribute('y', '5');
    r1.setAttribute('width', '4');
    r1.setAttribute('height', '14');
    r1.setAttribute('rx', '1');
    const r2 = document.createElementNS(ns, 'rect');
    r2.setAttribute('x', '14');
    r2.setAttribute('y', '5');
    r2.setAttribute('width', '4');
    r2.setAttribute('height', '14');
    r2.setAttribute('rx', '1');
    svg.append(r1, r2);
  }
  return svg;
}

export function createAudioPlayerController({ buildStreamUrl, formatBytes }) {
  const players = new Map();
  let activeId = null;

  function pauseOthers(exceptId) {
    for (const [id, entry] of players.entries()) {
      if (id !== exceptId && !entry.audio.paused) {
        entry.audio.pause();
      }
    }
  }

  function getOrCreateSlot(item) {
    const url = buildStreamUrl(item.id, false);
    let slot = players.get(item.id);
    if (slot) {
      if (slot.url !== url) {
        slot.url = url;
        slot.audio.src = url;
      }
      return slot;
    }

    const audio = new Audio(url);
    audio.preload = 'metadata';
    slot = {
      item,
      url,
      audio,
      seeking: false,
      ui: null
    };

    const syncUi = () => {
      const ui = slot.ui;
      if (!ui || !ui.root.isConnected) return;
      const dur = Number.isFinite(audio.duration) && audio.duration > 0 ? audio.duration : 0;
      const cur = Number.isFinite(audio.currentTime) ? audio.currentTime : 0;
      const isPaused = audio.paused;

      ui.playBtn.replaceChildren(createPlayIconSvg(isPaused));
      ui.playBtn.setAttribute('aria-label', isPaused ? 'Воспроизвести аудио' : 'Пауза');
      ui.root.classList.toggle('is-playing', !isPaused);

      const pct = dur > 0 ? Math.min(100, Math.max(0, (cur / dur) * 100)) : 0;
      if (!slot.seeking) {
        ui.seek.value = dur > 0 ? String(Math.round((cur / dur) * 1000)) : '0';
        ui.seek.style.setProperty('--audio-pct', `${pct.toFixed(1)}%`);
      }

      const sizeText = formatBytes ? formatBytes(item.sizeBytes) : '';
      if (dur > 0) {
        const clock = !isPaused || cur > 0 ? `${formatAudioClock(cur)} / ${formatAudioClock(dur)}` : formatAudioClock(dur);
        ui.subEl.textContent = sizeText ? `${clock} · ${sizeText}` : clock;
      } else {
        ui.subEl.textContent = sizeText || 'Аудио';
      }
    };

    slot.syncUi = syncUi;
    audio.addEventListener('loadedmetadata', syncUi);
    audio.addEventListener('timeupdate', syncUi);
    audio.addEventListener('play', () => {
      activeId = item.id;
      pauseOthers(item.id);
      syncUi();
    });
    audio.addEventListener('pause', syncUi);
    audio.addEventListener('ended', () => {
      audio.currentTime = 0;
      if (activeId === item.id) activeId = null;
      syncUi();
    });
    audio.addEventListener('error', () => {
      if (slot.ui?.subEl) slot.ui.subEl.textContent = 'Не удалось загрузить аудио';
      syncUi();
    });

    players.set(item.id, slot);
    return slot;
  }

  function pruneDeleted(activeItems) {
    const alive = new Set((activeItems || []).map((x) => x.id));
    for (const [id, slot] of players.entries()) {
      if (!alive.has(id)) {
        try { slot.audio.pause(); slot.audio.removeAttribute('src'); } catch {}
        players.delete(id);
      }
    }
  }

  function buildAudioContent(item) {
    const slot = getOrCreateSlot(item);
    const root = document.createElement('div');
    root.className = 'tg-audio-player';

    const playBtn = document.createElement('button');
    playBtn.type = 'button';
    playBtn.className = 'tg-audio-play-btn tg-audio-control';
    playBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (slot.audio.paused) {
        slot.audio.play().catch(() => {});
      } else {
        slot.audio.pause();
      }
    });

    const info = document.createElement('div');
    info.className = 'tg-audio-meta';

    const title = document.createElement('div');
    title.className = 'chat-file-name tg-audio-title';
    title.textContent = item.fileName || 'Аудио';

    const seek = document.createElement('input');
    seek.type = 'range';
    seek.min = '0';
    seek.max = '1000';
    seek.value = '0';
    seek.className = 'tg-audio-seek tg-audio-control';
    seek.setAttribute('aria-label', `Перемотка ${item.fileName || 'аудио'}`);
    seek.addEventListener('click', (e) => e.stopPropagation());
    seek.addEventListener('pointerdown', (e) => {
      e.stopPropagation();
      slot.seeking = true;
    });
    seek.addEventListener('input', (e) => {
      e.stopPropagation();
      const frac = Number(seek.value) / 1000;
      seek.style.setProperty('--audio-pct', `${(frac * 100).toFixed(1)}%`);
      if (Number.isFinite(slot.audio.duration) && slot.audio.duration > 0) {
        slot.audio.currentTime = frac * slot.audio.duration;
      }
    });
    const finishSeek = () => {
      slot.seeking = false;
      slot.syncUi();
    };
    seek.addEventListener('pointerup', finishSeek);
    seek.addEventListener('pointercancel', finishSeek);
    seek.addEventListener('change', finishSeek);

    const subEl = document.createElement('div');
    subEl.className = 'chat-file-size tg-audio-sub';

    info.append(title, seek, subEl);
    root.append(playBtn, info);

    slot.ui = { root, playBtn, seek, subEl };
    slot.syncUi();
    return root;
  }

  return { buildAudioContent, pruneDeleted };
}
