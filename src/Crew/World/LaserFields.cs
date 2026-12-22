using System.Collections.Generic;
using Crew.Net;
using UnityEngine;

namespace Crew.World
{
    // Syncs the Habitation Labs security field
    public class LaserFields : MonoBehaviour
    {
        private const string FieldKillType = "laserfield";
        private const float PollInterval = 0.25f;
        private const float ScanInterval = 1f;
        private const float StillDistance = 0.005f;
        private const float DoneAfter = 2f;

        private class Track
        {
            public Vector3 lastPos;
            public bool moved;
            public float stillFor;
        }

        private readonly Dictionary<UT_InstantDeath, Track> fields = new Dictionary<UT_InstantDeath, Track>();
        private float pollTimer;
        private float scanTimer;

        internal static bool IsField(Component c)
        {
            if (c == null)
            {
                return false;
            }
            UT_InstantDeath death = c.GetComponent<UT_InstantDeath>();
            return death != null && death.type == FieldKillType;
        }

        private void Update()
        {
            if (!NetSession.InLobbyRun)
            {
                fields.Clear();
                return;
            }
            scanTimer -= Time.deltaTime;
            if (scanTimer <= 0f)
            {
                scanTimer = ScanInterval;
                foreach (UT_InstantDeath death in FindObjectsByType<UT_InstantDeath>(FindObjectsSortMode.None))
                {
                    if (death != null && death.type == FieldKillType && !fields.ContainsKey(death))
                    {
                        fields[death] = new Track { lastPos = death.transform.position };
                    }
                }
            }
            pollTimer -= Time.deltaTime;
            if (pollTimer > 0f || fields.Count == 0)
            {
                return;
            }
            float dt = PollInterval - pollTimer;
            pollTimer = PollInterval;
            foreach (var pair in new List<KeyValuePair<UT_InstantDeath, Track>>(fields))
            {
                UT_InstantDeath death = pair.Key;
                Track t = pair.Value;
                if (death == null || !death.gameObject.activeInHierarchy)
                {
                    fields.Remove(death);
                    continue;
                }
                Vector3 pos = death.transform.position;
                float step = (pos - t.lastPos).magnitude;
                t.lastPos = pos;
                if (step > 50f)
                {
                    continue;
                }
                if (step > StillDistance)
                {
                    t.moved = true;
                    t.stillFor = 0f;
                    continue;
                }
                if (!t.moved)
                {
                    continue;
                }
                t.stillFor += dt;
                if (t.stillFor >= DoneAfter)
                {
                    Plugin.Log.LogInfo("Security field finished its sweep, switching it off: " + ButtonSync.ObjectId(death));
                    fields.Remove(death);
                    death.gameObject.SetActive(false);
                }
            }
        }
    }
}
