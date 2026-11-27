const ANCHOR = '\u200B';

function commonPrefixLen(a, b) {
  const len = Math.min(a.length, b.length);
  let i = 0;
  while (i < len && a.charCodeAt(i) === b.charCodeAt(i)) {
    i++;
  }
  return i;
}

export function initKeyboard({ sendReliable, haptic, showToast }) {
  const modeBtns = [...document.querySelectorAll('[data-kb-mode]')];
  const liveBox = document.getElementById('kbLiveBox');
  const draftBox = document.getElementById('kbDraftBox');

  const liveForm = document.getElementById('liveForm');
  const liveInput = document.getElementById('liveInput');
  const livePlaceholder = document.getElementById('livePlaceholder');
  const liveBackspaceBtn = document.getElementById('liveBackspaceBtn');
  const liveEnterBtn = document.getElementById('liveEnterBtn');

  const textInput = document.getElementById('textInput');
  const typeTextBtn = document.getElementById('typeTextBtn');
  const clipboardBtn = document.getElementById('clipboardBtn');
  const openUrlBtn = document.getElementById('openUrlBtn');

  let lastShadow = '';
  let isComposing = false;
  let suppressNextInput = false;

  function updatePlaceholder() {
    livePlaceholder.hidden = lastShadow.length > 0;
  }

  function resetLiveAnchor() {
    suppressNextInput = true;
    liveInput.value = ANCHOR;
    try {
      liveInput.setSelectionRange(1, 1);
    } catch {}
    lastShadow = '';
    updatePlaceholder();
    queueMicrotask(() => { suppressNextInput = false; });
  }

  function pushDiff(erase, text, pressEnter) {
    if (erase <= 0 && !text && !pressEnter) return;
    sendReliable(
      { type: 'diff', erase, text, pressEnter },
      '/api/input/diff',
      { erase, text, pressEnter }
    ).catch(() => {});
  }

  function pushEnter() {
    sendReliable({ type: 'key', key: 'enter' }, '/api/input/key', { key: 'enter' }).catch(() => {});
  }

  modeBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      haptic();
      const mode = btn.dataset.kbMode;
      modeBtns.forEach(b => {
        const active = b === btn;
        b.classList.toggle('is-active', active);
        b.setAttribute('aria-pressed', String(active));
      });
      liveBox.hidden = mode !== 'live';
      draftBox.hidden = mode !== 'draft';
      if (mode === 'live') {
        resetLiveAnchor();
        liveInput.focus();
      }
    });
  });

  liveInput.addEventListener('focus', () => {
    if (!liveInput.value) {
      resetLiveAnchor();
    } else if (liveInput.value === ANCHOR) {
      try { liveInput.setSelectionRange(1, 1); } catch {}
    }
  });

  liveInput.addEventListener('compositionstart', () => {
    isComposing = true;
  });

  liveInput.addEventListener('compositionend', () => {
    isComposing = false;
  });

  liveInput.addEventListener('beforeinput', (e) => {
    if (e.inputType === 'insertLineBreak' || e.inputType === 'insertParagraph') {
      e.preventDefault();
      haptic();
      pushEnter();
      resetLiveAnchor();
      return;
    }

    if (e.inputType === 'deleteContentBackward' && lastShadow.length === 0) {
      e.preventDefault();
      pushDiff(1, '', false);
      resetLiveAnchor();
    }
  });

  liveInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      haptic();
      pushEnter();
      resetLiveAnchor();
      return;
    }

    if (e.key === 'Backspace' && lastShadow.length === 0 && !e.isComposing) {
      e.preventDefault();
      pushDiff(1, '', false);
      resetLiveAnchor();
    }
  });

  liveInput.addEventListener('input', () => {
    if (suppressNextInput) return;

    const raw = liveInput.value;
    if (raw === '' && lastShadow.length === 0) {
      pushDiff(1, '', false);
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

    pushDiff(erase, insert, pressEnter);

    if (pressEnter) {
      resetLiveAnchor();
      return;
    }

    lastShadow = clean;
    if (!isComposing && clean.length > 50 && clean.endsWith(' ')) {
      resetLiveAnchor();
    } else {
      updatePlaceholder();
    }
  });

  liveForm.addEventListener('submit', (e) => {
    e.preventDefault();
    haptic();
    pushEnter();
    resetLiveAnchor();
  });

  liveBackspaceBtn.addEventListener('click', () => {
    haptic();
    if (lastShadow.length > 0) {
      lastShadow = lastShadow.slice(0, -1);
      suppressNextInput = true;
      liveInput.value = ANCHOR + lastShadow;
      updatePlaceholder();
      queueMicrotask(() => { suppressNextInput = false; });
    }
    pushDiff(1, '', false);
  });

  liveEnterBtn.addEventListener('click', () => {
    haptic();
    pushEnter();
    resetLiveAnchor();
  });

  // Draft / Paste mode
  const updateUrlBtnState = () => {
    const v = textInput.value.trim();
    openUrlBtn.disabled = !/^https?:\/\/\S+/i.test(v);
  };
  textInput.addEventListener('input', updateUrlBtnState);

  typeTextBtn.addEventListener('click', () => {
    const text = textInput.value;
    if (!text) return;
    haptic();
    sendReliable(
      { type: 'text', text, mode: 'type', pressEnter: false },
      '/api/input/text',
      { text, mode: 'type', pressEnter: false }
    ).then(() => {
      textInput.value = '';
      updateUrlBtnState();
      showToast('Напечатано на ПК');
    }).catch(() => {});
  });

  clipboardBtn.addEventListener('click', () => {
    const text = textInput.value;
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

  openUrlBtn.addEventListener('click', () => {
    const text = textInput.value.trim();
    if (!/^https?:\/\/\S+/i.test(text)) return;
    haptic();
    sendReliable(
      { type: 'text', text, mode: 'open_url' },
      '/api/input/text',
      { text, mode: 'open_url' }
    ).then(() => {
      textInput.value = '';
      updateUrlBtnState();
      showToast('Ссылка открыта на ПК');
    }).catch(() => {});
  });

  resetLiveAnchor();
}
