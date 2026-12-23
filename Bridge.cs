// Alle Zugriffe auf den Spielcode an einer Stelle. Jede Methode fängt Fehler ab,
// damit ein Spiel-Update die Mod nicht komplett lahmlegt.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class Bridge
    {
        const int UiTag = 77; // eigener Grund-Wert für die Sperrlisten des Spiels
        static readonly HashSet<string> reported = new HashSet<string>();
        static readonly List<GAT.Handle> testPups = new List<GAT.Handle>();
        static int spiralIndex = 30;
        static bool uiModeOn;

        static void Report(string where, Exception e)
        {
            if (reported.Add(where)) Log.Write("Spielzugriff '" + where + "' fehlgeschlagen: " + e.GetType().Name + ": " + e.Message);
        }

        public static string BuildId()
        {
            try
            {
                string p = typeof(GAT.World).Assembly.Location;
                using (var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return "csharp-" + f.Length;
            }
            catch (Exception e) { Report("BuildId", e); return "unbekannt"; }
        }

        public static bool IsPlaying()
        {
            try { return IsPlayingRaw(); } catch (Exception e) { Report("IsPlaying", e); return false; }
        }
        static bool IsPlayingRaw()
        {
            var s = family.GameSession.Instance;
            return s != null && s.IsPlaying;
        }

        public static int Seed()
        {
            try { return SeedRaw(); } catch (Exception e) { Report("Seed", e); return 0; }
        }
        static int SeedRaw()
        {
            var s = family.GameSession.Instance;
            return s != null && s.HasConfiguration ? s.Seed : 0;
        }

        public static float HeadOffset()
        {
            try { return HeadOffsetRaw(); } catch (Exception e) { Report("HeadOffset", e); return Avatar.EyeHeight; }
        }
        static float HeadOffsetRaw()
        {
            var pc = GAT.World.playerController;
            return pc != null ? pc.CurrentHeadOffset : Avatar.EyeHeight;
        }

        /// Zeigt den Mauszeiger und sperrt die Spielsteuerung, solange das Mod-Fenster offen ist.
        public static void SetUiMode(bool on)
        {
            if (uiModeOn == on) return;
            uiModeOn = on;
            try { SetUiModeRaw(on); } catch (Exception e) { Report("SetUiMode", e); }
        }
        static void SetUiModeRaw(bool on)
        {
            var cursor = GAT.PlayerController.showCursor;
            var controls = GAT.PlayerController.disableAllControls;
            var c = (GAT.PlayerController.ReasonToShowCursor)UiTag;
            var d = (GAT.PlayerController.ReasonToDisableAllControls)UiTag;
            if (on) { cursor.Add(c); controls.Add(d); }
            else { cursor.Remove(c); controls.Remove(d); }
        }

        /// Sperrt die Steuerung, solange der eigene Welpe getragen wird.
        public static void SetCarriedLock(bool on)
        {
            try
            {
                var d = (GAT.PlayerController.ReasonToDisableAllControls)(UiTag + 2);
                if (on) GAT.PlayerController.disableAllControls.Add(d); else GAT.PlayerController.disableAllControls.Remove(d);
            }
            catch (Exception e) { Report("SetCarriedLock", e); }
        }

        static int pupTemplate = -2;
        /// Vorlage der Welpen (wie das Spiel sie für neue Welpen benutzt), -1 wenn nicht verfügbar.
        public static int PupTemplate()
        {
            if (pupTemplate != -2) return pupTemplate;
            try
            {
                var sp = GAT.World.singleplayer;
                MethodInfo mi = typeof(Singleplayer).GetMethod("TryGetSpawnTemplateIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                object[] args = { 0 };
                if (sp != null && mi != null && (bool)mi.Invoke(sp, args)) pupTemplate = (int)args[0];
            }
            catch (Exception e) { Report("PupTemplate", e); }
            return pupTemplate == -2 ? -1 : pupTemplate;
        }
        public static void ForgetPupTemplate() { pupTemplate = -2; }

        /// Sperrt die Steuerung während des Rauswurf-Effekts (eigener Grund-Wert, unabhängig vom Mod-Fenster).
        public static void SetPunishMode(bool on)
        {
            try
            {
                var d = (GAT.PlayerController.ReasonToDisableAllControls)(UiTag + 1);
                if (on) GAT.PlayerController.disableAllControls.Add(d); else GAT.PlayerController.disableAllControls.Remove(d);
            }
            catch (Exception e) { Report("SetPunishMode", e); }
        }

        public static string SessionsFolder()
        {
            try { return GAT.WorldSerializer.GetSessionsFolder(); } catch (Exception e) { Report("SessionsFolder", e); return null; }
        }

        /// Speichert die laufende Welt unter dem Namen. Ruft done(true/false) im Hauptthread auf.
        public static bool SaveWorld(string name, Action<bool> done)
        {
            try { return SaveWorldRaw(name, done); } catch (Exception e) { Report("SaveWorld", e); return false; }
        }
        static bool SaveWorldRaw(string name, Action<bool> done)
        {
            var ws = GAT.World.worldSerializer;
            if (ws == null || ws.IsBusy) return false;
            string previous = ws.LastSaveName;
            ws.Save(name, ok =>
            {
                // Der Host soll danach weiter in seinen eigenen Spielstand speichern
                try
                {
                    var p = typeof(GAT.WorldSerializer).GetProperty("LastSaveName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (p != null && p.CanWrite) p.SetValue(ws, previous, null);
                }
                catch (Exception e) { Report("RestoreSaveName", e); }
                done(ok);
            });
            return true;
        }

        public static bool LoadWorld(string name)
        {
            try { return LoadWorldRaw(name); } catch (Exception e) { Report("LoadWorld", e); return false; }
        }
        static bool LoadWorldRaw(string name)
        {
            var s = family.GameSession.Instance;
            if (s == null || s.IsTransitioning) return false;
            s.LoadGame(name);
            return true;
        }

        // ---------- Welpen-Belastungstest ----------

        public static int InstanceCount()
        {
            try { return InstanceCountRaw(); } catch (Exception e) { Report("InstanceCount", e); return -1; }
        }
        static int InstanceCountRaw() { var g = GAT.World.gat; return g != null ? g.instanceCount : -1; }

        public static int TestPupCount { get { return testPups.Count; } }

        static void Spiral(int n, out int x, out int z)
        {
            if (n == 0) { x = 0; z = 0; return; }
            int k = (int)Math.Ceiling((Math.Sqrt(n + 1) - 1) / 2);
            int t = 2 * k + 1, m = t * t; t -= 1;
            if (n >= m - t) { x = k - (m - n); z = -k; return; }
            m -= t;
            if (n >= m - t) { x = -k; z = -k + (m - n); return; }
            m -= t;
            if (n >= m - t) { x = -k + (m - n); z = k; return; }
            x = k; z = k - (m - n - t);
        }

        /// Erzeugt Welpen in einer Spirale um den Mittelpunkt. Gibt null zurück oder eine Fehlermeldung.
        public static string SpawnPups(int count, Vector3 center, out int created)
        {
            created = 0;
            try { return SpawnPupsRaw(count, center, out created); }
            catch (Exception e) { Report("SpawnPups", e); return e.GetType().Name + ": " + e.Message; }
        }
        static string SpawnPupsRaw(int count, Vector3 center, out int created)
        {
            created = 0;
            var gat = GAT.World.gat; var sp = GAT.World.singleplayer;
            if (gat == null || sp == null) return L.T("Spielwelt nicht bereit", "Game world not ready");
            MethodInfo mi = typeof(Singleplayer).GetMethod("TryGetSpawnTemplateIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi == null) return L.T("Welpen-Vorlage nicht gefunden (Spielversion geändert?)", "Pup template not found (game version changed?)");
            object[] args = { 0 };
            if (!(bool)mi.Invoke(sp, args)) return L.T("Welpen-Vorlage nicht verfügbar", "Pup template not available");
            int template = (int)args[0];

            var hf = GAT.World.heightfield;
            var matrices = new Matrix4x4[count];
            for (int i = 0; i < count; i++)
            {
                int gx, gz; Spiral(spiralIndex++, out gx, out gz);
                float x = center.x + gx * 0.6f, z = center.z + gz * 0.6f, y = center.y;
                try { if (hf != null) y = hf.GetWorldHeight(x, z) + 0.15f; } catch { }
                matrices[i] = Matrix4x4.TRS(new Vector3(x, y, z), Quaternion.Euler(0, (spiralIndex * 47) % 360, 0), Vector3.one);
            }
            GAT.Handle[] handles = gat.CreateInstances(matrices, template, null);
            if (handles == null || handles.Length == 0) return L.T("Das Spiel hat keine weiteren Welpen angenommen (Grenze erreicht?)", "The game accepted no more pups (limit reached?)");
            foreach (var h in handles) if (!h.isNull) { testPups.Add(h); created++; }
            if (created < count) return L.T("Nur " + created + " von " + count + " erzeugt (Grenze erreicht?)", "Only " + created + " of " + count + " spawned (limit reached?)");
            return null;
        }

        public static string DeleteTestPups()
        {
            try { return DeleteTestPupsRaw(); } catch (Exception e) { Report("DeleteTestPups", e); return e.Message; }
        }
        static string DeleteTestPupsRaw()
        {
            var gat = GAT.World.gat;
            if (gat == null) return L.T("Spielwelt nicht bereit", "Game world not ready");
            int n = testPups.Count;
            if (n > 0) gat.DeleteInstances(testPups.ToArray());
            testPups.Clear(); spiralIndex = 30;
            return n + L.T(" Test-Welpen entfernt", " test pups removed");
        }

        public static void ForgetTestPups() { testPups.Clear(); spiralIndex = 30; }

        // ---------- Was trägt der Spieler? ----------
        // Laut Spieldaten: handSlot = Gegenstand vorne in den Händen (Mitte),
        // carrySlots = zwei Schulterplätze; der gespiegelte (mirrorCarryInfo) ist links.
        static FieldInfo fHandSlot, fCarrySlots;

        static bool Occupied(GAT.HandService.CarrySlot s)
        {
            return s != null && (!s.activeInstance.isNull || s.activeRigid != null);
        }

        public static byte CarryFlags()
        {
            try { return CarryFlagsRaw(); } catch (Exception e) { Report("CarryFlags", e); return 0; }
        }
        static byte CarryFlagsRaw()
        {
            var hs = GAT.PlayerController.hand;
            if (hs == null) return 0;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            if (fHandSlot == null) fHandSlot = typeof(GAT.HandService).GetField("handSlot", bf);
            if (fCarrySlots == null) fCarrySlots = typeof(GAT.HandService).GetField("carrySlots", bf);
            byte flags = 0;
            if (fHandSlot != null && Occupied(fHandSlot.GetValue(hs) as GAT.HandService.CarrySlot)) flags |= Proto.FlagCarryHand;
            var slots = fCarrySlots != null ? fCarrySlots.GetValue(hs) as GAT.HandService.CarrySlot[] : null;
            if (slots != null)
                foreach (var s in slots)
                    if (Occupied(s)) flags |= s.mirrorCarryInfo ? Proto.FlagCarryLeft : Proto.FlagCarryRight;
            return flags;
        }

        public static bool IsSleeping()
        {
            try { var s = family.GameSession.Instance; return s != null && s.IsSleeping; }
            catch (Exception e) { Report("IsSleeping", e); return false; }
        }
    }
}
