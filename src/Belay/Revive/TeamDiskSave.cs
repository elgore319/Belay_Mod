using System;
using System.Collections.Generic;
using Belay.Net;
using Steamworks;
using UnityEngine;

namespace Belay.Revive
{
    /// <summary>
    /// In co-op a disk save belongs to the team. The game's own save (its level, later levels and the mass) is
    /// sent to everyone under the same id. It's only used when the whole team is down: the host tells everyone to
    /// run the game's disk revive, so the team lands back together.
    /// </summary>
    internal static class TeamDiskSave
    {
        private const CL_SaveManager.SaveState.SaveType Disk = CL_SaveManager.SaveState.SaveType.disk;

        /// <summary>What a disk save looks like on the wire. The player part stays on each PC.</summary>
        [Serializable]
        private class Wire
        {
            public string id;
            public string flag;
            public int amount;
            public string gamemode;
            public List<M_Level.SaveData> levelData;
            public List<WorldLoader.BranchInfo.LevelId> levelGenerationList;
            public DEN_DeathFloor.SaveData gooData;
            public float playerTravelDistance;
            public float playerBestTravelDistance;
            public Vector3 playerLastTravelCheckpointOffset;
        }

        // Lives per disk save as last sent or received, to spot changes made at a terminal (moving or recycling
        // lives) that need sending.
        private static readonly Dictionary<string, int> known = new Dictionary<string, int>();

        /// <summary>A new run: the last run's saves are gone.</summary>
        internal static void NewRun() => known.Clear();

        internal static void Listen()
        {
            NetSession.Instance.On(PacketType.TeamDiskSave, (origin, r) => Receive(origin, r.ReadString()));
            NetSession.Instance.OnPeerHello += CatchUp;
        }

        /// <summary>
        /// Host: a teammate joined (or came back). Send them the team's disk saves, now and again once they're
        /// surely in the run (the game replaces its save list as the run starts), or they'd be left out of a team
        /// disk revive.
        /// </summary>
        private static void CatchUp(SteamId peer)
        {
            if (!NetSession.Instance.IsHost || ReviveSystem.Instance == null)
            {
                return;
            }
            SendAllTo(peer);
            // Again later: the game replaces its save list when the joiner's run scene starts, which can take a
            // while on a slow PC.
            ReviveSystem.Instance.StartCoroutine(SendLater(peer, 20f));
            ReviveSystem.Instance.StartCoroutine(SendLater(peer, 60f));
        }

        private static System.Collections.IEnumerator SendLater(SteamId peer, float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            if (NetSession.Instance.InLobby && NetSession.Instance.IsHost)
            {
                SendAllTo(peer);
            }
        }

        private static void SendAllTo(SteamId peer)
        {
            if (!NetSession.InLobbyRun || CL_SaveManager.saveStates == null)
            {
                return;
            }
            int n = 0;
            // Oldest first, so the newest lands last on their list too.
            foreach (CL_SaveManager.SaveState save in CL_SaveManager.saveStates.ToArray())
            {
                if (save != null && save.type == Disk && save.amount > 0)
                {
                    string json = ToJson(save);
                    if (json != null)
                    {
                        NetSession.Instance.SendTo(peer, PacketType.TeamDiskSave, w => w.Write(json));
                        n++;
                    }
                }
            }
            if (n > 0)
            {
                Plugin.Log.LogInfo($"Sent {n} team disk save(s) to {NetSession.NameOf(peer)}");
            }
        }

        /// <summary>
        /// The save page just changed lives here (moved between saves, recycled, or made an empty save for this
        /// terminal): send what changed, so every PC agrees on which save the team comes back from.
        /// </summary>
        internal static void ShareChanges()
        {
            if (!NetSession.InLobbyRun || CL_SaveManager.saveStates == null)
            {
                return;
            }
            var present = new HashSet<string>();
            foreach (CL_SaveManager.SaveState save in CL_SaveManager.saveStates.ToArray())
            {
                if (save == null || save.type != Disk || string.IsNullOrEmpty(save.id))
                {
                    continue;
                }
                present.Add(save.id);
                if (!known.TryGetValue(save.id, out int amount) || amount != save.amount)
                {
                    Share(save.id);
                }
            }
            foreach (string id in new List<string>(known.Keys))
            {
                if (!present.Contains(id))
                {
                    known.Remove(id);
                    // Removed here (all its lives moved away): an empty save with no levels says so.
                    string json = JsonUtility.ToJson(new Wire { id = id, amount = -1, levelData = new List<M_Level.SaveData>() });
                    NetSession.Instance.Send(PacketType.TeamDiskSave, w => w.Write(json));
                    Plugin.Log.LogInfo("Team disk save removed: " + id);
                }
            }
        }

        /// <summary>The local player just made (or added to) the disk save with this id: send it to the team.</summary>
        internal static void Share(string id)
        {
            CL_SaveManager.SaveState save = Find(id);
            if (save == null)
            {
                // No terminal id: the save the game just made is the newest one.
                save = string.IsNullOrEmpty(id) ? CL_SaveManager.GetMostRecentSaveStateByType(Disk) : null;
            }
            if (save == null)
            {
                Plugin.Log.LogWarning("Made a disk save but couldn't find it to share: " + id);
                return;
            }
            string json = ToJson(save);
            if (json == null)
            {
                return;
            }
            known[save.id] = save.amount;
            NetSession.Instance.Send(PacketType.TeamDiskSave, w => w.Write(json));
            Plugin.Log.LogInfo($"Shared the team disk save {save.id} ({save.amount} lives, {json.Length} chars)");
        }

        private static string ToJson(CL_SaveManager.SaveState save)
        {
            if (save.levelData == null || save.levelData.Count == 0)
            {
                return null;
            }
            var wire = new Wire
            {
                id = save.id,
                flag = save.flag,
                amount = save.amount,
                gamemode = save.gamemode,
                levelData = new List<M_Level.SaveData>(),
                levelGenerationList = save.levelGenerationList,
                gooData = save.gooData,
                playerTravelDistance = save.playerTravelDistance,
                playerBestTravelDistance = save.playerBestTravelDistance,
                playerLastTravelCheckpointOffset = save.playerLastTravelCheckpointOffset,
            };
            foreach (M_Level.SaveData level in save.levelData ?? new List<M_Level.SaveData>())
            {
                // A disk revive rebuilds the level fresh, without its saved creatures and loose items.
                var copy = JsonUtility.FromJson<M_Level.SaveData>(JsonUtility.ToJson(level));
                copy.baseEntitySaves = new List<GameEntity.BaseEntitySaveData>();
                wire.levelData.Add(copy);
            }
            return JsonUtility.ToJson(wire);
        }

        private static void Receive(SteamId origin, string json)
        {
            if (origin == NetSession.LocalId)
            {
                return;
            }
            Wire wire = JsonUtility.FromJson<Wire>(json);
            if (wire != null && wire.amount < 0 && !string.IsNullOrEmpty(wire.id))
            {
                // A teammate moved every life off this save, so the game removed it there.
                CL_SaveManager.SaveState gone = Find(wire.id);
                if (gone != null)
                {
                    CL_SaveManager.saveStates.Remove(gone);
                }
                known.Remove(wire.id);
                Plugin.Log.LogInfo($"{NetSession.NameOf(origin)} emptied the team disk save {wire.id}");
                return;
            }
            if (wire == null || string.IsNullOrEmpty(wire.id) || wire.levelData == null || wire.levelData.Count == 0)
            {
                Plugin.Log.LogWarning("Got an empty team disk save from " + NetSession.NameOf(origin));
                return;
            }
            CL_SaveManager.SaveState save = Find(wire.id);
            bool isNew = save == null;
            if (isNew)
            {
                save = new CL_SaveManager.SaveState { id = wire.id, type = Disk };
            }
            save.flag = string.IsNullOrEmpty(wire.flag) ? "disk" : wire.flag;
            save.amount = Mathf.Max(wire.amount, 0);
            save.gamemode = wire.gamemode;
            save.levelData = wire.levelData;
            save.levelGenerationList = wire.levelGenerationList;
            save.gooData = wire.gooData;
            // Travel distances are each player's own (like the player part): keep this PC's, as if it saved here.
            try
            {
                save.playerTravelDistance = CL_GameManager.GetPlayerLastTravelDistance();
                save.playerBestTravelDistance = CL_GameManager.gMan != null ? CL_GameManager.gMan.GetPlayerBestTravelDistance() : wire.playerBestTravelDistance;
            }
            catch (Exception)
            {
                save.playerTravelDistance = wire.playerTravelDistance;
                save.playerBestTravelDistance = wire.playerBestTravelDistance;
            }
            save.playerLastTravelCheckpointOffset = wire.playerLastTravelCheckpointOffset;
            save.clearItems = false;
            try
            {
                // Refreshed from the player again right before it's used; this just keeps it whole.
                if (ENT_Player.playerObject != null)
                {
                    save.UpdatePlayerData(ENT_Player.playerObject);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Team disk save: couldn't record the player: " + e.Message);
            }
            known[save.id] = save.amount;
            // The game updates an existing save where it sits and adds a new one as the newest; do the same, so
            // every PC agrees on which save is newest.
            if (isNew)
            {
                CL_SaveManager.saveStates.Add(save);
            }
            Plugin.Log.LogInfo($"{NetSession.NameOf(origin)} made a team disk save at {wire.id} in {wire.levelData[0].levelName} ({save.amount} lives)");
        }

        private static CL_SaveManager.SaveState Find(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            foreach (CL_SaveManager.SaveState s in CL_SaveManager.saveStates)
            {
                if (s != null && s.type == Disk && s.id == id)
                {
                    return s;
                }
            }
            return null;
        }

        /// <summary>The game revives from the newest disk save, so put this one last.</summary>
        private static void MakeMostRecent(CL_SaveManager.SaveState save)
        {
            CL_SaveManager.saveStates.Remove(save);
            CL_SaveManager.saveStates.Add(save);
        }

        /// <summary>The disk save the team would come back from now, if there's one with a life left.</summary>
        internal static bool Available(out string id)
        {
            CL_SaveManager.SaveState save = CL_SaveManager.GetMostRecentSaveStateByType(Disk, includeEmpty: false);
            id = save != null && save.amount > 0 ? save.id : null;
            return id != null;
        }

        /// <summary>
        /// Makes the save with this id the one the disk revive uses (or the newest one if it never arrived). False
        /// if there is none.
        /// </summary>
        internal static bool Prepare(string id)
        {
            CL_SaveManager.SaveState save = Find(id);
            if (save != null && save.amount > 0)
            {
                MakeMostRecent(save);
                return true;
            }
            if (Available(out string other))
            {
                Plugin.Log.LogWarning($"Team disk save {id} isn't here; coming back from {other} instead");
                return true;
            }
            return false;
        }
    }
}
