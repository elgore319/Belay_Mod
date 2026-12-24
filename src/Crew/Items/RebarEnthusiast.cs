using System.Collections;
using System.Collections.Generic;
using Crew.Net;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Crew.Items
{
    // Rebar Enthusiast perk: with it, using a rebar stabs it into your own chest instead of throwing it. Grab it and you fly where you look. Each rebar has a hidden amount of flight that only runs down while you're flying on it; when it's used up the rebar crumbles away. Without the perk rebar works as normal.
    public class RebarEnthusiast : MonoBehaviour
    {
        public const string PerkId = "Perk_RebarEnthusiast";

        // Seconds of flight in a fresh rebar.
        internal const float FlightPerRebar = 4f;
        // Flying speed, metres per second.
        internal const float FlySpeed = 10f;

        // The hidden counter rides in the item's own data, so it survives being pulled out and stabbed again.
        private const string FuelKey = "crew_rebar_fuel=";

        private static Perk perk;
        private static readonly AccessTools.FieldRef<Projectile, Item> HitItem = AccessTools.FieldRefAccess<Projectile, Item>("hitItem");
        private static readonly AccessTools.FieldRef<Perk, System.Guid> PerkGuid = AccessTools.FieldRefAccess<Perk, System.Guid>("guid");

        internal static RebarEnthusiast Instance { get; private set; }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            TryRegister();
            NetSession.Instance.On(PacketType.RebarStuck, OnTeammateRebar);
        }

        internal static bool HasPerk()
        {
            ENT_Player player = ENT_Player.playerObject;
            return player != null && !player.dead && player.HasPerk(PerkId);
        }

        internal static bool IsRebar(HandItem_Shoot shoot)
        {
            if (shoot == null || shoot.item == null)
            {
                return false;
            }
            string n = ((shoot.item.prefabName ?? "") + " " + (shoot.item.itemName ?? "") + " " + shoot.name).ToLowerInvariant();
            return n.Contains("rebar");
        }

        // ---------------------------------------------------------------- The perk itself

        // Adds the perk to the game's list once its asset database is loaded, so perk terminals can offer it.
        internal static void TryRegister()
        {
            try
            {
                WKAssetDatabase db = CL_AssetManager.GetBaseAssetDatabase();
                if (db == null || db.perkAssets == null)
                {
                    return;
                }
                if (perk != null && db.perkAssets.Contains(perk))
                {
                    return;
                }
                Perk template = db.perkAssets.Find(p => p != null && p.spawnPool == Perk.PerkPool.standard && p.perkType == Perk.PerkType.standard
                    && (p.modules == null || p.modules.Count == 0)) ?? db.perkAssets.Find(p => p != null && p.spawnPool == Perk.PerkPool.standard);
                if (template == null)
                {
                    return;
                }
                perk = perk ?? Build(template);
                db.perkAssets.Add(perk);
                Plugin.Log.LogInfo("Added the Rebar Enthusiast perk (looks based on " + template.id + ")");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogDebug("Rebar Enthusiast not added yet: " + e.Message);
            }
        }

        private static Perk Build(Perk template)
        {
            Perk p = Instantiate(template);
            p.name = PerkId;
            p.id = PerkId;
            p.title = "Rebar Enthusiast";
            p.description = "Rebar goes into your chest instead of being thrown. Grab it to fly.";
            p.flavorText = "";
            p.tags = new List<string> { "basic" };
            p.perkType = Perk.PerkType.standard;
            p.spawnPool = Perk.PerkPool.standard;
            p.spawnInEndless = true;
            p.canStack = false;
            p.stackMax = 1;
            p.useBuff = false;
            p.useBaseBuff = false;
            p.flags = new List<string>();
            p.playerTag = new List<string>();
            p.modules = new List<PerkModule>();
            p.perkBlacklist = new List<string>();
            p.perkWhitelist = new List<string>();
            p.unlockProgressionID = "";
            p.unlockXP = 0;
            p.icon = RebarIcon();
            PerkGuid(p) = System.Guid.Empty;
            return p;
        }

        // A plain pixel rebar for the perk's icon.
        private static Sprite RebarIcon()
        {
            const int n = 32;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var clear = new Color32(0, 0, 0, 0);
            var rust = new Color32(150, 74, 36, 255);
            var dark = new Color32(84, 40, 22, 255);
            var light = new Color32(201, 116, 58, 255);
            var px = new Color32[n * n];
            for (int i = 0; i < px.Length; i++) px[i] = clear;
            for (int i = 4; i < n - 4; i++)
            {
                // A diagonal bar, three pixels thick, with ridges every few pixels.
                Set(px, n, i, i, (i % 4 == 0) ? light : rust);
                Set(px, n, i + 1, i, dark);
                Set(px, n, i, i + 1, light);
            }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), n);
        }

        private static void Set(Color32[] px, int n, int x, int y, Color32 c)
        {
            if (x >= 0 && y >= 0 && x < n && y < n) px[y * n + x] = c;
        }

        // ---------------------------------------------------------------- Stabbing

        // Puts a copy of the held rebar into the local player's chest. The held one goes away, as a throw would.
        internal void Stab(Item held)
        {
            ENT_Player player = ENT_Player.playerObject;
            Camera cam = Camera.main;
            if (player == null || cam == null || held == null)
            {
                return;
            }
            if (!ChestSpot(player, out Transform anchor, out Vector3 chest, out Vector3 flat))
            {
                return;
            }

            float fuel = ReadFuel(held);
            Item clone = held.GetClone();
            clone.hasBeenDestroyed = false;
            clone.PlaceInWorld(chest, false);
            if (!Place(clone.GetDropObject(), clone, player, anchor, chest, flat, fuel, false))
            {
                return;
            }
            StartCoroutine(UseUp(held));
            Plugin.Log.LogInfo($"Stabbed a {held.prefabName} into your chest ({fuel:F1} s of flight left)");
        }

        // Sets a rebar into the local player's chest: it moves with them and can be grabbed to fly.
        private static bool Place(Item_Object obj, Item item, ENT_Player player, Transform anchor, Vector3 chest, Vector3 flat, float fuel, bool fromTeammate)
        {
            if (obj == null || item == null)
            {
                return false;
            }
            // Only ever ours: not a world item for the team to fight over.
            World.ItemSync.Instance?.Personal.Add(obj);
            // Pointing into the chest, the same way a thrown rebar points into the wall it hit.
            obj.transform.SetPositionAndRotation(chest, Quaternion.LookRotation(-flat));
            foreach (Rigidbody rb in obj.GetComponentsInChildren<Rigidbody>(true))
            {
                rb.isKinematic = true;
            }
            if (player.cCon != null)
            {
                foreach (Collider c in obj.GetComponentsInChildren<Collider>(true))
                {
                    Physics.IgnoreCollision(player.cCon, c, true);
                }
            }
            // A rebar in your chest is a hold, not a pickup: its own colliders go and a grabbable one takes over
            obj.SetCanPickup(false);
            foreach (Collider c in obj.GetComponentsInChildren<Collider>(true))
            {
                c.enabled = false;
            }
            AddHold(obj.transform, player);
            obj.gameObject.AddComponent<UT_SoftParent>().Initialize(anchor);
            obj.gameObject.AddComponent<ChestRebar>().Set(item, fuel, fromTeammate);
            return true;
        }

        private static void AddHold(Transform rebar, ENT_Player player)
        {
            var go = new GameObject("ChestRebarHold");
            go.transform.SetParent(rebar, false);
            go.layer = Players.PlayerContact.BodyLayer;
            var box = go.AddComponent<BoxCollider>();
            // The shaft sticks out of the chest towards you
            box.size = new Vector3(0.3f, 0.3f, 1.2f);
            box.center = new Vector3(0f, 0f, -0.45f);
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;
            var tagger = go.AddComponent<ObjectTagger>();
            tagger.tags = new List<string> { "Handhold" };
            var hold = go.AddComponent<CL_Handhold>();
            if (hold.activeEvent == null) hold.activeEvent = new UnityEngine.Events.UnityEvent();
            if (hold.stopEvent == null) hold.stopEvent = new UnityEngine.Events.UnityEvent();
            if (hold.hammerEvent == null) hold.hammerEvent = new UnityEngine.Events.UnityEvent();
            hold.useSharedHandholdMaterial = false;
            hold.canHammer = false;
            hold.secure = true;
            if (player.cCon != null)
            {
                Physics.IgnoreCollision(player.cCon, box, true);
            }
        }

        // Where a rebar goes in the local player's chest, and what it moves with.
        private static bool ChestSpot(ENT_Player player, out Transform anchor, out Vector3 chest, out Vector3 flat)
        {
            anchor = null;
            chest = flat = Vector3.zero;
            Camera cam = Camera.main;
            if (player == null || cam == null)
            {
                return false;
            }
            anchor = player.camRoot != null ? player.camRoot.transform : cam.transform;
            flat = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            flat = flat.sqrMagnitude > 0.001f ? flat.normalized : player.transform.forward;
            chest = cam.transform.position + flat * 0.3f + Vector3.down * 0.45f;
            return true;
        }

        // ---------------------------------------------------------------- A teammate's rebar in you

        // Without any perk: a rebar a teammate throws into you stays in your chest. Its flight never runs out, but while it's in you you're as weighed down as a full bag makes you. Pull it out and it's gone.
        private void OnTeammateRebar(SteamId origin, System.IO.BinaryReader r)
        {
            ulong victim = r.ReadUInt64();
            string prefabName = r.ReadString();
            if (origin == NetSession.LocalId || victim != NetSession.LocalId.Value || !NetSession.InLobbyRun)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || player.dead || !ChestSpot(player, out Transform anchor, out Vector3 chest, out Vector3 flat))
            {
                return;
            }
            try
            {
                Item_Object prefab = CL_AssetManager.GetItemObjectPrefab(prefabName);
                if (prefab == null)
                {
                    GameObject asset = CL_AssetManager.GetAssetGameObject(prefabName);
                    prefab = asset != null ? asset.GetComponent<Item_Object>() : null;
                }
                if (prefab == null)
                {
                    Plugin.Log.LogWarning("A teammate's rebar hit you, but this game has no " + prefabName);
                    return;
                }
                Item_Object obj = Instantiate(prefab, chest, Quaternion.identity, WorldLoader.initialized ? WorldLoader.GetCurrentLevelParentRoot() : null);
                obj.gameObject.SetActive(true);
                if (Place(obj, obj.itemData, player, anchor, chest, flat, float.PositiveInfinity, true))
                {
                    Encumbered.Refresh();
                    Plugin.Log.LogInfo($"{NetSession.NameOf(origin)} stuck a {prefabName} in you");
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't put a teammate's rebar in you: " + e.Message);
            }
        }

        // Our thrown rebar stuck in a teammate: tell them, so it's in their chest on their screen too.
        internal static void OnLocalHitTeammate(Item item, Players.RemoteBody body)
        {
            if (item == null || body == null || body.Owner == null || !NetSession.InLobbyRun
                || (item.prefabName ?? "").ToLowerInvariant().IndexOf("rebar", System.StringComparison.Ordinal) < 0)
            {
                return;
            }
            if (NetSession.Instance.LocalBots.Contains(body.Owner.SteamId))
            {
                return;
            }
            ulong victim = body.Owner.SteamId.Value;
            string prefabName = item.prefabName;
            NetSession.Instance.Send(PacketType.RebarStuck, w =>
            {
                w.Write(victim);
                w.Write(prefabName);
            });
            Plugin.Log.LogInfo($"Your {prefabName} stuck in {NetSession.NameOf(body.Owner.SteamId)}");
        }

        // Max encumbrance while a teammate's rebar is in you.
        internal static class Encumbered
        {
            internal static int Count;

            internal static void Refresh()
            {
                Count = 0;
                foreach (ChestRebar c in FindObjectsByType<ChestRebar>(FindObjectsSortMode.None))
                {
                    if (c != null && c.FromTeammate && !c.Gone)
                    {
                        Count++;
                    }
                }
                try
                {
                    Inventory.instance?.CalculateEncumberance(false);
                }
                catch (System.Exception)
                {
                }
            }
        }

        // After the throw code is done with it, the held rebar is gone (it's in your chest now).
        private static IEnumerator UseUp(Item held)
        {
            yield return null;
            if (held != null && !held.hasBeenDestroyed)
            {
                held.Destroy();
            }
        }

        internal static float ReadFuel(Item item)
        {
            if (item?.data != null)
            {
                foreach (string d in item.data)
                {
                    if (d != null && d.StartsWith(FuelKey, System.StringComparison.Ordinal)
                        && float.TryParse(d.Substring(FuelKey.Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f))
                    {
                        return f;
                    }
                }
            }
            return FlightPerRebar;
        }

        internal static void WriteFuel(Item item, float fuel)
        {
            if (item == null)
            {
                return;
            }
            item.data = item.data ?? new List<string>();
            item.data.RemoveAll(d => d != null && d.StartsWith(FuelKey, System.StringComparison.Ordinal));
            item.data.Add(FuelKey + fuel.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }

        // The stab, like using the syringe: the rebar is drawn back and turned to point at your chest, then driven in with a jolt. Moves the held rebar in camera space after its own animation each frame.
        internal class StabAnimation : MonoBehaviour
        {
            private const float WindUp = 0.28f;
            private const float Pause = 0.06f;
            private const float Plunge = 0.1f;

            private HandItem_Shoot shoot;
            private Item item;
            private float t;
            private bool done;
            private Vector3 fromPos;
            private Quaternion fromRot;

            // Where the rebar is driven to, in camera space: low in the middle of the chest.
            private static readonly Vector3 Chest = new Vector3(0f, -0.45f, 0.25f);
            private static readonly Vector3 Raised = new Vector3(0.12f, 0.05f, 0.45f);

            internal void Begin(HandItem_Shoot s)
            {
                shoot = s;
                item = s.item;
                Transform cam = Camera.main != null ? Camera.main.transform : null;
                if (cam != null)
                {
                    fromPos = cam.InverseTransformPoint(transform.position);
                    fromRot = Quaternion.Inverse(cam.rotation) * transform.rotation;
                }
                PlayClip("item:prime");
            }

            private void LateUpdate()
            {
                if (done)
                {
                    return;
                }
                Transform cam = Camera.main != null ? Camera.main.transform : null;
                if (cam == null || item == null || item.hasBeenDestroyed)
                {
                    Destroy(this);
                    return;
                }
                t += Time.deltaTime;
                // Point the tip from the raised spot at the chest.
                Quaternion aim = Quaternion.LookRotation(Chest - Raised, Vector3.up);
                Vector3 pos;
                Quaternion rot;
                if (t < WindUp)
                {
                    float k = Ease(t / WindUp);
                    pos = Vector3.Lerp(fromPos, Raised, k);
                    rot = Quaternion.Slerp(fromRot, aim, k);
                }
                else if (t < WindUp + Pause)
                {
                    pos = Raised;
                    rot = aim;
                }
                else
                {
                    float k = Mathf.Clamp01((t - WindUp - Pause) / Plunge);
                    k *= k; // speeds up into the hit
                    pos = Vector3.Lerp(Raised, Chest, k);
                    rot = aim;
                    if (k >= 1f)
                    {
                        Hit();
                        return;
                    }
                }
                transform.SetPositionAndRotation(cam.TransformPoint(pos), cam.rotation * rot);
            }

            private static float Ease(float x)
            {
                x = Mathf.Clamp01(x);
                return 1f - (1f - x) * (1f - x);
            }

            private void Hit()
            {
                done = true;
                // The same jolt the syringe gives when it goes in.
                CL_CameraControl.Shake(0.115f);
                ENT_Player.playerObject?.FOVShock(shoot != null ? Mathf.Max(shoot.shootPunchFOV, 6f) : 6f);
                PlayHitSound();
                Instance?.Stab(item);
                Destroy(this);
            }

            private void PlayClip(string id)
            {
                try
                {
                    shoot?.clipHandler?.PlaySound(id);
                }
                catch (System.Exception)
                {
                }
            }

            private void PlayHitSound()
            {
                try
                {
                    Projectile p = shoot != null && shoot.projectile != null ? shoot.projectile.GetComponent<Projectile>() : null;
                    if (p != null && p.hitSound != null && p.hitSound.Count > 0)
                    {
                        AudioManager.PlaySound(p.hitSound[Random.Range(0, p.hitSound.Count)], transform.position);
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Rebar stab sound failed: " + e.Message);
                }
            }
        }

        // The rebar in your chest. Holding onto it flies you where you look and runs its hidden counter down; letting go stops the counter. At zero it crumbles. It also goes if you die.
        internal class ChestRebar : MonoBehaviour
        {
            private const float TeammateIdleLimit = 30f;

            private Item item;
            private float fuel;
            private float idle;
            internal bool FromTeammate;
            internal bool Gone;

            internal void Set(Item i, float f, bool fromTeammate)
            {
                item = i;
                fuel = f;
                FromTeammate = fromTeammate;
            }

            private void OnDestroy()
            {
                Gone = true;
                if (FromTeammate)
                {
                    Encumbered.Refresh();
                }
            }

            private void FixedUpdate()
            {
                if (item != null && !item.hasBeenDestroyed && item.inventory != null && FromTeammate)
                {
                    // A teammate's rebar pulled out of you is just gone.
                    item.Destroy();
                }
                if (item == null || item.hasBeenDestroyed || item.inventory != null)
                {
                    // Pulled out (it's an item again, with its counter in its data) or gone.
                    Destroy(this);
                    return;
                }
                ENT_Player player = ENT_Player.playerObject;
                if (player == null || player.dead)
                {
                    Crumble();
                    return;
                }
                if (!Riding(player) || CL_GameManager.gMan == null || CL_GameManager.gMan.isPaused)
                {
                    // A teammate's rebar works loose if you leave it alone for a while
                    idle += Time.fixedDeltaTime;
                    if (FromTeammate && idle > TeammateIdleLimit)
                    {
                        Crumble();
                    }
                    return;
                }
                idle = 0f;
                if (!FromTeammate)
                {
                    fuel -= Time.fixedDeltaTime;
                    WriteFuel(item, fuel);
                }
                Camera cam = Camera.main;
                if (cam != null && player.cCon != null && player.cCon.enabled)
                {
                    player.cCon.Move(cam.transform.forward * FlySpeed * Time.fixedDeltaTime);
                }
                if (fuel <= 0f)
                {
                    Crumble();
                }
            }

            private bool Riding(ENT_Player player)
            {
                foreach (ENT_Player.Hand hand in player.hands)
                {
                    if (hand != null && hand.interactState == ENT_Player.InteractType.hanging && hand.holdTarget != null
                        && hand.holdTarget.IsChildOf(transform))
                    {
                        return true;
                    }
                }
                return false;
            }

            private void Crumble()
            {
                CL_Handhold hold = GetComponentInChildren<CL_Handhold>();
                try
                {
                    if (hold != null)
                    {
                        hold.ForceDropHands();
                        if (hold.breakObject != null)
                        {
                            Instantiate(hold.breakObject, hold.transform.position, hold.transform.rotation);
                        }
                        hold.GetComponent<UT_AudioClipHandler>()?.PlaySound("piton:break", hold.transform.position);
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Chest rebar break effect failed: " + e.Message);
                }
                Plugin.Log.LogInfo("Your chest rebar crumbled away");
                Item it = item;
                item = null;
                it?.Destroy();
                if (this != null && gameObject != null)
                {
                    Destroy(gameObject);
                }
            }
        }

        // ---------------------------------------------------------------- Patches

        [HarmonyPatch]
        internal static class Patches
        {
            [HarmonyPatch(typeof(CL_AssetManager), nameof(CL_AssetManager.InitializeDatabases))]
            [HarmonyPostfix]
            private static void DatabasesReady()
            {
                TryRegister();
            }

            // Perk terminals and save loading both read the perk list: make sure ours is in it first.
            // The game can swap its perk list after the menu, so lookups fall back to ours by id
            [HarmonyPatch(typeof(CL_AssetManager), nameof(CL_AssetManager.GetPerkAsset))]
            [HarmonyPostfix]
            private static void PerkLookup(string id, ref Perk __result)
            {
                if (__result != null || string.IsNullOrEmpty(id))
                {
                    return;
                }
                TryRegister();
                if (perk != null && PerkId.ToLowerInvariant().Contains(id.ToLowerInvariant()))
                {
                    __result = perk;
                }
            }

            [HarmonyPatch(typeof(CL_AssetManager), nameof(CL_AssetManager.GetFullCombinedAssetDatabase))]
            [HarmonyPostfix]
            private static void CombinedList(WKAssetDatabase __result)
            {
                if (perk == null)
                {
                    TryRegister();
                }
                if (perk != null && __result?.perkAssets != null && !__result.perkAssets.Contains(perk))
                {
                    __result.perkAssets.Add(perk);
                }
            }

            [HarmonyPatch(typeof(App_PerkPage), "GenerateCards")]
            [HarmonyPrefix]
            private static void BeforeCards()
            {
                TryRegister();
            }

            [HarmonyPatch(typeof(Inventory), nameof(Inventory.CalculateEncumberance))]
            [HarmonyPostfix]
            private static void MaxEncumbrance(Inventory __instance)
            {
                if (Encumbered.Count <= 0 || __instance.bagHandler == null)
                {
                    return;
                }
                __instance.encumberance = 0.1f;
                float free = Mathf.Max(1f, __instance.GetUnencumberanceAmount());
                __instance.bagHandler.SetEncumberance((free + 0.9f * __instance.maxEncumberedItems) / free, 0.1f);
            }

            [HarmonyPatch(typeof(Projectile), "ParentHitItem")]
            [HarmonyPrefix]
            private static void HitPrefix(Projectile __instance, out Item __state)
            {
                // The game can run this twice for one hit; only the first counts.
                __state = reported.Add(__instance.GetInstanceID()) ? HitItem(__instance) : null;
                if (reported.Count > 256)
                {
                    reported.Clear();
                }
            }

            private static readonly HashSet<int> reported = new HashSet<int>();

            // The game turns the thrown rebar back into its item where it lands: landing in a teammate counts.
            [HarmonyPatch(typeof(Projectile), "ParentHitItem")]
            [HarmonyPostfix]
            private static void HitPostfix(RaycastHit hit, Item __state)
            {
                if (__state == null || hit.collider == null)
                {
                    return;
                }
                try
                {
                    OnLocalHitTeammate(__state, hit.collider.GetComponent<Players.RemoteBody>());
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Rebar hit on a teammate not shared: " + e.Message);
                }
            }

            // A held (charged) throw also fires from the throw animation while our stab plays: block it, the stab finishes
            [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.Shoot))]
            [HarmonyPrefix]
            private static bool ShootDuringStab(HandItem_Shoot __instance)
            {
                return __instance == null || __instance.GetComponent<StabAnimation>() == null;
            }

            [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.Throw))]
            [HarmonyPrefix]
            private static bool ThrowDuringStab(HandItem_Shoot __instance)
            {
                return __instance == null || __instance.GetComponent<StabAnimation>() == null;
            }

            // Any other way the game fires a rebar (an empty throw, a charged release): straight into the chest
            [HarmonyPatch(typeof(HandItem_Shoot), "CreateProjectile")]
            [HarmonyPrefix]
            private static bool CreateProjectile(HandItem_Shoot __instance, ref Projectile __result)
            {
                if (Instance == null || !IsRebar(__instance) || !HasPerk()
                    || __instance.hand == null || __instance.hand.GetPlayer() != ENT_Player.playerObject
                    || __instance.GetComponent<StabAnimation>() != null)
                {
                    return true;
                }
                try
                {
                    CL_CameraControl.Shake(0.115f);
                    Instance.Stab(__instance.item);
                    __result = null;
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't stab the rebar in, throwing it instead: " + e.Message);
                    return true;
                }
            }

            // Using a rebar with the perk: a stab into your own chest instead of the throw.
            [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.StartShoot))]
            [HarmonyPrefix]
            private static bool StartShoot(HandItem_Shoot __instance)
            {
                if (Instance == null || !IsRebar(__instance) || !HasPerk()
                    || __instance.hand == null || __instance.hand.GetPlayer() != ENT_Player.playerObject)
                {
                    return true;
                }
                try
                {
                    if (__instance.GetComponent<StabAnimation>() == null)
                    {
                        Plugin.Log.LogInfo("Rebar Enthusiast: stabbing " + __instance.item.prefabName);
                        __instance.used = true;
                        __instance.gameObject.AddComponent<StabAnimation>().Begin(__instance);
                        Players.ActionSync.Send(__instance.hand.id, Crew.Players.Avatar.PlayerAction.Eat);
                    }
                    return false;
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't stab the rebar in, throwing it instead: " + e.Message);
                    return true;
                }
            }
        }
    }
}
