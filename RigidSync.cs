// Live-Abgleich von Physik-Gegenständen (Stämme, Bretter, Steine, Eimer usw.; Physik-Engine box3d).
// - Der simulierende Spieler schickt Positionen (10x pro Sekunde nur bewegte, alle 3 s alle).
// - Spiegelnde Spieler frieren ihre Kopien ein und setzen sie auf die empfangene Position.
// - Trägt ein spiegelnder Spieler selbst etwas, schickt er dessen Position an den Simulierenden (wie ein Lock bei Luna);
//   beim Loslassen übernimmt der Simulierende den Gegenstand mit Wurfgeschwindigkeit.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class RigidSync
    {
        public const byte FlagRigid = 0x80;          // im ersten Byte eines Entity-Pakets: Physik statt Welpen
        const byte FlagFull = 1, FlagFirst = 2, FlagLast = 4;
        const int EntrySize = 4 + 2 + 1 + 12 + 8;
        const int MaxPerPacket = 3000;
        public const byte EditHold = 20, EditRelease = 21, EditSpawn = 24, EditDelete = 25;
        static Action<GAT.RigidTransform> onRemoved;
        static bool ourDelete;
        // Spiegel: selbst verbrauchte Gegenstände (verbaut, gegessen, verbrannt ...), die der Simulierende auch löschen muss
        struct Gone { public int SimId, Prefab; public Vector3 Pos; }
        static readonly List<Gone> localDeletes = new List<Gone>();
        static readonly Dictionary<int, float> goneUntil = new Dictionary<int, float>();   // Sim-Nummer -> nicht neu erzeugen bis
        public static int DeletesSent, DeletesApplied;
        static object hookedRm; static Action<GAT.RigidTransform, int> onSpawned;
        static bool ourSpawn;
        static readonly List<KeyValuePair<GAT.RigidTransform, int>> localSpawns = new List<KeyValuePair<GAT.RigidTransform, int>>();

        // Sender
        static readonly Dictionary<int, Vector3> lastPos = new Dictionary<int, Vector3>();
        static readonly Dictionary<int, Quaternion> lastRot = new Dictionary<int, Quaternion>();
        static readonly MemoryStream outMs = new MemoryStream(MaxPerPacket * EntrySize + 16);
        static readonly BinaryWriter outW = new BinaryWriter(outMs);
        static readonly HashSet<int> remoteHeld = new HashSet<int>();         // Sim: von Mitspielern gehaltene Gegenstände
        static readonly Dictionary<int, bool> remoteHeldWasFrozen = new Dictionary<int, bool>();

        // Spiegel
        static readonly Dictionary<int, GAT.RigidTransform> simToLocal = new Dictionary<int, GAT.RigidTransform>();
        static readonly Dictionary<int, int> localToSim = new Dictionary<int, int>();
        static readonly Dictionary<int, bool> simFrozen = new Dictionary<int, bool>();     // Sim-Zustand, für spätere Übernahme
        static readonly Dictionary<int, float> spawnedAt = new Dictionary<int, float>();   // lokale id -> Zeitpunkt
        static readonly HashSet<int> seen = new HashSet<int>();
        static readonly HashSet<int> heldNow = new HashSet<int>(), heldBefore = new HashSet<int>();
        static List<GAT.RigidTransform> unmatched;
        static bool collecting;
        static FieldInfo fHandSlot, fCarrySlots;

        public static int SentLast, Tracked, Spawned, Deleted;
        static int matchedRound, spawnedRound, reconciles;
        static readonly Smoother<int> smooth = new Smoother<int>();   // Schlüssel: Sim-Nummer
        public static int Moving { get { return smooth.Moving; } }

        static bool Finite(Vector3 v) { return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) && Math.Abs(v.x) < 1e6f && Math.Abs(v.y) < 1e6f && Math.Abs(v.z) < 1e6f; }

        // ------------------------------------------------------------ Simulierender Spieler: senden

        public static void Capture(bool full, Action<byte[], int> send)
        {
            var rm = GAT.World.rigidTransformManager;
            if (rm == null) return;
            int n = rm.Count, count = 0, total = 0; bool first = true;
            Begin();
            for (int i = 0; i < n; i++)
            {
                GAT.RigidTransform rig; int prefab;
                if (!rm.TryGetManagedRigid(i, out rig, out prefab) || rig == null || !rig.IsAlive) continue;
                if (prefab < 0 || prefab > 65535) continue;
                int id = rig.id;
                Vector3 p = rig.position; Quaternion q = rig.rotation;
                if (!Finite(p) || !Sync.Near(p)) continue;
                Vector3 lp; Quaternion lq;
                if (!full && lastPos.TryGetValue(id, out lp) && lastRot.TryGetValue(id, out lq)
                    && (p - lp).sqrMagnitude < 0.0001f && Mathf.Abs(Quaternion.Dot(q, lq)) > 0.99995f) continue;
                lastPos[id] = p; lastRot[id] = q;
                outW.Write(id); outW.Write((ushort)prefab);
                outW.Write((byte)((rig.IsFrozen ? 1 : 0) | (rig.IsCarried ? 2 : 0)));
                outW.Write(p.x); outW.Write(p.y); outW.Write(p.z);
                outW.Write((short)(q.x * 32767f)); outW.Write((short)(q.y * 32767f)); outW.Write((short)(q.z * 32767f)); outW.Write((short)(q.w * 32767f));
                count++; total++;
                if (count >= MaxPerPacket)
                {
                    End(count, (byte)(FlagRigid | (full ? FlagFull : 0) | (full && first ? FlagFirst : 0)), send);
                    first = false; count = 0; Begin();
                }
            }
            if (full) End(count, (byte)(FlagRigid | FlagFull | (first ? FlagFirst : 0) | FlagLast), send);
            else if (count > 0) End(count, FlagRigid, send);
            if (full && lastPos.Count > n * 2 + 100) { lastPos.Clear(); lastRot.Clear(); }
            SentLast = total;
        }

        static void Begin() { outMs.Position = 0; outW.Write((byte)0); outW.Write((ushort)0); }
        static void End(int count, byte flags, Action<byte[], int> send)
        {
            outW.Flush();
            byte[] b = outMs.GetBuffer(); b[0] = flags; b[1] = (byte)count; b[2] = (byte)(count >> 8);
            send(b, (int)outMs.Position);
        }

        /// Sim: Ein Mitspieler hält einen Gegenstand (Position mitführen) oder lässt ihn los.
        public static void ApplyHolderEdit(byte kind, BinaryReader r)
        {
            int id = r.ReadInt32();
            Vector3 p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Quaternion q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Vector3 v = kind == EditRelease ? new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) : Vector3.zero;
            GAT.RigidTransform rig;
            if (!GAT.RigidTransform.TryGetById(id, out rig) || rig == null || !rig.IsAlive || rig.IsCarried) return;
            if (!Finite(p) || !Finite(v)) return;
            if (kind == EditHold)
            {
                if (remoteHeld.Add(id)) { remoteHeldWasFrozen[id] = rig.IsFrozen; if (!rig.IsFrozen) rig.SetFrozen(true); }
                rig.SetPosition(p); rig.SetRotation(Norm(q));
            }
            else
            {
                bool wasFrozen;
                if (!remoteHeldWasFrozen.TryGetValue(id, out wasFrozen)) wasFrozen = false;
                remoteHeld.Remove(id); remoteHeldWasFrozen.Remove(id);
                rig.SetPosition(p); rig.SetRotation(Norm(q));
                if (rig.IsFrozen != wasFrozen) rig.SetFrozen(wasFrozen);
                if (!wasFrozen) rig.SetLinearVelocity(v);
            }
        }

        static Quaternion Norm(Quaternion q)
        {
            float l = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return l > 0.5f ? new Quaternion(q.x / l, q.y / l, q.z / l, q.w / l) : Quaternion.identity;
        }

        // ------------------------------------------------------------ Spiegel: empfangen

        public static void Apply(byte[] data, float now)
        {
            var rm = GAT.World.rigidTransformManager;
            if (rm == null || data == null || data.Length < 3) return;
            byte flags = data[0];
            int count = data[1] | (data[2] << 8);
            if (data.Length < 3 + count * EntrySize) return;
            bool full = (flags & FlagFull) != 0;
            if ((flags & FlagFirst) != 0) StartFull(rm);
            ReadHeld();
            int spawnBudget = 80;
            using (var r = new BinaryReader(new MemoryStream(data, 3, data.Length - 3)))
            {
                for (int i = 0; i < count; i++)
                {
                    int id = r.ReadInt32(); int prefab = r.ReadUInt16(); byte f = r.ReadByte();
                    Vector3 p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    Quaternion q = Norm(new Quaternion(r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f));
                    if (!Finite(p)) continue;
                    simFrozen[id] = (f & 1) != 0;
                    GAT.RigidTransform rig = Resolve(rm, id, prefab, p, q, full, ref spawnBudget, now);
                    if (rig == null) continue;
                    if (collecting) seen.Add(rig.id);
                    if (heldNow.Contains(rig.id)) { smooth.Remove(id); continue; }   // hält gerade der eigene Spieler
                    if (!rig.IsFrozen) rig.SetFrozen(true);               // eigene Physik aus, Position kommt vom Netz
                    if (smooth.Push(id, p, q, 1f, now)) Place(rig, p, q);   // sonst gleitet Tick() dorthin
                }
            }
            Tracked = simToLocal.Count;
            if (full && collecting && (flags & FlagLast) != 0) { collecting = false; Reconcile(rm, now); }
        }

        static void Place(GAT.RigidTransform rig, Vector3 p, Quaternion q)
        {
            if ((rig.position - p).sqrMagnitude > 0.000001f) rig.SetPosition(p);
            if (Mathf.Abs(Quaternion.Dot(rig.rotation, q)) < 0.999999f) rig.SetRotation(q);
        }

        /// Spiegel: pro Bild die geglätteten Positionen schreiben.
        public static void Tick(float now)
        {
            if (smooth.Moving == 0) return;
            smooth.Tick(now, (simId, p, q, sc) =>
            {
                GAT.RigidTransform rig;
                if (!simToLocal.TryGetValue(simId, out rig) || rig == null || !rig.IsAlive) return false;
                if (heldNow.Contains(rig.id)) return false;
                Place(rig, p, q);
                return true;
            });
        }

        static void StartFull(GAT.RigidTransformManager rm)
        {
            seen.Clear(); collecting = true;
            unmatched = new List<GAT.RigidTransform>();
            for (int i = 0; i < rm.Count; i++)
            {
                GAT.RigidTransform rig; int prefab;
                if (rm.TryGetManagedRigid(i, out rig, out prefab) && rig != null && rig.IsAlive && !localToSim.ContainsKey(rig.id)) unmatched.Add(rig);
            }
        }

        static GAT.RigidTransform Resolve(GAT.RigidTransformManager rm, int simId, int prefab, Vector3 p, Quaternion q, bool full, ref int budget, float now)
        {
            GAT.RigidTransform rig;
            if (simToLocal.TryGetValue(simId, out rig))
            {
                if (rig != null && rig.IsAlive) return rig;
                simToLocal.Remove(simId);
                if (rig != null) localToSim.Remove(rig.id);
            }
            float until;
            if (goneUntil.TryGetValue(simId, out until))
            {
                if (now < until) return null;      // gerade verbraucht, der Simulierende löscht ihn gleich
                goneUntil.Remove(simId);
            }
            if (!full) return null;
            // Gleicher Gegenstand aus dem geladenen Spielstand? Nächster unbelegter derselben Art in der Nähe.
            if (unmatched != null)
            {
                int best = -1; float bestD = 2.25f;
                for (int i = 0; i < unmatched.Count; i++)
                {
                    var c = unmatched[i];
                    if (c == null || !c.IsAlive) continue;
                    int cp;
                    if (!rm.TryGetManagedPrefabIndex(c, out cp) || cp != prefab) continue;
                    float d = (c.position - p).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = i; }
                }
                if (best >= 0)
                {
                    matchedRound++;
                    rig = unmatched[best]; unmatched.RemoveAt(best);
                    simToLocal[simId] = rig; localToSim[rig.id] = simId;
                    return rig;
                }
            }
            if (budget <= 0) return null;
            budget--;
            family.RigidTransformDefinition def;
            if (!rm.TryGetPrefab(prefab, out def) || def == null) return null;
            ourSpawn = true;
            try { rig = rm.Spawn(def, p, q, null); } finally { ourSpawn = false; }
            if (rig == null) return null;
            simToLocal[simId] = rig; localToSim[rig.id] = simId; spawnedAt[rig.id] = now;
            Spawned++; spawnedRound++;
            return rig;
        }

        static void Reconcile(GAT.RigidTransformManager rm, float now)
        {
            var del = new List<GAT.RigidTransform>();
            for (int i = 0; i < rm.Count; i++)
            {
                GAT.RigidTransform rig; int prefab;
                if (!rm.TryGetManagedRigid(i, out rig, out prefab) || rig == null || !rig.IsAlive) continue;
                if (seen.Contains(rig.id) || heldNow.Contains(rig.id) || rig.IsCarried) continue;
                if (!Sync.InMyArea(rig.position)) continue;
                float t;
                if (spawnedAt.TryGetValue(rig.id, out t) && now - t < 4f) continue;
                del.Add(rig);
            }
            foreach (var rig in del)
            {
                int sim;
                if (localToSim.TryGetValue(rig.id, out sim)) { simToLocal.Remove(sim); localToSim.Remove(rig.id); smooth.Remove(sim); }
                spawnedAt.Remove(rig.id);
                ourDelete = true;
                try { rm.Delete(rig); } finally { ourDelete = false; }
            }
            Deleted += del.Count;
            // Diagnose fürs Log: beim ersten Abgleich und danach jede Minute
            if (reconciles++ % 20 == 0 || spawnedRound + del.Count > 20)
                Log.Write("Physik-Abgleich: " + seen.Count + " gesehen, " + matchedRound + " zugeordnet, " + spawnedRound + " neu erzeugt, " + del.Count + " entfernt, " + simToLocal.Count + " verknüpft");
            matchedRound = 0; spawnedRound = 0;
            unmatched = null;
            if (spawnedAt.Count > 4000) spawnedAt.Clear();
        }

        // ------------------------------------------------------------ Spiegel: selbst Gehaltenes

        static void ReadHeld()
        {
            heldNow.Clear();
            try
            {
                var hs = GAT.PlayerController.hand;
                if (hs == null) return;
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                if (fHandSlot == null) fHandSlot = typeof(GAT.HandService).GetField("handSlot", bf);
                if (fCarrySlots == null) fCarrySlots = typeof(GAT.HandService).GetField("carrySlots", bf);
                var h = fHandSlot != null ? fHandSlot.GetValue(hs) as GAT.HandService.CarrySlot : null;
                if (h != null && h.activeRigid != null) heldNow.Add(h.activeRigid.id);
                var slots = fCarrySlots != null ? fCarrySlots.GetValue(hs) as GAT.HandService.CarrySlot[] : null;
                if (slots != null) foreach (var s in slots) if (s != null && s.activeRigid != null) heldNow.Add(s.activeRigid.id);
            }
            catch { }
        }

        /// Spiegel: jeden Abgleich-Takt die selbst gehaltenen Gegenstände an den Simulierenden melden.
        public static void TickHolder(Action<byte[], int> sendEdit)
        {
            ReadHeld();
            foreach (int localId in heldNow)
            {
                int sim; GAT.RigidTransform rig;
                if (!localToSim.TryGetValue(localId, out sim) || !GAT.RigidTransform.TryGetById(localId, out rig) || rig == null) continue;
                SendHold(EditHold, sim, rig, sendEdit);
            }
            foreach (int localId in heldBefore)
            {
                if (heldNow.Contains(localId)) continue;
                int sim; GAT.RigidTransform rig;
                if (!localToSim.TryGetValue(localId, out sim) || !GAT.RigidTransform.TryGetById(localId, out rig) || rig == null) continue;
                SendHold(EditRelease, sim, rig, sendEdit);
            }
            heldBefore.Clear();
            foreach (int id in heldNow) heldBefore.Add(id);
        }

        static void SendHold(byte kind, int simId, GAT.RigidTransform rig, Action<byte[], int> sendEdit)
        {
            outMs.Position = 0;
            outW.Write(kind); outW.Write(simId);
            Vector3 p = rig.position; Quaternion q = rig.rotation;
            outW.Write(p.x); outW.Write(p.y); outW.Write(p.z);
            outW.Write(q.x); outW.Write(q.y); outW.Write(q.z); outW.Write(q.w);
            if (kind == EditRelease) { Vector3 v = rig.LinearVelocity; outW.Write(v.x); outW.Write(v.y); outW.Write(v.z); }
            outW.Flush();
            sendEdit(outMs.GetBuffer(), (int)outMs.Position);
        }


        // ------------------------------------------------------------ Spiegel: selbst Entstandenes (z. B. Stämme beim Baumfällen)

        /// Spiegel: neu entstandene Gegenstände melden, damit der Simulierende sie auch erzeugt.
        /// Die eigene Kopie bleibt liegen und wird beim nächsten vollständigen Abbild mit seiner verknüpft.
        public static void HookSpawns(float now)
        {
            var rm = GAT.World.rigidTransformManager;
            if (rm == null || ReferenceEquals(rm, hookedRm)) return;
            if (onSpawned == null) onSpawned = (rig, prefab) =>
            {
                if (ourSpawn || rig == null || !mirroring) return;
                localSpawns.Add(new KeyValuePair<GAT.RigidTransform, int>(rig, prefab));
            };
            rm.onRigidSpawned += onSpawned;
            if (onRemoved == null) onRemoved = rig =>
            {
                if (ourDelete || !mirroring || rig == null) return;
                try
                {
                    int id = rig.id, sim;
                    // Noch nicht gemeldete eigene Entstehung? Dann einfach nicht melden.
                    for (int i = localSpawns.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(localSpawns[i].Key, rig)) { localSpawns.RemoveAt(i); return; }
                    int prefab; if (!rm.TryGetManagedPrefabIndex(rig, out prefab)) prefab = -1;
                    if (localToSim.TryGetValue(id, out sim))
                    {
                        localToSim.Remove(id); simToLocal.Remove(sim); smooth.Remove(sim);
                        localDeletes.Add(new Gone { SimId = sim, Prefab = prefab, Pos = rig.position });
                        goneUntil[sim] = Time.unscaledTime + 10f;   // sofort: nicht erst beim Senden
                    }
                    else if (spawnedAt.ContainsKey(id) && prefab >= 0)
                        // selbst entstanden, beim Simulierenden schon erzeugt, aber noch nicht verknüpft: über Art + Ort finden
                        localDeletes.Add(new Gone { SimId = -1, Prefab = prefab, Pos = rig.position });
                    spawnedAt.Remove(id);
                }
                catch (Exception e) { Log.Write("Physik-Löschen: " + e.Message); }
            };
            rm.onRigidRemoved += onRemoved;
            hookedRm = rm;
        }

        static bool mirroring;
        public static void SetMirroring(bool on) { mirroring = on; if (!on) { localSpawns.Clear(); localDeletes.Clear(); } }

        /// Spiegel: verbrauchte Gegenstände an den Simulierenden melden (sonst tauchen sie wieder auf = Dupe).
        public static void SendLocalDeletes(float now, Action<byte[], int> sendEdit)
        {
            if (localDeletes.Count == 0) return;
            if (localDeletes.Count > 300)
            {
                // So viel auf einmal verbraucht niemand: das ist ein Aufräumen/Neuladen, nicht weitergeben
                Log.Write("Physik-Löschen: " + localDeletes.Count + " auf einmal, nicht übertragen");
                localDeletes.Clear();
                return;
            }
            outMs.Position = 0;
            outW.Write(EditDelete); outW.Write((ushort)localDeletes.Count);
            foreach (var g in localDeletes)
            {
                outW.Write(g.SimId); outW.Write(g.Prefab);
                outW.Write(g.Pos.x); outW.Write(g.Pos.y); outW.Write(g.Pos.z);
                if (g.SimId >= 0) goneUntil[g.SimId] = now + 10f;
            }
            outW.Flush();
            sendEdit(outMs.GetBuffer(), (int)outMs.Position);
            DeletesSent += localDeletes.Count;
            localDeletes.Clear();
            if (goneUntil.Count > 2000) goneUntil.Clear();
        }

        /// Sim: Gegenstände löschen, die ein Mitspieler verbraucht hat.
        public static void ApplyDeleteEdit(BinaryReader r)
        {
            var rm = GAT.World.rigidTransformManager;
            if (rm == null) return;
            int n = r.ReadUInt16();
            for (int k = 0; k < n && k < 300; k++)
            {
                int simId = r.ReadInt32(), prefab = r.ReadInt32();
                Vector3 p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                GAT.RigidTransform rig = null;
                if (simId >= 0) { if (!GAT.RigidTransform.TryGetById(simId, out rig)) rig = null; }
                else if (prefab >= 0 && Finite(p))
                {
                    // nächster Gegenstand derselben Art innerhalb von 1,5 m
                    float best = 2.25f;
                    for (int i = 0; i < rm.Count; i++)
                    {
                        GAT.RigidTransform c; int cp;
                        if (!rm.TryGetManagedRigid(i, out c, out cp) || c == null || !c.IsAlive || cp != prefab) continue;
                        float d = (c.position - p).sqrMagnitude;
                        if (d < best) { best = d; rig = c; }
                    }
                }
                if (rig == null || !rig.IsAlive || rig.IsCarried) continue;   // hält der Simulierende selbst: bleibt
                remoteHeld.Remove(rig.id); remoteHeldWasFrozen.Remove(rig.id);
                lastPos.Remove(rig.id); lastRot.Remove(rig.id);
                rm.Delete(rig);
                DeletesApplied++;
            }
        }

        public static void SendLocalSpawns(float now, Action<byte[], int> sendEdit)
        {
            if (localSpawns.Count == 0) return;
            foreach (var kv in localSpawns)
            {
                var rig = kv.Key;
                if (rig == null || !rig.IsAlive) continue;
                spawnedAt[rig.id] = now + 2f;     // etwas länger schützen, bis der Simulierende ihn zurückmeldet
                outMs.Position = 0;
                outW.Write(EditSpawn); outW.Write(kv.Value);
                Vector3 p = rig.position; Quaternion q = rig.rotation; Vector3 v = rig.LinearVelocity;
                outW.Write(p.x); outW.Write(p.y); outW.Write(p.z);
                outW.Write(q.x); outW.Write(q.y); outW.Write(q.z); outW.Write(q.w);
                outW.Write(v.x); outW.Write(v.y); outW.Write(v.z);
                outW.Flush();
                sendEdit(outMs.GetBuffer(), (int)outMs.Position);
            }
            localSpawns.Clear();
        }

        /// Sim: Gegenstand, der bei einem Mitspieler entstanden ist, ebenfalls erzeugen.
        public static void ApplySpawnEdit(BinaryReader r)
        {
            var rm = GAT.World.rigidTransformManager;
            if (rm == null) return;
            int prefab = r.ReadInt32();
            Vector3 p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Quaternion q = Norm(new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
            Vector3 v = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!Finite(p) || !Finite(v)) return;
            family.RigidTransformDefinition def;
            if (!rm.TryGetPrefab(prefab, out def) || def == null) return;
            var rig = rm.Spawn(def, p, q, null);
            if (rig != null && v.sqrMagnitude > 0.0001f) rig.SetLinearVelocity(v);
        }

        // ------------------------------------------------------------ Rollenwechsel

        /// Dieser Spieler simuliert ab jetzt: eingefrorene Kopien wieder freigeben (sofern sie beim Sim nicht eingefroren waren).
        public static void BecomeSimulator()
        {
            try
            {
                foreach (var kv in simToLocal)
                {
                    var rig = kv.Value; bool fr;
                    if (rig == null || !rig.IsAlive) continue;
                    if (simFrozen.TryGetValue(kv.Key, out fr) && fr) continue;
                    if (rig.IsFrozen) rig.SetFrozen(false);
                }
            }
            catch (Exception e) { Log.Write("Physik-Übernahme: " + e.Message); }
            Clear();
        }

        public static void Clear()
        {
            simToLocal.Clear(); localToSim.Clear(); simFrozen.Clear(); spawnedAt.Clear(); seen.Clear();
            heldNow.Clear(); heldBefore.Clear(); unmatched = null; collecting = false;
            smooth.Clear();
            lastPos.Clear(); lastRot.Clear(); remoteHeld.Clear(); remoteHeldWasFrozen.Clear();
            localDeletes.Clear(); goneUntil.Clear();
            SentLast = 0; Tracked = 0;
        }
    }
}
