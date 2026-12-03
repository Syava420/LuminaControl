const ANCHOR = '\u200B';

function commonPrefixLen(a, b) {
  const len = Math.min(a.length, b.length);
  let i = 0;
  while (i < len && a.charCodeAt(i) === b.charCodeAt(i)) {
    i++;
  }
  return i;
}

function bindLiveInputField({
  formEl,
  inputEl,
  placeholderEl,
  backspaceBtn,
  enterBtn,
  sendDiff,
  sendEnter,
  haptic
}) {
  if (!inputEl) return { reset: () => {} };

  let lastShadow = '';
  let isComposing = false;
  let suppressNextInput = false;

  function updatePlaceholder() {
    if (placeholderEl) {
      placeholderEl.hidden = lastShadow.length > 0;
    }
  }

  function resetLiveAnchor() {
    suppressNextInput = true;
    inputEl.value = ANCHOR;
    try {
      inputEl.setSelectionRange(1, 1);
    } catch {}
    lastShadow = '';
    updatePlaceholder();
    queueMicrotask(() => { suppressNextInput = false; });
  }

  inputEl.addEventListener('focus', () => {
    if (!inputEl.value) {
      resetLiveAnchor();
    } else if (inputEl.value === ANCHOR) {
      try { inputEl.setSelectionRange(1, 1); } catch {}
    }
  });

  inputEl.addEventListener('compositionstart', () => {
    isComposing = true;
  });

  function syncFromInputValue(forceFlush = false) {
    if (suppressNextInput) return;

    const raw = inputEl.value;
    if (raw === '' && lastShadow.length === 0) {
      sendDiff(1, '', false);
      resetLiveAnchor();
      return;
    }

    let clean = raw.replace(/\u200B/g, '');
    let pressEnter = false;
    if (clean.endsWith('\n')) {
      clean = clean.slice(0, -1);
      pressEnter = true;
    }

    const prefix = commonPrefixLen(lastShadow, clean);
    const erase = lastShadow.length - prefix;
    const insert = clean.slice(prefix);

    sendDiff(erase, insert, pressEnter);

    if (pressEnter) {
      resetLiveAnchor();
      return;
    }

    lastShadow = clean;
    if ((forceFlush || (!isComposing && clean.length > 50 && clean.endsWith(' ')))) {
      resetLiveAnchor();
    } else {
      updatePlaceholder();
    }
  }

  inputEl.addEventListener('compositionend', () => {
    isComposing = false;
    queueMicrotask(() => syncFromInputValue(false));
  });

  inputEl.addEventListener('beforeinput', (e) => {
    if (e.inputType === 'insertLineBreak' || e.inputType === 'insertParagraph') {
      e.preventDefault();
      haptic();
      syncFromInputValue(false);
      sendEnter();
      resetLiveAnchor();
      return;
    }

    if (e.inputType === 'deleteContentBackward' && lastShadow.length === 0 && !isComposing) {
      e.preventDefault();
      sendDiff(1, '', false);
      resetLiveAnchor();
    }
  });

  inputEl.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' || e.keyCode === 13) {
      e.preventDefault();
      haptic();
      isComposing = false;
      syncFromInputValue(false);
      sendEnter();
      resetLiveAnchor();
      return;
    }

    if (e.key === 'Backspace' && lastShadow.length === 0 && !e.isComposing && !isComposing) {
      e.preventDefault();
      sendDiff(1, '', false);
      resetLiveAnchor();
    }
  });

  inputEl.addEventListener('input', () => syncFromInputValue(false));

  formEl?.addEventListener('submit', (e) => {
    e.preventDefault();
    haptic();
    isComposing = false;
    syncFromInputValue(false);
    sendEnter();
    resetLiveAnchor();
  });

  backspaceBtn?.addEventListener('click', () => {
    haptic();
    isComposing = false;
    if (lastShadow.length > 0) {
      lastShadow = lastShadow.slice(0, -1);
      suppressNextInput = true;
      inputEl.value = ANCHOR + lastShadow;
      const caret = inputEl.value.length;
      try { inputEl.setSelectionRange(caret, caret); } catch {}
      updatePlaceholder();
      queueMicrotask(() => { suppressNextInput = false; });
    }
    sendDiff(1, '', false);
  });

  enterBtn?.addEventListener('click', () => {
    haptic();
    sendEnter();
    resetLiveAnchor();
  });

  resetLiveAnchor();
  return { reset: resetLiveAnchor };
}

export function initKeyboard({ sendReliable, haptic, showToast, onOpenKeyboard }) {
  const kbDrawer = document.getElementById('kbDrawer');
  const kbToggleBtn = document.getElementById('kbToggleBtn');
  const kbCloseBtn = document.getElementById('kbCloseBtn');
  const kbAutoBtn = document.getElementById('kbAutoBtn');
  const modeBtns = [...document.querySelectorAll('[data-kb-mode]')];
  const liveBox = document.getElementById('kbLiveBox');
  const draftBox = document.getElementById('kbDraftBox');

  const liveInput = document.getElementById('liveInput');
  const textInput = document.getElementById('textInput');
  const typeTextBtn = document.getElementById('typeTextBtn');
  const clipboardBtn = document.getElementById('clipboardBtn');
  const openUrlBtn = document.getElementById('openUrlBtn');

  const screenKbBtn = document.getElementById('screenFullKbBtn');
  const screenKbBar = document.getElementById('screenKbBar');
  const screenKbCloseBtn = document.getElementById('screenKbCloseBtn');
  const screenLiveInput = document.getElementById('screenLiveInput');

  function sendDiff(erase, text, pressEnter) {
    if (erase <= 0 && !text && !pressEnter) return;
    sendReliable(
      { type: 'diff', erase, text, pressEnter },
      '/api/input/diff',
      { erase, text, pressEnter }
    ).catch(() => {});
  }

  function sendEnter() {
    sendReliable({ type: 'key', key: 'enter' }, '/api/input/key', { key: 'enter' }).catch(() => {});
  }

  const mainLiveCtrl = bindLiveInputField({
    formEl: document.getElementById('liveForm'),
    inputEl: liveInput,
    placeholderEl: document.getElementById('livePlaceholder'),
    backspaceBtn: document.getElementById('liveBackspaceBtn'),
    enterBtn: document.getElementById('liveEnterBtn'),
    sendDiff,
    sendEnter,
    haptic
  });

  const screenLiveCtrl = bindLiveInputField({
    formEl: document.getElementById('screenLiveForm'),
    inputEl: screenLiveInput,
    placeholderEl: document.getElementById('screenLivePlaceholder'),
    backspaceBtn: document.getElementById('screenLiveBackspaceBtn'),
    enterBtn: document.getElementById('screenLiveEnterBtn'),
    sendDiff,
    sendEnter,
    haptic
  });

  let autoKbEnabled = (() => {
    try { return localStorage.getItem('lumina_auto_kb') !== 'false'; } catch { return true; }
  })();
  let autoOpenedByFocus = false;

  function syncAutoKbUi() {
    if (!kbAutoBtn) return;
    kbAutoBtn.classList.toggle('is-active', autoKbEnabled);
    kbAutoBtn.setAttribute('aria-pressed', String(autoKbEnabled));
  }
  syncAutoKbUi();

  kbAutoBtn?.addEventListener('click', () => {
    haptic();
    autoKbEnabled = !autoKbEnabled;
    try { localStorage.setItem('lumina_auto_kb', String(autoKbEnabled)); } catch {}
    syncAutoKbUi();
    showToast(autoKbEnabled ? 'Автоклава включена' : 'Автоклава выключена');
  });

  function setDrawerOpen(open, focusInput = false, isAuto = false) {
    if (!kbDrawer) return;
    const isOpen = Boolean(open);
    if (!isOpen) autoOpenedByFocus = false;
    else if (isAuto) autoOpenedByFocus = true;
    else autoOpenedByFocus = false;
    kbDrawer.hidden = !isOpen;
    if (isOpen) onOpenKeyboard?.();
    if (kbToggleBtn) {
      kbToggleBtn.classList.toggle('is-active', isOpen);
      kbToggleBtn.setAttribute('aria-expanded', String(isOpen));
    }
    if (isOpen && focusInput) {
      mainLiveCtrl.reset();
      if (liveBox && !liveBox.hidden) liveInput?.focus();
      else textInput?.focus();
    } else if (!isOpen) {
      liveInput?.blur();
      textInput?.blur();
    }
  }

  function setScreenKbOpen(open, focusInput = false, isAuto = false) {
    if (!screenKbBar) return;
    const isOpen = Boolean(open);
    if (!isOpen) autoOpenedByFocus = false;
    else if (isAuto) autoOpenedByFocus = true;
    else autoOpenedByFocus = false;
    screenKbBar.hidden = !isOpen;
    if (screenKbBtn) {
      screenKbBtn.classList.toggle('is-active', isOpen);
      screenKbBtn.setAttribute('aria-expanded', String(isOpen));
    }
    if (isOpen && focusInput) {
      screenLiveCtrl.reset();
      screenLiveInput?.focus();
    } else if (!isOpen) {
      screenLiveInput?.blur();
    }
  }

  function handleTextFocus(data) {
    if (!autoKbEnabled || !data) return;
    const screenDlg = document.getElementById('screenDialog');
    const inputPanel = document.getElementById('panel-input');
    const isFullOpen = Boolean(screenDlg?.classList?.contains('is-open'));
    const isInputTab = Boolean(inputPanel && !inputPanel.hidden);
    if (!isFullOpen && !isInputTab) return;

    if (data.focused) {
      if (!data.byClick) return;
      if (isFullOpen) {
        if (screenKbBar?.hidden) setScreenKbOpen(true, true, true);
      } else if (kbDrawer?.hidden) {
        setDrawerOpen(true, true, true);
      }
    } else if (autoOpenedByFocus) {
      if (isFullOpen && !screenKbBar?.hidden) setScreenKbOpen(false);
      if (!kbDrawer?.hidden) setDrawerOpen(false);
    }
  }

  kbToggleBtn?.addEventListener('click', () => {
    haptic();
    setDrawerOpen(Boolean(kbDrawer?.hidden), true);
  });

  kbCloseBtn?.addEventListener('click', () => {
    haptic();
    setDrawerOpen(false);
  });

  screenKbBtn?.addEventListener('click', () => {
    haptic();
    setScreenKbOpen(Boolean(screenKbBar?.hidden), true);
  });

  screenKbCloseBtn?.addEventListener('click', () => {
    haptic();
    setScreenKbOpen(false);
  });

  modeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      const mode = btn.dataset.kbMode;
      modeBtns.forEach(b => {
        const active = b === btn;
        b.classList.toggle('is-active', active);
        b.setAttribute('aria-pressed', String(active));
      });
      if (liveBox) liveBox.hidden = mode !== 'live';
      if (draftBox) draftBox.hidden = mode !== 'draft';
      if (mode === 'live') {
        mainLiveCtrl.reset();
        liveInput?.focus();
      } else {
        textInput?.focus();
      }
    });
  });

  const updateUrlBtnState = () => {
    if (!openUrlBtn || !textInput) return;
    const v = textInput.value.trim();
    openUrlBtn.disabled = !/^https?:\/\/\S+/i.test(v);
  };
  textInput?.addEventListener('input', updateUrlBtnState);

  typeTextBtn?.addEventListener('click', () => {
    const text = textInput?.value || '';
    if (!text) return;
    haptic();
    sendReliable(
      { type: 'text', text, mode: 'type', pressEnter: false },
      '/api/input/text',
      { text, mode: 'type', pressEnter: false }
    ).then(() => {
      if (textInput) textInput.value = '';
      updateUrlBtnState();
      showToast('Напечатано на ПК');
    }).catch(() => {});
  });

  clipboardBtn?.addEventListener('click', () => {
    const text = textInput?.value || '';
    if (!text) return;
    haptic();
    sendReliable(
      { type: 'text', text, mode: 'clipboard' },
      '/api/input/text',
      { text, mode: 'clipboard' }
    ).then(() => {
      showToast('Скопировано в буфер ПК');
    }).catch(() => {});
  });

  openUrlBtn?.addEventListener('click', () => {
    const text = textInput?.value.trim() || '';
    if (!/^https?:\/\/\S+/i.test(text)) return;
    haptic();
    sendReliable(
      { type: 'text', text, mode: 'open_url' },
      '/api/input/text',
      { text, mode: 'open_url' }
    ).then(() => {
      if (textInput) textInput.value = '';
      updateUrlBtnState();
      showToast('Ссылка открыта на ПК');
    }).catch(() => {});
  });

  return {
    handleTextFocus,
    closeAll: () => {
      setDrawerOpen(false);
      setScreenKbOpen(false);
    },
    closeScreenKb: () => setScreenKbOpen(false)
  };
}
