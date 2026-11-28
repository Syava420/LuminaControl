(function (global) {
  "use strict";

  const QUICK_SWATCHES = [
    "#FFFFFF", "#FFE4C4", "#FF3B5C", "#FF7A1A",
    "#18D98A", "#00D4FF", "#2563EB", "#A855F7"
  ];

  const ZONE_NAMES = {
    Keyboard: "Клавиатура",
    Logo: "Логотип",
    Vents: "Выдувы",
    NeonStrip: "Нижняя полоса"
  };

  const state = {
    connected: false,
    deviceName: "",
    effectiveOff: false,
    autoOffReason: "",
    config: null,
    selectedZone: "Keyboard",
    selectedKeys: new Set(),
    brushMode: false,
    isBrushing: false,
    keyDefs: [],
    applyTimer: null,
    pendingPersist: false
  };

  const dom = {
    backToRemote: document.getElementById("back-to-remote"),
    hwBadge: document.getElementById("hw-badge"),
    hwText: document.getElementById("hw-text"),
    modeUnified: document.getElementById("mode-unified"),
    modeCustom: document.getElementById("mode-custom"),
    layoutIso: document.getElementById("layout-iso"),
    layoutAnsi: document.getElementById("layout-ansi"),
    btnToggleOff: document.getElementById("btn-toggle-off"),
    btnReapply: document.getElementById("btn-reapply"),
    btnReapplyMobile: document.getElementById("btn-reapply-mobile"),
    btnRgbSettings: document.getElementById("btn-rgb-settings"),
    rgbSettingsDialog: document.getElementById("rgb-settings-dialog"),
    tabButtons: Array.from(document.querySelectorAll("[data-rgb-tab]")),
    quickZoneButtons: Array.from(document.querySelectorAll("[data-quick-zone]")),
    quickZoneDots: Array.from(document.querySelectorAll("[data-quick-dot]")),
    btnHardware: document.getElementById("btn-hardware"),
    keyToolbar: document.getElementById("key-toolbar"),
    btnBrush: document.getElementById("btn-brush"),
    btnResetKeys: document.getElementById("btn-reset-keys"),
    keyboardGrid: document.getElementById("keyboard-grid"),
    zoneBars: Array.from(document.querySelectorAll(".zone-bar")),
    brightTags: Array.from(document.querySelectorAll("[data-zone-bright]")),
    targetBadge: document.getElementById("target-badge"),
    colorPreview: document.getElementById("color-preview"),
    hexInput: document.getElementById("hex-input"),
    rgbReadout: document.getElementById("rgb-readout"),
    quickSwatches: document.getElementById("quick-swatches"),
    brightnessTarget: document.getElementById("brightness-target"),
    brightnessRange: document.getElementById("brightness-range"),
    brightnessValue: document.getElementById("brightness-value"),
    btnBrightnessAll: document.getElementById("btn-brightness-all"),
    wakeRestore: document.getElementById("wake-restore"),
    autoOffExternal: document.getElementById("auto-off-external"),
    autoOffMonitor: document.getElementById("auto-off-monitor"),
    presetsList: document.getElementById("presets-list"),
    presetName: document.getElementById("preset-name"),
    btnPresetNew: document.getElementById("btn-preset-new"),
    btnPresetUpdate: document.getElementById("btn-preset-update"),
    btnPresetDelete: document.getElementById("btn-preset-delete"),
    statusText: document.getElementById("status-text")
  };

  const picker = global.LegionColorPicker.createColorPicker({
    svCanvas: document.getElementById("sv-canvas"),
    hueCanvas: document.getElementById("hue-canvas"),
    onChange: ({ hex, persist }) => applyColorToSelection(hex, persist, true)
  });

  function setStatus(message, isError) {
    dom.statusText.textContent = message;
    dom.statusText.dataset.error = isError ? "true" : "false";
  }

  function ensureZoneBrightness(cfg) {
    const fb = cfg.Brightness != null ? cfg.Brightness : 85;
    if (!cfg.ZoneBrightness) cfg.ZoneBrightness = {};
    for (const z of ["Keyboard", "Logo", "Vents", "NeonStrip"]) {
      if (cfg.ZoneBrightness[z] == null) cfg.ZoneBrightness[z] = fb;
    }
  }

  function getActiveEditingHex() {
    const cfg = state.config;
    if (!cfg) return "#00A8FF";
    if (cfg.UnifiedMode) return cfg.UnifiedColorHex || "#00A8FF";

    if (state.selectedZone === "Keyboard" && state.selectedKeys.size > 0) {
      const firstId = state.selectedKeys.values().next().value;
      const keyDef = state.keyDefs.find((k) => k.id === firstId);
      if (keyDef) return global.LegionKeyboardView.getKeyEffectiveHex(keyDef, cfg);
    }
    return (cfg.ZoneColors && cfg.ZoneColors[state.selectedZone]) || "#00A8FF";
  }

  function getActiveEditingBrightness() {
    const cfg = state.config;
    if (!cfg) return 85;
    if (cfg.UnifiedMode) return Number(cfg.Brightness != null ? cfg.Brightness : 85);
    ensureZoneBrightness(cfg);
    return Number(cfg.ZoneBrightness[state.selectedZone]);
  }

  function rebuildKeyboard() {
    const layout = (state.config && state.config.KeyboardLayout) || "ISO";
    state.keyDefs = global.LegionKeyboardView.buildKeyboardDom(dom.keyboardGrid, layout, {
      onPointerDown: onKeyPointerDown,
      onPointerEnter: onKeyPointerEnter
    });
  }

  function onKeyPointerDown(keyId, e) {
    if (e.button !== 0 || !state.config) return;
    if (state.config.UnifiedMode) {
      state.config.UnifiedMode = false;
      state.config.ActivePresetId = null;
    }
    state.selectedZone = "Keyboard";

    if (state.brushMode) {
      state.isBrushing = true;
      state.selectedKeys.clear();
      state.selectedKeys.add(keyId);
      applyColorToKeys([keyId], dom.hexInput.value, false);
    } else if (e.ctrlKey || e.metaKey) {
      if (state.selectedKeys.has(keyId)) state.selectedKeys.delete(keyId);
      else state.selectedKeys.add(keyId);
    } else {
      state.selectedKeys.clear();
      state.selectedKeys.add(keyId);
    }
    renderAll();
  }

  function onKeyPointerEnter(keyId) {
    if (!state.isBrushing || !state.brushMode || !state.config) return;
    state.selectedKeys.clear();
    state.selectedKeys.add(keyId);
    applyColorToKeys([keyId], dom.hexInput.value, false);
    renderVisualOnly();
  }

  window.addEventListener("pointerup", () => {
    if (state.isBrushing) {
      state.isBrushing = false;
      scheduleHardwareApply(true);
    }
  });

  window.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && (state.selectedKeys.size > 0 || state.brushMode)) {
      state.selectedKeys.clear();
      state.brushMode = false;
      renderAll();
      setStatus("Выделение клавиш снято.", false);
    }
  });

  function applyColorToKeys(keyIds, hex, persist) {
    const cfg = state.config;
    if (!cfg.KeyColors) cfg.KeyColors = {};
    for (const id of keyIds) {
      const def = state.keyDefs.find((k) => k.id === id);
      if (!def) continue;
      for (const led of def.leds) cfg.KeyColors[global.LegionMap.toLedHex(led)] = hex;
    }
    cfg.IsOff = false;
    cfg.ActivePresetId = null;
    scheduleHardwareApply(persist);
  }

  function applyColorToSelection(hex, persist, fromPicker) {
    const parsed = global.LegionColorPicker.parseHex(hex);
    if (!parsed || !state.config) return;

    const cfg = state.config;
    cfg.IsOff = false;
    cfg.ActivePresetId = null;

    if (cfg.UnifiedMode) {
      cfg.UnifiedColorHex = parsed.hex;
      cfg.ZoneColors.Keyboard = parsed.hex;
      cfg.ZoneColors.Logo = parsed.hex;
      cfg.ZoneColors.Vents = parsed.hex;
      cfg.ZoneColors.NeonStrip = parsed.hex;
    } else if (state.selectedZone === "Keyboard" && state.selectedKeys.size > 0) {
      applyColorToKeys(Array.from(state.selectedKeys), parsed.hex, persist);
      if (!fromPicker) picker.setHex(parsed.hex);
      updateColorInspectorReadouts(parsed.hex);
      renderVisualOnly();
      return;
    } else {
      cfg.ZoneColors[state.selectedZone] = parsed.hex;
    }

    if (!fromPicker) picker.setHex(parsed.hex);
    updateColorInspectorReadouts(parsed.hex);
    renderVisualOnly();
    scheduleHardwareApply(persist);
  }

  function scheduleHardwareApply(persist) {
    if (persist) state.pendingPersist = true;
    if (state.applyTimer) return;
    state.applyTimer = setTimeout(async () => {
      state.applyTimer = null;
      const shouldPersist = state.pendingPersist;
      state.pendingPersist = false;
      await sendApplyNow(shouldPersist);
    }, 35);
  }

  async function sendApplyNow(persist) {
    const cfg = state.config;
    if (!cfg) return;
    ensureZoneBrightness(cfg);
    try {
      const res = await global.LegionApi.applyState({
        unifiedMode: cfg.UnifiedMode,
        unifiedColorHex: cfg.UnifiedColorHex,
        zoneColors: cfg.ZoneColors,
        zoneBrightness: cfg.ZoneBrightness,
        keyColors: cfg.KeyColors,
        brightness: cfg.Brightness,
        isOff: cfg.IsOff,
        keyboardLayout: cfg.KeyboardLayout,
        activePresetId: cfg.ActivePresetId,
        persist
      });
      syncFromServerResponse(res, false);
      const bVal = getActiveEditingBrightness();
      setStatus(
        cfg.IsOff
          ? "Подсветка выключена."
          : (cfg.UnifiedMode
            ? `Подсветка применена (${bVal}%).`
            : `${ZONE_NAMES[state.selectedZone]}: яркость ${bVal}%.`),
        false
      );
    } catch (err) {
      state.connected = false;
      renderHardwareBadge();
      setStatus(err.message, true);
    }
  }

  function updateColorInspectorReadouts(hex) {
    const parsed = global.LegionColorPicker.parseHex(hex) || { hex: "#00A8FF", r: 0, g: 168, b: 255 };
    document.documentElement.style.setProperty("--active-color", parsed.hex);
    dom.colorPreview.style.background = parsed.hex;
    if (document.activeElement !== dom.hexInput) dom.hexInput.value = parsed.hex;
    dom.rgbReadout.textContent = `${parsed.r}, ${parsed.g}, ${parsed.b}`;
  }

  function formatPauseText(reason) {
    if (reason === "external") return "Пауза (внешний экран)";
    if (reason === "monitors") return "Пауза (мониторы выкл.)";
    return "Выключена";
  }

  function renderHardwareBadge() {
    dom.hwBadge.dataset.state = state.connected ? "ok" : "error";
    if (!state.connected) {
      dom.hwText.textContent = "ITE 8258 • Не найден";
      return;
    }
    dom.hwText.textContent = state.effectiveOff && state.autoOffReason
      ? `${state.deviceName} • ${formatPauseText(state.autoOffReason)}`
      : `${state.deviceName} • Подключено`;
  }

  function renderVisualOnly() {
    global.LegionKeyboardView.renderChassisColors({
      container: dom.keyboardGrid,
      zoneBars: dom.zoneBars,
      brightTags: dom.brightTags,
      keyDefs: state.keyDefs,
      config: state.config,
      selectedZone: state.selectedZone,
      selectedKeys: state.selectedKeys
    });
    const cfg = state.config;
    if (!cfg) return;
    for (const dot of dom.quickZoneDots) {
      const z = dot.dataset.quickDot;
      const col = z === "Unified"
        ? (cfg.UnifiedColorHex || (cfg.ZoneColors && cfg.ZoneColors.Keyboard) || "#A855F7")
        : ((cfg.ZoneColors && cfg.ZoneColors[z]) || cfg.UnifiedColorHex || "#A855F7");
      dot.style.background = col;
    }
    for (const qBtn of dom.quickZoneButtons) {
      const z = qBtn.dataset.quickZone;
      const active = z === "Unified" ? Boolean(cfg.UnifiedMode) : (!cfg.UnifiedMode && state.selectedZone === z);
      qBtn.setAttribute("aria-pressed", String(active));
    }
  }

  function renderBadges() {
    const cfg = state.config;
    if (cfg.UnifiedMode) {
      dom.targetBadge.textContent = "Весь ноутбук";
      dom.brightnessTarget.textContent = "Все зоны";
      dom.btnBrightnessAll.hidden = true;
      return;
    }

    dom.btnBrightnessAll.hidden = false;
    dom.brightnessTarget.textContent = ZONE_NAMES[state.selectedZone] || state.selectedZone;

    if (state.brushMode) {
      dom.targetBadge.textContent = "Кисть • Клавиатура";
    } else if (state.selectedZone === "Keyboard" && state.selectedKeys.size > 0) {
      if (state.selectedKeys.size === 1) {
        const id = state.selectedKeys.values().next().value;
        const def = state.keyDefs.find((k) => k.id === id);
        dom.targetBadge.textContent = `Клавиша: ${def ? def.label : id}`;
      } else {
        dom.targetBadge.textContent = `Клавиш: ${state.selectedKeys.size}`;
      }
    } else {
      dom.targetBadge.textContent = `Зона: ${ZONE_NAMES[state.selectedZone] || state.selectedZone}`;
    }
  }

  function renderAll() {
    const cfg = state.config;
    if (!cfg) return;
    ensureZoneBrightness(cfg);

    renderHardwareBadge();
    dom.modeUnified.setAttribute("aria-pressed", String(cfg.UnifiedMode));
    dom.modeCustom.setAttribute("aria-pressed", String(!cfg.UnifiedMode));
    dom.layoutIso.setAttribute("aria-pressed", String(cfg.KeyboardLayout !== "ANSI"));
    dom.layoutAnsi.setAttribute("aria-pressed", String(cfg.KeyboardLayout === "ANSI"));
    const isOff = Boolean(cfg.IsOff || state.effectiveOff);
    dom.btnToggleOff.setAttribute("aria-pressed", String(isOff));
    dom.btnToggleOff.textContent = isOff ? "Включить" : "Выключить";
    dom.btnBrush.setAttribute("aria-pressed", String(state.brushMode));

    const activeHex = getActiveEditingHex();
    picker.setHex(activeHex);
    updateColorInspectorReadouts(activeHex);

    const activeBright = getActiveEditingBrightness();
    dom.brightnessRange.value = activeBright;
    dom.brightnessValue.textContent = `${activeBright}%`;
    dom.wakeRestore.checked = Boolean(cfg.ReapplyOnWake);
    if (dom.autoOffExternal) dom.autoOffExternal.checked = cfg.AutoOffOnExternalDisplay !== false;
    if (dom.autoOffMonitor) dom.autoOffMonitor.checked = cfg.AutoOffOnMonitorOff !== false;

    renderBadges();
    renderVisualOnly();
    global.LegionPresetsUi.renderPresetsList({
      container: dom.presetsList,
      nameInput: dom.presetName,
      btnUpdate: dom.btnPresetUpdate,
      btnDelete: dom.btnPresetDelete,
      config: cfg,
      onSelect: selectPreset
    });
  }

  function syncFromServerResponse(res, forceRebuild) {
    const prevLayout = state.config ? state.config.KeyboardLayout : null;
    state.connected = Boolean(res.connected);
    state.deviceName = res.deviceName || "ITE 8258";
    state.effectiveOff = Boolean(res.effectiveOff);
    state.autoOffReason = res.autoOffReason || "";
    state.config = res.config;
    ensureZoneBrightness(state.config);
    if (forceRebuild || prevLayout !== state.config.KeyboardLayout) rebuildKeyboard();
    renderAll();
  }

  async function selectPreset(id) {
    try {
      const res = await global.LegionApi.selectPreset(id);
      state.selectedKeys.clear();
      state.brushMode = false;
      syncFromServerResponse(res, false);
      setStatus("Пресет применён.", false);
    } catch (err) {
      setStatus(err.message, true);
    }
  }

  function bindUiEvents() {
    for (const hex of QUICK_SWATCHES) {
      const sw = document.createElement("button");
      sw.type = "button";
      sw.className = "swatch-btn";
      sw.style.background = hex;
      sw.setAttribute("aria-label", `Цвет ${hex}`);
      sw.addEventListener("click", () => applyColorToSelection(hex, true, false));
      dom.quickSwatches.appendChild(sw);
    }

    dom.modeUnified.addEventListener("click", () => {
      if (!state.config || state.config.UnifiedMode) return;
      state.config.UnifiedMode = true;
      state.config.ActivePresetId = null;
      state.selectedKeys.clear();
      state.brushMode = false;
      renderAll();
      sendApplyNow(true);
    });

    dom.modeCustom.addEventListener("click", () => {
      if (!state.config || !state.config.UnifiedMode) return;
      state.config.UnifiedMode = false;
      state.config.ActivePresetId = null;
      renderAll();
      sendApplyNow(true);
    });

    const switchLayout = async (layout) => {
      if (!state.config || state.config.KeyboardLayout === layout) return;
      state.config.KeyboardLayout = layout;
      state.selectedKeys.clear();
      rebuildKeyboard();
      renderAll();
      try {
        await global.LegionApi.updateSettings({ keyboardLayout: layout });
        setStatus(`Раскладка переключена на ${layout}.`, false);
      } catch (err) {
        setStatus(err.message, true);
      }
    };
    dom.layoutIso.addEventListener("click", () => switchLayout("ISO"));
    dom.layoutAnsi.addEventListener("click", () => switchLayout("ANSI"));

    for (const zBtn of dom.zoneBars) {
      zBtn.addEventListener("click", () => {
        state.config.UnifiedMode = false;
        state.selectedZone = zBtn.dataset.zone;
        state.selectedKeys.clear();
        state.brushMode = false;
        renderAll();
      });
    }

    for (const grpBtn of dom.keyToolbar.querySelectorAll("[data-select-group]")) {
      grpBtn.addEventListener("click", () => {
        const grp = grpBtn.dataset.selectGroup;
        state.config.UnifiedMode = false;
        state.selectedZone = "Keyboard";
        state.brushMode = false;
        state.selectedKeys.clear();
        if (grp !== "all") {
          const ids = global.LegionMap.GROUPS[grp] || [];
          for (const id of ids) state.selectedKeys.add(id);
        }
        renderAll();
      });
    }

    dom.btnBrush.addEventListener("click", () => {
      state.brushMode = !state.brushMode;
      if (state.brushMode) {
        state.config.UnifiedMode = false;
        state.selectedZone = "Keyboard";
        state.selectedKeys.clear();
      }
      renderAll();
      setStatus(state.brushMode ? "Режим «Кисть»: зажмите мышь и ведите по клавишам." : "Режим «Кисть» выключен.", false);
    });

    dom.btnResetKeys.addEventListener("click", () => {
      if (!state.config) return;
      if (!state.config.KeyColors) state.config.KeyColors = {};
      if (state.selectedKeys.size > 0) {
        for (const id of state.selectedKeys) {
          const def = state.keyDefs.find((k) => k.id === id);
          if (!def) continue;
          for (const led of def.leds) delete state.config.KeyColors[global.LegionMap.toLedHex(led)];
        }
      } else {
        state.config.KeyColors = {};
      }
      state.config.ActivePresetId = null;
      renderAll();
      sendApplyNow(true);
    });

    dom.hexInput.addEventListener("input", () => {
      const parsed = global.LegionColorPicker.parseHex(dom.hexInput.value);
      if (parsed) applyColorToSelection(parsed.hex, false, false);
    });
    dom.hexInput.addEventListener("change", () => {
      const parsed = global.LegionColorPicker.parseHex(dom.hexInput.value);
      if (parsed) applyColorToSelection(parsed.hex, true, false);
      else dom.hexInput.value = getActiveEditingHex();
    });

    dom.brightnessRange.addEventListener("input", () => {
      const val = Number(dom.brightnessRange.value);
      const cfg = state.config;
      ensureZoneBrightness(cfg);
      cfg.IsOff = false;
      cfg.ActivePresetId = null;
      if (cfg.UnifiedMode) {
        cfg.Brightness = val;
      } else {
        cfg.ZoneBrightness[state.selectedZone] = val;
      }
      dom.brightnessValue.textContent = `${val}%`;
      renderVisualOnly();
      scheduleHardwareApply(false);
    });
    dom.brightnessRange.addEventListener("change", () => sendApplyNow(true));

    dom.btnBrightnessAll.addEventListener("click", () => {
      const cfg = state.config;
      if (!cfg) return;
      const val = Number(dom.brightnessRange.value);
      ensureZoneBrightness(cfg);
      cfg.Brightness = val;
      for (const z of ["Keyboard", "Logo", "Vents", "NeonStrip"]) cfg.ZoneBrightness[z] = val;
      cfg.IsOff = false;
      cfg.ActivePresetId = null;
      renderAll();
      sendApplyNow(true);
    });

    dom.btnToggleOff.addEventListener("click", () => {
      if (state.effectiveOff && !state.config.IsOff) {
        state.config.IsOff = false;
      } else {
        state.config.IsOff = !state.config.IsOff;
      }
      state.effectiveOff = state.config.IsOff;
      state.autoOffReason = "";
      renderAll();
      sendApplyNow(true);
    });

    const triggerReapply = async () => {
      try {
        const res = await global.LegionApi.reapply();
        syncFromServerResponse(res, false);
        setStatus("Подсветка применена повторно.", false);
      } catch (err) {
        setStatus(err.message, true);
      }
    };
    dom.btnReapply?.addEventListener("click", triggerReapply);
    dom.btnReapplyMobile?.addEventListener("click", triggerReapply);

    dom.btnRgbSettings?.addEventListener("click", () => {
      if (dom.rgbSettingsDialog && !dom.rgbSettingsDialog.open) {
        dom.rgbSettingsDialog.showModal();
      }
    });
    dom.rgbSettingsDialog?.addEventListener("click", (e) => {
      if (e.target === dom.rgbSettingsDialog) dom.rgbSettingsDialog.close();
    });

    for (const tBtn of dom.tabButtons) {
      tBtn.addEventListener("click", () => {
        const nextTab = tBtn.dataset.rgbTab || "quick";
        document.body.dataset.rgbTab = nextTab;
        for (const b of dom.tabButtons) {
          b.setAttribute("aria-pressed", String(b === tBtn));
        }
      });
    }

    for (const qBtn of dom.quickZoneButtons) {
      qBtn.addEventListener("click", () => {
        if (!state.config) return;
        const zone = qBtn.dataset.quickZone;
        state.selectedKeys.clear();
        state.brushMode = false;
        if (zone === "Unified") {
          state.config.UnifiedMode = true;
          state.config.ActivePresetId = null;
          renderAll();
          sendApplyNow(true);
        } else {
          state.config.UnifiedMode = false;
          state.selectedZone = zone;
          renderAll();
        }
      });
    }

    dom.btnHardware.addEventListener("click", async () => {
      try {
        await global.LegionApi.hardwareMode();
        setStatus("Переключено на встроенные эффекты Fn + Пробел.", false);
      } catch (err) {
        setStatus(err.message, true);
      }
    });

    dom.wakeRestore.addEventListener("change", async () => {
      try {
        const res = await global.LegionApi.updateSettings({ reapplyOnWake: dom.wakeRestore.checked });
        syncFromServerResponse(res, false);
        setStatus("Настройка восстановления после сна сохранена.", false);
      } catch (err) {
        setStatus(err.message, true);
      }
    });

    dom.autoOffExternal?.addEventListener("change", async () => {
      try {
        const res = await global.LegionApi.updateSettings({ autoOffOnExternalDisplay: dom.autoOffExternal.checked });
        syncFromServerResponse(res, false);
        setStatus("Настройка гашения на внешнем экране сохранена.", false);
      } catch (err) {
        setStatus(err.message, true);
      }
    });

    dom.autoOffMonitor?.addEventListener("change", async () => {
      try {
        const res = await global.LegionApi.updateSettings({ autoOffOnMonitorOff: dom.autoOffMonitor.checked });
        syncFromServerResponse(res, false);
        setStatus("Настройка гашения при отключении мониторов сохранена.", false);
      } catch (err) {
        setStatus(err.message, true);
      }
    });

    global.LegionPresetsUi.bindPresetActions({
      nameInput: dom.presetName,
      btnNew: dom.btnPresetNew,
      btnUpdate: dom.btnPresetUpdate,
      btnDelete: dom.btnPresetDelete,
      getConfig: () => state.config,
      onSync: (res, clearSel) => {
        if (clearSel) state.selectedKeys.clear();
        syncFromServerResponse(res, false);
      },
      onStatus: setStatus
    });
  }

  async function refreshStateSilent() {
    try {
      const res = await global.LegionApi.getState();
      syncFromServerResponse(res, false);
    } catch {}
  }

  async function init() {
    if (dom.backToRemote) {
      const tok = global.LegionApi.getToken();
      dom.backToRemote.href = tok ? `/?token=${encodeURIComponent(tok)}` : "/";
    }
    global.LegionToolbar.initAllToolbars();
    bindUiEvents();
    document.addEventListener("visibilitychange", () => {
      if (document.visibilityState === "visible") refreshStateSilent();
    });
    global.addEventListener("focus", refreshStateSilent);
    try {
      const res = await global.LegionApi.getState();
      syncFromServerResponse(res, true);
      if (!res.connected) {
        setStatus("Контроллер ITE 8258 не найден.", true);
      } else if (res.effectiveOff && res.autoOffReason) {
        setStatus(formatPauseText(res.autoOffReason), false);
      } else {
        setStatus("Готово к работе.", false);
      }
    } catch (err) {
      setStatus("Не удалось загрузить состояние: " + err.message, true);
    }
  }

  init();
})(window);
