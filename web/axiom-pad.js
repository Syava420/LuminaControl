let cmdCounter = 0;

function nextCommandId() {
  cmdCounter += 1;
  return `ax-${Date.now().toString(36)}-${cmdCounter}`;
}

export function initAxiomPad({
  sendReliable,
  haptic,
  showToast,
  getPrefs,
  getActiveSite,
  onExitAxiomMode,
  onStatusTextChange
}) {
  const topControls = document.getElementById('axiomTopControls');
  const exitModeBtn = document.getElementById('axiomExitBtn');
  const statusChip = document.getElementById('axiomStatusChip');
  const editBtn = document.getElementById('axiomEditBtn');
  const editForm = document.getElementById('axiomEditForm');
  const amountInput = document.getElementById('axiomAmountInput');
  const editCancelBtn = document.getElementById('axiomEditCancelBtn');
  const sitesAmountLabel = document.getElementById('sitesAxiomAmountLabel');
  const tradeStage = document.getElementById('padTradeStage');
  const mouseButtonsRow = document.querySelector('.mouse-buttons');
  const watermarkEl = document.getElementById('touchpadWatermark');
  const buyBtn = document.getElementById('axiomBuyBtn');
  const buyAmountLabel = document.getElementById('axiomBuyAmountLabel');
  const sellBtn = document.getElementById('axiomSellBtn');

  let currentState = {
    connected: false,
    axiomActive: false,
    tokenActive: false,
    hasPosition: false,
    txPending: false,
    buyPresets: [0.5, 1.0, 1.5, 2.0],
    fastBuyAmount: 0.1
  };
  let isEditing = false;
  let activeCommandId = null;
  let lockTimer = null;

  function isModeEnabled() {
    return getActiveSite?.() === 'axiom';
  }

  function formatSol(val) {
    const num = Number(val);
    if (!Number.isFinite(num) || num <= 0) return '0.1';
    return String(Number(num.toFixed(4)));
  }

  function getBuyAmount(state = currentState) {
    if (Array.isArray(state.buyPresets) && state.buyPresets.length > 0) {
      const first = Number(state.buyPresets[0]);
      if (Number.isFinite(first) && first > 0) return first;
    }
    const fast = Number(state.fastBuyAmount);
    return Number.isFinite(fast) && fast > 0 ? fast : 0.1;
  }

  function canTradeNow() {
    return (
      isModeEnabled() &&
      currentState.connected &&
      currentState.axiomActive &&
      currentState.tokenActive &&
      !currentState.txPending &&
      !activeCommandId
    );
  }

  function lockBriefly(commandId) {
    clearTimeout(lockTimer);
    activeCommandId = commandId;
    syncControls();
    lockTimer = setTimeout(() => {
      if (activeCommandId === commandId) {
        activeCommandId = null;
        syncControls();
      }
    }, 3500);
  }

  async function dispatchCommand(payload) {
    const commandId = nextCommandId();
    const full = { commandId, ...payload };
    lockBriefly(commandId);
    try {
      const res = await sendReliable(
        { type: 'axiom_command', ...full },
        '/api/axiom/command',
        full
      );
      if (res && (res.ok === false || (res.ack && res.ack.ok === false))) {
        clearTimeout(lockTimer);
        if (activeCommandId === commandId) activeCommandId = null;
        const msg = res.ack?.message || res.message || res.error || 'Команда отклонена';
        showToast(msg);
        syncControls();
      }
    } catch {
      clearTimeout(lockTimer);
      if (activeCommandId === commandId) activeCommandId = null;
      showToast('Не удалось отправить команду');
      syncControls();
    }
  }

  function resolveExtensionBadge(busy) {
    if (!currentState.connected) return ['offline', 'Оффлайн'];
    if (!currentState.axiomActive) return ['warn', 'Нет Axiom'];
    if (busy) return ['busy', 'Сделка'];
    if (currentState.tokenActive) return ['ready', 'Монета'];
    return ['idle', 'Pulse'];
  }

  function syncControls() {
    const enabled = isModeEnabled();
    const prefs = getPrefs?.() || {};
    const layout = prefs.axiomLayout || 'both';
    const sideWidth = Number.isFinite(Number(prefs.axiomSideWidth)) ? Number(prefs.axiomSideWidth) : 84;

    const busy = currentState.txPending || Boolean(activeCommandId);
    const inToken = enabled && currentState.connected && currentState.axiomActive && currentState.tokenActive;
    const canTrade = canTradeNow();
    const formatted = formatSol(getBuyAmount());

    if (topControls) {
      topControls.hidden = !enabled;
    }
    if (mouseButtonsRow) {
      mouseButtonsRow.hidden = enabled;
    }
    if (!enabled && isEditing) {
      isEditing = false;
      if (editForm) editForm.hidden = true;
    }

    const isSingle = layout === 'single-left' || layout === 'single-right';
    const showBuy = inToken && (!isSingle || !currentState.hasPosition);
    const showSell = inToken && (!isSingle || currentState.hasPosition);

    if (tradeStage) {
      tradeStage.style.setProperty('--axiom-side-width', `${sideWidth}px`);
      tradeStage.dataset.hasToken = String(inToken);
      tradeStage.dataset.layout = inToken ? layout : 'none';
    }

    if (buyAmountLabel) {
      buyAmountLabel.textContent = `${formatted} SOL`;
    }
    if (sitesAmountLabel) {
      sitesAmountLabel.textContent = `${formatted} SOL`;
    }
    if (buyBtn) {
      buyBtn.hidden = !showBuy;
      buyBtn.disabled = !canTrade;
    }
    if (sellBtn) {
      sellBtn.hidden = !showSell;
      sellBtn.disabled = !canTrade;
    }

    if (watermarkEl) {
      if (!enabled) {
        watermarkEl.textContent = '1 тап — ЛКМ · 2× — двойной клик · 2 пальца — скролл';
      } else if (inToken) {
        watermarkEl.textContent = '2× тап — выход в Pulse';
      } else {
        watermarkEl.textContent = 'Pulse: выбери монету на экране ПК';
      }
    }

    if (editBtn) {
      editBtn.textContent = `${formatted} SOL ✎`;
      editBtn.disabled = !currentState.connected || busy;
      editBtn.classList.toggle('is-active', isEditing);
      editBtn.setAttribute('aria-pressed', String(isEditing));
    }

    const [badgeState, badgeLabel] = resolveExtensionBadge(busy);
    if (statusChip) {
      statusChip.dataset.state = badgeState;
      statusChip.textContent = badgeLabel;
    }
    onStatusTextChange?.(badgeState, badgeLabel);
  }

  function setEditMode(editing) {
    isEditing = Boolean(editing);
    if (editForm) editForm.hidden = !isEditing;
    syncControls();
    if (isEditing && amountInput) {
      amountInput.value = formatSol(getBuyAmount());
      amountInput.focus();
      try {
        amountInput.select();
      } catch {}
    }
  }

  function handlePadDoubleTap() {
    if (!isModeEnabled() || !currentState.connected || !currentState.axiomActive || !currentState.tokenActive) {
      return false;
    }
    if (!activeCommandId) {
      dispatchCommand({ action: 'pulse' });
    }
    return true;
  }

  exitModeBtn?.addEventListener('click', () => {
    haptic();
    setEditMode(false);
    onExitAxiomMode?.();
  });

  buyBtn?.addEventListener('click', () => {
    if (!canTradeNow()) return;
    haptic();
    dispatchCommand({ action: 'buy', amountSol: getBuyAmount() });
  });

  sellBtn?.addEventListener('click', () => {
    if (!canTradeNow()) return;
    haptic();
    dispatchCommand({ action: 'sell', percent: 1.0 });
  });

  editBtn?.addEventListener('click', () => {
    haptic();
    setEditMode(!isEditing);
  });

  editCancelBtn?.addEventListener('click', () => {
    haptic();
    setEditMode(false);
  });

  editForm?.addEventListener('submit', (ev) => {
    ev.preventDefault();
    haptic();
    const raw = (amountInput?.value || '').trim().replace(',', '.');
    const parsed = Number.parseFloat(raw);
    if (!Number.isFinite(parsed) || parsed < 0.001 || parsed > 1000) {
      showToast('Укажи сумму от 0.001 до 1000 SOL');
      return;
    }
    const rounded = Number(parsed.toFixed(4));
    currentState = {
      ...currentState,
      buyPresets: [rounded, rounded, rounded, rounded],
      fastBuyAmount: rounded
    };
    setEditMode(false);
    dispatchCommand({ action: 'set_buy_presets', presets: [rounded, rounded, rounded, rounded] });
  });

  function renderState(nextState) {
    if (!nextState) return;
    const isConnected = Boolean(nextState.connected);
    currentState = {
      connected: isConnected,
      axiomActive: Boolean(nextState.axiomActive),
      tokenActive: Boolean(nextState.tokenActive),
      hasPosition: Boolean(nextState.hasPosition),
      txPending: Boolean(nextState.txPending),
      buyPresets: Array.isArray(nextState.buyPresets) && nextState.buyPresets.length > 0
        ? nextState.buyPresets.slice(0, 4)
        : currentState.buyPresets,
      fastBuyAmount: Number.isFinite(Number(nextState.fastBuyAmount)) && Number(nextState.fastBuyAmount) > 0
        ? Number(nextState.fastBuyAmount)
        : currentState.fastBuyAmount
    };
    if (!isConnected && isEditing) {
      setEditMode(false);
    }
    if (!currentState.txPending && activeCommandId && !lockTimer) {
      activeCommandId = null;
    }
    syncControls();
  }

  function handleAck(ack) {
    if (!ack) return;
    if (ack.commandId && activeCommandId && ack.commandId !== activeCommandId) {
      return;
    }
    clearTimeout(lockTimer);
    lockTimer = null;
    activeCommandId = null;
    if (ack.message) {
      showToast(ack.message);
    } else if (ack.ok === false) {
      showToast('Команда не выполнена');
    }
    syncControls();
  }

  syncControls();
  return { renderState, handleAck, handlePadDoubleTap, syncControls };
}
