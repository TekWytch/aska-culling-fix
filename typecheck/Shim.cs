// Minimal BepInEx 6 (IL2CPP) + HarmonyX surface, ONLY so CullingFix.cs can be
// type-checked on a machine without BepInEx installed. Not shipped, not used at
// runtime. Signatures mirror the real APIs.
using System;
using System.Reflection;

namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class)]
    public class BepInPlugin : Attribute
    {
        public BepInPlugin(string guid, string name, string version) { }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public class BepInProcess : Attribute { public BepInProcess(string p) { } }
}

namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public void LogInfo(object d) { }
        public void LogError(object d) { }
    }
}

namespace BepInEx.Configuration
{
    public class ConfigDescription
    {
        public ConfigDescription(string d, object[] tags = null) { }
    }

    public class ConfigEntry<T>
    {
        public T Value { get; set; }
        public ConfigEntry<T> WithDescription(ConfigDescription d) { return this; }
    }

    public class ConfigFile
    {
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue,
                                      string description = null, params object[] tags)
            => new ConfigEntry<T> { Value = defaultValue };

        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue,
                                      ConfigDescription description, params object[] tags)
            => new ConfigEntry<T> { Value = defaultValue };
    }
}

namespace BepInEx.Unity.IL2CPP
{
    using BepInEx.Configuration;

    public abstract class BasePlugin
    {
        public ConfigFile Config { get; } = new ConfigFile();
        public BepInEx.Logging.ManualLogSource Log { get; } = new BepInEx.Logging.ManualLogSource();
        public abstract void Load();
    }

    public static class ClassInjector
    {
        public static void RegisterTypeInIl2Cpp<T>() { }
    }
}

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)]
    public class HarmonyPatch : Attribute
    {
        public HarmonyPatch(Type t, string method) { }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPrefix : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPostfix : Attribute { }

    public class Harmony
    {
        public Harmony(string id) { }
        public void PatchAll() { }
        public void PatchAll(Assembly asm) { }
    }

    public delegate ref F FieldRef<in T, F>(T instance);

    public static class AccessTools
    {
        public static FieldRef<T, F> FieldRefAccess<T, F>(string fieldName) => null;
    }
}
