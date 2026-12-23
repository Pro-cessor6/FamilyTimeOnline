// Glättung für gespiegelte Objekte (Interpolation zwischen den letzten zwei Netz-Positionen).
// Angezeigt wird mit kleiner Verzögerung (Delay), damit immer zwei Stützpunkte vorhanden sind.
using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    public class SmoothTrack
    {
        public float T0, T1;
        public Vector3 P0, P1, Shown;
        public Quaternion Q0, Q1, ShownRot;
        public float Scale = 1f;
        public bool Active;
    }

    public class Smoother<TKey>
    {
        public const float Delay = 0.12f;         // Anzeige-Verzögerung in Sekunden (10 Updates/s plus etwas Puffer für Netz-Schwankungen)
        const float Stale = 0.25f;                // Sicherheitsgrenze: spätestens dann ist eine Überblendung beendet
        const float SnapDistSq = 25f;             // über 5 m: springen statt gleiten
        const float MaxExtrapolate = 1.0f;        // nicht über das letzte Ziel hinaus (sonst Rückfedern beim Anhalten)

        readonly Dictionary<TKey, SmoothTrack> tracks = new Dictionary<TKey, SmoothTrack>();
        readonly List<TKey> active = new List<TKey>();
        readonly List<TKey> done = new List<TKey>();

        public int Count { get { return tracks.Count; } }
        public int Moving { get { return active.Count; } }

        /// Neue Netz-Position. Gibt true zurück, wenn sofort gesetzt werden soll (neu oder weiter Sprung).
        public bool Push(TKey key, Vector3 p, Quaternion q, float scale, float now)
        {
            SmoothTrack t;
            if (!tracks.TryGetValue(key, out t))
            {
                t = new SmoothTrack { T0 = now, T1 = now, P0 = p, P1 = p, Shown = p, Q0 = q, Q1 = q, ShownRot = q, Scale = scale };
                tracks[key] = t;
                return true;
            }
            t.Scale = scale;
            if ((p - t.Shown).sqrMagnitude > SnapDistSq)
            {
                t.T0 = now; t.T1 = now; t.P0 = p; t.P1 = p; t.Q0 = q; t.Q1 = q; t.Shown = p; t.ShownRot = q;
                return true;
            }
            bool same = (p - t.P1).sqrMagnitude < 1e-8f && Mathf.Abs(Quaternion.Dot(q, t.Q1)) > 0.999999f;
            if (same) { if (!t.Active) t.T1 = now; return false; }   // unverändert: laufende Überblendung zu Ende bringen
            // Immer von der aktuellen Anzeige aus weiterblenden: keine Sprünge, wenn Pakete früh oder spät kommen.
            // Das neue Ziel wird Delay Sekunden nach Ankunft erreicht.
            t.P0 = t.Shown; t.Q0 = t.ShownRot; t.T0 = now - Delay;
            t.P1 = p; t.Q1 = q; t.T1 = now;
            if (!t.Active) { t.Active = true; active.Add(key); }
            return false;
        }

        /// Pro Bild aufrufen. apply(key, position, rotation, scale) setzt die Anzeige.
        public void Tick(float now, System.Func<TKey, Vector3, Quaternion, float, bool> apply)
        {
            float rt = now - Delay;
            done.Clear();
            for (int i = 0; i < active.Count; i++)
            {
                TKey key = active[i];
                SmoothTrack t;
                if (!tracks.TryGetValue(key, out t)) { done.Add(key); continue; }
                float span = t.T1 - t.T0;
                float a = span > 1e-4f ? (rt - t.T0) / span : 1f;
                if (a < 0f) a = 0f;
                bool finished = a >= MaxExtrapolate || now - t.T1 > Stale;
                Vector3 p; Quaternion q;
                if (finished) { p = t.P1; q = t.Q1; }
                else
                {
                    if (a > MaxExtrapolate) a = MaxExtrapolate;
                    p = Vector3.LerpUnclamped(t.P0, t.P1, a);
                    q = Quaternion.Slerp(t.Q0, t.Q1, Mathf.Clamp01(a));
                }
                t.Shown = p; t.ShownRot = q;
                if (!apply(key, p, q, t.Scale)) { finished = true; tracks.Remove(key); }
                if (finished) { t.Active = false; done.Add(key); }
            }
            if (done.Count > 0)
            {
                var keep = new List<TKey>(active.Count);
                var gone = new HashSet<TKey>(done);
                foreach (var k in active) if (!gone.Contains(k)) keep.Add(k);
                active.Clear(); active.AddRange(keep);
            }
        }

        public void Remove(TKey key) { tracks.Remove(key); }
        public void Clear() { tracks.Clear(); active.Clear(); }
    }
}
