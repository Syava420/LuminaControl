(function (global) {
  "use strict";

  function hsvToRgb(h, s, v) {
    const c = v * s;
    const x = c * (1 - Math.abs(((h / 60) % 2) - 1));
    const m = v - c;
    let r1 = 0, g1 = 0, b1 = 0;

    if (h < 60) { r1 = c; g1 = x; }
    else if (h < 120) { r1 = x; g1 = c; }
    else if (h < 180) { g1 = c; b1 = x; }
    else if (h < 240) { g1 = x; b1 = c; }
    else if (h < 300) { r1 = x; b1 = c; }
    else { r1 = c; b1 = x; }

    return {
      r: Math.round((r1 + m) * 255),
      g: Math.round((g1 + m) * 255),
      b: Math.round((b1 + m) * 255)
    };
  }

  function rgbToHsv(r, g, b) {
    const rn = r / 255, gn = g / 255, bn = b / 255;
    const max = Math.max(rn, gn, bn);
    const min = Math.min(rn, gn, bn);
    const d = max - min;
    let h = 0;
    const s = max === 0 ? 0 : d / max;
    const v = max;

    if (d !== 0) {
      if (max === rn) h = 60 * (((gn - bn) / d) % 6);
      else if (max === gn) h = 60 * ((bn - rn) / d + 2);
      else h = 60 * ((rn - gn) / d + 4);
      if (h < 0) h += 360;
    }
    return { h, s, v };
  }

  function rgbToHex(r, g, b) {
    return "#" + [r, g, b].map((n) => n.toString(16).toUpperCase().padStart(2, "0")).join("");
  }

  function parseHex(raw) {
    if (!raw) return null;
    const m = String(raw).trim().match(/^#?([0-9a-fA-F]{6})$/);
    if (!m) return null;
    const hex = m[1].toUpperCase();
    return {
      hex: "#" + hex,
      r: parseInt(hex.slice(0, 2), 16),
      g: parseInt(hex.slice(2, 4), 16),
      b: parseInt(hex.slice(4, 6), 16)
    };
  }

  function createColorPicker({ svCanvas, hueCanvas, onChange }) {
    let hue = 200;
    let sat = 1;
    let val = 1;
    let dragTarget = null;

    function drawHue() {
      const ctx = hueCanvas.getContext("2d");
      const w = hueCanvas.width;
      const h = hueCanvas.height;
      const grad = ctx.createLinearGradient(0, 0, 0, h);
      const stops = [
        [0, "#ff0000"], [1 / 6, "#ffff00"], [2 / 6, "#00ff00"],
        [3 / 6, "#00ffff"], [4 / 6, "#0000ff"], [5 / 6, "#ff00ff"], [1, "#ff0000"]
      ];
      for (const [pos, col] of stops) grad.addColorStop(pos, col);
      ctx.fillStyle = grad;
      ctx.fillRect(0, 0, w, h);

      const y = Math.max(2, Math.min(h - 2, (hue / 360) * h));
      ctx.fillStyle = "#000000";
      ctx.fillRect(0, y - 2, w, 4);
      ctx.fillStyle = "#ffffff";
      ctx.fillRect(0, y - 1, w, 2);
    }

    function drawSv() {
      const ctx = svCanvas.getContext("2d");
      const w = svCanvas.width;
      const h = svCanvas.height;
      const pure = hsvToRgb(hue, 1, 1);

      ctx.fillStyle = `rgb(${pure.r}, ${pure.g}, ${pure.b})`;
      ctx.fillRect(0, 0, w, h);

      const whiteGrad = ctx.createLinearGradient(0, 0, w, 0);
      whiteGrad.addColorStop(0, "rgba(255,255,255,1)");
      whiteGrad.addColorStop(1, "rgba(255,255,255,0)");
      ctx.fillStyle = whiteGrad;
      ctx.fillRect(0, 0, w, h);

      const blackGrad = ctx.createLinearGradient(0, 0, 0, h);
      blackGrad.addColorStop(0, "rgba(0,0,0,0)");
      blackGrad.addColorStop(1, "rgba(0,0,0,1)");
      ctx.fillStyle = blackGrad;
      ctx.fillRect(0, 0, w, h);

      const cx = Math.max(7, Math.min(w - 7, sat * w));
      const cy = Math.max(7, Math.min(h - 7, (1 - val) * h));
      ctx.beginPath();
      ctx.arc(cx, cy, 6, 0, Math.PI * 2);
      ctx.lineWidth = 3;
      ctx.strokeStyle = "#000000";
      ctx.stroke();
      ctx.lineWidth = 1.8;
      ctx.strokeStyle = "#ffffff";
      ctx.stroke();
    }

    function emit(persist) {
      const rgb = hsvToRgb(hue, sat, val);
      onChange({
        hex: rgbToHex(rgb.r, rgb.g, rgb.b),
        r: rgb.r,
        g: rgb.g,
        b: rgb.b,
        persist
      });
    }

    function updateSv(e, persist) {
      const rect = svCanvas.getBoundingClientRect();
      sat = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      val = Math.max(0, Math.min(1, 1 - (e.clientY - rect.top) / rect.height));
      drawSv();
      emit(persist);
    }

    function updateHue(e, persist) {
      const rect = hueCanvas.getBoundingClientRect();
      hue = Math.max(0, Math.min(359.9, ((e.clientY - rect.top) / rect.height) * 360));
      drawHue();
      drawSv();
      emit(persist);
    }

    svCanvas.addEventListener("pointerdown", (e) => {
      dragTarget = "sv";
      svCanvas.setPointerCapture(e.pointerId);
      updateSv(e, false);
    });
    svCanvas.addEventListener("pointermove", (e) => {
      if (dragTarget === "sv") updateSv(e, false);
    });
    svCanvas.addEventListener("pointerup", (e) => {
      if (dragTarget === "sv") {
        dragTarget = null;
        updateSv(e, true);
      }
    });

    hueCanvas.addEventListener("pointerdown", (e) => {
      dragTarget = "hue";
      hueCanvas.setPointerCapture(e.pointerId);
      updateHue(e, false);
    });
    hueCanvas.addEventListener("pointermove", (e) => {
      if (dragTarget === "hue") updateHue(e, false);
    });
    hueCanvas.addEventListener("pointerup", (e) => {
      if (dragTarget === "hue") {
        dragTarget = null;
        updateHue(e, true);
      }
    });

    function setHex(hexStr) {
      const parsed = parseHex(hexStr);
      if (!parsed) return;
      const hsv = rgbToHsv(parsed.r, parsed.g, parsed.b);
      if (hsv.s > 0.01) hue = hsv.h;
      sat = hsv.s;
      val = hsv.v;
      drawHue();
      drawSv();
    }

    drawHue();
    drawSv();
    return { setHex, parseHex, rgbToHex };
  }

  global.LegionColorPicker = { createColorPicker, parseHex, rgbToHex };
})(window);
