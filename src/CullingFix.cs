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
// MinShadowExtendDistance = 300. 0.1.9 and 0.1.10 change configuration, packaging and
// patch-install robustness, not what the patches do.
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
using SandSailorStudio.Culling;
using SSSGame;
using UnityEngine;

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
        public const string Version = "0.1.10";

        // Verified in game as the value that stops shadow popping. Also the fallback
        // used when MinShadowExtendDistance is left at 0 (= auto).
        internal const float DefaultShadowExtend = 300f;

        internal static ManualLogSource Logger;

        // How many times PinShadowDistance had to override the game's value (0 = not pinning).
        internal static long PinFixes;

        // Restore shadow casting on renderers the game downgrades at distance.
        internal static ConfigEntry<bool> RestoreShadows;

        // Point the culling system at the camera that is actually rendering.
        internal static ConfigEntry<bool> BindCullingToCamera;

        // Point the TurboBatch (vegetation) shadow cull at the rendering camera.
        internal static ConfigEntry<bool> RetargetTurboBatchShadows;

        // Nuclear option: make every batched instance a shadow caster.
        internal static ConfigEntry<bool> ForceAllShadowInstances;

        // Pin the cull camera to one by name. Empty = auto (highest-depth
        // screen camera). Set this when a third-party cam mod's camera is not
        // the one the heuristic picks — the census log names them all.
        internal static ConfigEntry<string> CullCameraName;

        // Diagnostics: the per-minute telemetry line, the batcher census, and the camera
        // census. Off by default so a normal session writes nothing but one startup line.
        internal static ConfigEntry<bool> Diagnostics;

        internal static ConfigEntry<string> ProbeHotkey;
        internal static ConfigEntry<float> PinShadowDistance;

        // 0.1.7: the batched-vegetation system keeps its OWN shadow range on each
        // CRBDrawBatch asset. It is not the engine's QualitySettings.shadowDistance, so
        // pinning that changed nothing. Default 1/0/false = inert.
        internal static ConfigEntry<float> ShadowDrawDistanceScale;
        internal static ConfigEntry<float> MinShadowExtendDistance;
        internal static ConfigEntry<bool> ForceLowLodShadows;

        // Optional hotkey (legacy Input only). Off by default: ASKA may run the
        // new Input System exclusively, where UnityEngine.Input throws.
        internal static ConfigEntry<bool> UseHotkey;
        internal static ConfigEntry<string> Hotkey;

        public static bool Active = true;

        public override void Load()
        {
            Logger = Log;

            RestoreShadows = Config.Bind("Fixes", "RestoreShadows", true,
                "Keep shadow casting enabled on renderers beyond the game's full-quality distance band. " +
                "Fixes large ground/canopy shadows snapping in and out while you move.");

            BindCullingToCamera = Config.Bind("Fixes", "BindCullingToCamera", true,
                "Re-point the culling viewpoint at the active camera each frame. " +
                "Fixes empty world / missing forest when a freecam looks somewhere the player is not facing.");

            RetargetTurboBatchShadows = Config.Bind("Fixes", "RetargetTurboBatchShadows", true,
                "Build the batched-vegetation shadow cull from the camera that is actually rendering. " +
                "Fixes single tree/rock shadows blinking out of the ground while a freecam orbits.");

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

            // ---- Diagnostics: off by default. ----

            Diagnostics = Config.Bind("Diagnostics", "Enabled", false,
                "Write a telemetry line once a minute (fps, worst frame, downgrades blocked, batcher counts, " +
                "shadow range) plus a census of batchers and cameras as they appear. " +
                "Only turn this on when reporting a problem - it is chatty by design.");

            ProbeHotkey = Config.Bind("Diagnostics", "ProbeHotkey", "",
                "Optional in-game key that dumps the live shadow state to the log: shadow distance, sun shadow " +
                "settings, and every LOD group within 80 m with each level's shadow-casting mode. " +
                "Empty = disabled (default), so this mod never claims a key you didn't ask it to. " +
                "Suggested: F10. Press it twice - once while a shadow is missing, once when it is back - " +
                "and the two lines show what changed. Works whether or not Diagnostics.Enabled is on.");

            UseHotkey = Config.Bind("Hotkey", "Enabled", false,
                "Enable the master on/off hotkey. Requires legacy UnityEngine.Input; " +
                "leave off if ASKA runs the new Input System only - the mod logs a warning and disables it.");

            Hotkey = Config.Bind("Hotkey", "Key", "F5",
                "Key that toggles the fix. See UnityEngine.KeyCode names.");

            // Install one patch class at a time rather than PatchAll(). A game update that
            // renames or removes a single method would otherwise throw out of Load() and take
            // the whole plugin down — including the patches that still work. Degrade instead.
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
                        $"Fixes: restore_shadows={RestoreShadows.Value} bind_cull_to_camera={BindCullingToCamera.Value} " +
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
            internal static readonly System.Collections.Generic.HashSet<int> Assets = new System.Collections.Generic.HashSet<int>();
            static int _censusCalls;
            internal static long Tuned;

            // Learn the numbers the game actually set instead of assuming them. Stops after
            // 4000 calls — every batcher has run by then — so the hot path pays for nothing
            // beyond a counter compare in a normal session.
            static void Census(TurboBatchRenderer inst)
            {
                // Tuning must run for every asset, including ones streamed in late, so the
                // call cap applies to the LOGGING only. A normal session with diagnostics off
                // pays nothing beyond two dictionary lookups.
                bool verbose = CullingFixPlugin.Diagnostics.Value && _censusCalls < 4000;
                if (verbose) _censusCalls++;

                try
                {
                    int iid = inst.GetInstanceID();
                    bool newRenderer = Renderers.Add(iid);
                    var batch = inst.drawBatch;
                    if (batch == null)
                    {
                        if (verbose && newRenderer) CullingFixPlugin.Logger?.LogInfo($"batcher {iid}: drawBatch is null.");
                        return;
                    }

                    bool newAsset = Assets.Add(batch.GetInstanceID());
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

                    // Per-asset knobs: applied once, or a shared asset would be scaled N times.
                    if (newAsset)
                    {
                        float scale = CullingFixPlugin.ShadowDrawDistanceScale.Value;
                        if (scale > 0.0001f && Mathf.Abs(scale - 1f) > 0.001f)
                        {
                            batch.shadowDrawDistance *= scale;
                            Tuned++;
                        }

                        float minExtend = CullingFixPlugin.MinShadowExtendDistance.Value;
                        if (minExtend <= 0f) minExtend = CullingFixPlugin.DefaultShadowExtend;   // 0 = auto
                        if (batch.shadowExtendDistance < minExtend)
                        {
                            batch.shadowExtendDistance = minExtend;
                            Tuned++;
                        }
                    }

                    if (newRenderer && CullingFixPlugin.ForceLowLodShadows.Value && !inst.hasLowLODShadows)
                    {
                        inst.hasLowLODShadows = true;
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
                Census(__instance);
                if (!Active) return;

                if (ForceAllShadowInstances.Value)
                {
                    try { __instance.debugMakeShadowInstancesVisible = true; } catch { /* build moved */ }
                }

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
        static bool _hotkeyBroken;
        static bool _probeBroken;
        static bool _lookupTried;
        static float _nextProbe;

        void LateUpdate()
        {
            Report();

            HandleHotkey();
            HandleProbeHotkey();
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
                $"batch_shadow_retargeted={retargeted - _lastRetargeted} (total {retargeted}) " +
                $"prepare_calls={prepareCalls} frame_calls={frameCalls} retarget_no_cam={noCam} " +
                $"batchers={CullingFixPlugin.TurboBatchShadowPatch.Renderers.Count} " +
                $"shadow_assets={CullingFixPlugin.TurboBatchShadowPatch.Assets.Count} " +
                $"tuned={CullingFixPlugin.TurboBatchShadowPatch.Tuned} " +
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
        static void Restore()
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

        // Only runs when the user has set a key: dump the shadow state so a "shadow gone"
        // moment becomes numbers. Independent of the master hotkey — probing must work even
        // when the fix is disabled.
        static void HandleProbeHotkey()
        {
            if (_probeBroken) return;
            try
            {
                var key = CullingFixPlugin.ProbeHotkey?.Value;
                if (string.IsNullOrWhiteSpace(key)) return;
                if (Input.GetKeyDown(key.Trim()))
                    Probe("hotkey " + key.Trim());
            }
            catch (System.Exception)
            {
                _probeBroken = true;
            }
        }

        static void ApplyShadowDistancePin()
        {
            float want = CullingFixPlugin.PinShadowDistance?.Value ?? 0f;
            if (want <= 0f) return;
            if (Mathf.Approximately(QualitySettings.shadowDistance, want)) return;
            QualitySettings.shadowDistance = want;
            CullingFixPlugin.PinFixes++;
        }

        static void HandleHotkey()
        {
            if (_hotkeyBroken || !CullingFixPlugin.UseHotkey.Value) return;
            try
            {
                if (Input.GetKeyDown(CullingFixPlugin.Hotkey.Value))
                {
                    CullingFixPlugin.Active = !CullingFixPlugin.Active;
                    if (!CullingFixPlugin.Active) Restore();
                }
            }
            catch (System.Exception)
            {
                // New Input System only — legacy Input is unavailable.
                _hotkeyBroken = true;
            }
        }
    }
}
