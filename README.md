# ASKA Culling Fix

Stops ASKA's renderer from culling shadows and geometry it should keep.

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE) [![Release](https://img.shields.io/github/v/release/TekWytch/aska-culling-fix?color=2f855a&label=release)](https://github.com/TekWytch/aska-culling-fix/releases)

> **Status:** 0.1.10 — verified against ASKA 1.0.x. Feature-complete: it does one thing at
> load and needs nothing after install.

Two symptoms, one cause:

- **Shadows snap on and off while you rotate the camera in place.** Large ground and canopy
  shadows blink out and come back, with no movement to explain it.
- **The world behind you disappears.** With a freecam, everything the player isn't facing is
  missing — empty terrain, no forest.

## What it does

The batched-vegetation system builds its shadow-caster list from the camera's view frustum
extended by a short distance — ASKA's own per-asset values are only **2–30 m**. Any tree or
rock that leaves the frame loses its shadow entirely, so rotating on the spot is enough to
make shadows pop. Separately, the culling viewpoint is owned by `SSSGame.WorldManager` and
re-asserted every frame, so a detached camera looks from somewhere the culler isn't
rendering from.

This plugin extends the batcher's shadow-caster range to **300 m** and points the culling
viewpoint at the camera that is actually rendering.

## Requirements

- **BepInEx 6 (IL2CPP) for ASKA** — installed and confirmed working (the game must launch
  once with it before this plugin can load).
- ASKA on Windows (Steam).
- Verified on BepInEx `6.0.0-be.788`, Unity `6000.3.12f1`. Not tested on Linux/Proton or macOS.

## Install

1. Install BepInEx 6 IL2CPP for ASKA if you haven't, and launch the game once so BepInEx
   generates its folders. Close the game.
2. Copy `AskaCullingFix.dll` into `BepInEx/plugins/`.
3. Launch. The config file appears at `BepInEx/config/aelithcreative.aska.cullingfix.cfg`
   after the first run — it is created with defaults that already fix the problem, so you
   normally don't need to open it.

To uninstall, delete the DLL. Nothing is written to your save.

## Configuration

Config sections, all optional beyond the defaults:

### `Fixes`

| key | default | what it does |
|---|---|---|
| `RestoreShadows` | `true` | Keeps shadow casting enabled on renderers beyond the game's full-quality distance band. |
| `BindCullingToCamera` | `true` | Re-points the culling viewpoint at the active camera each frame. |
| `RetargetTurboBatchShadows` | `true` | Builds the batched-vegetation shadow cull from the rendering camera. |

### `Tuning`

Defaults are correct for most machines. Change these only when diagnosing a remaining
artefact.

| key | default | what it does |
|---|---|---|
| `MinShadowExtendDistance` | `300` | **The fix.** Batcher shadow-caster range in metres. `0` = auto (same as default). Raise only if popping survives at 300; lower it if the shadow cost is too high. |
| `ShadowDrawDistanceScale` | `1` | Multiplier on the batcher's own per-asset `shadowDrawDistance`. Try 2–3 if shadows still drop out at distance. |
| `ForceLowLodShadows` | `false` | Forces low-LOD tree meshes to keep casting shadows. |
| `ForceAllShadowInstances` | `false` | Last resort: flags every batched instance as a shadow caster, bypassing the instance cull. Heavy in dense forest — diagnostic only. |
| `CullCameraName` | *(empty)* | Pins the cull camera to one camera by partial name, e.g. `FlyCam`. Empty = auto-pick the highest-depth screen camera. Only needed with third-party camera mods. |
| `PinShadowDistance` | `0` | `0` = off. Pins `QualitySettings.shadowDistance` to a value every frame — a diagnostic for testing whether the game shrinks the shadow range dynamically. |

### `Diagnostics`

| key | default | what it does |
|---|---|---|
| `Enabled` | `false` | Writes a telemetry line once a minute (fps, worst frame, downgrades blocked, batcher counts, shadow range) plus a batcher/camera census. Off by default. |
| `ProbeHotkey` | *(empty)* | Optional in-game key that dumps live shadow state to the log — shadow distance, sun settings, and every LOD group within 80 m with each level's shadow mode. Empty = disabled. Suggested: `F10`. |

### `Hotkey`

| key | default | what it does |
|---|---|---|
| `Enabled` | `false` | Enables the master on/off toggle. Requires legacy `UnityEngine.Input`. |
| `Key` | `F5` | Key that toggles the fix. |

## Reporting a problem

Turn on `Diagnostics/Enabled`, reproduce it, then send the `BepInEx/LogOutput.log` plus:

- your GPU, driver version, and in-game graphics preset
- whether `MinShadowExtendDistance = 300` was already in effect
- one screenshot while the shadow is missing and one when it's back, from the same spot

If shadows still pop, try in this order: `MinShadowExtendDistance = 500`, then
`ShadowDrawDistanceScale = 3`, then `ForceLowLodShadows = true`, then
`ForceAllShadowInstances = true` (confirm the cause only — it's expensive). A `ProbeHotkey`
press before and after each change shows which number actually moved.

## If the log mentions a patch that did not apply

Patches are installed one at a time and each one is logged. After an ASKA update you may see
`patch class ... not applied on this build` — that single patch is inert, the rest of the mod
still runs. Include the line in a bug report: it names exactly which part of the game moved.

## Compatibility

- Client-side only. Nothing is written to world or save data, and no gameplay values are touched.
- Visual only — it cannot desync a multiplayer session.
- No game assets are redistributed. The plugin is a Harmony patch set against the game's own
  assemblies.
- Conflicts with other mods that patch `RendererCullPropertyCastShadows.ApplyLowQuality`,
  `TurboBatchRenderer`, or `WorldManager.SetCullingReference` — the last one to load wins on
  those methods.

## Building from source

```bash
# against an ASKA install that has BepInEx 6 installed (interop assemblies generated)
dotnet build -c Release -p:GameDir="/path/to/steamapps/common/ASKA"

# or against a copy of the interop set, with no game present
dotnet build -c Release -p:BepInExCore=<refs> -p:InteropDir=<refs> -o out/
```

Compile against `BepInEx/interop/` — the runtime interop assemblies — not the Cpp2IL
`DummyDll` set, which is metadata-only and belongs to typechecking.

Note that `SandSailorStudio.Culling.*` lives in `SandSailorStudio.dll`, **not**
`Assembly-CSharp.dll`; `SSSGame.WorldManager` is the other way round. Missing that reference
is the first thing to check if the build fails on `TurboBatchRenderer`.

## Issues and pull requests

Bugs: open an [issue](https://github.com/TekWytch/aska-culling-fix/issues) with
`BepInEx/LogOutput.log` attached — *Reporting a problem* above says which lines matter. Small pull
requests are welcome; say which game and BepInEx build you tested against, or it cannot be merged.

## Licence

MIT — full text in `LICENSE`. Releases ship a compiled DLL; the source that produced it is in this
repository, which is what MIT asks for.
