# Changelog

## 0.1.10 — 2026-11-08

First published build. Behaviour is identical to 0.1.9; this is the packaged release.

Verified against ASKA 1.0.x with BepInEx `6.0.0-be.788`, Unity `6000.3.12f1`.
Release zip SHA-256: `30dfe727fd8ac62bcb0807d38df3d0edccdf1c5fa55ef62ceda560e3c8199a55`.

## 0.1.9 — 2026-11-08

- Mod GUID is now `aelithcreative.aska.cullingfix` (public names). Config file is now
  `BepInEx/config/aelithcreative.aska.cullingfix.cfg` — if you had a config from a test build,
  copy your values across once.
- Config reorganised into `Fixes` / `Tuning` / `Diagnostics` / `Hotkey`. Every setting that
  existed before is still there, under the section that describes what it is for.
- Logging off by default: a normal launch writes one line. The per-minute telemetry, the batcher
  census and the camera census all require `Diagnostics/Enabled = true`.
