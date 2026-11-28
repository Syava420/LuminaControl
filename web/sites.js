const ACTIVE_SITE_KEY = 'lumina_active_site';

export function loadActiveSite() {
  try {
    return localStorage.getItem(ACTIVE_SITE_KEY) === 'axiom' ? 'axiom' : 'none';
  } catch {
    return 'none';
  }
}

export function saveActiveSite(site) {
  try {
    localStorage.setItem(ACTIVE_SITE_KEY, site === 'axiom' ? 'axiom' : 'none');
  } catch {}
}

export function initSites({ onSiteChange, onOpenTouchpad, onAxiomSettingsChange, haptic }) {
  const statusChip = document.getElementById('sitesAxiomStatus');
  const card = document.getElementById('siteAxiomCard');
  const enterBtn = document.getElementById('sitesAxiomEnterBtn');
  const disableBtn = document.getElementById('sitesAxiomDisableBtn');
  const layoutBtns = [...document.querySelectorAll('[data-axiom-layout]')];
  const widthRange = document.getElementById('axiomSideWidthRange');
  const widthValue = document.getElementById('axiomSideWidthValue');

  let activeSite = loadActiveSite();

  function renderSiteUi() {
    const isAxiom = activeSite === 'axiom';
    card?.classList.toggle('is-active-site', isAxiom);

    if (enterBtn) {
      enterBtn.textContent = isAxiom ? 'Открыть тачпад Axiom' : 'Включить для Axiom';
      enterBtn.classList.toggle('btn-axiom-buy', !isAxiom);
      enterBtn.classList.toggle('btn-accent', isAxiom);
    }
    if (disableBtn) {
      disableBtn.hidden = !isAxiom;
    }
  }

  function renderAxiomSettings({ axiomLayout = 'both', axiomSideWidth = 84 } = {}) {
    for (const btn of layoutBtns) {
      const active = btn.dataset.axiomLayout === axiomLayout;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-pressed', String(active));
    }
    if (widthRange && widthValue) {
      widthRange.value = String(axiomSideWidth);
      widthValue.textContent = `${axiomSideWidth}px`;
      widthRange.style.setProperty('--attr-min', widthRange.min || '64');
      widthRange.style.setProperty('--attr-max', widthRange.max || '150');
      widthRange.style.setProperty('--control-value', widthRange.value);
      widthRange.setAttribute('aria-valuetext', `${axiomSideWidth}px`);
    }
  }

  function setActiveSite(nextSite, { openPad = false } = {}) {
    activeSite = nextSite === 'axiom' ? 'axiom' : 'none';
    saveActiveSite(activeSite);
    renderSiteUi();
    onSiteChange?.(activeSite);
    if (openPad) {
      onOpenTouchpad?.();
    }
  }

  function setExtensionStatus(state, label) {
    if (!statusChip) return;
    statusChip.dataset.state = state;
    statusChip.textContent = label;
  }

  enterBtn?.addEventListener('click', () => {
    haptic();
    setActiveSite('axiom', { openPad: true });
  });

  disableBtn?.addEventListener('click', () => {
    haptic();
    setActiveSite('none', { openPad: false });
  });

  for (const btn of layoutBtns) {
    btn.addEventListener('click', () => {
      haptic();
      onAxiomSettingsChange?.({ axiomLayout: btn.dataset.axiomLayout });
    });
  }

  widthRange?.addEventListener('input', () => {
    const num = Number(widthRange.value);
    if (widthValue) widthValue.textContent = `${num}px`;
    onAxiomSettingsChange?.({ axiomSideWidth: num });
  });

  renderSiteUi();

  return {
    getActiveSite: () => activeSite,
    setActiveSite,
    setExtensionStatus,
    renderAxiomSettings
  };
}
