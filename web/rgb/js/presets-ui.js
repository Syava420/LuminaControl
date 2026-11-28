(function (global) {
  "use strict";

  function renderPresetsList({ container, nameInput, btnUpdate, btnDelete, config, onSelect }) {
    container.innerHTML = "";
    const presets = config.Presets || [];
    const activePreset = presets.find((p) => p.Id === config.ActivePresetId) || null;

    btnUpdate.setAttribute("aria-disabled", String(!activePreset));
    btnDelete.setAttribute("aria-disabled", String(!activePreset));
    if (activePreset && document.activeElement !== nameInput) {
      nameInput.value = activePreset.Name;
    }

    if (presets.length === 0) {
      const empty = document.createElement("p");
      empty.textContent = "Нет сохранённых пресетов.";
      empty.style.color = "var(--text-muted)";
      empty.style.fontSize = "12px";
      container.appendChild(empty);
      return;
    }

    for (const p of presets) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "preset-pill";
      btn.setAttribute("aria-pressed", String(p.Id === config.ActivePresetId));

      const dot = document.createElement("span");
      dot.className = "preset-dot";
      const dotCol = p.UnifiedMode ? p.UnifiedColorHex : (p.ZoneColors && p.ZoneColors.Keyboard) || "#00A8FF";
      dot.style.background = dotCol;

      const label = document.createElement("span");
      label.textContent = p.Name;

      btn.appendChild(dot);
      btn.appendChild(label);
      btn.addEventListener("click", () => onSelect(p.Id));
      container.appendChild(btn);
    }
  }

  function bindPresetActions({ nameInput, btnNew, btnUpdate, btnDelete, getConfig, onSync, onStatus }) {
    btnNew.addEventListener("click", async () => {
      try {
        const res = await global.LegionApi.savePreset({ name: nameInput.value.trim(), asNew: true });
        onSync(res);
        onStatus("Новый пресет сохранён.", false);
      } catch (err) {
        onStatus(err.message, true);
      }
    });

    btnUpdate.addEventListener("click", async () => {
      if (btnUpdate.getAttribute("aria-disabled") === "true") return;
      const cfg = getConfig();
      try {
        const res = await global.LegionApi.savePreset({
          id: cfg ? cfg.ActivePresetId : null,
          name: nameInput.value.trim(),
          asNew: false
        });
        onSync(res);
        onStatus("Выбранный пресет обновлён.", false);
      } catch (err) {
        onStatus(err.message, true);
      }
    });

    btnDelete.addEventListener("click", async () => {
      if (btnDelete.getAttribute("aria-disabled") === "true") return;
      const cfg = getConfig();
      try {
        const res = await global.LegionApi.deletePreset(cfg ? cfg.ActivePresetId : null);
        onSync(res, true);
        onStatus("Пресет удалён.", false);
      } catch (err) {
        onStatus(err.message, true);
      }
    });
  }

  global.LegionPresetsUi = { renderPresetsList, bindPresetActions };
})(window);
