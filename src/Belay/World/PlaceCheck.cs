using System.Collections.Generic;
using Belay.Players;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Shared checks for the things Belay stands in a room (vote terminal copies and biochambers): what counts
    /// as being in the way, furniture and see-only props included, and whether a spot is in a doorway.
    /// </summary>
    internal static class PlaceCheck
    {
        /// <summary>Loose things smaller than this (largest side, m) get pushed aside; bigger ones are furniture.</summary>
        private const float FurnitureSize = 0.55f;

        /// <summary>Whether this collider is something a placed object mustn't overlap.</summary>
        internal static bool Blocks(Collider c, HashSet<Collider> own = null)
        {
            if (c == null || !c.enabled || c.isTrigger || (own != null && own.Contains(c)))
            {
                return false;
            }
            if (ENT_Player.playerObject != null && c.transform.IsChildOf(ENT_Player.playerObject.transform))
            {
                return false;
            }
            if (c.GetComponentInParent<RemoteBody>() != null || c.GetComponentInParent<RemotePlayer>() != null)
            {
                return false; // teammates and bots move
            }
            if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic)
            {
                // Bottles and boxes get pushed aside, but a couch or shelf would end up inside the copy.
                Vector3 s = c.bounds.size;
                return Mathf.Max(s.x, Mathf.Max(s.y, s.z)) >= FurnitureSize;
            }
            return true;
        }

        /// <summary>Solid things inside this box.</summary>
        internal static int Overlaps(Vector3 center, Vector3 half, Quaternion rotation, HashSet<Collider> own = null)
        {
            int hits = 0;
            foreach (Collider c in Physics.OverlapBox(center, half, rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Blocks(c, own))
                {
                    hits++;
                }
            }
            return hits + SeeOnly(center, half, rotation);
        }

        /// <summary>
        /// Props with no collider at all (pipes, cabinets, crates dressed onto a wall) that would show through the
        /// placed object: renderers of a prop's size whose middle is inside the box.
        /// </summary>
        private static int SeeOnly(Vector3 center, Vector3 half, Quaternion rotation, Transform ignore = null)
        {
            int hits = 0;
            Quaternion inv = Quaternion.Inverse(rotation);
            foreach (MeshRenderer r in Candidates(center, half.magnitude + 2f))
            {
                if (ignore != null && r.transform.IsChildOf(ignore))
                {
                    continue;
                }
                Bounds b = r.bounds;
                Vector3 local = inv * (b.center - center);
                if (Mathf.Abs(local.x) > half.x || Mathf.Abs(local.y) > half.y || Mathf.Abs(local.z) > half.z)
                {
                    continue;
                }
                hits++;
            }
            return hits;
        }

        /// <summary>The level being placed into: its collider-less props are the ones checked.</summary>
        internal static M_Level Scope;

        private static readonly Dictionary<M_Level, List<MeshRenderer>> seeOnly = new Dictionary<M_Level, List<MeshRenderer>>();

        /// <summary>Collider-less prop-sized renderers of the level being placed into, near this point.</summary>
        private static IEnumerable<MeshRenderer> Candidates(Vector3 point, float radius)
        {
            M_Level level = Scope;
            if (level == null)
            {
                yield break;
            }
            if (!seeOnly.TryGetValue(level, out List<MeshRenderer> list))
            {
                if (seeOnly.Count > 64)
                {
                    seeOnly.Clear();
                }
                list = new List<MeshRenderer>();
                foreach (MeshRenderer r in level.GetComponentsInChildren<MeshRenderer>())
                {
                    if (r == null || r.GetComponentInParent<Revive.BioChamberMarker>() != null || r.GetComponentInParent<VoteTerminalMarker>() != null)
                    {
                        continue;
                    }
                    Vector3 s = r.bounds.size;
                    float big = Mathf.Max(s.x, Mathf.Max(s.y, s.z));
                    // Prop-sized and standing up (flat decals, wires and level shells don't count).
                    if (big < 0.35f || big > 2.6f || s.y < 0.3f)
                    {
                        continue;
                    }
                    if (r.GetComponentInChildren<Collider>() != null || r.GetComponentInParent<Collider>() != null)
                    {
                        continue; // has collision, so the physics checks already see it
                    }
                    list.Add(r);
                }
                seeOnly[level] = list;
            }
            float r2 = radius * radius;
            foreach (MeshRenderer r in list)
            {
                if (r != null && r.enabled && r.gameObject.activeInHierarchy && (r.bounds.center - point).sqrMagnitude < r2)
                {
                    yield return r;
                }
            }
        }

        /// <summary>Whether a point is within reach of a door of the level, on about the same floor.</summary>
        internal static bool NearDoor(M_Level level, Vector3 point, float reach)
        {
            foreach ((Transform door, Vector3 middle) in DoorsIn(level))
            {
                if (door == null)
                {
                    continue;
                }
                Vector3 d = door.TransformPoint(middle) - point;
                if (Mathf.Abs(d.y) < 2.5f && new Vector2(d.x, d.z).magnitude < reach)
                {
                    return true;
                }
            }
            return false;
        }

        private static readonly Dictionary<M_Level, List<(Transform, Vector3)>> doors = new Dictionary<M_Level, List<(Transform, Vector3)>>();

        private static List<(Transform, Vector3)> DoorsIn(M_Level level)
        {
            if (level == null)
            {
                return new List<(Transform, Vector3)>();
            }
            if (!doors.TryGetValue(level, out List<(Transform, Vector3)> list))
            {
                if (doors.Count > 128)
                {
                    doors.Clear();
                }
                list = new List<(Transform, Vector3)>();
                foreach (UT_Door d in level.GetComponentsInChildren<UT_Door>(true))
                {
                    if (d != null)
                    {
                        // The door's own mesh middle is where people walk through, not its hinge.
                        Renderer r = d.GetComponentInChildren<Renderer>();
                        list.Add((d.transform, r != null ? d.transform.InverseTransformPoint(r.bounds.center) : Vector3.zero));
                    }
                }
                doors[level] = list;
            }
            return list;
        }

        /// <summary>
        /// How far a flat wall is behind a point, felt for at three heights and on both sides (m). False when
        /// any of the rays finds nothing or the wall isn't flat there, so the object wouldn't sit flush.
        /// </summary>
        internal static bool FlatWallBehind(Vector3 floor, Vector3 back, Vector3 side, float halfWidth, float reach, out float gap)
        {
            gap = 0f;
            float min = float.MaxValue, max = 0f;
            foreach (float h in new[] { 0.35f, 1.1f, 1.9f })
            {
                foreach (float s in new[] { -halfWidth, 0f, halfWidth })
                {
                    Vector3 from = floor + Vector3.up * h + side * s;
                    if (!Physics.Raycast(from, back, out RaycastHit hit, reach, ~0, QueryTriggerInteraction.Ignore) || !Blocks(hit.collider))
                    {
                        return false;
                    }
                    min = Mathf.Min(min, hit.distance);
                    max = Mathf.Max(max, hit.distance);
                }
            }
            gap = min;
            return max - min < 0.2f;
        }
    }
}
