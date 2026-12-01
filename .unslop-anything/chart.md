# Chart

Stack: Vanilla HTML/CSS/ES-modules web app embedded in C# .NET 8 WPF/WinForms host (`web/`).
Platforms: mobile web (Android/iOS touch) + desktop web.
Visits: on

## Top tasks
1. Control PC screen brightness, display topology, audio volume/mute, media playback, power/sleep timer, and keyboard RGB from the `#panel-remote` tab.
2. Control mouse/touchpad and live PC screen from `#panel-input`.
3. Transfer files/text between phone and PC in `#panel-drop`.

## Users and context
Single user controlling their laptop/PC from a phone in low-light / couch scenarios, one-handed with thumb reach.

## Brand
- Color: `#6366f1` accent, `#121214` background, `#1a1d21` elevated cards, `#f3f4f6` primary text.
- Type: System UI sans (`system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`) with `tabular-nums` for readouts.
- Keep: Neon glow on active range slider thumbs and brand mark (`glow-shadow`), representing the LuminaControl lighting identity.
- Style: none

## Accepted
- `glow-shadow`: Slider thumb neon glow (`web/style.css:389,1403`) and header brand/status dots (`web/style.css:110,190`) are intentional LuminaControl visual signatures, kept per user review, 2026-12-02.
- `glass-everywhere`: `backdrop-filter` is used only on fixed bottom navigation (`web/style.css:860`) and chat bars (`web/drop-chat.css:103`), not content cards, 2026-12-02.
- `invented-stat`: `100%` on `#axiomSellBtn` (`web/index.html:283`) means "sell 100% of position" (action quantity, not a stat); `55%`/`85%` in settings/RGB HTML are initial slider defaults synced by JS, 2026-12-02.

## Off limits
- Business logic, WebSocket/HTTP API contracts, and C# backend behavior unless required by a fix.
