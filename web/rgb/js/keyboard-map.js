(function (global) {
  "use strict";

  const GROUPS = {
    all: [],
    wasd: ["k_w", "k_a", "k_s", "k_d"],
    arrows: ["k_up", "k_left", "k_down", "k_right"],
    frow: ["k_f1", "k_f2", "k_f3", "k_f4", "k_f5", "k_f6", "k_f7", "k_f8", "k_f9", "k_f10", "k_f11", "k_f12"],
    digits: ["k_1", "k_2", "k_3", "k_4", "k_5", "k_6", "k_7", "k_8", "k_9", "k_0"],
    numpad: [
      "k_numlock", "k_num_div", "k_num_mul", "k_num_sub",
      "k_num7", "k_num8", "k_num9", "k_num_add",
      "k_num4", "k_num5", "k_num6",
      "k_num1", "k_num2", "k_num3", "k_num_enter",
      "k_num0", "k_num_dot"
    ]
  };

  function buildMainFKeys() {
    const defs = [
      ["k_esc", "Esc", [0x01]],
      ["k_f1", "F1", [0x02]], ["k_f2", "F2", [0x03]], ["k_f3", "F3", [0x04]], ["k_f4", "F4", [0x05]],
      ["k_f5", "F5", [0x06]], ["k_f6", "F6", [0x07]], ["k_f7", "F7", [0x08]], ["k_f8", "F8", [0x09]],
      ["k_f9", "F9", [0x0A]], ["k_f10", "F10", [0x0B]], ["k_f11", "F11", [0x0C]], ["k_f12", "F12", [0x0D]],
      ["k_ins", "Ins", [0x0E]], ["k_prtsc", "PrtSc", [0x0F]], ["k_del", "Del", [0x10]]
    ];
    return defs.map(([id, label, leds]) => ({ id, label, leds, section: "f" }));
  }

  function buildNumpadKeys() {
    return [
      // Row 1 (F-line)
      { id: "k_home", label: "Home", leds: [0x11], section: "num", col: "1 / span 4", row: "1" },
      { id: "k_end", label: "End", leds: [0x12], section: "num", col: "5 / span 4", row: "1" },
      { id: "k_pgup", label: "PgUp", leds: [0x13], section: "num", col: "9 / span 4", row: "1" },
      { id: "k_pgdn", label: "PgDn", leds: [0x14], section: "num", col: "13 / span 4", row: "1" },
      // Row 2
      { id: "k_numlock", label: "Num", leds: [0x26, 0x3B], section: "num", col: "1 / span 4", row: "2" },
      { id: "k_num_div", label: "/", leds: [0x27], section: "num", col: "5 / span 4", row: "2" },
      { id: "k_num_mul", label: "*", leds: [0x28], section: "num", col: "9 / span 4", row: "2" },
      { id: "k_num_sub", label: "-", leds: [0x29], section: "num", col: "13 / span 4", row: "2" },
      // Row 3 + 4 (+)
      { id: "k_num7", label: "7", sub: "Home", leds: [0x4F, 0x64], section: "num", col: "1 / span 4", row: "3" },
      { id: "k_num8", label: "8", sub: "↑", leds: [0x50, 0x65], section: "num", col: "5 / span 4", row: "3" },
      { id: "k_num9", label: "9", sub: "PgUp", leds: [0x51, 0x66], section: "num", col: "9 / span 4", row: "3" },
      { id: "k_num_add", label: "+", leds: [0x67, 0x68], section: "num", col: "13 / span 4", row: "3 / span 2" },
      { id: "k_num4", label: "4", sub: "←", leds: [0x79, 0x7D], section: "num", col: "1 / span 4", row: "4" },
      { id: "k_num5", label: "5", leds: [0x7B], section: "num", col: "5 / span 4", row: "4" },
      { id: "k_num6", label: "6", sub: "→", leds: [0x7C, 0x7A], section: "num", col: "9 / span 4", row: "4" },
      // Row 5 + 6 (Enter)
      { id: "k_num1", label: "1", sub: "End", leds: [0x8E, 0x8F], section: "num", col: "1 / span 4", row: "5" },
      { id: "k_num2", label: "2", sub: "↓", leds: [0x90, 0x91], section: "num", col: "5 / span 4", row: "5" },
      { id: "k_num3", label: "3", sub: "PgDn", leds: [0x92, 0x93], section: "num", col: "9 / span 4", row: "5" },
      { id: "k_num_enter", label: "Enter", leds: [0xA7, 0xA8], section: "num", col: "13 / span 4", row: "5 / span 2" },
      { id: "k_num0", label: "0", sub: "Ins", leds: [0xA3, 0xA4], section: "num", col: "1 / span 8", row: "6" },
      { id: "k_num_dot", label: ".", sub: "Del", leds: [0xA5, 0xA6], section: "num", col: "9 / span 4", row: "6" }
    ];
  }

  function packRow(rowIndex, defs) {
    let cursor = 1;
    return defs.map((d) => {
      const units = d.w || 4;
      const item = {
        id: d.id,
        label: d.label,
        sub: d.sub || "",
        leds: d.leds,
        section: "main",
        col: `${cursor} / span ${units}`,
        row: d.rowSpan ? `${rowIndex} / span ${d.rowSpan}` : String(rowIndex)
      };
      cursor += units;
      return item;
    });
  }

  function getKeyboardLayoutKeys(layoutName) {
    const isIso = String(layoutName || "ISO").toUpperCase() !== "ANSI";

    const row2 = packRow(2, [
      { id: "k_grave", label: "`", sub: "~", leds: [0x2B, 0x16] },
      { id: "k_1", label: "1", sub: "!", leds: [0x2C, 0x17] },
      { id: "k_2", label: "2", sub: isIso ? "\"" : "@", leds: [0x2D, 0x18] },
      { id: "k_3", label: "3", sub: isIso ? "£" : "#", leds: [0x2E, 0x19] },
      { id: "k_4", label: "4", sub: "$", leds: [0x2F, 0x1A] },
      { id: "k_5", label: "5", sub: "%", leds: [0x30, 0x1B] },
      { id: "k_6", label: "6", sub: "^", leds: [0x31, 0x1C] },
      { id: "k_7", label: "7", sub: "&", leds: [0x32, 0x1D] },
      { id: "k_8", label: "8", sub: "*", leds: [0x33, 0x1E] },
      { id: "k_9", label: "9", sub: "(", leds: [0x34, 0x1F] },
      { id: "k_0", label: "0", sub: ")", leds: [0x35, 0x20] },
      { id: "k_minus", label: "-", sub: "_", leds: [0x36, 0x21] },
      { id: "k_equal", label: "=", sub: "+", leds: [0x37, 0x22] },
      { id: "k_bksp", label: "Backspace", leds: [0x38, 0x39, 0x3A], w: 8 }
    ]);

    const row3Defs = [
      { id: "k_tab", label: "Tab", leds: [0x40], w: 6 },
      { id: "k_q", label: "Q", leds: [0x42] },
      { id: "k_w", label: "W", leds: [0x43] },
      { id: "k_e", label: "E", leds: [0x44] },
      { id: "k_r", label: "R", leds: [0x45] },
      { id: "k_t", label: "T", leds: [0x46] },
      { id: "k_y", label: "Y", leds: [0x47] },
      { id: "k_u", label: "U", leds: [0x48] },
      { id: "k_i", label: "I", leds: [0x49] },
      { id: "k_o", label: "O", leds: [0x4A] },
      { id: "k_p", label: "P", leds: [0x4B] },
      { id: "k_lbr", label: "[", sub: "{", leds: [0x61, 0x4C] },
      { id: "k_rbr", label: "]", sub: "}", leds: [0x62, 0x4D] }
    ];
    if (isIso) {
      row3Defs.push({ id: "k_enter", label: "Enter", leds: [0x4E], w: 6, rowSpan: 2 });
    } else {
      row3Defs.push({ id: "k_bslash", label: "\\", sub: "|", leds: [0x63, 0x4E], w: 6 });
    }
    const row3 = packRow(3, row3Defs);

    const row4Defs = [
      { id: "k_caps", label: "Caps", leds: [0x55, 0x56, 0x57], w: isIso ? 6 : 7 },
      { id: "k_a", label: "A", leds: [0x6D] },
      { id: "k_s", label: "S", leds: [0x6E] },
      { id: "k_d", label: "D", leds: [0x58] },
      { id: "k_f", label: "F", leds: [0x59] },
      { id: "k_g", label: "G", leds: [0x5A] },
      { id: "k_h", label: "H", leds: [0x71] },
      { id: "k_j", label: "J", leds: [0x72] },
      { id: "k_k", label: "K", leds: [0x5B] },
      { id: "k_l", label: "L", leds: [0x5C] },
      { id: "k_semi", label: ";", sub: ":", leds: [0x5E, 0x5D] },
      { id: "k_quote", label: "'", sub: isIso ? "@" : "\"", leds: [0x60, 0x5F] }
    ];
    if (isIso) {
      row4Defs.push({ id: "k_hash", label: "#", sub: "~", leds: [0x77, 0x78], w: 4 });
    } else {
      row4Defs.push({ id: "k_enter", label: "Enter", leds: [0x77, 0x78], w: 9 });
    }
    const row4 = packRow(4, row4Defs);

    const row5Defs = isIso
      ? [
          { id: "k_lshift", label: "Shift", leds: [0x6A], w: 5 },
          { id: "k_iso_bs", label: "\\", sub: "|", leds: [0x81, 0x6C], w: 4 }
        ]
      : [{ id: "k_lshift", label: "Shift", leds: [0x6A, 0x6B], w: 9 }];

    row5Defs.push(
      { id: "k_z", label: "Z", leds: [0x82] },
      { id: "k_x", label: "X", leds: [0x83] },
      { id: "k_c", label: "C", leds: [0x6F] },
      { id: "k_v", label: "V", leds: [0x70] },
      { id: "k_b", label: "B", leds: [0x87] },
      { id: "k_n", label: "N", leds: [0x88] },
      { id: "k_m", label: "M", leds: [0x73] },
      { id: "k_comma", label: ",", sub: "<", leds: [0x89, 0x74] },
      { id: "k_dot", label: ".", sub: ">", leds: [0x8A, 0x75] },
      { id: "k_slash", label: "/", sub: "?", leds: [0x8B, 0x76] },
      { id: "k_rshift", label: "Shift", leds: [0x8D, 0xA2], w: 7 },
      { id: "k_up", label: "↑", leds: [0x9D, 0x9E], w: 4 }
    );
    const row5 = packRow(5, row5Defs);

    const row6 = packRow(6, [
      { id: "k_lctrl", label: "Ctrl", leds: [0x7F], w: 5 },
      { id: "k_fn", label: "Fn", leds: [0x80], w: 4 },
      { id: "k_win", label: "Win", leds: [0x96], w: 4 },
      { id: "k_lalt", label: "Alt", leds: [0x97], w: 5 },
      { id: "k_space", label: "Space", leds: [0x98, 0x99], w: 22 },
      { id: "k_ralt", label: "Alt", leds: [0x9A], w: 4 },
      { id: "k_rctrl", label: "Ctrl", leds: [0x9B], w: 4 },
      { id: "k_left", label: "←", leds: [0x9C], w: 4 },
      { id: "k_down", label: "↓", leds: [0x9F, 0xA0], w: 4 },
      { id: "k_right", label: "→", leds: [0xA1], w: 4 }
    ]);

    return [
      ...buildMainFKeys(),
      ...row2,
      ...row3,
      ...row4,
      ...row5,
      ...row6,
      ...buildNumpadKeys()
    ];
  }

  function toLedHex(ledByte) {
    return ledByte.toString(16).toUpperCase().padStart(2, "0");
  }

  global.LegionMap = {
    GROUPS,
    getKeyboardLayoutKeys,
    toLedHex
  };
})(window);
