# ASKA Culling Fix

Stops ASKA's renderer from culling shadows and geometry it should keep.

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE) [![Release](https://img.shields.io/github/v/release/TekWytch/aska-culling-fix?color=2f855a&label=release)](https://github.com/TekWytch/aska-culling-fix/releases)

> **Status:** 0.1.27 — verified against ASKA 1.0.x on Windows and on macOS via CrossOver.
> 0.1.27 is a packaging release: identical behaviour to 0.1.26, plus the generated-code
> declaration embedded in the assembly.
> Feature-complete: it does one thing at load and needs nothing after install. **It reads no
> input and claims no keys**, so it can never collide with another mod's keybinds. Switching
> the fix off is a config edit — `[Fixes] StartEnabled = false` — and a restart.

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
- ASKA on Windows (Steam) or macOS via CrossOver.
- Verified on BepInEx `6.0.0-be.788`, Unity `6000.3.12f1`, on Windows/Steam and on macOS
  through CrossOver (Wine). Not tested on native Linux/Proton.

## Install

1. Install BepInEx 6 IL2CPP for ASKA if you haven't, and launch the game once so BepInEx
   generates its folders. Close the game. *(Or install through a mod manager — the package is on
   [Thunderstore](https://thunderstore.io/c/aska/p/Aelith_Creative/CullingFix/), which pulls
   BepInEx in for you.)*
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
| `InactiveKeepsShadows` | `true` | Keeps a renderer's shadow casting when the culler marks it INACTIVE (camera pans away). Visibility culling is untouched — only the shadow mode is restored. |
| `BindCullingToCamera` | `true` | Re-points the culling viewpoint at the active camera each frame. |
| `RetargetTurboBatchShadows` | `true` | Builds the batched-vegetation shadow cull from the rendering camera. |
| `StartEnabled` | `true` | Start with the fix on. `false` launches the untouched game, which is how the before/after screenshots were taken; changing it takes effect on the next launch. |

### `Tuning`

Defaults are correct for most machines. Change these only when diagnosing a remaining
artefact.

| key | default | what it does |
|---|---|---|
| `MinShadowExtendDistance` | `300` | **The fix.** Batcher shadow-caster range in metres. `0` = auto (same as default). Raise only if popping survives at 300; lower it if the shadow cost is too high. |
| `InactiveShadowRadius` | `120` | Only restores shadow casting for INACTIVE renderers within this many metres — keeps the cost bounded. |
| `ShadowDrawDistanceScale` | `1` | Multiplier on the batcher's own per-asset `shadowDrawDistance`. Try 2–3 if shadows still drop out at distance. |
| `ForceLowLodShadows` | `false` | Forces low-LOD tree meshes to keep casting shadows. |
| `ForceAllShadowInstances` | `false` | Last resort: flags every batched instance as a shadow caster, bypassing the instance cull. Heavy in dense forest — diagnostic only. |
| `CullCameraName` | *(empty)* | Pins the cull camera to one camera by partial name, e.g. `FlyCam`. Empty = auto-pick the highest-depth screen camera. Only needed with third-party camera mods. |
| `PinShadowDistance` | `0` | `0` = off. Pins `QualitySettings.shadowDistance` to a value every frame — a diagnostic for testing whether the game shrinks the shadow range dynamically. |

### `Diagnostics`

| key | default | what it does |
|---|---|---|
| `Enabled` | `false` | Writes a telemetry line once a minute (fps, worst frame, downgrades blocked, batcher counts, shadow range) plus a batcher/camera census. Also runs one shadow-state probe at startup — shadow distance, sun settings, and every LOD group within 80 m with each level's shadow mode. Off by default. |
| `AutoMarkSeconds` | `60` | Writes a compact state snapshot (camera, sun angle, shadow distance, cascade count, cull counters) every N seconds, so a defect is bracketed in the log without anyone having to press anything. `0` = off. |
| `DawnRig` | `false` | Pins the sun at `DawnRigElevation` every frame. The defect only shows with a low sun, so this reproduces the geometry on demand instead of waiting for in-game dawn. Screenshot/A-B aid; leave off for normal play. |
| `DawnRigElevation` | `12` | Sun elevation in degrees for `DawnRig`. Useful range 0–25; `12` matches first light. |

## Reporting a problem

Turn on `Diagnostics/Enabled`, reproduce it, then send the `BepInEx/LogOutput.log` plus:

- your GPU, driver version, and in-game graphics preset
- whether `MinShadowExtendDistance = 300` was already in effect
- one screenshot while the shadow is missing and one when it's back, from the same spot

If shadows still pop, try in this order: `MinShadowExtendDistance = 500`, then
`ShadowDrawDistanceScale = 3`, then `ForceLowLodShadows = true`, then
`ForceAllShadowInstances = true` (confirm the cause only — it's expensive). With
`Diagnostics/Enabled = true` and `Diagnostics/AutoMarkSeconds = 30`, the log carries a state
snapshot every 30 s naming the camera, sun angle, shadow distance, cascade count and the cull
counters — compare those lines before and after each change, and the number that actually moved
is your answer. (The one-shot startup probe describes the launch frame, which is often before a
world exists, so treat empty probe values as normal rather than as a failure.)

## If the log mentions a patch that did not apply

Patches are installed one at a time and each one is logged. After an ASKA update you may see
`patch class ... not applied on this build` — that single patch is inert, the rest of the mod
still runs. Include the line in a bug report: it names exactly which part of the game moved.

## Compatibility

- Client-side only. Nothing is written to world or save data, and no gameplay values are touched.
- Reads no input and claims no keybinds — it cannot fight another mod over a key. Anything that
  used to be a key (the on/off switch, the dawn rig, the shadow-state probe) is a config value
  applied at load.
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
`DummyDll` set. DummyDll is metadata-only: it cannot express private fields or some
property accessors, so a build against it does not prove this plugin compiles.

Note that `SandSailorStudio.Culling.*` lives in `SandSailorStudio.dll`, **not**
`Assembly-CSharp.dll`; `SSSGame.WorldManager` is the other way round. Missing that reference
is the first thing to check if the build fails on `TurboBatchRenderer`.

## Issues and pull requests

Bugs: open an [issue](https://github.com/TekWytch/aska-culling-fix/issues) with
`BepInEx/LogOutput.log` attached — *Reporting a problem* above says which lines matter. Small pull
requests are welcome; say which game and BepInEx build you tested against, or it cannot be merged.

## AI disclosure

**The C# and the documentation were written by an AI agent** (Sophia, a Hermes agent) working
under my continuous direction. My repository, my specification, my in-game testing, and every
accept/reject decision on a build. That is agent work under direction, not a prompt-to-asset
generator, and no generated art, audio or game asset ships in the release.

The declaration is also embedded in the assembly itself — `AssemblyMetadata` attributes
`AI_Assisted_Creation` and `AI_Model_Vendor` in `AskaCullingFix.dll` — so it travels with the
binary and not only with this file.

## Licence

MIT — full text in `LICENSE`. Releases ship a compiled DLL; the source that produced it is in this
repository, which is what MIT asks for.
