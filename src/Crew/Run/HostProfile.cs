using System.Collections.Generic;
using System.Text;
using Crew.Net;
using HarmonyLib;

namespace Crew.Run
{
    internal static class HostProfile
    {
        public const string LobbyKey = "crew_profile";
        private const int MaxLength = 7500;

        private static readonly HashSet<string> Flags = new HashSet<string>();
        private static readonly HashSet<string> Unlocks = new HashSet<string>();
        private static readonly HashSet<string> Upgrades = new HashSet<string>();
        private static readonly Dictionary<string, string> Codes = new Dictionary<string, string>();
        private static readonly Dictionary<ulong, string> MemberProfiles = new Dictionary<ulong, string>();
        private static readonly string[] CodeFlags = { "sinkcode", "chutecode", "diverfrequency", "diveramplitude" };
        private static bool won;
        private static bool unlockAll;
        private static int loadedRunId;
        // True while reading this PC's own progress, so the patches below don't answer for it
        internal static bool Capturing;
        private static string lastSent;
        private static float nextSendCheck;

        public static bool Active
        {
            get
            {
                NetSession net = NetSession.Instance;
                return !Capturing && loadedRunId != 0 && net != null && net.InLobby && net.CurrentRun.RunId == loadedRunId
                    && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Main-Menu";
            }
        }

        public static string Capture()
        {
            List<string> flags = new List<string>();
            List<string> unlocks = new List<string>();
            List<string> upgrades = new List<string>();
            List<string> wonModes = new List<string>();
            List<string> codes = new List<string>();
            Capturing = true;
            try
            {
                if (StatManager.saveData?.flags != null)
                {
                    foreach (StatManager.SaveData.SaveFlags f in StatManager.saveData.flags)
                    {
                        if (f == null || string.IsNullOrEmpty(f.name) || f.name.IndexOf('|') >= 0) continue;
                        if (System.Array.IndexOf(CodeFlags, f.name) >= 0)
                        {
                            if (!string.IsNullOrEmpty(f.data) && f.data.IndexOf('|') < 0 && f.data.IndexOf('\n') < 0) codes.Add(f.name + "=" + f.data);
                        }
                        else if (f.value) flags.Add(f.name);
                    }
                }
                Dictionary<string, ProgressionUnlock> dict = Traverse.Create(typeof(CL_ProgressionManager)).Field("progressionDict").GetValue<Dictionary<string, ProgressionUnlock>>();
                if (dict != null)
                {
                    foreach (KeyValuePair<string, ProgressionUnlock> kv in dict)
                    {
                        if (kv.Value != null && kv.Value.state) unlocks.Add(kv.Key);
                    }
                }
                if (StatManager.saveData?.facilities != null)
                {
                    foreach (StatManager.SaveData.Facility fac in StatManager.saveData.facilities)
                    {
                        if (fac?.upgrades == null) continue;
                        foreach (StatManager.SaveData.Facility.Upgrade up in fac.upgrades)
                        {
                            if (up != null && up.owned) upgrades.Add(fac.id + "/" + up.id);
                        }
                    }
                }
                if (StatManager.saveData?.gameModes != null)
                {
                    foreach (StatManager.SaveData.GameModeData gm in StatManager.saveData.gameModes)
                    {
                        if (gm?.stats == null || string.IsNullOrEmpty(gm.name) || gm.name.IndexOf('|') >= 0) continue;
                        if (StatManager.GetStatisticInt(gm.stats, "wins") > 0) wonModes.Add(gm.name);
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Reading progress failed: " + e.Message);
            }
            finally
            {
                Capturing = false;
            }
            bool all = SettingsManager.settings != null && SettingsManager.settings.unlockAll;

            StringBuilder sb = new StringBuilder();
            sb.Append("A:").Append(all ? '1' : '0').Append('\n');
            sb.Append("M:").Append(string.Join("|", wonModes)).Append('\n');
            sb.Append("D:").Append(string.Join("|", codes)).Append('\n');
            sb.Append("U:").Append(string.Join("|", unlocks)).Append('\n');
            sb.Append("G:").Append(string.Join("|", upgrades)).Append('\n');
            sb.Append("F:").Append(string.Join("|", flags));
            return sb.ToString();
        }

        public static string CaptureTeam(M_Gamemode mode)
        {
            string own = Capture();
            HashSet<string> flags = new HashSet<string>();
            HashSet<string> unlocks = new HashSet<string>();
            HashSet<string> upgrades = new HashSet<string>();
            HashSet<string> wonModes = new HashSet<string>();
            string codes = "";
            bool all = false;
            int teammates = 0;
            NetSession net = NetSession.Instance;
            List<string> texts = new List<string> { own };
            if (net != null)
            {
                foreach (Steamworks.SteamId id in net.MemberIds())
                {
                    if (id != NetSession.LocalId && MemberProfiles.TryGetValue(id.Value, out string theirs))
                    {
                        texts.Add(theirs);
                        teammates++;
                    }
                }
            }
            for (int i = 0; i < texts.Count; i++)
            {
                foreach (string line in texts[i].Split('\n'))
                {
                    if (line.Length < 2 || line[1] != ':') continue;
                    string body = line.Substring(2);
                    switch (line[0])
                    {
                        case 'A': if (i == 0) all = body == "1"; break;
                        case 'D': if (i == 0) codes = body; break;
                        case 'M': AddAll(wonModes, body); break;
                        case 'U': AddAll(unlocks, body); break;
                        case 'G': AddAll(upgrades, body); break;
                        case 'F': AddAll(flags, body); break;
                    }
                }
            }
            string modeName = null;
            try { modeName = mode != null ? mode.GetGamemodeName() : null; } catch { }
            bool hasWon = mode != null && ((modeName != null && wonModes.Contains(modeName)) || wonModes.Contains(mode.gamemodeName));
            if (!hasWon && mode != null)
            {
                Capturing = true;
                try { hasWon = mode.HasWonGamemode(); } catch { } finally { Capturing = false; }
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("W:").Append(hasWon ? '1' : '0').Append('\n');
            sb.Append("A:").Append(all ? '1' : '0').Append('\n');
            sb.Append("D:").Append(codes).Append('\n');
            sb.Append("U:").Append(string.Join("|", unlocks)).Append('\n');
            sb.Append("G:").Append(string.Join("|", upgrades)).Append('\n');
            sb.Append("F:").Append(string.Join("|", flags));
            string text = sb.ToString();
            Plugin.Log.LogInfo($"Team progress for this run: host + {teammates} teammate(s), {flags.Count} flags, {unlocks.Count} unlocks, {upgrades.Count} upgrades");
            if (text.Length > MaxLength)
            {
                Plugin.Log.LogWarning($"Team progress snapshot is {text.Length} chars; trimming flags to fit lobby data");
                text = text.Substring(0, MaxLength);
                int lastBar = text.LastIndexOf('|');
                if (lastBar > 0)
                {
                    text = text.Substring(0, lastBar);
                }
            }
            return text;
        }

        public static void Register(NetSession net)
        {
            net.On(PacketType.ProgressProfile, (origin, r) =>
            {
                string text = r.ReadString();
                if (!net.IsHost || text.Length > 60000) return;
                MemberProfiles[origin.Value] = text;
                Plugin.Log.LogInfo($"Got progress from {NetSession.NameOf(origin)} ({text.Length} chars)");
            });
        }

        public static void Tick()
        {
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby)
            {
                lastSent = null;
                if (MemberProfiles.Count > 0) MemberProfiles.Clear();
                return;
            }
            if (net.IsHost || UnityEngine.Time.unscaledTime < nextSendCheck) return;
            nextSendCheck = UnityEngine.Time.unscaledTime + 3f;
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Main-Menu" || StatManager.saveData == null) return;
            string text = Capture();
            string key = net.HostId.Value + "\n" + text;
            if (key == lastSent) return;
            lastSent = key;
            net.Send(PacketType.ProgressProfile, w => w.Write(text));
        }

        public static void Load(string text, int runId)
        {
            Flags.Clear();
            Unlocks.Clear();
            Upgrades.Clear();
            Codes.Clear();
            won = false;
            unlockAll = false;
            loadedRunId = 0;
            if (string.IsNullOrEmpty(text))
            {
                Plugin.Log.LogWarning("No host progress in lobby data; using your own save for this run");
                return;
            }
            foreach (string line in text.Split('\n'))
            {
                if (line.Length < 2 || line[1] != ':') continue;
                string body = line.Substring(2);
                switch (line[0])
                {
                    case 'W': won = body == "1"; break;
                    case 'A': unlockAll = body == "1"; break;
                    case 'U': AddAll(Unlocks, body); break;
                    case 'G': AddAll(Upgrades, body); break;
                    case 'F': AddAll(Flags, body); break;
                    case 'D':
                        foreach (string pair in body.Split('|'))
                        {
                            int eq = pair.IndexOf('=');
                            if (eq > 0) Codes[pair.Substring(0, eq)] = pair.Substring(eq + 1);
                        }
                        break;
                }
            }
            loadedRunId = runId;
            Plugin.Log.LogInfo($"Using the team's progress for this run: {Flags.Count} flags, {Unlocks.Count} unlocks, {Upgrades.Count} upgrades, beaten={won}");
        }

        public static void ApplyToRunFlags(CL_GameManager gMan)
        {
            if (!Active || gMan == null || gMan.sessionFlags == null) return;
            int turnedOn = 0, turnedOff = 0;
            HashSet<string> present = new HashSet<string>();
            foreach (CL_GameManager.SessionFlag f in gMan.sessionFlags)
            {
                if (f == null || string.IsNullOrEmpty(f.name)) continue;
                present.Add(f.name);
                if (System.Array.IndexOf(CodeFlags, f.name) >= 0) continue;
                bool want = Flags.Contains(f.name);
                if (f.state != want)
                {
                    f.state = want;
                    if (want) turnedOn++; else turnedOff++;
                }
            }
            foreach (string name in Flags)
            {
                if (present.Contains(name)) continue;
                CL_GameManager.SetGameFlag(name, true);
                turnedOn++;
            }
            foreach (KeyValuePair<string, string> code in Codes)
            {
                CL_GameManager.SetGameFlag(code.Key, true, code.Value);
            }
            Plugin.Log.LogInfo($"Run flags set from team progress: {turnedOn} turned on, {turnedOff} turned off, {Codes.Count} codes");
        }

        private static void AddAll(HashSet<string> set, string body)
        {
            foreach (string s in body.Split('|'))
            {
                if (s.Length > 0) set.Add(s);
            }
        }

        public static bool HasFlag(string name) => Flags.Contains(name);
        public static bool HasUnlock(string name) => Unlocks.Contains(name);
        public static bool OwnsUpgrade(string facility, string upgrade) => Upgrades.Contains(facility + "/" + upgrade);
        public static bool HasWon => won;
        public static bool UnlockAll => unlockAll;
    }

    [HarmonyPatch]
    internal static class HostProfilePatches
    {
        [HarmonyPatch(typeof(CL_GameManager), "SetupFlags")]
        [HarmonyPostfix]
        private static void SetupFlags(CL_GameManager __instance)
        {
            try { HostProfile.ApplyToRunFlags(__instance); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Applying team progress to run flags failed: " + e.Message); }
        }

        [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.HasActiveFlag))]
        [HarmonyPrefix]
        private static bool HasActiveFlag(string name, ref bool __result)
        {
            if (!HostProfile.Active || string.IsNullOrEmpty(name) || CL_GameManager.gMan == null)
            {
                return true;
            }
            System.Collections.IDictionary session = Traverse.Create(CL_GameManager.gMan).Field("sessionFlagDict").GetValue() as System.Collections.IDictionary;
            if (session != null && session.Contains(name))
            {
                return true;
            }
            __result = HostProfile.HasFlag(name);
            return false;
        }

        [HarmonyPatch(typeof(CL_ProgressionManager), nameof(CL_ProgressionManager.HasProgressionUnlock))]
        [HarmonyPrefix]
        private static bool HasProgressionUnlock(string unlockName, ref bool __result)
        {
            if (!HostProfile.Active) return true;
            __result = HostProfile.HasUnlock(unlockName);
            return false;
        }

        [HarmonyPatch(typeof(FacilityUpgrade), nameof(FacilityUpgrade.IsOwned))]
        [HarmonyPrefix]
        private static bool IsOwned(FacilityUpgrade __instance, string facilityID, ref bool __result)
        {
            if (!HostProfile.Active || CL_GameManager.IsIronKnuckle()) return true;
            __result = HostProfile.OwnsUpgrade(facilityID, __instance.id);
            return false;
        }

        [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.HasWonGamemode))]
        [HarmonyPrefix]
        private static bool HasWonGamemode(M_Gamemode __instance, ref bool __result)
        {
            if (!HostProfile.Active || CL_GameManager.gamemode == null || __instance.gamemodeName != CL_GameManager.gamemode.gamemodeName) return true;
            __result = HostProfile.HasWon;
            return false;
        }

        [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.HasBeatGamemode))]
        [HarmonyPrefix]
        private static bool HasBeatGamemode(M_Gamemode __instance, ref bool __result)
        {
            return HasWonGamemode(__instance, ref __result);
        }

        [HarmonyPatch(typeof(SpawnTable.SpawnSettings), nameof(SpawnTable.SpawnSettings.GetEffectiveSpawnChance))]
        [HarmonyPrefix]
        private static void SpawnChancePrefix(out bool __state)
        {
            __state = SettingsManager.settings != null && SettingsManager.settings.unlockAll;
            if (HostProfile.Active && SettingsManager.settings != null)
            {
                SettingsManager.settings.unlockAll = HostProfile.UnlockAll;
            }
        }

        [HarmonyPatch(typeof(SpawnTable.SpawnSettings), nameof(SpawnTable.SpawnSettings.GetEffectiveSpawnChance))]
        [HarmonyPostfix]
        private static void SpawnChancePostfix(bool __state)
        {
            if (SettingsManager.settings != null)
            {
                SettingsManager.settings.unlockAll = __state;
            }
        }
    }
}
