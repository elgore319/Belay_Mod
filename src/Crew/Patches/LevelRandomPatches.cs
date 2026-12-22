using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew.Patches
{
    // Seeds UnityEngine.Random during level loads so props and spawns match
    internal static class LevelRandomPatches
    {
        private static readonly ConditionalWeakTable<M_Level, LevelKey> Keys = new ConditionalWeakTable<M_Level, LevelKey>();
        private static readonly FieldInfo IdCounter = AccessTools.Field(typeof(WorldLoader), "idCounter");

        private class LevelKey
        {
            public int Id;
        }

        private static bool Active
        {
            get
            {
                NetSession net = NetSession.Instance;
                return net != null && net.InLobby && net.Seed != 0;
            }
        }

        public static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(M_Level), nameof(M_Level.OnSpawn)),
                prefix: new HarmonyMethod(typeof(LevelRandomPatches), nameof(OnSpawnPrefix)));

            try
            {
                MethodInfo build = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorldLoader), "GenerateLevels"));
                harmony.Patch(build, transpiler: new HarmonyMethod(typeof(LevelRandomPatches), nameof(FlipTranspiler)));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't sync level mirroring: " + e.Message);
            }

            harmony.Patch(AccessTools.Method(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.GenerateDiver)),
                prefix: new HarmonyMethod(typeof(LevelRandomPatches), nameof(ComponentPrefix)));

            harmony.Patch(AccessTools.Method(typeof(ENV_ArtifactDevice), "Start"),
                prefix: new HarmonyMethod(typeof(LevelRandomPatches), nameof(PersonalPrefix)));

            var componentPrefix = new HarmonyMethod(typeof(LevelRandomPatches), nameof(ComponentPrefix));
            int patched = 0;
            foreach (MethodInfo method in FindRandomSetupMethods())
            {
                try
                {
                    harmony.Patch(method, prefix: componentPrefix);
                    patched++;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Couldn't sync randomness in {method.DeclaringType?.Name}.{method.Name}: {e.Message}");
                }
            }
            Plugin.Log.LogInfo($"Level randomness synced for {patched} setup methods");
        }

        private static int LevelId(M_Level level)
        {
            if (Keys.TryGetValue(level, out LevelKey key))
            {
                return key.Id;
            }
            int id = BranchKeys.SpawningLevelKey()
                ?? (WorldLoader.instance != null && IdCounter != null ? (int)IdCounter.GetValue(WorldLoader.instance) - 1 : 0);
            Keys.Add(level, new LevelKey { Id = id });
            return id;
        }

        internal static int LevelIdOf(M_Level level) => LevelId(level);

        private static void OnSpawnPrefix(M_Level __instance)
        {
            if (!Active)
            {
                return;
            }
            int id = LevelId(__instance);
            int h = Hash(NetSession.Instance.Seed, id, "level:" + LevelName(__instance));
            UnityEngine.Random.InitState(h);
            FlipSeed = h;
        }

        private static int? FlipSeed;

        // The game decides whether a level is mirrored with its build rng right after the level spawns
        private static float FlipRoll(ref PcgRandom rng)
        {
            float own = rng.NextF();
            if (!Active || !FlipSeed.HasValue)
            {
                return own;
            }
            uint s = unchecked((uint)FlipSeed.Value * 2654435761u);
            FlipSeed = null;
            return (s >> 8) / 16777216f;
        }

        private static IEnumerable<CodeInstruction> FlipTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo next = AccessTools.Method(typeof(PcgRandom), nameof(PcgRandom.NextF));
            MethodInfo roll = AccessTools.Method(typeof(LevelRandomPatches), nameof(FlipRoll));
            int swapped = 0;
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.Calls(next))
                {
                    ins.opcode = System.Reflection.Emit.OpCodes.Call;
                    ins.operand = roll;
                    swapped++;
                }
                yield return ins;
            }
            Plugin.Log.LogInfo($"Level mirroring synced ({swapped} roll(s))");
        }

        private static void ComponentPrefix(Component __instance)
        {
            if (!Active || __instance == null)
            {
                return;
            }
            M_Level level = __instance.GetComponentInParent<M_Level>(true);
            if (level == null)
            {
                return;
            }
            string path = PathInLevel(__instance, level);
            UnityEngine.Random.InitState(Hash(NetSession.Instance.Seed, LevelId(level), path));
        }

        private static void PersonalPrefix(Component __instance)
        {
            if (!Active || __instance == null)
            {
                return;
            }
            M_Level level = __instance.GetComponentInParent<M_Level>(true);
            string path = level != null ? PathInLevel(__instance, level) : __instance.name;
            int levelId = level != null ? LevelId(level) : 0;
            UnityEngine.Random.InitState(Hash(NetSession.Instance.Seed, levelId, path + "|player:" + NetSession.LocalId.Value));
        }

        private static string LevelName(M_Level level)
        {
            return level.name.Replace("(Clone)", "");
        }

        private static string PathInLevel(Component component, M_Level level)
        {
            var sb = new StringBuilder(LevelName(level));
            var stack = new List<int>();
            for (Transform t = component.transform; t != null && t != level.transform; t = t.parent)
            {
                stack.Add(t.GetSiblingIndex());
            }
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                sb.Append('/').Append(stack[i]);
            }
            Component[] all = component.GetComponents(component.GetType());
            sb.Append(':').Append(component.GetType().Name).Append('#').Append(Array.IndexOf(all, component));
            return sb.ToString();
        }

        private static int Hash(int seed, int levelId, string text)
        {
            unchecked
            {
                uint h = 2166136261;
                void Mix(uint v)
                {
                    h ^= v;
                    h *= 16777619;
                }
                Mix((uint)seed);
                Mix((uint)levelId);
                foreach (char c in text)
                {
                    Mix(c);
                }
                return (int)h;
            }
        }

        private static readonly string[] SetupMethods = { "Awake", "Start", "OnEnable" };

        private static IEnumerable<MethodInfo> FindRandomSetupMethods()
        {
            Assembly game = typeof(M_Level).Assembly;
            Type[] types;
            try
            {
                types = game.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = Array.FindAll(e.Types, t => t != null);
            }

            var cache = new Dictionary<MethodBase, bool>();
            foreach (Type type in types)
            {
                if (type.ContainsGenericParameters || !typeof(MonoBehaviour).IsAssignableFrom(type))
                {
                    continue;
                }
                if (type == typeof(ENV_ArtifactDevice))
                {
                    continue;
                }
                if (typeof(ENT_Player).IsAssignableFrom(type) || type.Name.StartsWith("UI_") || type.Name.StartsWith("CL_") || type.Name.StartsWith("DEN_"))
                {
                    continue;
                }
                foreach (string name in SetupMethods)
                {
                    MethodInfo method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    if (method == null || method.ReturnType != typeof(void) || method.GetMethodBody() == null)
                    {
                        continue;
                    }
                    if (UsesRandom(method, game, cache, 3))
                    {
                        yield return method;
                    }
                }
            }
        }

        private static bool UsesRandom(MethodBase method, Assembly game, Dictionary<MethodBase, bool> cache, int depth)
        {
            if (cache.TryGetValue(method, out bool known))
            {
                return known;
            }
            cache[method] = false;
            bool uses = false;
            try
            {
                foreach (CodeInstruction ins in PatchProcessor.GetOriginalInstructions(method))
                {
                    if (!(ins.operand is MethodBase callee))
                    {
                        continue;
                    }
                    if (callee.DeclaringType == typeof(UnityEngine.Random))
                    {
                        uses = true;
                        break;
                    }
                    if (depth > 0 && callee.DeclaringType != null && callee.DeclaringType.Assembly == game
                        && !callee.IsAbstract && UsesRandom(callee, game, cache, depth - 1))
                    {
                        uses = true;
                        break;
                    }
                }
            }
            catch
            {
                uses = false;
            }
            cache[method] = uses;
            return uses;
        }
    }
}
