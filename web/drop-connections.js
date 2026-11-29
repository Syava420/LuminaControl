import { attachDialogLightDismissFallback } from './settings.js';

function formatSessionWhen(unixMs) {
  const ts = Number(unixMs || 0);
  if (!ts) return 'ранее';
  const diffSec = Math.max(0, Math.floor((Date.now() - ts) / 1000));
  if (diffSec < 60) return 'только что';
  if (diffSec < 3600) return `${Math.floor(diffSec / 60)} мин назад`;
  const d = new Date(ts);
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  const target = new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((today - target) / 86400000);
  const hhmm = d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
  if (diffDays === 0) return `Сегодня, ${hhmm}`;
  if (diffDays === 1) return `Вчера, ${hhmm}`;
  return d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'short' }) + `, ${hhmm}`;
}

function getNative() {
  return window.LuminaNative || null;
}

export function createConnectionsController({ haptic, showToast }) {
  const dialog = document.getElementById('dropConnectionsDialog');
  const closeBtn = document.getElementById('dropConnCloseBtn');
  const refreshBtn = document.getElementById('dropConnRefreshBtn');
  const activeCard = document.getElementById('dropConnActiveCard');
  const errorBanner = document.getElementById('dropConnErrorBanner');
  const pairBanner = document.getElementById('dropConnPairBanner');
  const scanHint = document.getElementById('dropConnScanHint');
  const discoveredList = document.getElementById('dropDiscoveredList');
  const sessionsList = document.getElementById('dropSessionsList');
  const scanQrBtn = document.getElementById('dropConnScanQrBtn');
  const hostLocalBtn = document.getElementById('dropConnHostLocalBtn');
  const pasteLinkBtn = document.getElementById('dropConnPasteLinkBtn');
  const countBadge = document.getElementById('dropConnCountBadge');

  attachDialogLightDismissFallback(dialog);

  function readState() {
    try {
      const api = getNative();
      if (!api || typeof api.getConnectionsStateJson !== 'function') return null;
      return JSON.parse(api.getConnectionsStateJson() || '{}');
    } catch {
      return null;
    }
  }

  function render() {
    const state = readState();
    if (!state) return;

    const sessions = Array.isArray(state.savedSessions) ? state.savedSessions : [];
    const peers = Array.isArray(state.discoveredPeers) ? state.discoveredPeers : [];
    const onlineCount = sessions.filter((s) => s.online).length;
    if (countBadge) {
      countBadge.textContent = sessions.length > 0 ? `${onlineCount || sessions.length}` : '';
    }

    if (!dialog || !dialog.open) return;

    if (activeCard) {
      if (state.activeKind === 'local') {
        activeCard.innerHTML = '';
        const t = document.createElement('strong');
        t.textContent = 'Локальный режим телефона (QR)';
        const s = document.createElement('span');
        s.textContent = state.activeHost ? `${state.activeHost}:${state.activePort}` : 'Раздаёт чат другим устройствам';
        activeCard.append(t, s);
      } else {
        activeCard.innerHTML = '';
        const t = document.createElement('strong');
        t.textContent = `Подключено: ${state.activeName || 'ПК'}`;
        const s = document.createElement('span');
        s.textContent = `${state.activeHost || ''}:${state.activePort || 8765} · ${state.activeScope === 'chatOnly' ? 'Только чат' : 'Полный доступ'}`;
        activeCard.append(t, s);
      }
    }

    if (errorBanner) {
      if (state.lastError) {
        errorBanner.hidden = false;
        errorBanner.textContent = state.lastError;
      } else {
        errorBanner.hidden = true;
        errorBanner.textContent = '';
      }
    }

    if (pairBanner) {
      if (state.pairingPendingName) {
        pairBanner.hidden = false;
        pairBanner.replaceChildren();
        const msg = document.createElement('span');
        msg.textContent = `Ожидаем «Разрешить» на «${state.pairingPendingName}»…`;
        const cancelBtn = document.createElement('button');
        cancelBtn.type = 'button';
        cancelBtn.className = 'btn btn-subtle btn-compact';
        cancelBtn.textContent = 'Отмена';
        cancelBtn.addEventListener('click', () => {
          getNative()?.cancelPairing?.();
        });
        pairBanner.append(msg, cancelBtn);
      } else {
        pairBanner.hidden = true;
      }
    }

    if (scanHint) {
      scanHint.textContent = state.scanning ? 'поиск…' : `${peers.length} найдено`;
    }

    if (discoveredList) {
      const unpairedOrPeers = peers;
      if (!unpairedOrPeers.length) {
        const empty = document.createElement('div');
        empty.className = 'conn-empty';
        empty.textContent = state.scanning
          ? 'Ищем устройства LuminaControl в Wi-Fi…'
          : 'Новых устройств в этой Wi-Fi сети не найдено.';
        discoveredList.replaceChildren(empty);
      } else {
        discoveredList.replaceChildren(...unpairedOrPeers.map((peer) => {
          const card = document.createElement('div');
          card.className = 'conn-card';
          const avatar = document.createElement('div');
          avatar.className = 'conn-avatar';
          avatar.textContent = peer.kind === 'mobile' ? 'ТЛ' : 'ПК';

          const meta = document.createElement('div');
          meta.className = 'conn-meta';
          const title = document.createElement('div');
          title.className = 'conn-name';
          title.textContent = peer.deviceName || 'ПК в сети';
          const sub = document.createElement('div');
          sub.className = 'conn-sub';
          sub.innerHTML = '';
          const dot = document.createElement('span');
          dot.className = 'conn-dot is-online';
          const info = document.createTextNode(`в сети · ${peer.host}:${peer.port}`);
          sub.append(dot, info);
          meta.append(title, sub);

          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'btn btn-accent btn-compact';
          btn.textContent = peer.savedSessionId ? 'Открыть' : 'Подключить';
          btn.addEventListener('click', () => {
            haptic?.();
            if (peer.savedSessionId) {
              getNative()?.connectSession?.(peer.savedSessionId);
              dialog.close();
            } else {
              getNative()?.connectDiscoveredPeer?.(peer.host, Number(peer.port || 8765));
            }
          });

          card.append(avatar, meta, btn);
          return card;
        }));
      }
    }

    if (sessionsList) {
      if (!sessions.length) {
        const empty = document.createElement('div');
        empty.className = 'conn-empty';
        empty.textContent = 'Пока нет сохранённых сессий. Подключитесь по Wi-Fi выше или через QR-код.';
        sessionsList.replaceChildren(empty);
      } else {
        sessionsList.replaceChildren(...sessions.map((sess) => {
          const isCurrent = state.activeSessionId && state.activeSessionId === sess.id;
          const card = document.createElement('div');
          card.className = `conn-card is-clickable${isCurrent ? ' is-current' : ''}`;
          card.addEventListener('click', () => {
            haptic?.();
            getNative()?.connectSession?.(sess.id);
            dialog.close();
          });

          const avatar = document.createElement('div');
          avatar.className = 'conn-avatar';
          avatar.textContent = sess.kind === 'mobile' ? 'ТЛ' : 'ПК';

          const meta = document.createElement('div');
          meta.className = 'conn-meta';
          const title = document.createElement('div');
          title.className = 'conn-name';
          title.textContent = sess.displayName || 'Домашний ПК';

          const sub = document.createElement('div');
          sub.className = 'conn-sub';
          const dot = document.createElement('span');
          dot.className = `conn-dot${sess.online ? ' is-online' : ''}`;
          const when = isCurrent ? 'подключено сейчас' : formatSessionWhen(sess.lastConnectedAtMs);
          const role = sess.kind === 'mobile' ? 'Телефон' : (sess.scope === 'chatOnly' ? 'Чат' : 'Пульт и чат');
          sub.append(dot, document.createTextNode(`${sess.online ? 'в сети' : 'не в сети'} · ${when} · ${role}`));
          meta.append(title, sub);

          const actions = document.createElement('div');
          actions.className = 'conn-row-actions';

          const renameBtn = document.createElement('button');
          renameBtn.type = 'button';
          renameBtn.className = 'conn-mini-btn';
          renameBtn.textContent = '✎';
          renameBtn.title = 'Переименовать';
          renameBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            const next = prompt('Новое название подключения:', sess.displayName || 'Домашний ПК');
            if (next && next.trim()) {
              getNative()?.renameSession?.(sess.id, next.trim());
            }
          });

          const delBtn = document.createElement('button');
          delBtn.type = 'button';
          delBtn.className = 'conn-mini-btn is-danger';
          delBtn.textContent = '✕';
          delBtn.title = 'Удалить сессию';
          delBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            getNative()?.deleteSession?.(sess.id);
            showToast?.('Сессия удалена');
          });

          actions.append(renameBtn, delBtn);
          card.append(avatar, meta, actions);
          return card;
        }));
      }
    }
  }

  function open() {
    if (!dialog) return;
    if (!dialog.open) dialog.showModal();
    render();
    getNative()?.refreshDiscovery?.();
  }

  closeBtn?.addEventListener('click', () => dialog?.close());
  refreshBtn?.addEventListener('click', () => {
    haptic?.();
    getNative()?.refreshDiscovery?.();
  });
  scanQrBtn?.addEventListener('click', () => {
    haptic?.();
    dialog?.close();
    getNative()?.scanPcQr?.();
  });
  hostLocalBtn?.addEventListener('click', () => {
    haptic?.();
    getNative()?.switchToLocalServer?.();
    dialog?.close();
  });
  pasteLinkBtn?.addEventListener('click', () => {
    haptic?.();
    dialog?.close();
    getNative()?.openPcSetup?.();
  });

  window.addEventListener('lumina-connections-update', render);
  window.addEventListener('lumina-open-connections', open);

  return { open, render };
}
