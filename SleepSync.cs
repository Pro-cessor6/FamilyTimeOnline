// Gemeinsames Schlafen: Wer sich ins Bett legt, bleibt im dunklen Bildschirm, bis alle Spieler dieser Welt
// schlafen. Dann läuft die Nacht bei allen gleichzeitig. Technisch: Das Spiel blendet zum Schlafen ab und
// ruft danach die Nacht-Abläufe auf (Rückruf in FadeUI). Diesen Rückruf hält die Mod fest und gibt ihn erst
// frei, wenn alle schlafen. Aufstehen (F2) macht das Abblenden rückgängig.
// Dazu: Welpen-Zuwachs pro Nacht = 0,3 x 1,6 x Spielerzahl, begrenzt durch die Obergrenze des Raums.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class SleepSync
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static FieldInfo fPending, fCompletions, fGrowth;
        static MethodInfo mSetState;
        static GAT.BedManager bed;
        static readonly List<Action> held = new List<Action>();
        static int rageBefore = -1, lastRage = -1;
        static float originalGrowth = -1f;

        /// Liegt im Bett und wartet auf die anderen.
        public static bool Holding { get { return held.Count > 0; } }
        public static float HoldingSince { get; private set; }
        public static string LastInfo = "";

        static GAT.BedManager Bed()
        {
            if (bed != null) return bed;
            try
            {
                foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(typeof(GAT.BedManager)))
                {
                    var b = o as GAT.BedManager;
                    if (b != null && b.isActiveAndEnabled) { bed = b; break; }
                }
            }
            catch (Exception e) { Log.Write("Bett suchen: " + e.Message); }
            return bed;
        }

        static bool Ensure()
        {
            if (fPending != null && fCompletions != null) return true;
            fPending = typeof(GAT.BedManager).GetField("sleepTransitionPending", Any);
            fCompletions = typeof(GAT.FadeUI).GetField("fadeToBlackCompletions", Any);
            mSetState = typeof(family.GameSession).GetMethod("set_State", Any);
            fGrowth = typeof(Singleplayer).GetField("childGrowthMult", Any);
            if (fPending == null || fCompletions == null) Log.Write("Gemeinsames Schlafen: Spiel-Felder nicht gefunden");
            return fPending != null && fCompletions != null;
        }

        /// Jedes Bild: Schlaf-Übergang abfangen, solange noch jemand wach ist.
        /// othersInWorld = andere Spieler in derselben Welt.
        public static void Tick(bool othersInWorld)
        {
            try
            {
                // Wut-Punkte merken, um sie beim Aufstehen zurückzusetzen (Schlafen mit hungrigen Welpen zählt sonst doppelt)
                var wm = WolfRole.Mama;
                if (!Holding && wm != null) lastRage = wm.RagePoints;

                if (Holding || !othersInWorld || !Ensure()) return;
                var b = Bed(); var fade = GAT.World.fadeUI;
                if (b == null || fade == null) return;
                if (!(bool)fPending.GetValue(b)) return;
                var list = fCompletions.GetValue(fade) as List<Action>;
                if (list == null || list.Count == 0) return;
                held.AddRange(list);
                list.Clear();
                HoldingSince = Time.unscaledTime;
                rageBefore = lastRage;
                Log.Write("Schlafen: warte auf die anderen Spieler");
            }
            catch (Exception e) { Log.Write("Schlafen abfangen: " + e.Message); ReleaseAll(); }
        }

        /// Alle schlafen: Nacht starten.
        public static void ReleaseAll()
        {
            if (held.Count == 0) return;
            var copy = new List<Action>(held);
            held.Clear();
            Log.Write("Schlafen: alle schlafen, die Nacht beginnt");
            foreach (var a in copy)
            {
                try { a(); } catch (Exception e) { Log.Write("Nacht starten: " + e.Message); }
            }
        }

        /// Aufstehen: Abblenden rückgängig machen, weiterspielen.
        public static void WakeUp()
        {
            if (held.Count == 0) return;
            held.Clear();
            try
            {
                var b = Bed();
                if (b != null && fPending != null) fPending.SetValue(b, false);
                var s = family.GameSession.Instance;
                if (s != null && mSetState != null) mSetState.Invoke(s, new object[] { Enum.ToObject(typeof(family.GameSessionState), 5) });   // Playing
                var fade = GAT.World.fadeUI;
                if (fade != null) fade.FadeFromBlack(null);
                var wm = WolfRole.Mama;
                if (wm != null && rageBefore >= 0 && wm.RagePoints > rageBefore)
                {
                    var m = typeof(GAT.WolfMama).GetMethod("RestoreRagePoints", Any);
                    if (m != null) m.Invoke(wm, new object[] { rageBefore });
                }
                Log.Write("Schlafen: aufgestanden");
            }
            catch (Exception e) { Log.Write("Aufstehen: " + e.Message); }
        }

        /// Simulierender Spieler: Welpen-Zuwachs für die nächste Nacht einstellen.
        public static void ApplyGrowth(int players, int cap)
        {
            try
            {
                Ensure();
                var sp = GAT.World.singleplayer;
                if (sp == null || fGrowth == null) return;
                float cur = (float)fGrowth.GetValue(sp);
                if (originalGrowth < 0f) originalGrowth = cur;
                float want = Proto.GrowthPerPlayer * Mathf.Max(1, players);
                int count = 0;
                try { count = sp.GetCurrentChildCount(); } catch { }
                if (count > 0)
                {
                    float room = (cap - count) / (float)count;     // so viel Zuwachs passt noch unter die Obergrenze
                    want = Mathf.Clamp(Mathf.Min(want, room), 0f, want);
                }
                if (Mathf.Abs(cur - want) > 0.0001f)
                {
                    fGrowth.SetValue(sp, want);
                    LastInfo = players + L.T(" Spieler: +", " players: +") + Mathf.RoundToInt(want * 100f) + L.T(" % Welpen pro Nacht", " % pups per night") + (count > 0 ? " (" + count + "/" + cap + ")" : "");
                }
            }
            catch (Exception e) { Log.Write("Welpen-Zuwachs: " + e.Message); }
        }

        /// Verbindung weg: Originalwert des Spiels zurück, wartenden Schlaf freigeben.
        public static void Reset()
        {
            ReleaseAll();
            try
            {
                var sp = GAT.World.singleplayer;
                if (sp != null && fGrowth != null && originalGrowth >= 0f) fGrowth.SetValue(sp, originalGrowth);
            }
            catch { }
            LastInfo = "";
        }
    }
}
