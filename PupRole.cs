// Spieler als Welpe.
// - Der simulierende Spieler sucht für jeden Welpen-Spieler einen Welpen in der Nähe (oder erzeugt einen),
//   schaltet dessen eigene Bewegung und Kollision ab und setzt ihn jedes Bild an die Stelle des Spielers.
//   Über den normalen Welpen-Abgleich sehen ihn alle anderen dort.
// - Hebt jemand diesen Welpen hoch, steuert der Simulierende ihn nicht mehr: Der Welpen-Spieler kann sich
//   dann nicht bewegen, seine Kamera fährt im Welpen mit. Beim Absetzen steht er dort, wo der Welpe landet.
// - Beim Welpen-Spieler selbst sitzt die Kamera auf Welpenhöhe.
// Der Simulierende verteilt die Zuordnung (Spieler -> Welpe, getragen ja/nein) als Edit 40 an alle.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class PupRole
    {
        public const byte EditPupLinks = 40;
        public const float EyeHeight = 0.6f, CrouchEye = 0.4f;
        const float BehindPlayer = 0.35f;      // Welpe etwas hinter der Kamera, damit man nicht in seinem Kopf steckt
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        public class Link
        {
            public ushort Sim;                 // Nummer des Welpen beim Simulierenden
            public bool Carried;
            public float Scale = 1f;
            public Vector3 Cur; public float Yaw; public bool HasCur;
        }

        /// Zuordnung, wie sie der Simulierende zuletzt verteilt hat (bei ihm selbst: seine eigene).
        public static readonly Dictionary<int, Link> Links = new Dictionary<int, Link>();
        /// Gehören die Nummern in Links zu meiner eigenen Welt (ich simuliere)?
        public static bool IsSimLocal;
        static float nextSend, nextFlags;
        static string lastSent = "";
        public static string Info = "";

        // ---------------------------------------------------------------- Simulierender Spieler

        /// players: Welpen-Spieler in dieser Welt mit Fußposition und Blickrichtung.
        public static void TickSim(Dictionary<int, KeyValuePair<Vector3, float>> players, float dt, Action<byte[], int> sendEdit)
        {
            var gat = GAT.World.gat;
            if (gat == null) return;
            // nicht mehr gebrauchte Welpen freigeben
            var gone = new List<int>();
            foreach (var kv in Links) if (!players.ContainsKey(kv.Key)) gone.Add(kv.Key);
            foreach (int id in gone) { Release(gat, Links[id]); Links.Remove(id); }

            bool flagsNow = Time.unscaledTime >= nextFlags;
            if (flagsNow) nextFlags = Time.unscaledTime + 0.5f;
            foreach (var kv in players)
            {
                Link l;
                if (!Links.TryGetValue(kv.Key, out l) || !gat.IsHandleValid(new GAT.Handle { stableIndex = l.Sim }))
                {
                    l = Assign(gat, kv.Value.Key);
                    if (l == null) continue;
                    Links[kv.Key] = l;
                }
                var h = new GAT.Handle { stableIndex = l.Sim };
                l.Carried = Sync.IsHeldOnSim(l.Sim);
                if (l.Carried) { l.HasCur = false; continue; }
                if (flagsNow)
                {
                    try { gat.SetInstanceFlag(h, GAT.GAT.InstanceFlags.Movement, false); gat.SetInstanceFlag(h, GAT.GAT.InstanceFlags.Collision, false); } catch { }
                }
                float yaw = kv.Value.Value;
                Vector3 feet = kv.Value.Key - Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * BehindPlayer;
                if (!l.HasCur || (feet - l.Cur).sqrMagnitude > 25f) { l.Cur = feet; l.Yaw = yaw; l.HasCur = true; }
                else
                {
                    l.Cur = Vector3.Lerp(l.Cur, feet, 1f - Mathf.Exp(-16f * dt));
                    float dy = ((yaw - l.Yaw) % 360f + 540f) % 360f - 180f;
                    l.Yaw += dy * (1f - Mathf.Exp(-12f * dt));
                }
                gat.SetInstanceMatrix(h, Matrix4x4.TRS(l.Cur, Quaternion.Euler(0f, l.Yaw, 0f), new Vector3(l.Scale, l.Scale, l.Scale)), false, false);
            }
            Sync.SetNoCollide(Links);

            // Zuordnung verteilen (bei Änderung sofort, sonst jede Sekunde)
            var sb = new System.Text.StringBuilder();
            foreach (var kv in Links) sb.Append(kv.Key).Append(':').Append(kv.Value.Sim).Append(kv.Value.Carried ? "c" : "").Append(';');
            string state = sb.ToString();
            if (state != lastSent || Time.unscaledTime >= nextSend)
            {
                lastSent = state; nextSend = Time.unscaledTime + 1f;
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(EditPupLinks); w.Write((byte)Math.Min(Links.Count, 64));
                    int n = 0;
                    foreach (var kv in Links) { if (n++ >= 64) break; w.Write(kv.Key); w.Write(kv.Value.Sim); w.Write(kv.Value.Carried); }
                    w.Flush();
                    sendEdit(ms.GetBuffer(), (int)ms.Length);
                }
            }
            IsSimLocal = true;
            Info = Links.Count > 0 ? Links.Count + L.T(" Welpen-Spieler", " pup players") : "";
        }

        /// Welpe in der Nähe übernehmen, sonst einen neuen erzeugen.
        static Link Assign(GAT.GAT gat, Vector3 feet)
        {
            int template = Bridge.PupTemplate();
            if (template < 0) { Info = L.T("Welpen-Vorlage nicht gefunden", "Pup template not found"); return null; }
            var used = new HashSet<ushort>();
            foreach (var kv in Links) used.Add(kv.Value.Sim);
            int n = gat.instanceCount;
            Matrix4x4[] mats = n > 0 && n <= 65535 ? gat.GetInstanceMatricesImmediate(0, n, false) : null;
            GAT.Handle best = GAT.Handle.Null; float bestD = 20f * 20f, scale = 1f;
            if (mats != null)
                for (int phys = 0; phys < n && phys < mats.Length; phys++)
                {
                    if (gat.GetTemplateIndexFromPhysical((ushort)phys) != template) continue;
                    GAT.Handle h = gat.GetHandle((ushort)phys);
                    if (h.isNull || used.Contains(h.stableIndex) || Sync.IsHeldOnSim(h.stableIndex)) continue;
                    Matrix4x4 m = mats[phys];
                    float d = (new Vector3(m.m03, m.m13, m.m23) - feet).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = h; scale = new Vector3(m.m00, m.m10, m.m20).magnitude; }
                }
            if (best.isNull)
            {
                best = gat.CreateInstance(Matrix4x4.TRS(feet, Quaternion.identity, Vector3.one), template, null);
                scale = 1f;
                if (best.isNull) { Info = L.T("Kein Welpe frei (Grenze erreicht?)", "No pup available (limit reached?)"); return null; }
                Log.Write("Welpen-Spieler: neuen Welpen erzeugt");
            }
            if (scale < 0.05f || scale > 20f) scale = 1f;
            return new Link { Sim = best.stableIndex, Scale = scale };
        }

        static void Release(GAT.GAT gat, Link l)
        {
            try
            {
                var h = new GAT.Handle { stableIndex = l.Sim };
                if (!gat.IsHandleValid(h)) return;
                gat.SetInstanceFlag(h, GAT.GAT.InstanceFlags.Collision, true);
                gat.SetInstanceFlag(h, GAT.GAT.InstanceFlags.Movement, true);
            }
            catch (Exception e) { Log.Write("Welpe freigeben: " + e.Message); }
        }

        /// Rolle wechselt (kein Simulierender mehr): alle Welpen zurückgeben.
        public static void ReleaseAll()
        {
            var gat = GAT.World.gat;
            if (gat != null) foreach (var l in Links.Values) Release(gat, l);
            Links.Clear(); lastSent = ""; Info = ""; IsSimLocal = false;
            Sync.SetNoCollide(Links);
        }

        // ---------------------------------------------------------------- Alle: Zuordnung empfangen

        public static void ApplyEdit(BinaryReader r, bool fromSim, bool iAmSim)
        {
            if (!fromSim || iAmSim) return;
            IsSimLocal = false;
            int n = r.ReadByte();
            var next = new Dictionary<int, Link>();
            for (int i = 0; i < n; i++)
            {
                int pid = r.ReadInt32(); ushort sim = r.ReadUInt16(); bool carried = r.ReadBoolean();
                next[pid] = new Link { Sim = sim, Carried = carried };
            }
            Links.Clear();
            foreach (var kv in next) Links[kv.Key] = kv.Value;
            Sync.SetNoCollide(Links);
        }

        // ---------------------------------------------------------------- Der Welpen-Spieler selbst

        static float savedHead = -1f, savedCrouch = -1f;
        static FieldInfo fHead, fCrouch;
        public static bool Small { get { return savedHead >= 0f; } }

        /// Kamera auf Welpenhöhe (bzw. zurück).
        public static void SetSmall(bool on)
        {
            try
            {
                var pc = GAT.World.playerController;
                if (pc == null) return;
                if (fHead == null) { fHead = typeof(GAT.PlayerController).GetField("headOffset", Any); fCrouch = typeof(GAT.PlayerController).GetField("crouchOffset", Any); }
                if (fHead == null || fCrouch == null) return;
                if (on && savedHead < 0f)
                {
                    savedHead = (float)fHead.GetValue(pc); savedCrouch = (float)fCrouch.GetValue(pc);
                    fHead.SetValue(pc, EyeHeight); fCrouch.SetValue(pc, Mathf.Min(CrouchEye, savedCrouch));
                }
                else if (!on && savedHead >= 0f)
                {
                    fHead.SetValue(pc, savedHead); fCrouch.SetValue(pc, savedCrouch);
                    savedHead = savedCrouch = -1f;
                }
            }
            catch (Exception e) { Log.Write("Welpen-Kamera: " + e.Message); }
        }

        /// Welt neu geladen: der Spieler-Controller ist neu, die gemerkten Werte gelten nicht mehr.
        public static void WorldChanged() { savedHead = savedCrouch = -1f; Links.Clear(); lastSent = ""; }

        // Position des eigenen Welpen (für die Kamera beim Getragenwerden)
        static Vector3 carriedPos; static bool carriedKnown, carriedRequest;
        public static Vector3 CarriedPos { get { return carriedPos; } }
        public static bool CarriedKnown { get { return carriedKnown; } }

        public static void PollCarriedPos(ushort simId, bool iAmSim)
        {
            if (carriedRequest) return;
            var gat = GAT.World.gat;
            if (gat == null) return;
            GAT.Handle h = iAmSim ? new GAT.Handle { stableIndex = simId } : Sync.LocalHandleFor(simId);
            if (h.isNull || !gat.IsHandleValid(h)) return;
            carriedRequest = true;
            gat.GetInstanceMatrixAsync(h, m =>
            {
                carriedRequest = false;
                if (!m.HasValue) return;
                Matrix4x4 v = m.Value;
                carriedPos = new Vector3(v.m03, v.m13, v.m23); carriedKnown = true;
            });
        }

        public static void ForgetCarried() { carriedKnown = false; }
    }
}
