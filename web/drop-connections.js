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

export function createConnectionsController({ token, haptic, showToast, isChatOnlyFn }) {
  const dialog = document.getElementById('dropConnectionsDialog');
  const closeBtn = document.getElementById('dropConnCloseBtn');
  const tabsRow = document.getElementById('dropConnTabs');
  const tabConnectBtn = document.getElementById('dropConnTabConnectBtn');
  const tabShareBtn = document.getElementById('dropConnTabShareBtn');
  const connectPane = document.getElementById('dropConnConnectPane');
  const sharePane = document.getElementById('dropConnSharePane');

  // Connect pane
  const refreshBtn = document.getElementById('dropConnRefreshBtn');
  const activeCard = document.getElementById('dropConnActiveCard');
  const errorBanner = document.getElementById('dropConnErrorBanner');
  const pairBanner = document.getElementById('dropConnPairBanner');
  const manualForm = document.getElementById('dropConnManualForm');
  const urlInput = document.getElementById('dropConnUrlInput');
  const inlineQrBtn = document.getElementById('dropConnInlineQrBtn');
  const scanHint = document.getElementById('dropConnScanHint');
  const discoveredList = document.getElementById('dropDiscoveredList');
  const sessionsList = document.getElementById('dropSessionsList');
  const countBadge = document.getElementById('dropConnCountBadge');

  // Share pane
  const shareNetSeg = document.getElementById('dropShareNetSeg');
  const shareModeNetworkBtn = document.getElementById('dropShareModeNetworkBtn');
  const shareModeHotspotBtn = document.getElementById('dropShareModeHotspotBtn');
  const shareScopeSeg = document.getElementById('dropShareScopeSeg');
  const shareScopeChatBtn = document.getElementById('dropShareScopeChatBtn');
  const shareScopeFullBtn = document.getElementById('dropShareScopeFullBtn');
  const hotspotBox = document.getElementById('dropShareHotspotControls');
  const hotspotStartRow = document.getElementById('dropShareHotspotStartRow');
  const hotspotToggleBtn = document.getElementById('dropShareHotspotToggleBtn');
  const hotspotActiveBar = document.getElementById('dropShareHotspotActiveBar');
  const hotspotSsidLabel = document.getElementById('dropHotspotSsidLabel');
  const hotspotPassLabel = document.getElementById('dropHotspotPassLabel');
  const hotspotStopBtn = document.getElementById('dropShareHotspotStopBtn');
  const audSeg = document.getElementById('dropShareAudienceSeg');
  const audAppBtn = document.getElementById('dropShareAudAppBtn');
  const audBrowserBtn = document.getElementById('dropShareAudBrowserBtn');
  const stepSeg = document.getElementById('dropShareBrowserStepSeg');
  const stepWifiBtn = document.getElementById('dropShareStepWifiBtn');
  const stepChatBtn = document.getElementById('dropShareStepChatBtn');
  const shareDesc = document.getElementById('dropShareDesc');
  const shareQrBox = document.getElementById('dropShareQrBox');
  const shareQrImg = document.getElementById('dropShareQrImg');
  const shareUrlField = document.getElementById('dropShareUrlField');
  const shareCopyBtn = document.getElementById('dropShareCopyBtn');
  const sysHotspotBtn = document.getElementById('dropShareSysHotspotBtn');

  attachDialogLightDismissFallback(dialog);

  let activeTab = 'connect';
  let shareNetMode = 'network'; // 'network' | 'hotspot'
  let shareScope = 'chat'; // 'chat' | 'full'
  let hotspotAudience = 'app'; // 'app' | 'browser'
  let browserStep = 'wifi'; // 'wifi' | 'chat'
  let lastNetworkQrKey = '';

  function readState() {
    try {
      const api = getNative();
      if (!api || typeof api.getConnectionsStateJson !== 'function') return null;
      return JSON.parse(api.getConnectionsStateJson() || '{}');
    } catch {
      return null;
    }
  }

  function setActiveTab(tab) {
    activeTab = tab === 'share' ? 'share' : 'connect';
    const isConn = activeTab === 'connect';
    tabConnectBtn?.classList.toggle('is-active', isConn);
    tabConnectBtn?.setAttribute('aria-selected', String(isConn));
    tabShareBtn?.classList.toggle('is-active', !isConn);
    tabShareBtn?.setAttribute('aria-selected', String(!isConn));
    if (connectPane) connectPane.hidden = !isConn;
    if (sharePane) sharePane.hidden = isConn;
    render();
  }

  function renderConnectPane(state) {
    if (activeCard) {
      activeCard.replaceChildren();
      const t = document.createElement('strong');
      const s = document.createElement('span');
      if (state.activeKind === 'local') {
        t.textContent = state.hotspot?.active
          ? `Точка Wi-Fi активна: ${state.hotspot.ssid || 'LuminaDrop'}`
          : 'Локальный режим телефона';
        s.textContent = state.activeHost ? `${state.activeHost}:${state.activePort}` : 'Раздача чата устройствам рядом';
      } else {
        t.textContent = `Подключено: ${state.activeName || 'ПК'}`;
        s.textContent = `${state.activeHost || ''}:${state.activePort || 8765} · ${state.activeScope === 'chatOnly' ? 'Только чат' : 'Полный доступ'}`;
      }
      activeCard.append(t, s);
    }

    if (errorBanner) {
      errorBanner.hidden = !state.lastError;
      errorBanner.textContent = state.lastError || '';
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
        cancelBtn.addEventListener('click', () => getNative()?.cancelPairing?.());
        pairBanner.append(msg, cancelBtn);
      } else {
        pairBanner.hidden = true;
      }
    }

    const peers = Array.isArray(state.discoveredPeers) ? state.discoveredPeers : [];
    const sessions = Array.isArray(state.savedSessions) ? state.savedSessions : [];
    if (scanHint) {
      scanHint.textContent = state.scanning ? 'поиск…' : (peers.length ? `${peers.length} в сети` : 'пусто');
    }

    if (discoveredList) {
      if (!peers.length) {
        const empty = document.createElement('div');
        empty.className = 'conn-empty';
        empty.textContent = state.scanning
          ? 'Ищем LuminaControl в домашнем Wi-Fi…'
          : 'Новых ПК в этой Wi-Fi сети не найдено.';
        discoveredList.replaceChildren(empty);
      } else {
        discoveredList.replaceChildren(...peers.map((peer) => {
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
          const dot = document.createElement('span');
          dot.className = 'conn-dot is-online';
          sub.append(dot, document.createTextNode(`в сети · ${peer.host}:${peer.port}`));
          meta.append(title, sub);

          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'btn btn-accent btn-compact';
          btn.textContent = peer.savedSessionId ? 'Открыть' : 'Подключить';
          btn.addEventListener('click', () => {
            haptic?.();
            if (peer.savedSessionId) {
              getNative()?.connectSession?.(peer.savedSessionId);
              dialog?.close();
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
        empty.textContent = 'Сохранённых подключений пока нет — вставь ссылку, отсканируй QR или выбери ПК выше.';
        sessionsList.replaceChildren(empty);
      } else {
        sessionsList.replaceChildren(...sessions.map((sess) => {
          const isCurrent = state.activeSessionId && state.activeSessionId === sess.id;
          const card = document.createElement('div');
          card.className = `conn-card is-clickable${isCurrent ? ' is-current' : ''}`;
          card.addEventListener('click', () => {
            haptic?.();
            getNative()?.connectSession?.(sess.id);
            dialog?.close();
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
            const next = prompt('Название устройства:', sess.displayName || 'Домашний ПК');
            if (next && next.trim()) getNative()?.renameSession?.(sess.id, next.trim());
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

  async function fetchNetworkQr(mode) {
    const reqKey = `${mode}:${token}`;
    lastNetworkQrKey = reqKey;
    if (shareUrlField) shareUrlField.value = 'Генерация QR…';
    try {
      const params = new URLSearchParams({ token, mode });
      const res = await fetch(`/api/drop/qr?${params.toString()}`, { cache: 'no-store' });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = await res.json();
      if (lastNetworkQrKey !== reqKey || shareNetMode !== 'network' || activeTab !== 'share') return;
      if (shareQrImg && data.qrDataUrl) shareQrImg.src = data.qrDataUrl;
      if (shareUrlField && data.url) shareUrlField.value = data.url;
    } catch {
      if (shareNetMode === 'network' && activeTab === 'share' && shareUrlField) shareUrlField.value = 'Не удалось сформировать QR';
    }
  }

  function renderSharePane(state) {
    const hasNative = Boolean(state);
    if (shareNetSeg) shareNetSeg.hidden = !hasNative;
    if (sysHotspotBtn) sysHotspotBtn.hidden = !hasNative;

    if (!hasNative) shareNetMode = 'network';
    const isHotspotMode = hasNative && shareNetMode === 'hotspot';

    shareModeNetworkBtn?.classList.toggle('is-active', !isHotspotMode);
    shareModeNetworkBtn?.setAttribute('aria-pressed', String(!isHotspotMode));
    shareModeHotspotBtn?.classList.toggle('is-active', isHotspotMode);
    shareModeHotspotBtn?.setAttribute('aria-pressed', String(isHotspotMode));

    const canChooseScope = !isHotspotMode && !(isChatOnlyFn?.());
    if (shareScopeSeg) shareScopeSeg.hidden = !canChooseScope;
    shareScopeChatBtn?.classList.toggle('is-active', shareScope === 'chat');
    shareScopeFullBtn?.classList.toggle('is-active', shareScope === 'full');

    if (hotspotBox) hotspotBox.hidden = !isHotspotMode;

    if (!isHotspotMode) {
      if (shareQrBox) shareQrBox.hidden = false;
      if (shareDesc) {
        shareDesc.textContent = canChooseScope && shareScope === 'full'
          ? 'Полный доступ ко всем вкладкам пульта ПК, тачпаду и переписке.'
          : 'Отсканируй со второго устройства в том же Wi-Fi — откроется этот чат без пульта ПК.';
      }
      const modeKey = `${shareScope}:${token}`;
      if (lastNetworkQrKey !== modeKey || !shareQrImg?.getAttribute('src')) {
        fetchNetworkQr(canChooseScope ? shareScope : 'chat');
      }
      return;
    }

    // Hotspot mode (SHAREit-style)
    const hs = state?.hotspot || {};
    const hsActive = Boolean(hs.active);
    if (hotspotStartRow) hotspotStartRow.hidden = hsActive;
    if (hotspotActiveBar) hotspotActiveBar.hidden = !hsActive;
    if (audSeg) audSeg.hidden = !hsActive;
    if (stepSeg) stepSeg.hidden = !hsActive || hotspotAudience !== 'browser';
    if (hotspotToggleBtn) hotspotToggleBtn.textContent = hs.starting ? 'Запуск точки…' : 'Включить точку Wi-Fi';

    if (!hsActive) {
      if (shareQrBox) shareQrBox.hidden = true;
      if (shareUrlField) shareUrlField.value = hs.error || '';
      if (shareDesc) {
        shareDesc.textContent = hs.error
          ? hs.error
          : 'Нажми «Включить точку Wi-Fi», чтобы раздать чат по QR без домашнего роутера.';
      }
      return;
    }

    if (hotspotSsidLabel) hotspotSsidLabel.textContent = `Сеть: ${hs.ssid || 'LuminaDrop'}`;
    if (hotspotPassLabel) hotspotPassLabel.textContent = hs.passphrase ? `Пароль: ${hs.passphrase}` : 'Без пароля';

    const isAppAud = hotspotAudience === 'app';
    audAppBtn?.classList.toggle('is-active', isAppAud);
    audBrowserBtn?.classList.toggle('is-active', !isAppAud);
    stepWifiBtn?.classList.toggle('is-active', browserStep === 'wifi');
    stepChatBtn?.classList.toggle('is-active', browserStep === 'chat');

    if (shareQrBox) shareQrBox.hidden = false;
    if (isAppAud) {
      if (shareQrImg && hs.smartQrDataUrl) shareQrImg.src = hs.smartQrDataUrl;
      if (shareUrlField) shareUrlField.value = hs.chatUrl || '';
      if (shareDesc) shareDesc.textContent = 'На другом телефоне с LuminaMobile отсканируй этот один QR — он сам подключится к Wi-Fi и откроет чат.';
    } else if (browserStep === 'wifi') {
      if (shareQrImg && hs.wifiQrDataUrl) shareQrImg.src = hs.wifiQrDataUrl;
      if (shareUrlField) shareUrlField.value = `Сеть: ${hs.ssid} · Пароль: ${hs.passphrase}`;
      if (shareDesc) shareDesc.textContent = 'Шаг 1: отсканируй обычной камерой телефона, чтобы подключиться к Wi-Fi без ввода пароля.';
    } else {
      if (shareQrImg && hs.chatQrDataUrl) shareQrImg.src = hs.chatQrDataUrl;
      if (shareUrlField) shareUrlField.value = hs.chatUrl || '';
      if (shareDesc) shareDesc.textContent = 'Шаг 2: после подключения к Wi-Fi отсканируй этот QR, чтобы открыть чат в браузере.';
    }
  }

  function render() {
    const state = readState();
    const sessions = Array.isArray(state?.savedSessions) ? state.savedSessions : [];
    const onlineCount = sessions.filter((s) => s.online).length;
    if (countBadge) {
      countBadge.textContent = sessions.length > 0 ? `${onlineCount || sessions.length}` : '';
    }
    if (!dialog || !dialog.open) return;

    if (tabsRow) tabsRow.hidden = !state;
    if (!state && activeTab !== 'share') {
      activeTab = 'share';
    }
    if (connectPane) connectPane.hidden = activeTab !== 'connect';
    if (sharePane) sharePane.hidden = activeTab !== 'share';

    if (activeTab === 'connect' && state) renderConnectPane(state);
    else renderSharePane(state);
  }

  function open(initialTab = 'connect') {
    if (!dialog) return;
    const state = readState();
    if (!state) initialTab = 'share';
    setActiveTab(initialTab);
    if (!dialog.open) dialog.showModal();
    render();
    if (initialTab === 'connect') {
      getNative()?.refreshDiscovery?.();
    }
  }

  closeBtn?.addEventListener('click', () => dialog?.close());
  tabConnectBtn?.addEventListener('click', () => { haptic?.(); setActiveTab('connect'); getNative()?.refreshDiscovery?.(); });
  tabShareBtn?.addEventListener('click', () => { haptic?.(); setActiveTab('share'); });

  refreshBtn?.addEventListener('click', () => { haptic?.(); getNative()?.refreshDiscovery?.(); });
  inlineQrBtn?.addEventListener('click', () => { haptic?.(); getNative()?.scanPcQr?.(); });
  manualForm?.addEventListener('submit', (e) => {
    e.preventDefault();
    const val = (urlInput?.value || '').trim();
    if (!val) {
      urlInput?.focus();
      return;
    }
    haptic?.();
    getNative()?.connectByUrl?.(val);
    urlInput.value = '';
  });

  shareModeNetworkBtn?.addEventListener('click', () => {
    haptic?.();
    shareNetMode = 'network';
    lastNetworkQrKey = '';
    render();
  });
  shareModeHotspotBtn?.addEventListener('click', () => {
    haptic?.();
    shareNetMode = 'hotspot';
    render();
  });
  shareScopeChatBtn?.addEventListener('click', () => { haptic?.(); shareScope = 'chat'; lastNetworkQrKey = ''; render(); });
  shareScopeFullBtn?.addEventListener('click', () => { haptic?.(); shareScope = 'full'; lastNetworkQrKey = ''; render(); });

  hotspotToggleBtn?.addEventListener('click', () => { haptic?.(); getNative()?.startLocalHotspot?.(); });
  hotspotStopBtn?.addEventListener('click', () => { haptic?.(); getNative()?.stopLocalHotspot?.(); });
  audAppBtn?.addEventListener('click', () => { haptic?.(); hotspotAudience = 'app'; render(); });
  audBrowserBtn?.addEventListener('click', () => { haptic?.(); hotspotAudience = 'browser'; render(); });
  stepWifiBtn?.addEventListener('click', () => { haptic?.(); browserStep = 'wifi'; render(); });
  stepChatBtn?.addEventListener('click', () => { haptic?.(); browserStep = 'chat'; render(); });

  shareCopyBtn?.addEventListener('click', async () => {
    const val = shareUrlField?.value || '';
    if (!val) return;
    haptic?.();
    try {
      await navigator.clipboard.writeText(val);
      showToast?.('Скопировано');
    } catch {
      showToast?.('Не удалось скопировать');
    }
  });
  sysHotspotBtn?.addEventListener('click', () => { haptic?.(); getNative()?.openSystemHotspotSettings?.(); });

  window.addEventListener('lumina-connections-update', render);
  window.addEventListener('lumina-open-connections', (e) => {
    open(e?.detail?.tab || 'connect');
  });

  return { open, render };
}
