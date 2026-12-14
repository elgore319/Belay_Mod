using System.IO;
using Belay.Net;
using Belay.World;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.Players
{
    /// <summary>
    /// Rebar riding: throw a rebar (or anything that sticks like one) into a teammate and it stays stuck in them.
    /// It's a handhold that moves with them, so whoever grabs it gets dragged along wherever they go. This started
    /// as a bug that only worked on the thrower's PC; now the stuck rebar shows up in the teammate on every PC, so
    /// anyone can grab it and ride. Pull it out like any rebar (it's gone for everyone), and it falls off if the
    /// teammate dies or leaves.
    /// </summary>
    public class RebarRide : MonoBehaviour
    {
        public static RebarRide Instance { get; private set; }

        /// <summary>The item being stuck by the projectile hit that's running right now.</summary>
        internal static Item Sticking;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.RebarStuck, HandleStuck);
        }

        internal static bool Live => Instance != null && NetSession.InLobbyRun && ItemSync.Instance != null;

        // ---------------------------------------------------------------- Our throw hit a teammate

        internal void OnLocalStuck(Projectile projectile, Item item, RemoteBody body)
        {
            Item_Object obj = item?.GetDropObject();
            if (obj == null || body == null || body.Owner == null)
            {
                return;
            }
            // Shared like a drop, then told where in the teammate it sits.
            string id = ItemSync.Instance.ShareStuck(item);
            if (id == null)
            {
                return;
            }
            Stuck.Attach(obj, body, false);
            Transform t = body.transform;
            Vector3 offset = t.InverseTransformPoint(obj.transform.position);
            Quaternion rot = Quaternion.Inverse(t.rotation) * obj.transform.rotation;
            ulong victim = body.Owner.SteamId.Value;
            string shot = projectile != null ? projectile.name.Replace("(Clone)", "").Trim() : "";
            Plugin.Log.LogInfo($"Stuck {item.prefabName} in {NetSession.NameOf(body.Owner.SteamId)} ({id})");
            NetSession.Instance.Send(PacketType.RebarStuck, w =>
            {
                w.Write(id);
                w.Write(victim);
                w.WriteVector(offset);
                w.Write(rot.x); w.Write(rot.y); w.Write(rot.z); w.Write(rot.w);
                w.Write(shot);
            });
        }

        // ---------------------------------------------------------------- A teammate's throw hit someone

        private void HandleStuck(SteamId origin, BinaryReader r)
        {
            string id = r.ReadString();
            ulong victim = r.ReadUInt64();
            Vector3 offset = r.ReadVector();
            var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            string shot = r.ReadString();
            if (origin == NetSession.LocalId || !Live || !WorldSpace.Ready)
            {
                return;
            }
            Item_Object obj = ItemSync.Instance.Find(id);
            if (obj == null)
            {
                return;
            }
            Freeze(obj);
            if (victim == NetSession.LocalId.Value)
            {
                // It's in us. We can't see it, and grabbing a hold stuck in yourself would go nowhere sensible.
                // It stays registered, so a teammate pulling it out still takes it away here.
                obj.gameObject.SetActive(false);
                Plugin.Log.LogInfo($"{NetSession.NameOf(origin)} stuck a {obj.itemData?.prefabName} in you ({id})");
                return;
            }
            RemoteBody body = RemoteBody.All.Find(b => b != null && b.Owner != null && b.Owner.SteamId.Value == victim);
            if (body == null)
            {
                // That teammate isn't on this map right now.
                obj.gameObject.SetActive(false);
                return;
            }
            Transform t = body.transform;
            obj.transform.SetPositionAndRotation(t.TransformPoint(offset), t.rotation * rot);
            Stuck.Attach(obj, body, true);
            RemoveGhost(shot, obj.transform.position);
            Plugin.Log.LogInfo($"{NetSession.NameOf(origin)} stuck a {obj.itemData?.prefabName} in {NetSession.NameOf(body.Owner.SteamId)} ({id})");
        }

        private static void Freeze(Item_Object obj)
        {
            foreach (Rigidbody rb in obj.GetComponentsInChildren<Rigidbody>(true))
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.isKinematic = true;
            }
        }

        /// <summary>The look-alike throw flew through the teammate and may sit in the wall behind them: the real one is in them.</summary>
        private static void RemoveGhost(string shot, Vector3 near)
        {
            if (string.IsNullOrEmpty(shot))
            {
                return;
            }
            string name = "Belay_Shot_" + shot;
            GhostShot best = null;
            float bestDist = 6f;
            foreach (GhostShot g in FindObjectsByType<GhostShot>(FindObjectsSortMode.None))
            {
                if (g == null || g.name != name)
                {
                    continue;
                }
                float d = Vector3.Distance(g.transform.position, near);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = g;
                }
            }
            if (best != null)
            {
                Destroy(best.gameObject);
            }
        }

        /// <summary>Keeps a rebar in its teammate, and lets it fall off when they die, go out of sight or leave.</summary>
        internal class Stuck : MonoBehaviour
        {
            private RemoteBody body;
            private UT_SoftParent soft;
            private Item_Object item;
            private bool copy;

            internal static void Attach(Item_Object obj, RemoteBody body, bool copy)
            {
                Stuck s = obj.gameObject.GetComponent<Stuck>() ?? obj.gameObject.AddComponent<Stuck>();
                s.body = body;
                s.item = obj;
                s.copy = copy;
                s.soft = obj.GetComponent<UT_SoftParent>();
                if (obj.transform.IsChildOf(body.transform))
                {
                    return; // the game parented it to the body outright
                }
                if (s.soft == null || s.soft.parent != body.transform)
                {
                    if (s.soft == null)
                    {
                        s.soft = obj.gameObject.AddComponent<UT_SoftParent>();
                    }
                    s.soft.enabled = true;
                    s.soft.Initialize(body.transform);
                }
            }

            private void Update()
            {
                if (item == null || item.itemData == null || item.itemData.inventory != null || !item.gameObject.activeInHierarchy)
                {
                    Destroy(this); // pulled out
                    return;
                }
                if (body != null && body.Collider != null && body.Collider.enabled && body.Owner != null && !body.Owner.Ghost)
                {
                    return;
                }
                FallOff();
            }

            private void FallOff()
            {
                if (soft != null)
                {
                    soft.ClearParent();
                    soft.enabled = false;
                }
                if (body != null && item.transform.IsChildOf(body.transform))
                {
                    item.transform.SetParent(WorldLoader.initialized ? WorldLoader.GetCurrentLevelParentRoot() : null, true);
                }
                CL_Handhold hold = item.GetComponentInChildren<CL_Handhold>();
                if (hold != null)
                {
                    hold.ForceDropHands();
                }
                foreach (Rigidbody rb in item.GetComponentsInChildren<Rigidbody>(true))
                {
                    rb.isKinematic = false;
                }
                if (!copy)
                {
                    // Ours: once it lands, everyone puts it where it landed here.
                    ItemSync.Instance?.Resettle(item);
                }
                Plugin.Log.LogInfo($"A stuck {item.itemData?.prefabName} fell out of its teammate");
                Destroy(this);
            }
        }

        // ---------------------------------------------------------------- Patches

        [HarmonyPatch]
        internal static class Patches
        {
            // The projectile turns back into its item where it hits ("ParentHitItem"); the item is placed by
            // Item.PlaceInWorld inside it, so that's where we learn which item it was.
            [HarmonyPatch(typeof(Projectile), "ParentHitItem")]
            [HarmonyPrefix]
            private static void ParentHitItemPrefix()
            {
                Sticking = null;
            }

            [HarmonyPatch(typeof(Item), nameof(Item.PlaceInWorld))]
            [HarmonyPostfix]
            private static void PlaceInWorld(Item __instance)
            {
                Sticking = __instance;
            }

            [HarmonyPatch(typeof(Projectile), "ParentHitItem")]
            [HarmonyPostfix]
            private static void ParentHitItemPostfix(Projectile __instance, RaycastHit hit)
            {
                Item item = Sticking;
                Sticking = null;
                if (item == null || !Live || hit.collider == null)
                {
                    return;
                }
                RemoteBody body = hit.collider.GetComponent<RemoteBody>();
                if (body == null)
                {
                    return;
                }
                try
                {
                    Instance.OnLocalStuck(__instance, item, body);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Rebar stuck in a teammate not shared: " + e.Message);
                }
            }
        }
    }
}
