using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Crew.World
{
    // Spots picked by hand in the dev pack's placement editor. Rooms listed here skip the automatic search,
    // and only rooms with a vote spot get a vote terminal beside their game terminal.
    internal static class HandPlaced
    {
        internal const string Vote = "vote";
        internal const string Pod = "pod";

        internal struct Spot
        {
            public Vector3 Position;
            public float Yaw;
        }

        private static Dictionary<string, Spot> shipped;

        internal static readonly Dictionary<string, Spot> Local = new Dictionary<string, Spot>();

        internal static string Key(M_Level level, string kind) => RoomName(level) + " " + kind;

        internal static string RoomName(M_Level level) => level.name.Replace("(Clone)", "").Trim();

        internal static bool TryGet(M_Level level, string kind, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (level == null)
            {
                return false;
            }
            string key = Key(level, kind);
            if (!Local.TryGetValue(key, out Spot spot) && !Shipped().TryGetValue(key, out spot))
            {
                return false;
            }
            position = level.transform.TransformPoint(spot.Position);
            rotation = Quaternion.Euler(0f, level.transform.eulerAngles.y + spot.Yaw, 0f);
            return true;
        }

        internal static bool Has(M_Level level, string kind)
        {
            if (level == null)
            {
                return false;
            }
            string key = Key(level, kind);
            return Local.ContainsKey(key) || Shipped().ContainsKey(key);
        }

        internal static Spot ToLocal(M_Level level, Transform t)
        {
            return new Spot
            {
                Position = level.transform.InverseTransformPoint(t.position),
                Yaw = Mathf.Repeat(t.eulerAngles.y - level.transform.eulerAngles.y, 360f),
            };
        }

        internal static Dictionary<string, Spot> Parse(IEnumerable<string> lines)
        {
            Dictionary<string, Spot> spots = new Dictionary<string, Spot>();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                {
                    continue;
                }
                string[] p = line.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 6
                    || !float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                    || !float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)
                    || !float.TryParse(p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float yaw))
                {
                    continue;
                }
                spots[p[0] + " " + p[1]] = new Spot { Position = new Vector3(x, y, z), Yaw = yaw };
            }
            return spots;
        }

        internal static string Format(string key, Spot s)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} {1:0.###} {2:0.###} {3:0.###} {4:0.#}", key, s.Position.x, s.Position.y, s.Position.z, s.Yaw);
        }

        private static Dictionary<string, Spot> Shipped()
        {
            if (shipped != null)
            {
                return shipped;
            }
            shipped = new Dictionary<string, Spot>();
            try
            {
                using (Stream s = typeof(HandPlaced).Assembly.GetManifestResourceStream("Crew.Placements.txt"))
                {
                    if (s != null)
                    {
                        using (StreamReader reader = new StreamReader(s))
                        {
                            shipped = Parse(reader.ReadToEnd().Split('\n'));
                        }
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't read the hand-placed spots: " + e.Message);
            }
            return shipped;
        }
    }
}
