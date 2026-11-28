(function (global) {
  "use strict";

  function buildKeyboardDom(container, layoutName, handlers) {
    const keyDefs = global.LegionMap.getKeyboardLayoutKeys(layoutName);
    container.innerHTML = "";

    const mainBlock = document.createElement("div");
    mainBlock.className = "kb-main";

    const fRow = document.createElement("div");
    fRow.className = "kb-f-row";
    mainBlock.appendChild(fRow);

    const numBlock = document.createElement("div");
    numBlock.className = "kb-numpad";

    for (const keyDef of keyDefs) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "key-btn";
      btn.dataset.keyId = keyDef.id;
      btn.setAttribute("aria-label", keyDef.sub ? `${keyDef.label} ${keyDef.sub}` : keyDef.label);

      if (keyDef.sub) {
        const subEl = document.createElement("span");
        subEl.className = "sub";
        subEl.textContent = keyDef.sub;
        btn.appendChild(subEl);
      }
      const mainEl = document.createElement("span");
      mainEl.className = "main";
      mainEl.textContent = keyDef.label;
      btn.appendChild(mainEl);

      if (keyDef.section === "f") {
        fRow.appendChild(btn);
      } else {
        btn.style.gridColumn = keyDef.col;
        btn.style.gridRow = keyDef.row;
        if (keyDef.section === "num") numBlock.appendChild(btn);
        else mainBlock.appendChild(btn);
      }

      btn.addEventListener("pointerdown", (e) => handlers.onPointerDown(keyDef.id, e));
      btn.addEventListener("pointerenter", () => handlers.onPointerEnter(keyDef.id));
    }

    container.appendChild(mainBlock);
    container.appendChild(numBlock);
    return keyDefs;
  }

  function getKeyEffectiveHex(keyDef, cfg) {
    if (!cfg) return "#00A8FF";
    if (cfg.UnifiedMode) return cfg.UnifiedColorHex || "#00A8FF";
    if (cfg.KeyColors) {
      for (const led of keyDef.leds) {
        const ledHex = global.LegionMap.toLedHex(led);
        if (cfg.KeyColors[ledHex]) return cfg.KeyColors[ledHex];
      }
    }
    return (cfg.ZoneColors && cfg.ZoneColors.Keyboard) || "#00A8FF";
  }

  function isKeyOverridden(keyDef, cfg) {
    if (!cfg || cfg.UnifiedMode || !cfg.KeyColors) return false;
    return keyDef.leds.some((led) => Boolean(cfg.KeyColors[global.LegionMap.toLedHex(led)]));
  }

  function getZoneBrightness(cfg, zoneName) {
    if (!cfg) return 85;
    if (cfg.IsOff) return 0;
    if (cfg.UnifiedMode) return Number(cfg.Brightness != null ? cfg.Brightness : 85);
    const zb = cfg.ZoneBrightness;
    if (zb && zb[zoneName] != null) return Number(zb[zoneName]);
    return Number(cfg.Brightness != null ? cfg.Brightness : 85);
  }

  function renderChassisColors({ container, zoneBars, brightTags, keyDefs, config, selectedZone, selectedKeys }) {
    if (!config) return;
    const isOff = config.IsOff;
    const kbdBright = getZoneBrightness(config, "Keyboard");

    for (const btn of container.querySelectorAll(".key-btn")) {
      const def = keyDefs.find((k) => k.id === btn.dataset.keyId);
      if (!def) continue;
      const col = isOff ? "#151923" : getKeyEffectiveHex(def, config);
      btn.style.setProperty("--key-color", col);
      btn.style.setProperty("--key-bright", String(kbdBright));
      btn.classList.toggle("is-selected", !config.UnifiedMode && selectedZone === "Keyboard" && selectedKeys.has(def.id));
      btn.classList.toggle("is-overridden", !isOff && isKeyOverridden(def, config));
    }

    for (const zBtn of zoneBars) {
      const zone = zBtn.dataset.zone;
      const zBright = getZoneBrightness(config, zone);
      const col = isOff
        ? "#151923"
        : (config.UnifiedMode ? config.UnifiedColorHex : (config.ZoneColors[zone] || "#00A8FF"));
      zBtn.style.setProperty("--zone-color", col);
      zBtn.style.setProperty("--zone-bright", String(zBright));
      zBtn.setAttribute("aria-pressed", String(!config.UnifiedMode && selectedZone === zone));
    }

    for (const tag of brightTags) {
      const zone = tag.dataset.zoneBright;
      tag.textContent = `${getZoneBrightness(config, zone)}%`;
    }
  }

  global.LegionKeyboardView = {
    buildKeyboardDom,
    getKeyEffectiveHex,
    getZoneBrightness,
    renderChassisColors
  };
})(window);
