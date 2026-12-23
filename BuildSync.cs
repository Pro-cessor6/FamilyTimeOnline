// Live-Abgleich von Gebäuden (fertige Bauteile) und Bauplänen (blaue Vorschauen).
// - Der simulierende Spieler schickt bei jeder Änderung ein vollständiges Abbild; die anderen gleichen sich daran an.
// - Spiegelnde Spieler schicken ihre eigenen Änderungen als einzelne Ereignisse; der Simulierende übernimmt sie,
//   seine Welpen bauen die Pläne, und das nächste Abbild verteilt das Ergebnis an alle.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public struct BuildEntry
    {
        public int T; public int X, Y, Z; public byte R;
        public long Key { get { return ((long)(T & 0xFFF) << 52) ^ ((long)(X & 0xFFFF) << 34) ^ ((long)(Y & 0xFFFF) << 18) ^ ((long)(Z & 0xFFFF) << 2) ^ R; } }
        public void Write(BinaryWriter w) { w.Write(T); w.Write(X); w.Write(Y); w.Write(Z); w.Write(R); }
        public static BuildEntry Read(BinaryReader r) { return new BuildEntry { T = r.ReadInt32(), X = r.ReadInt32(), Y = r.ReadInt32(), Z = r.ReadInt32(), R = r.ReadByte() }; }
    }

    public static class BuildSync
    {
        const int Unset = -2147483647;
        const byte KSnapshot = 1, KPartAdd = 2, KPartRemove = 3, KPlanAdd = 4, KPlanRemove = 5;

        // Spiel-Zugriffe (teilweise privat, daher per Reflection)
        static MethodInfo mGetPlaced, mTryCreate, mCreatePlan, mRemovePlan;
        static PropertyInfo pKeyT, pKeyPos, pKeyRot;
        static FieldInfo fPlans;
        static object[] createDefaults;
        static bool hooked; static object hookedOn;
        static bool ready, failed;

        // Zustand
        static readonly Dictionary<long, BuildEntry> knownParts = new Dictionary<long, BuildEntry>();
        static readonly Dictionary<long, BuildEntry> knownPlans = new Dictionary<long, BuildEntry>();
        static readonly Dictionary<long, float> recentLocal = new Dictionary<long, float>();
        static int lastPartVersion = Unset, lastPlanVersion = Unset;
        static bool applying;
        static float nextSnapshot, nextCheck;
        static readonly MemoryStream ms = new MemoryStream();
        public static int Parts, Plans, SentEdits, AppliedEdits;
        public static string Error = "";

        static void Fail(string what, Exception e)
        {
            if (!failed) Log.Write("Bau-Abgleich aus (" + what + "): " + (e == null ? "" : e.GetType().Name + ": " + e.Message));
            failed = true; Error = what;
        }

        static bool Ensure()
        {
            if (failed) return false;
            if (ready) return true;
            try
            {
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type bpm = typeof(GAT.BuildPartManager), bplm = typeof(GAT.BuildPlanManager);
                mGetPlaced = bpm.GetMethod("GetPlacedParts", bf, null, Type.EmptyTypes, null);
                foreach (var m in bpm.GetMethods(bf)) if (m.Name == "TryCreateBuildPart" && m.GetParameters().Length >= 4) mTryCreate = m;
                foreach (var m in bplm.GetMethods(bf))
                {
                    if (m.Name == "CreateBuildPlan" && m.GetParameters().Length == 4) mCreatePlan = m;
                    if (m.Name == "RemoveBuildPlan" && m.GetParameters().Length == 1) mRemovePlan = m;
                }
                fPlans = bplm.GetField("activeBuildPlans", bf);
                if (mGetPlaced == null || mTryCreate == null || mCreatePlan == null || mRemovePlan == null || fPlans == null)
                { Fail("Spielfunktionen nicht gefunden", null); return false; }
                Type keyType = mGetPlaced.ReturnType.GetGenericArguments()[0];
                pKeyT = keyType.GetProperty("TemplateIndex", bf); pKeyPos = keyType.GetProperty("Position", bf); pKeyRot = keyType.GetProperty("Rotation", bf);
                if (pKeyT == null || pKeyPos == null || pKeyRot == null) { Fail("Bauteil-Schlüssel unbekannt", null); return false; }
                ParameterInfo[] ps = mTryCreate.GetParameters();
                createDefaults = new object[ps.Length];
                // Standardwerte laut Spielcode: rigidCollision = null, paintHue = -1, adoptedLightId = -1, useSavedCellHeight = false
                for (int i = 4; i < ps.Length; i++)
                {
                    Type pt = ps[i].ParameterType;
                    if (pt == typeof(float)) createDefaults[i] = -1f;
                    else if (pt == typeof(int)) createDefaults[i] = -1;
                    else if (pt == typeof(bool)) createDefaults[i] = false;
                    else createDefaults[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                }
                ready = true;
                return true;
            }
            catch (Exception e) { Fail("Vorbereitung", e); return false; }
        }

        static void Hook(GAT.BuildPlanManager plm)
        {
            if (hooked && ReferenceEquals(hookedOn, plm)) return;
            hooked = true; hookedOn = plm;
            // Versionen reichen zur Erkennung; Ereignisse hier nur, damit Änderungen sofort auffallen
            plm.onBuildPlanCreated += p => { if (!applying) nextCheck = 0; };
            plm.onBuildPlanRemoved += p => { if (!applying) nextCheck = 0; };
        }

        public static void Reset()
        {
            knownParts.Clear(); knownPlans.Clear(); recentLocal.Clear();
            lastPartVersion = Unset; lastPlanVersion = Unset;
            nextSnapshot = 0; nextCheck = 0; Parts = 0; Plans = 0;
            hooked = false; hookedOn = null;
        }

        // ------------------------------------------------------------ Lesen

        static void ReadParts(GAT.BuildPartManager bpm, Dictionary<long, BuildEntry> into)
        {
            into.Clear();
            var list = mGetPlaced.Invoke(bpm, null) as IList;
            if (list == null) return;
            foreach (object k in list)
            {
                Vector3Int p = (Vector3Int)pKeyPos.GetValue(k, null);
                var e = new BuildEntry { T = (int)pKeyT.GetValue(k, null), X = p.x, Y = p.y, Z = p.z, R = (byte)Convert.ToInt32(pKeyRot.GetValue(k, null)) };
                into[e.Key] = e;
            }
        }

        static void ReadPlans(GAT.BuildPlanManager plm, Dictionary<long, BuildEntry> into)
        {
            into.Clear();
            var list = fPlans.GetValue(plm) as IList;
            if (list == null) return;
            foreach (object o in list)
            {
                var bp = o as GAT.BuildPlanManager.BuildPlan;
                if (bp == null) continue;
                var e = new BuildEntry { T = bp.templateIndex, X = bp.gridPosition.x, Y = bp.gridPosition.y, Z = bp.gridPosition.z, R = (byte)(int)bp.rotation };
                into[e.Key] = e;
            }
        }

        // ------------------------------------------------------------ Ändern

        static bool CreatePart(GAT.BuildPartManager bpm, BuildEntry e)
        {
            object[] args = (object[])createDefaults.Clone();
            args[0] = e.T; args[1] = new Vector3Int(e.X, e.Y, e.Z); args[2] = (GAT.BuildPart.Rotation)e.R; args[3] = false;
            object ok = mTryCreate.Invoke(bpm, args);
            return ok is bool && (bool)ok;
        }

        static void RemovePart(GAT.BuildPartManager bpm, BuildEntry e)
        {
            bpm.RemoveBuildPart(e.T, new Vector3Int(e.X, e.Y, e.Z), (GAT.BuildPart.Rotation)e.R);
        }

        static void CreatePlan(GAT.BuildPlanManager plm, BuildEntry e)
        {
            mCreatePlan.Invoke(plm, new object[] { e.T, new Vector3Int(e.X, e.Y, e.Z), (GAT.BuildPart.Rotation)e.R, plm.OverlapVolumePercent });
        }

        static void RemovePlan(GAT.BuildPlanManager plm, BuildEntry e)
        {
            var list = fPlans.GetValue(plm) as IList;
            if (list == null) return;
            foreach (object o in list)
            {
                var bp = o as GAT.BuildPlanManager.BuildPlan;
                if (bp != null && bp.templateIndex == e.T && bp.gridPosition.x == e.X && bp.gridPosition.y == e.Y && bp.gridPosition.z == e.Z && (int)bp.rotation == e.R)
                { mRemovePlan.Invoke(plm, new object[] { bp }); return; }
            }
        }

        // ------------------------------------------------------------ Ablauf pro Frame

        /// role: 1 = simuliert, 2 = spiegelt, sonst nichts tun.
        public static void Tick(int role, float now, Action<byte[], int> send)
        {
            if (role != 1 && role != 2) return;
            var bpm = GAT.World.buildPartManager; var plm = GAT.World.buildPlanManager;
            if (bpm == null || plm == null || !Ensure()) return;
            try
            {
                Hook(plm);
                if (now < nextCheck) return;
                nextCheck = now + 0.25f;
                int pv = bpm.PlacementVersion, lv = plm.ActiveBuildPlanVersion;
                bool changed = pv != lastPartVersion || lv != lastPlanVersion;

                if (role == 1)
                {
                    if (changed || now >= nextSnapshot)
                    {
                        ReadParts(bpm, knownParts); ReadPlans(plm, knownPlans);
                        lastPartVersion = pv; lastPlanVersion = lv;
                        nextSnapshot = now + 10f;
                        SendSnapshot(send);
                    }
                }
                else if (changed && lastPartVersion != Unset)
                {
                    // Eigene Änderungen des Spiegels finden und an alle schicken
                    var parts = new Dictionary<long, BuildEntry>(); var plans = new Dictionary<long, BuildEntry>();
                    ReadParts(bpm, parts); ReadPlans(plm, plans);
                    SendDiff(knownParts, parts, KPartAdd, KPartRemove, now, send);
                    SendDiff(knownPlans, plans, KPlanAdd, KPlanRemove, now, send);
                    Replace(knownParts, parts); Replace(knownPlans, plans);
                    lastPartVersion = pv; lastPlanVersion = lv;
                }
                else if (lastPartVersion == Unset)
                {
                    ReadParts(bpm, knownParts); ReadPlans(plm, knownPlans);
                    lastPartVersion = pv; lastPlanVersion = lv;
                }
                Parts = knownParts.Count; Plans = knownPlans.Count;
            }
            catch (Exception e) { Fail("Ablauf", e); }
        }

        static void Replace(Dictionary<long, BuildEntry> target, Dictionary<long, BuildEntry> src)
        {
            target.Clear(); foreach (var kv in src) target[kv.Key] = kv.Value;
        }

        static void SendDiff(Dictionary<long, BuildEntry> before, Dictionary<long, BuildEntry> after, byte add, byte remove, float now, Action<byte[], int> send)
        {
            foreach (var kv in after) if (!before.ContainsKey(kv.Key)) { SendOne(add, kv.Value, send); recentLocal[kv.Key] = now; }
            foreach (var kv in before) if (!after.ContainsKey(kv.Key)) { SendOne(remove, kv.Value, send); recentLocal[kv.Key] = now; }
        }

        static void SendOne(byte kind, BuildEntry e, Action<byte[], int> send)
        {
            ms.Position = 0;
            var w = new BinaryWriter(ms);
            w.Write(kind); e.Write(w); w.Flush();
            send(ms.GetBuffer(), (int)ms.Position);
            SentEdits++;
        }

        static void SendSnapshot(Action<byte[], int> send)
        {
            ms.Position = 0;
            var w = new BinaryWriter(ms);
            w.Write(KSnapshot);
            w.Write(knownParts.Count); foreach (var e in knownParts.Values) e.Write(w);
            w.Write(knownPlans.Count); foreach (var e in knownPlans.Values) e.Write(w);
            w.Flush();
            if (ms.Position <= Proto.MaxEntityBytes) send(ms.GetBuffer(), (int)ms.Position);
            else Log.Write("Bau-Abbild zu groß: " + ms.Position + " Bytes");
        }

        // ------------------------------------------------------------ Empfangen

        /// fromSim = Absender hält die Simulations-Sperre. role wie bei Tick.
        public static void Apply(byte[] data, bool fromSim, int role, float now)
        {
            if (data == null || data.Length < 1 || (role != 1 && role != 2)) return;
            var bpm = GAT.World.buildPartManager; var plm = GAT.World.buildPlanManager;
            if (bpm == null || plm == null || !Ensure()) return;
            applying = true;
            try
            {
                var r = new BinaryReader(new MemoryStream(data));
                byte kind = r.ReadByte();
                if (kind == KSnapshot)
                {
                    if (!fromSim || role != 2) return;
                    var parts = new Dictionary<long, BuildEntry>(); var plans = new Dictionary<long, BuildEntry>();
                    int n = r.ReadInt32(); for (int i = 0; i < n && i < 100000; i++) { var e = BuildEntry.Read(r); parts[e.Key] = e; }
                    n = r.ReadInt32(); for (int i = 0; i < n && i < 100000; i++) { var e = BuildEntry.Read(r); plans[e.Key] = e; }
                    var curParts = new Dictionary<long, BuildEntry>(); var curPlans = new Dictionary<long, BuildEntry>();
                    ReadParts(bpm, curParts); ReadPlans(plm, curPlans);
                    // Eigene, gerade erst gemachte Änderungen nicht sofort zurückdrehen
                    foreach (var kv in curParts) if (!parts.ContainsKey(kv.Key) && !Recent(kv.Key, now)) { RemovePart(bpm, kv.Value); AppliedEdits++; }
                    foreach (var kv in curPlans) if (!plans.ContainsKey(kv.Key) && !Recent(kv.Key, now)) { RemovePlan(plm, kv.Value); AppliedEdits++; }
                    foreach (var kv in plans) if (!curPlans.ContainsKey(kv.Key) && !Recent(kv.Key, now)) { CreatePlan(plm, kv.Value); AppliedEdits++; }
                    foreach (var kv in parts) if (!curParts.ContainsKey(kv.Key) && !Recent(kv.Key, now)) { CreatePart(bpm, kv.Value); AppliedEdits++; }
                }
                else if (kind == RigidSync.EditHold || kind == RigidSync.EditRelease)
                {
                    if (role == 1) RigidSync.ApplyHolderEdit(kind, r);
                    return;
                }
                else if (kind == Sync.EditGatHold || kind == Sync.EditGatRelease)
                {
                    if (role == 1) Sync.ApplyHolderEdit(kind, r);
                    return;
                }
                else if (kind == RigidSync.EditDelete)
                {
                    if (role == 1) RigidSync.ApplyDeleteEdit(r);
                    return;
                }
                else if (kind == RigidSync.EditSpawn)
                {
                    if (role == 1) RigidSync.ApplySpawnEdit(r);
                    return;
                }
                else if (kind == WorldEditSync.EditPropRemove || kind == WorldEditSync.EditHeight)
                {
                    WorldEditSync.Apply(kind, r);   // gilt für alle Rollen
                    return;
                }
                else
                {
                    var e = BuildEntry.Read(r);
                    if (kind == KPartAdd) CreatePart(bpm, e);
                    else if (kind == KPartRemove) RemovePart(bpm, e);
                    else if (kind == KPlanAdd) CreatePlan(plm, e);
                    else if (kind == KPlanRemove) RemovePlan(plm, e);
                    AppliedEdits++;
                }
                // Was wir gerade selbst angewendet haben, ist keine eigene Änderung
                ReadParts(bpm, knownParts); ReadPlans(plm, knownPlans);
                lastPartVersion = bpm.PlacementVersion; lastPlanVersion = plm.ActiveBuildPlanVersion;
                if (role == 1) nextSnapshot = 0; // Ergebnis sofort an alle
            }
            catch (Exception e) { Log.Write("Bau-Abgleich: Änderung nicht anwendbar: " + e.GetType().Name + ": " + e.Message); }
            finally { applying = false; }
        }

        static bool Recent(long key, float now)
        {
            float t;
            return recentLocal.TryGetValue(key, out t) && now - t < 4f;
        }
    }
}
