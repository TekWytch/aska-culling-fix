// AskaCullingFix — restores off-screen geometry + shadow casting that ASKA's
// renderer culling system downgrades, and binds culling to the active camera so
// freecam / cinematic shots can see the world behind the player.
//
// Target: ASKA (Unity 6 HDRP, IL2CPP), BepInEx 6 (IL2CPP bleed build).
// Namespaces verified against the shipped Assembly-CSharp:
//   SSSGame.WorldManager                        — single owner of culling viewpoint
//   SandSailorStudio.Culling.*                  — the culling layers
//
// Runtime status: the fix was verified in game on 0.1.8 (BepInEx 6.0.0-be.788, Unity
// 6000.3.12f1) — shadow popping while rotating the camera is gone at
// MinShadowExtendDistance = 300. 0.1.11 made the A/B switch restore captured originals;
// 0.1.26 removes the in-game keys altogether - the mod reads no input, and on/off is
// [Fixes] StartEnabled in the config.
//
// Release notes live in README.md. Keep the comments in this file about the game and the
// fix: this source ships to users, so provenance and reasoning are welcome, dated session
// history and internal process notes are not.

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using System.Reflection;
using System.Collections.Generic;
using System.Text;
using SandSailorStudio.Culling;
using SSSGame;
using UnityEngine;
using UnityEngine.Rendering;

namespace AskaCullingFix
{
    [BepInPlugin(Guid, "ASKA Culling Fix", Version)]
    public class CullingFixPlugin : BasePlugin
    {
        // Public, attributable namespace. A published GUID can never change without
        // orphaning every user's config file, so this is fixed from 0.1.9 onward.
        public const string Guid = "aelithcreative.aska.cullingfix";

        // Keep in sync with <Version> in CullingFix.csproj — BepInPlugin requires a
        // const, so it can't be read from the assembly attribute.
        public const string Version = "0.1.26";

        // Verified in game as the value that stops shadow popping. Also the fallback
        // used when MinShadowExtendDistance is left at 0 (= auto).
        internal const float DefaultShadowExtend = 300f;

        internal static ManualLogSource Logger;

        // How many times PinShadowDistance had to override the game's value (0 = not pinning).
        internal static long PinFixes;

        // Restore shadow casting on renderers the game downgrades at distance.
        internal static ConfigEntry<bool> RestoreShadows;
        internal static ConfigEntry<bool> InactiveKeepsShadows;
        internal static ConfigEntry<float> InactiveShadowRadius;

        // Point the culling system at the camera that is actually rendering.
        internal static ConfigEntry<bool> BindCullingToCamera;

        // Point the TurboBatch (vegetation) shadow cull at the rendering camera.
        internal static ConfigEntry<bool> RetargetTurboBatchShadows;

        // Start with the fix switched on. Set false to launch the untouched game; switching it back
        // on is a config edit and a restart. The two states then differ by the fix and nothing else.
        internal static ConfigEntry<bool> StartEnabled;

        // Nuclear option: make every batched instance a shadow caster.
        internal static ConfigEntry<bool> ForceAllShadowInstances;

        // Dawn rig. The defect only appears with a low sun, so this pins the sun's elevation to a
        // sunrise angle every frame and lets time of day stop being a blocker for testing. Config
        // only ([Diagnostics] DawnRig): this mod reads no input and claims no key.
        internal static bool DawnRig;
        internal static ConfigEntry<bool> ConfigDawnRig;
        internal static ConfigEntry<float> ConfigDawnElevation;
        internal static long RigWrites;
        static float _dirsAt;
        static Light[] _dirs;
        static readonly System.Collections.Generic.Dictionary<Light, LightShadows> Muted =
            new System.Collections.Generic.Dictionary<Light, LightShadows>();

        static Light[] Directionals(bool force)
        {
            if (_dirs != null && !force && Time.realtimeSinceStartup < _dirsAt) return _dirs;
            _dirsAt = Time.realtimeSinceStartup + 10f;
            try
            {
                var list = new System.Collections.Generic.List<Light>();
                foreach (var l in Object.FindObjectsOfType<Light>())
                    if (l != null && l.type == LightType.Directional) list.Add(l);
                _dirs = list.ToArray();
            }
            catch { }
            return _dirs ?? new Light[0];
        }

        // The rig must drive whichever light the game is actually using. Rigging the light *named*
        // SUN while the MOON is the active caster puts two directional shadow casters in the scene,
        // and Unity then logs "Cascade Shadow atlasing has failed" and breaks shadows wholesale.
        internal static Light RigSun()
        {
            var active = UnityEngine.RenderSettings.sun;
            if (active != null && active.type == LightType.Directional) return active;
            foreach (var l in Directionals(false))
                if (l.name != null && l.name.IndexOf("SUN", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return l;
            var d = Directionals(false);
            return d.Length > 0 ? d[0] : null;
        }

        internal static void ApplyDawnRig()
        {
            if (!DawnRig) return;
            try
            {
                var sun = RigSun();
                if (sun == null) return;
                var e = sun.transform.eulerAngles;
                sun.transform.rotation = Quaternion.Euler(ConfigDawnElevation.Value, e.y, 0f);
                if (!sun.enabled) sun.enabled = true;
                if (sun.shadows == LightShadows.None) sun.shadows = LightShadows.Soft;

                // Exactly one directional light may cast shadows. Mute every other one for as long
                // as the rig is on, and put its original mode back when the rig is released.
                foreach (var l in Directionals(false))
                {
                    if (l == null || l == sun || l.shadows == LightShadows.None) continue;
                    if (!Muted.ContainsKey(l)) Muted[l] = l.shadows;
                    l.shadows = LightShadows.None;
                }
                RigWrites++;
            }
            catch { }
        }

        // Pin the cull camera to one by name. Empty = auto (highest-depth
        // screen camera). Set this when a third-party cam mod's camera is not
        // the one the heuristic picks — the census log names them all.
        internal static ConfigEntry<string> CullCameraName;

        // Diagnostics: the per-minute telemetry line, the batcher census, and the camera
        // census. Off by default so a normal session writes nothing but one startup line.
        internal static ConfigEntry<bool> Diagnostics;

        internal static ConfigEntry<float> PinShadowDistance;

        // 0.1.7: the batched-vegetation system keeps its OWN shadow range on each
        // CRBDrawBatch asset. It is not the engine's QualitySettings.shadowDistance, so
        // pinning that changed nothing. Default 1/0/false = inert.
        internal static ConfigEntry<float> ShadowDrawDistanceScale;
        internal static ConfigEntry<float> MinShadowExtendDistance;
        internal static ConfigEntry<float> AutoMarkSeconds;
        internal static ConfigEntry<bool> ForceLowLodShadows;

        // Master switch. Every patch is gated on it and every value we touch is restored from
        // a captured original, so flipping it in place is a clean A/B: same camera, same spot,
        // fix on vs fix off, no reload between shots.
        public static bool Active = true;

        internal static void SetActive(bool on, string why)
        {
            if (Active == on) return;
            Active = on;
            if (!on) CullingDriver.Restore();
            Logger?.LogInfo($"A/B: fixes {(on ? "ON" : "OFF")} ({why}) frame={Time.frameCount} t={Time.realtimeSinceStartup:F1}s. Batchers revert on their next cull pass.");
        }

        public override void Load()
        {
            Logger = Log;

            RestoreShadows = Config.Bind("Fixes", "RestoreShadows", true,
                "Keep shadow casting enabled on renderers beyond the game's full-quality distance band. " +
                "Fixes large ground/canopy shadows snapping in and out while you move.");

            InactiveKeepsShadows = Config.Bind("Fixes", "InactiveKeepsShadows", true,
                "Keep a renderer's shadow casting when the culler marks it INACTIVE (camera pans away). " +
                "Visibility culling is untouched - only the shadow mode is restored. " +
                "Fixes a shadow vanishing while its caster is off screen but the shadow still lands in view.");

            InactiveShadowRadius = Config.Bind("Tuning", "InactiveShadowRadius", 120f,
                "Only restore shadow casting for INACTIVE renderers within this many metres of the camera. " +
                "Keeps the cost bounded: a caster further out than this is not landing a shadow you can see.");

            BindCullingToCamera = Config.Bind("Fixes", "BindCullingToCamera", true,
                "Re-point the culling viewpoint at the active camera each frame. " +
                "Fixes empty world / missing forest when a freecam looks somewhere the player is not facing.");

            RetargetTurboBatchShadows = Config.Bind("Fixes", "RetargetTurboBatchShadows", true,
                "Build the batched-vegetation shadow cull from the camera that is actually rendering. " +
                "Fixes single tree/rock shadows blinking out of the ground while a freecam orbits.");

            StartEnabled = Config.Bind("Fixes", "StartEnabled", true,
                "Start with the fix switched on. Set false to launch the untouched game - that is the " +
                "A/B the screenshots are taken with. Changing it takes effect on the next launch.");

            // ---- Tuning: defaults are correct for most machines. Change these only to debug. ----

            MinShadowExtendDistance = Config.Bind("Tuning", "MinShadowExtendDistance", DefaultShadowExtend,
                $"THE FIX: {DefaultShadowExtend:F0}. The batcher builds its shadow-caster list from the camera's " +
                "view frustum plus this many metres of extension, so any caster that leaves the frame loses " +
                "its shadow - seen as shadows popping in and out while the camera ROTATES in place. The game's " +
                "own values are only 2-30 m, far too short. 0 = auto (same as the default). " +
                "Raise only if popping survives at the default; lower it if the shadow cost is too high.");

            ShadowDrawDistanceScale = Config.Bind("Tuning", "ShadowDrawDistanceScale", 1f,
                "Multiplier on the batched-vegetation system's own per-asset shadowDrawDistance, which is " +
                "separate from QualitySettings.shadowDistance. 1 = leave the game's value alone. " +
                "Try 2 or 3 if shadows still drop out at distance: the caster was outside the batcher's range.");

            AutoMarkSeconds = Config.Bind("Diagnostics", "AutoMarkSeconds", 60f,
                "Write a compact state snapshot (camera, sun angle, shadow distance, cascade count, cull " +
                "counters) every N seconds so a shadow defect is bracketed in the log with nobody having " +
                "to press anything. 0 = off. Costs one short log line per interval.");

            ForceLowLodShadows = Config.Bind("Tuning", "ForceLowLodShadows", false,
                "Force the low-LOD meshes of batched trees to keep casting shadows. LOD level is picked by " +
                "screen size, so if the low LOD has no shadow you get popping that tracks camera angle and distance.");

            ForceAllShadowInstances = Config.Bind("Tuning", "ForceAllShadowInstances", false,
                "Last resort: flag every batched instance as a shadow caster, bypassing the game's shadow " +
                "instance cull entirely. Heavy in dense forest - only use to confirm the cause.");

            CullCameraName = Config.Bind("Tuning", "CullCameraName", "",
                "Pin the cull camera to one camera by (partial) name, e.g. 'FlyCam' catches 'FlyCam(Clone)'. " +
                "Empty = auto-pick the highest-depth screen camera, which is right for the vanilla game. " +
                "Set this only if a third-party camera mod renders from a camera the heuristic misses. " +
                "Turn on Diagnostics.Enabled to log the names of every active camera.");

            PinShadowDistance = Config.Bind("Tuning", "PinShadowDistance", 0f,
                "0 = off. Anything else pins QualitySettings.shadowDistance to that value every frame. " +
                "Diagnostic: use it to test whether the game is shrinking the shadow range dynamically.");

            ConfigDawnElevation = Config.Bind("Diagnostics", "DawnRigElevation", 12f,
                "Sun elevation in degrees used by the dawn rig ([Diagnostics] DawnRig). Low sun = long shadows, which is the " +
                "condition the shadow defect appears in, so the rig reproduces it on demand instead of " +
                "waiting for in-game morning. 0-25 is the useful range; 12 matches first light.");

            // ---- Diagnostics: off by default. ----

            Diagnostics = Config.Bind("Diagnostics", "Enabled", false,
                "Write a telemetry line once a minute (fps, worst frame, downgrades blocked, batcher counts, " +
                "shadow range) plus a census of batchers and cameras as they appear. " +
                "Only turn this on when reporting a problem - it is chatty by design.");

            ConfigDawnRig = Config.Bind("Diagnostics", "DawnRig", false,
                "Pin the sun at DawnRigElevation every frame. The shadow defect only shows with a low " +
                "sun, so this reproduces the geometry on demand instead of waiting for in-game dawn. " +
                "A screenshot/A-B aid; leave off for normal play.");



            // Install one patch class at a time rather than PatchAll(). A game update that
            // renames or removes a single method would otherwise throw out of Load() and take
            // the whole plugin down — including the patches that still work. Degrade instead.
            Active = StartEnabled.Value;
            DawnRig = ConfigDawnRig.Value;
            Logger.LogInfo("This mod reads no input and claims no keys. To launch with the fix off, set "
                + "[Fixes] StartEnabled = false in the config and restart.");
            if (!Active) Logger.LogInfo("StartEnabled=false: launching with the fix OFF.");

            var harmony = new Harmony(Guid);
            int applied = InstallPatches(harmony);

            // Patched by hand rather than by attribute: a miss on a private game method must
            // not abort the patches that already installed.
            PatchTurboBatch(harmony, typeof(TurboBatchShadowPatch), "PrepareCullingWork", nameof(TurboBatchShadowPatch.Prefix));
            PatchTurboBatch(harmony, typeof(TurboBatchFramePatch), "OnBeginFrameRendering", nameof(TurboBatchFramePatch.Prefix));

            // Registering the injected type twice (plugin reload, second instance) throws.
            // That must not abort Load() after the patches are already installed.
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<CullingDriver>();
            }
            catch (System.Exception e)
            {
                Logger.LogWarning("CullingDriver injection skipped (already registered?): " + e.Message);
            }

            var go = new GameObject("AskaCullingFix");
            go.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(go);
            go.AddComponent<CullingDriver>();

            Log.LogInfo($"AskaCullingFix {Version} loaded. " +
                        $"Fixes: restore_shadows={RestoreShadows.Value} inactive_keeps_shadows={InactiveKeepsShadows.Value} " +
                        $"inactive_radius={InactiveShadowRadius.Value:F0}m bind_cull_to_camera={BindCullingToCamera.Value} " +
                        $"retarget_batch_shadows={RetargetTurboBatchShadows.Value}. " +
                        $"Shadow extend={MinShadowExtendDistance.Value:F0}m scale={ShadowDrawDistanceScale.Value:F1} " +
                        $"force_low_lod={ForceLowLodShadows.Value} force_all_instances={ForceAllShadowInstances.Value} " +
                        $"cull_camera={(string.IsNullOrWhiteSpace(CullCameraName.Value) ? "<auto>" : CullCameraName.Value)}. " +
                        $"Diagnostics={(Diagnostics.Value ? "on (per-minute telemetry)" : "off")} " +
                        $"patches={applied}.");
        }

        // Install every [HarmonyPatch] class in this assembly, one at a time, so a single
        // target that has moved in a game update costs that one patch instead of all of them.
        static int InstallPatches(Harmony harmony)
        {
            System.Type[] types;
            try { types = typeof(CullingFixPlugin).Assembly.GetTypes(); }
            catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types; }

            int ok = 0, missed = 0;
            foreach (var type in types)
            {
                if (type == null) continue;
                if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (System.Exception e)
                {
                    missed++;
                    Logger.LogWarning($"patch class {type.Name} not applied on this build: {e.Message}");
                }
            }

            if (missed > 0)
                Logger.LogWarning($"{missed} patch class(es) did not apply — the game build has probably " +
                                  "moved. The patches listed above are still active.");

            return ok;
        }

        static void PatchTurboBatch(Harmony harmony, System.Type patchType, string targetName, string prefixName)
        {
            try
            {
                var target = AccessTools.Method(typeof(TurboBatchRenderer), targetName);
                if (target == null)
                {
                    Logger.LogWarning($"TurboBatchRenderer.{targetName} not found on this build — not patched.");
                    return;
                }

                harmony.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(patchType, prefixName)));
                Logger.LogInfo($"TurboBatch patch installed: {targetName}.");
            }
            catch (System.Exception e)
            {
                Logger.LogWarning($"TurboBatch patch failed for {targetName}: {e.Message}");
            }
        }

        // The game downgrades shadow casting through exactly one method. Skipping it
        // leaves each renderer on its default (full) shadow mode.
        [HarmonyPatch(typeof(RendererCullPropertyCastShadows), nameof(RendererCullPropertyCastShadows.ApplyLowQuality))]
        internal static class ShadowDowngradePatch
        {
            // Diagnostics: how many renderer downgrades this fix has swallowed. A
            // stagnant counter in dense forest means ApplyLowQuality is not the call
            // that is demoting shadows on this build, and the patch is a no-op.
            internal static long Blocked;

            [HarmonyPrefix]
            static bool Prefix()
            {
                if (Active && RestoreShadows.Value)
                {
                    Blocked++;
                    return false;
                }
                return true;
            }
        }

        // ApplyLowQuality is only ONE of the cull states. A renderer the camera pans away from
        // can be pushed to INACTIVE instead, which kills its shadow without ever calling the
        // method above - that loss is invisible to the block. This counts every INACTIVE
        // transition and names the renderer, so the object losing its shadow is identified
        // rather than inferred, and restores just the shadow mode when the fix is armed.
        [HarmonyPatch(typeof(RendererCullPropertyCastShadows), nameof(RendererCullPropertyCastShadows.ApplyInactive))]
        internal static class InactiveShadowPatch
        {
            internal static long Calls;
            internal static long Restored;
            internal static long Changed;
            static long _logged;
            const long LogCap = 250;

            static void Prefix(Renderer renderer, ref ShadowCastingMode __state)
            {
                if (renderer != null) __state = renderer.shadowCastingMode;
            }

            static void Postfix(Renderer renderer, ShadowCastingMode __state)
            {
                if (renderer == null) return;
                Calls++;
                bool changed = renderer.shadowCastingMode != __state;
                if (changed) Changed++;
                if (Active && InactiveKeepsShadows.Value && renderer.enabled && __state != ShadowCastingMode.Off)
                {
                    if (renderer.shadowCastingMode != __state && InRange(renderer))
                    {
                        renderer.shadowCastingMode = __state;
                        Restored++;
                    }
                }
                if (_logged < LogCap && (changed || Calls <= 20))
                {
                    _logged++;
                    Logger?.LogInfo(
                        $"cullstate INACTIVE renderer='{renderer.name}' enabled={renderer.enabled} " +
                        $"was={__state} now={renderer.shadowCastingMode} changed={changed} frame={Time.frameCount}");
                }
            }

            // Bounds are unreliable on a renderer the culler has just disabled, so gate on the
            // transform position instead - always valid and cheap.
            static bool InRange(Renderer renderer)
            {
                try
                {
                    var cam = CullingDriver.CameraTransform;
                    if (cam == null) return true;
                    float r = InactiveShadowRadius.Value;
                    if (r <= 0f) return true;
                    return (renderer.transform.position - cam.position).sqrMagnitude <= r * r;
                }
                catch { return true; }
            }
        }

        // Every caller that changes the culling viewpoint — the reference tracker,
        // respawn, streaming — goes through WorldManager. Substituting here catches
        // them all without needing to know which one moved.
        [HarmonyPatch(typeof(WorldManager), nameof(WorldManager.SetCullingReference))]
        internal static class CullingReferencePatch
        {
            internal static bool Bypass;

            [HarmonyPrefix]
            static void Prefix(ref Transform transform)
            {
                if (Bypass || !Active || !BindCullingToCamera.Value) return;
                if (CullingDriver.CameraTransform != null) transform = CullingDriver.CameraTransform;
            }
        }

        [HarmonyPatch(typeof(WorldManager), nameof(WorldManager.SetCullingCamera))]
        internal static class CullingCameraPatch
        {
            [HarmonyPrefix]
            static void Prefix(ref Camera camera)
            {
                if (CullingReferencePatch.Bypass || !Active || !BindCullingToCamera.Value) return;
                if (CullingDriver.CullCamera != null) camera = CullingDriver.CullCamera;
            }
        }

        // ASKA draws trees, grass and resources through TurboBatchRenderer: a GPU-indirect
        // batcher that rebuilds its draw *and shadow* instance lists from one
        // (directional light, camera) pair.
        //
        // The retarget exists for cameras the game does not hand the batcher — a detached
        // freecam or photo-mode camera. In the vanilla game the camera passed in is already
        // the one CullingDriver picks, so the swap is a no-op that costs one reference compare.
        internal static class TurboBatchShadowPatch
        {
            internal static long Calls;
            internal static long Retargeted;
            internal static long NoCullCamera;

            internal static readonly System.Collections.Generic.HashSet<int> Renderers = new System.Collections.Generic.HashSet<int>();

            // Live batch references, kept so the F7 mark can report real per-batch state at the
            // exact moment a shadow misbehaves instead of inferring it from counters afterwards.
            internal static readonly System.Collections.Generic.List<TurboBatchRenderer> Live = new System.Collections.Generic.List<TurboBatchRenderer>();
            internal static readonly System.Collections.Generic.HashSet<int> Assets = new System.Collections.Generic.HashSet<int>();
            static int _censusCalls;
            internal static long Tuned;
            internal static long Reverted;

            // Values the game had *before* the first write, plus the value we last wrote.
            // The master switch can be flipped mid-session because of these: on the way back
            // every batcher is handed its own original numbers again, with no world reload.
            // A float entry is dropped on revert when the live value is no longer the one we
            // wrote - the game changed it since, so it owns it now and we stay out of the way.
            static readonly System.Collections.Generic.Dictionary<int, float> OrigExtend = new System.Collections.Generic.Dictionary<int, float>();
            static readonly System.Collections.Generic.Dictionary<int, float> OrigDraw = new System.Collections.Generic.Dictionary<int, float>();
            static readonly System.Collections.Generic.Dictionary<int, float> WroteExtend = new System.Collections.Generic.Dictionary<int, float>();
            static readonly System.Collections.Generic.Dictionary<int, float> WroteDraw = new System.Collections.Generic.Dictionary<int, float>();
            static readonly System.Collections.Generic.Dictionary<int, bool> OrigLowLod = new System.Collections.Generic.Dictionary<int, bool>();
            static readonly System.Collections.Generic.Dictionary<int, bool> OrigForceAll = new System.Collections.Generic.Dictionary<int, bool>();

            // Learn the numbers the game actually set instead of assuming them. Stops after
            // 4000 calls — every batcher has run by then — so the hot path pays for nothing
            // beyond a counter compare in a normal session.
            static void Census(TurboBatchRenderer inst, int iid)
            {
                if (Live.Count < 24 && !Live.Contains(inst)) Live.Add(inst);

                // Tuning must run for every asset, including ones streamed in late, so the
                // call cap applies to the LOGGING only. A normal session with diagnostics off
                // pays nothing beyond two dictionary lookups.
                bool verbose = CullingFixPlugin.Diagnostics.Value && _censusCalls < 4000;
                if (verbose) _censusCalls++;

                try
                {
                    bool newRenderer = Renderers.Add(iid);
                    var batch = inst.drawBatch;
                    if (batch == null)
                    {
                        if (verbose && newRenderer) CullingFixPlugin.Logger?.LogInfo($"batcher {iid}: drawBatch is null.");
                        return;
                    }

                    int aid = batch.GetInstanceID();
                    bool newAsset = Assets.Add(aid);
                    if (verbose && newRenderer)
                    {
                        CullingFixPlugin.Logger?.LogInfo(
                            $"batcher {iid}: asset='{batch.name}' hasLowLODShadows={inst.hasLowLODShadows}");
                    }
                    if (verbose && newAsset)
                    {
                        CullingFixPlugin.Logger?.LogInfo(
                            $"batched-shadow asset '{batch.name}' [{batch.GetInstanceID()}] " +
                            $"shadowDrawDistance={batch.shadowDrawDistance:F0} " +
                            $"shadowExtendDistance={batch.shadowExtendDistance:F0} " +
                            $"castShadows={batch.castShadows} lodDistances={batch.lodDistances} " +
                            $"maxInstances={batch.maxInstanceCount}");
                    }

                    // Per-asset knobs. Recomputed from the captured originals on every call
                    // instead of being multiplied in once, so the master switch is a true A/B:
                    // same camera, same frame, fix on vs fix off. A write only happens when the
                    // value actually differs, so a steady frame costs two compares and nothing else.
                    if (!OrigExtend.ContainsKey(aid))
                    {
                        OrigExtend[aid] = batch.shadowExtendDistance;
                        OrigDraw[aid] = batch.shadowDrawDistance;
                    }

                    // Gated on Active only: the extend write is either installed this session
                    // ([Fixes] StartEnabled) or it is not. The per-frame kill switch this used to
                    // honour went away with the hotkeys.
                    if (Active)
                    {
                        float minExtend = CullingFixPlugin.MinShadowExtendDistance.Value;
                        if (minExtend <= 0f) minExtend = CullingFixPlugin.DefaultShadowExtend;   // 0 = auto

                        float wantExtend = Mathf.Max(OrigExtend[aid], minExtend);
                        if (Mathf.Abs(batch.shadowExtendDistance - wantExtend) > 0.01f)
                        {
                            batch.shadowExtendDistance = wantExtend;
                            WroteExtend[aid] = wantExtend;
                            Tuned++;
                        }

                        float scale = CullingFixPlugin.ShadowDrawDistanceScale.Value;
                        if (scale > 0.0001f && Mathf.Abs(scale - 1f) > 0.001f)
                        {
                            float wantDraw = OrigDraw[aid] * scale;
                            if (Mathf.Abs(batch.shadowDrawDistance - wantDraw) > 0.01f)
                            {
                                batch.shadowDrawDistance = wantDraw;
                                WroteDraw[aid] = wantDraw;
                                Tuned++;
                            }
                        }
                    }
                    else
                    {
                        if (WroteExtend.TryGetValue(aid, out float wroteExtend) &&
                            Mathf.Abs(batch.shadowExtendDistance - wroteExtend) <= 0.01f)
                        {
                            batch.shadowExtendDistance = OrigExtend[aid];
                            Reverted++;
                        }
                        WroteExtend.Remove(aid);

                        if (WroteDraw.TryGetValue(aid, out float wroteDraw) &&
                            Mathf.Abs(batch.shadowDrawDistance - wroteDraw) <= 0.01f)
                        {
                            batch.shadowDrawDistance = OrigDraw[aid];
                            Reverted++;
                        }
                        WroteDraw.Remove(aid);
                    }

                    // Renderer flags follow the same rule: capture before the first write, then
                    // recompute the wanted value from the original on every call.
                    if (!OrigLowLod.ContainsKey(iid)) OrigLowLod[iid] = inst.hasLowLODShadows;
                    bool wantLowLod = (Active && CullingFixPlugin.ForceLowLodShadows.Value) || OrigLowLod[iid];
                    if (inst.hasLowLODShadows != wantLowLod)
                    {
                        inst.hasLowLODShadows = wantLowLod;
                        Tuned++;
                    }
                }
                catch (System.Exception e)
                {
                    CullingFixPlugin.Logger?.LogWarning("batch census failed: " + e.Message);
                }
            }

            [HarmonyPrefix]
            internal static void Prefix(TurboBatchRenderer __instance, ref Camera mainCam)
            {
                Calls++;
                int iid = __instance.GetInstanceID();
                Census(__instance, iid);

                // Force-all is reversible too, so an A/B shows the real difference instead of
                // leaving every instance flagged for the rest of the session once it was on.
                if (!OrigForceAll.ContainsKey(iid))
                {
                    try { OrigForceAll[iid] = __instance.debugMakeShadowInstancesVisible; } catch { /* build moved */ }
                }
                bool wantForceAll = (Active && ForceAllShadowInstances.Value) ||
                                    (OrigForceAll.TryGetValue(iid, out bool origForceAll) && origForceAll);
                try
                {
                    if (__instance.debugMakeShadowInstancesVisible != wantForceAll)
                        __instance.debugMakeShadowInstancesVisible = wantForceAll;
                }
                catch { /* build moved */ }

                if (!Active) return;

                if (!RetargetTurboBatchShadows.Value) return;

                var cam = CullingDriver.CullCamera;
                if (cam == null) { NoCullCamera++; return; }
                if (ReferenceEquals(cam, mainCam)) return;
                mainCam = cam;
                Retargeted++;
            }
        }

        // Diagnostic only: does this build actually drive the batcher from
        // OnBeginFrameRendering? Counts calls so one in-game minute tells us which
        // method is live, instead of us guessing from metadata.
        internal static class TurboBatchFramePatch
        {
            internal static long Calls;
            internal static bool LoggedCensus;

            [HarmonyPrefix]
            internal static void Prefix(TurboBatchRenderer __instance)
            {
                Calls++;
                CullingFixPlugin.ApplyDawnRig();
                if (LoggedCensus || !CullingFixPlugin.Diagnostics.Value) return;
                LoggedCensus = true;
                CullingDriver.LogCameraCensus("first TurboBatch frame");
            }
        }
    }

    // Must be public: ClassInjector injects this type into the IL2CPP domain.
    public class CullingDriver : MonoBehaviour
    {
        internal static Transform CameraTransform;
        internal static Camera CullCamera;

        static WorldManager _wm;
        static Camera _originalCamera;
        static Transform _originalReference;
        static Camera _lastSet;
        static bool _lookupTried;
        static float _nextProbe;

        // The static flag alone proves nothing: writing a static through the interop can land in a
        // managed mirror and never reach the native side. This instead flips castShadows on the
        // live batch objects every frame, so if batched vegetation still casts, the write is real.
        static bool _killBatchShadows;
        static bool _restoreRefused;

        static void ToggleBatchShadows()
        {
            // Restoring casting is not symmetric with removing it. Turning shadows off lets the batch
            // reallocate its indirect args for the no-shadow submesh set; nothing ever grows that
            // allocation back, so re-enabling leaves a draw command past the end of the args buffer.
            // Measured: 253 s of forced-off produced zero errors, and the single OFF->ON toggle
            // produced 20,807 `RenderMeshIndirect ... offset reads out of bound (offset=0x78)` errors
            // that never cleared. One way only — reload the scene to get shadows back.
            if (_killBatchShadows && !_restoreRefused)
            {
                _restoreRefused = true;
                CullingFixPlugin.Logger?.LogWarning(
                    "OWNERSHIP re-enable REFUSED: batch indirect args do not regrow after shadows are " +
                    "removed (RenderMeshIndirect out-of-bounds at offset 0x78). Reload the save to " +
                    "restore shadow casting. Staying OFF for the rest of this session.");
                Mark("ownership-restore-refused", false);
                return;
            }
            _killBatchShadows = !_killBatchShadows;
            int n = 0;
            foreach (var b in CullingFixPlugin.TurboBatchShadowPatch.Live)
            {
                var db = b.drawBatch;
                if (db == null) continue;
                db.castShadows = !_killBatchShadows;
                n++;
            }
            CullingFixPlugin.Logger?.LogInfo(
                $"OWNERSHIP batch_cast_shadows={(_killBatchShadows ? "OFF" : "ON")} applied_to={n} " +
                $"batches frame={Time.frameCount} t={Time.realtimeSinceStartup:F1}s");
            Mark("after-ownership-toggle");
        }

        // While the flag is forced off the game rewrites castShadows every frame, so a one-shot write
        // reverts immediately. Re-asserting every frame is therefore required — and measured harmless:
        // 253 s of 60 Hz writes produced zero errors. Rate-limited to 2 Hz anyway so the diagnostic
        // never becomes the loudest thing in the log.
        static float _nextEnforce;

        static void EnforceBatchShadows()
        {
            if (!_killBatchShadows) return;
            var now = Time.realtimeSinceStartup;
            if (now < _nextEnforce) return;
            _nextEnforce = now + 0.5f;
            foreach (var b in CullingFixPlugin.TurboBatchShadowPatch.Live)
            {
                var db = b.drawBatch;
                if (db != null) db.castShadows = false;
            }
        }

        // Which batch asset owns the thing under the crosshair. A harvestable object has a collider
        // but no Renderer, so its mesh and its shadow come from a batch asset with a matching name;
        // naming that asset is what turns "the shadow is wrong" into "this batch is configured wrong".
        static void ProbeBatches(string root)
        {
            if (string.IsNullOrEmpty(root)) return;
            int hits = 0;
            try
            {
                foreach (var b in CullingFixPlugin.TurboBatchShadowPatch.Live)
                {
                    if (b == null || string.IsNullOrEmpty(b.name)) continue;
                    if (b.name.IndexOf(root, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits++;
                    CullingFixPlugin.Logger?.LogInfo("PROBE batch " + Describe(b));
                    if (hits >= 6) break;
                }
            }
            catch (System.Exception e)
            {
                CullingFixPlugin.Logger?.LogInfo($"PROBE batch lookup failed: {e.GetType().Name}: {e.Message}");
                return;
            }
            if (hits == 0)
                CullingFixPlugin.Logger?.LogInfo(
                    $"PROBE no live batch name contains '{root}' - its shadow is not drawn by a batch");
        }

        static string Path(Transform t)
        {
            if (t == null) return "<none>";
            var parts = new List<string>();
            for (int depth = 0; t != null && depth < 8; depth++, t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        static string DescribeRenderer(Renderer r)
        {
            try
            {
                var b = r.bounds;
                bool batched = false;
                var p = r.transform;
                for (int i = 0; i < 8 && p != null; i++, p = p.parent)
                    if (p.GetComponent<TurboBatchRenderer>() != null) { batched = true; break; }
                return $"'{r.name}' type={r.GetType().Name} enabled={r.enabled} " +
                       $"cast={r.shadowCastingMode} recv={r.receiveShadows} " +
                       $"extent={b.extents.magnitude:F1} batched={batched}";
            }
            catch (System.Exception e) { return $"ERR {e.GetType().Name}: {e.Message}"; }
        }

        // Shadow distance is 20 m with a single cascade on this rig. One directional cascade is
        // fitted to the camera frustum, so a caster that leaves the view can stop rendering into
        // the shadow map while its shadow still lands in view. Sweeping distance and cascades live
        // is the cheapest way to find out whether that geometry is what the player is seeing.
        static float _nextAutoMark;

        static bool _startupProbed;

        // The probe used to be a key you pressed while a shadow was missing. With the keys gone the
        // same dump runs once at start when Diagnostics.Enabled is on: shadow distance, sun settings
        // and every LOD group within 80 m. Set Diagnostics.Enabled, restart, read the log.
        static void StartupProbe()
        {
            if (_startupProbed) return;
            _startupProbed = true;
            if (!CullingFixPlugin.Diagnostics.Value) return;
            Probe("startup");
        }

        // Brackets the event without depending on the player noticing in time: a compact snapshot
        // every AutoMarkSeconds (no per-batch spam) so the log shows the state just before and
        // just after a shadow misbehaves.
        static void AutoMark()
        {
            float every = CullingFixPlugin.AutoMarkSeconds.Value;
            if (every <= 0f) return;
            float now = Time.realtimeSinceStartup;
            if (now < _nextAutoMark) return;
            _nextAutoMark = now + every;
            Mark("auto", false);
        }

        // Snapshot taken at the instant the player sees the defect - the only moment the state is
        // worth anything. Counters alone can't say which batch dropped its shadow; this names it.
        internal static void Mark(string why, bool batches = true)
        {
            var cam = CameraTransform;
            string camTxt = cam == null
                ? "cam=<none>"
                : $"cam=({cam.position.x:F1},{cam.position.y:F1},{cam.position.z:F1}) " +
                  $"rot=({cam.eulerAngles.x:F0},{cam.eulerAngles.y:F0},{cam.eulerAngles.z:F0})";
            var sun = Sun();
            string sunTxt = sun == null
                ? "sun=<none>"
                : $"sun='{sun.name}' sun_euler=({sun.transform.eulerAngles.x:F0},{sun.transform.eulerAngles.y:F0}) " +
                  $"sun_int={sun.intensity:F2} sun_shadows={sun.shadows}";
            CullingFixPlugin.Logger?.LogInfo(
                $"MARK[{why}] frame={Time.frameCount} t={Time.realtimeSinceStartup:F1}s {camTxt} {sunTxt} " +
                $"shadow_dist={QualitySettings.shadowDistance:F0} cascades={QualitySettings.shadowCascades} " +
                $"quality={QualitySettings.names[QualitySettings.GetQualityLevel()]} " +
                $"dawn_rig={(CullingFixPlugin.DawnRig ? $"ON@{CullingFixPlugin.ConfigDawnElevation.Value:F0}" : "off")} " +
                $"rig_writes={CullingFixPlugin.RigWrites} fix={(CullingFixPlugin.Active ? "on" : "OFF")} " +
                $"blocked_low={CullingFixPlugin.ShadowDowngradePatch.Blocked} " +
                $"inactive_calls={CullingFixPlugin.InactiveShadowPatch.Calls} " +
                $"inactive_changed={CullingFixPlugin.InactiveShadowPatch.Changed} " +
                $"skip_shadows={TurboBatchRenderer.SKIP_SHADOWS} " +
                $"batches={CullingFixPlugin.TurboBatchShadowPatch.Live.Count}");

            if (!batches) return;
            foreach (var b in CullingFixPlugin.TurboBatchShadowPatch.Live)
                CullingFixPlugin.Logger?.LogInfo("MARK  " + Describe(b));
        }

        // The private IL2CPP instance counters aren't reachable through the interop's FieldInfo,
        // so this reports only the members that read reliably. The batch-level numbers were never
        // the discriminator anyway - cast/lowLOD/draw/ext are what identify a misbehaving batch.
        static string Describe(TurboBatchRenderer b)
        {
            try
            {
                var db = b.drawBatch;
                return $"'{b.name}' lowLOD={b.hasLowLODShadows} " +
                       $"forceAll={b.debugMakeShadowInstancesVisible} cast={db?.castShadows} " +
                       $"draw={db?.shadowDrawDistance:F0} ext={db?.shadowExtendDistance:F0}";
            }
            catch (System.Exception e) { return $"'{b?.name}' ERR {e.GetType().Name}: {e.Message}"; }
        }

        // A shadow that disappears and reappears at the same spot across sessions points at the
        // sun, not at culling: same geometry, different light angle. RenderSettings.sun is the
        // light that actually drives shadow direction.
        static Light _sun;
        static float _sunProbeAt;

        static Light Sun()
        {
            // Re-probed on a timer instead of cached forever: ASKA swaps which directional light is
            // active between sun and moon, and a permanent cache reports the first one it ever saw.
            // That is how a mark can read "sun_int=413" at midday - it is the moon.
            float now = Time.realtimeSinceStartup;
            if (now < _sunProbeAt) return _sun;
            _sunProbeAt = now + 10f;
            try
            {
                var sun = RenderSettings.sun;
                if (sun == null)
                {
                    Light best = null;
                    foreach (var l in Object.FindObjectsOfType<Light>())
                    {
                        if (l == null || l.type != LightType.Directional) continue;
                        if (best == null || l.intensity > best.intensity) best = l;
                    }
                    sun = best;
                }
                _sun = sun;
            }
            catch { }
            return _sun;
        }

        void LateUpdate()
        {
            Report();

            StartupProbe();
            EnforceBatchShadows();
            AutoMark();
            ApplyShadowDistancePin();

            if (!CullingFixPlugin.Active || !CullingFixPlugin.BindCullingToCamera.Value)
            {
                Restore();
                return;
            }

            // WorldManager only exists inside a loaded world; re-probe periodically.
            if (_wm == null)
            {
                if (Time.unscaledTime < _nextProbe) return;
                _nextProbe = Time.unscaledTime + 1f;
                _wm = Object.FindFirstObjectByType<WorldManager>();
                if (_wm == null) return;
            }

            var cam = PickCamera();
            if (cam == null) return;

            CameraTransform = cam.transform;
            CullCamera = cam;

            if (cam != _lastSet)
            {
                if (_originalCamera == null && _lastSet == null && !_lookupTried)
                {
                    _lookupTried = true;
                    try
                    {
                        _originalCamera = _wm._cullingCamera;
                        _originalReference = _wm._cullingReferenceTransform;
                    }
                    catch (System.Exception e)
                    {
                        // Field names move between game builds. Remember the failure so a
                        // missing field can't throw out of LateUpdate on every frame.
                        CullingFixPlugin.Logger?.LogWarning("culling viewpoint fields not found: " + e.Message);
                    }
                }

                _lastSet = cam;
                LogCameraCensus("cull camera changed");
                _wm.SetCullingCamera(cam);   // prefix rewrites to the same value; harmless
            }

            // Keep the distance bands centred on the camera, not the player.
            _wm.SetCullingReference(cam.transform);
        }

        // Telemetry: one line a minute, so a live session can be judged on numbers
        // instead of impressions. Cheap on purpose — no logging from the hot prefix.
        static float _windowStart, _nextReport;
        static int _frames;
        static float _worstMs;
        static long _lastBlocked;
        static long _lastRetargeted;
        static float _sdMin = float.MaxValue;
        static float _sdMax;

        static void Report()
        {
            if (!CullingFixPlugin.Diagnostics.Value) return;

            float now = Time.unscaledTime;
            if (_windowStart <= 0f)
            {
                _windowStart = now;
                _nextReport = now + 60f;
            }

            _frames++;
            float ms = Time.unscaledDeltaTime * 1000f;
            if (ms > _worstMs) _worstMs = ms;

            // Shadow range is camera-relative: if the game shrinks it dynamically, a tree's
            // shadow drops out for some viewpoints and returns for others. Track the window's
            // min/max so that shows up as a number instead of a hunch.
            float sd = QualitySettings.shadowDistance;
            if (sd < _sdMin) _sdMin = sd;
            if (sd > _sdMax) _sdMax = sd;

            if (now < _nextReport) return;

            float span = now - _windowStart;
            long blocked = CullingFixPlugin.ShadowDowngradePatch.Blocked;
            long retargeted = CullingFixPlugin.TurboBatchShadowPatch.Retargeted;
            long prepareCalls = CullingFixPlugin.TurboBatchShadowPatch.Calls;
            long frameCalls = CullingFixPlugin.TurboBatchFramePatch.Calls;
            long noCam = CullingFixPlugin.TurboBatchShadowPatch.NoCullCamera;
            float fps = _frames / span;

            CullingFixPlugin.Logger?.LogInfo(
                $"telemetry {span:F0}s: fps_avg={fps:F0} worst_frame={_worstMs:F0}ms " +
                $"shadow_downgrades_blocked={blocked - _lastBlocked} (total {blocked}) " +
                $"inactive_calls={CullingFixPlugin.InactiveShadowPatch.Calls} " +
                $"inactive_changed={CullingFixPlugin.InactiveShadowPatch.Changed} " +
                $"inactive_restored={CullingFixPlugin.InactiveShadowPatch.Restored} " +
                $"batch_shadow_retargeted={retargeted - _lastRetargeted} (total {retargeted}) " +
                $"prepare_calls={prepareCalls} frame_calls={frameCalls} retarget_no_cam={noCam} " +
                $"batchers={CullingFixPlugin.TurboBatchShadowPatch.Renderers.Count} " +
                $"shadow_assets={CullingFixPlugin.TurboBatchShadowPatch.Assets.Count} " +
                $"tuned={CullingFixPlugin.TurboBatchShadowPatch.Tuned} reverted={CullingFixPlugin.TurboBatchShadowPatch.Reverted} " +
                $"fix={(CullingFixPlugin.Active ? "on" : "off")} " +
                $"shadow_dist={sd:F0} shadow_dist_min={_sdMin:F0} shadow_dist_max={_sdMax:F0} pin_fixes={CullingFixPlugin.PinFixes} " +
                $"cull_cam={(CullingDriver.CullCamera != null ? CullingDriver.CullCamera.name : "<none>")} " +
                $"cam_bind={(CullingFixPlugin.Active && CullingFixPlugin.BindCullingToCamera.Value ? "on" : "off")} " +
                $"batch_retarget={(CullingFixPlugin.Active && CullingFixPlugin.RetargetTurboBatchShadows.Value ? "on" : "off")}");

            _windowStart = now;
            _nextReport = now + 60f;
            _frames = 0;
            _worstMs = 0f;
            _sdMin = float.MaxValue;
            _sdMax = 0f;
            _lastBlocked = blocked;
            _lastRetargeted = retargeted;
        }

        // Probe the live shadow state. Deliberately dumps *values*, not pictures: two presses
        // (shadow gone / shadow back) at nearby angles is an A/B of the engine's own numbers,
        // which is the only thing that can tell QualitySettings/cascades from a LOD swap.
        static void Probe(string why)
        {
            var log = CullingFixPlugin.Logger;
            try
            {
                var head = new System.Text.StringBuilder();
                head.Append($"probe ({why}): shadow_distance={QualitySettings.shadowDistance:F1} ")
                    .Append($"cascades={QualitySettings.shadowCascades} res={QualitySettings.shadowResolution} ")
                    .Append($"projection={QualitySettings.shadowProjection} ");

                var sun = RenderSettings.sun;
                if (sun != null)
                {
                    head.Append($"sun={sun.name} shadows={sun.shadows} strength={sun.shadowStrength:F2} ")
                        .Append($"bias={sun.shadowBias:F3} normal_bias={sun.shadowNormalBias:F2} ")
                        .Append($"near_plane={sun.shadowNearPlane:F2} ");
                }
                else head.Append("sun=<none> ");

                var cam = PickCamera();
                if (cam != null)
                    head.Append($"cam={cam.name} near={cam.nearClipPlane:F2} far={cam.farClipPlane:F0} ");

                log?.LogInfo(head.ToString());
            }
            catch (System.Exception e)
            {
                log?.LogWarning("probe head failed: " + e.Message);
            }

            try
            {
                var cam = PickCamera();
                Vector3 origin = cam != null ? cam.transform.position : Vector3.zero;
                var groups = Object.FindObjectsOfType<LODGroup>();
                int near = 0, dump = 0, silent = 0;

                foreach (var g in groups)
                {
                    if (g == null) continue;
                    float d = Vector3.Distance(origin, g.transform.position);
                    if (d > 80f) continue;
                    near++;

                    // A group whose visible-at-distance levels cast no shadow is exactly the
                    // "tree drawn, shadow missing, comes back when you nudge" signature.
                    bool anySilent = false;
                    var line = new System.Text.StringBuilder();
                    try
                    {
                        var lods = g.GetLODs();
                        line.Append($"lod_group={g.name} d={d:F1} levels={lods.Length} size={g.size:F1} [");
                        for (int i = 0; i < lods.Length; i++)
                        {
                            var lod = lods[i];
                            var rs = lod.renderers;
                            bool casts = false;
                            int n = 0;
                            if (rs != null)
                                foreach (var r in rs)
                                {
                                    if (r == null) continue;
                                    n++;
                                    if (r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off) casts = true;
                                }
                            if (i > 0 && n > 0 && !casts) anySilent = true;
                            line.Append($"L{i}@{lod.screenRelativeTransitionHeight:F2}:{(n == 0 ? "empty" : (casts ? "casts" : "NO-SHADOW"))} ");
                        }
                        line.Append(']');
                    }
                    catch (System.Exception e)
                    {
                        line.Append("lod_read_failed=" + e.Message);
                    }

                    if (anySilent) silent++;
                    if (dump < 12 && (anySilent || d < 30f))
                    {
                        dump++;
                        log?.LogInfo("probe " + line);
                    }
                }

                log?.LogInfo($"probe summary: lod_groups_within_80m={near} with_shadowless_levels={silent} " +
                             $"quality={QualitySettings.GetQualityLevel()} vSync={QualitySettings.vSyncCount}");
            }
            catch (System.Exception e)
            {
                log?.LogWarning("probe lod census failed: " + e.Message);
            }
        }

        // On exit, hand the viewpoint back to whatever the game had.
        internal static void Restore()
        {
            if (_wm == null)
            {
                _lastSet = null;
                _originalCamera = null;
                _originalReference = null;
                _lookupTried = false;
                return;
            }

            if (_lastSet != null)
            {
                CullingFixPlugin.CullingReferencePatch.Bypass = true;
                try
                {
                    if (_originalCamera != null) _wm.SetCullingCamera(_originalCamera);
                    if (_originalReference != null) _wm.SetCullingReference(_originalReference);
                }
                catch { /* world unloading */ }
                finally { CullingFixPlugin.CullingReferencePatch.Bypass = false; }

                _lastSet = null;
            }

            CameraTransform = null;
            CullCamera = null;
            _originalCamera = null;
            _originalReference = null;

            // Re-read the private viewpoint fields on the next world, so a world change
            // (or a return to the main menu and back) still restores the right camera.
            _lookupTried = false;
        }

        internal static void LogCameraCensus(string why)
        {
            try
            {
                var cams = Camera.allCameras;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < cams.Length; i++)
                {
                    var c = cams[i];
                    if (c == null) continue;
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append($"{c.name}[{c.cameraType} d={c.depth} {(c.isActiveAndEnabled ? "on" : "off")}" +
                              $"{(c.targetTexture != null ? " rt" : "")} {c.transform.position}]");
                }
                var pick = PickCamera();
                CullingFixPlugin.Logger?.LogInfo(
                    $"camera census ({why}): picked={pick?.name ?? "<none>"} :: {sb}");
            }
            catch (System.Exception e)
            {
                CullingFixPlugin.Logger?.LogWarning("camera census failed: " + e.Message);
            }
        }

        static Camera PickCamera()
        {
            var cams = Camera.allCameras;

            // Explicit pin wins: a detached-cam mod can render from a camera the
            // depth heuristic would never choose. Substring match, so "FlyCam"
            // catches "FlyCam(Clone)".
            var want = CullingFixPlugin.CullCameraName?.Value;
            if (!string.IsNullOrWhiteSpace(want))
            {
                var needle = want.Trim();
                for (int i = 0; i < cams.Length; i++)
                {
                    var c = cams[i];
                    if (c == null || !c.isActiveAndEnabled) continue;
                    if (c.name == null || c.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    return c;
                }
            }

            // The rendering camera is the enabled one with the highest depth that
            // draws to the screen. Freecam mods typically move this camera itself.
            Camera best = null;
            for (int i = 0; i < cams.Length; i++)
            {
                var c = cams[i];
                if (c == null || !c.enabled || !c.isActiveAndEnabled) continue;
                if (c.targetTexture != null) continue;
                if (c.cameraType == CameraType.Preview || c.cameraType == CameraType.Reflection) continue;
                if (best == null || c.depth >= best.depth) best = c;
            }
            return best;
        }

        static void ApplyShadowDistancePin()
        {
            float want = CullingFixPlugin.PinShadowDistance?.Value ?? 0f;
            if (want <= 0f) return;
            if (Mathf.Approximately(QualitySettings.shadowDistance, want)) return;
            QualitySettings.shadowDistance = want;
            CullingFixPlugin.PinFixes++;
        }

    }
}