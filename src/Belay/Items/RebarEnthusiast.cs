using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Belay.Items
{
    /// <summary>
    /// Rebar Enthusiast perk: with it, using a rebar stabs it into your own chest instead of throwing it. Grab it
    /// and you fly where you look. Each rebar has a hidden amount of flight that only runs down while you're
    /// flying on it; when it's used up the rebar crumbles away. Without the perk rebar works as normal.
    /// </summary>
    public class RebarEnthusiast : MonoBehaviour
    {
        public const string PerkId = "Perk_RebarEnthusiast";

        /// <summary>Seconds of flight in a fresh rebar.</summary>
        internal const float FlightPerRebar = 4f;
        /// <summary>Flying speed, metres per second.</summary>
        internal const float FlySpeed = 10f;

        /// <summary>The hidden counter rides in the item's own data, so it survives being pulled out and stabbed again.</summary>
        private const string FuelKey = "belay_rebar_fuel=";

        private static Perk perk;
        private static readonly AccessTools.FieldRef<Perk, System.Guid> PerkGuid = AccessTools.FieldRefAccess<Perk, System.Guid>("guid");

        internal static RebarEnthusiast Instance { get; private set; }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            TryRegister();
        }

        internal static bool HasPerk()
        {
            ENT_Player player = ENT_Player.playerObject;
            return player != null && !player.dead && player.HasPerk(PerkId);
        }

        internal static bool IsRebar(HandItem_Shoot shoot)
        {
            return shoot != null && shoot.useSelfItemAsProjectileHitEffect && shoot.item != null
                && (shoot.item.prefabName ?? "").ToLowerInvariant().Contains("rebar");
        }

        // ---------------------------------------------------------------- The perk itself

        /// <summary>Adds the perk to the game's list once its asset database is loaded, so perk terminals can offer it.</summary>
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

        /// <summary>A plain pixel rebar for the perk's icon.</summary>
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

        /// <summary>Puts a copy of the held rebar into the local player's chest. The held one goes away, as a throw would.</summary>
        internal void Stab(Item held)
        {
            ENT_Player player = ENT_Player.playerObject;
            Camera cam = Camera.main;
            if (player == null || cam == null || held == null)
            {
                return;
            }
            Transform anchor = player.camRoot != null ? player.camRoot.transform : cam.transform;
            Vector3 flat = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            flat = flat.sqrMagnitude > 0.001f ? flat.normalized : player.transform.forward;
            Vector3 chest = cam.transform.position + flat * 0.3f + Vector3.down * 0.45f;

            float fuel = ReadFuel(held);
            Item clone = held.GetClone();
            clone.hasBeenDestroyed = false;
            clone.PlaceInWorld(chest, false);
            Item_Object obj = clone.GetDropObject();
            if (obj == null)
            {
                return;
            }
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
            obj.gameObject.AddComponent<UT_SoftParent>().Initialize(anchor);
            obj.gameObject.AddComponent<ChestRebar>().Set(clone, fuel);
            StartCoroutine(UseUp(held));
            Plugin.Log.LogInfo($"Stabbed a {held.prefabName} into your chest ({fuel:F1} s of flight left)");
        }

        /// <summary>After the throw code is done with it, the held rebar is gone (it's in your chest now).</summary>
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

        /// <summary>
        /// The rebar in your chest. Holding onto it flies you where you look and runs its hidden counter down;
        /// letting go stops the counter. At zero it crumbles. It also goes if you die.
        /// </summary>
        internal class ChestRebar : MonoBehaviour
        {
            private Item item;
            private float fuel;

            internal void Set(Item i, float f)
            {
                item = i;
                fuel = f;
            }

            private void FixedUpdate()
            {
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
                    return;
                }
                fuel -= Time.fixedDeltaTime;
                WriteFuel(item, fuel);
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
            [HarmonyPatch(typeof(CL_AssetManager), nameof(CL_AssetManager.GetPerkAsset))]
            [HarmonyPrefix]
            private static void BeforePerkLookup()
            {
                if (perk == null)
                {
                    TryRegister();
                }
            }

            [HarmonyPatch(typeof(App_PerkPage), "GenerateCards")]
            [HarmonyPrefix]
            private static void BeforeCards()
            {
                TryRegister();
            }

            // Using a rebar with the perk: into your chest, not through the air.
            [HarmonyPatch(typeof(HandItem_Shoot), "CreateProjectile")]
            [HarmonyPrefix]
            private static bool CreateProjectile(HandItem_Shoot __instance, ref Projectile __result)
            {
                if (Instance == null || !IsRebar(__instance) || !HasPerk()
                    || __instance.hand == null || __instance.hand.GetPlayer() != ENT_Player.playerObject)
                {
                    return true;
                }
                try
                {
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
        }
    }
}
