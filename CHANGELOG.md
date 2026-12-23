# Changelog

## 0.1.27 — 2026-12-23

Packaging release for the Thunderstore debut. **No behaviour change** — the patch set is the same
as 0.1.26.

- The generated-code declaration now lives **in the assembly**, as `AssemblyMetadata` attributes
  `AI_Assisted_Creation` and `AI_Model_Vendor`, so it travels with the DLL instead of only with
  the README.
- README documents `Fixes/InactiveKeepsShadows` and `Tuning/InactiveShadowRadius`, which 0.1.26
  shipped without listing.
- New icon and a Thunderstore package (`Aelith_Creative-CullingFix`).

## 0.1.26 — 2026-12-22

First release since 0.1.10: this folds in every fix from the 0.1.11–0.1.25 test builds.

**No hotkeys.** The plugin reads no input at all — no key is bound, polled or claimed — so it
cannot collide with another mod's keybinds. The only switch is `[Fixes] StartEnabled` in the
config file, and it applies on the next launch. If a config from a test build still has a
`[Hotkey]` section, delete it; it is ignored.

- `Fixes/RestoreShadows` — keep shadow casting on renderers past the game's full-quality
  distance band, so large ground and canopy shadows stop snapping in and out as you move.
- `Fixes/InactiveKeepsShadows` and `Tuning/InactiveShadowRadius` (120 m) — restore shadow
  casting on renderers the culler marks INACTIVE, so a shadow no longer disappears while its
  caster is off screen but the shadow still lands in view. Visibility culling is untouched.
- `Fixes/BindCullingToCamera` — re-point the culling viewpoint at the camera that is actually
  rendering. Fixes an empty world / missing forest when a freecam looks where the player is not.
- `Fixes/RetargetTurboBatchShadows` — build the batched-vegetation shadow cull from the
  rendering camera. Fixes single tree and rock shadows blinking out while a freecam orbits.
- `Tuning/MinShadowExtendDistance` (default 300 m) — the fix itself: the batcher's
  shadow-caster list is the camera's view frustum plus this much extension, so a caster that
  leaves the frame keeps its shadow. The game's own values are only 2–30 m. `0` = auto.
- `Tuning/ShadowDrawDistanceScale`, `ForceLowLodShadows`, `ForceAllShadowInstances` —
  escalation steps if popping survives the default. The last one flags every batched instance
  as a shadow caster, is heavy in dense forest, and exists to confirm the cause rather than to
  play with.
- `Tuning/CullCameraName` and `PinShadowDistance` — manual overrides for third-party camera
  mods, and a diagnostic for whether the game shrinks the shadow range dynamically.
- `Diagnostics/Enabled`, `AutoMarkSeconds`, `DawnRig`, `DawnRigElevation` — telemetry, and a
  dawn rig that reproduces a low sun on demand instead of waiting for in-game morning. All off
  by default: a normal launch writes one line to the log.

Verified against ASKA 1.0.x with BepInEx `6.0.0-be.788`, Unity `6000.3.12f1`, on Windows/Steam
and on macOS via CrossOver.
DLL SHA-256 `515b66ffb13659fb9eb017a9e6109dd8f64fb2d5f6015d582d7455ae0e8b70ec`.
Release zip SHA-256 `afabeebe8eb1c871922e50b14d5e428cb5a58d3a11b98502d9fcc54c5424d6a3`.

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
