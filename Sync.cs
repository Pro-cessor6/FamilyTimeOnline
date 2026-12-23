// Live-Abgleich von Welpen, Tieren und Gegenständen (alles, was im GAT-System des Spiels lebt).
// Wer die Simulations-Sperre hält, liest Positionen aus und sendet sie. Alle anderen "spiegeln":
// Ihre eigene Bewegungssimulation für diese Objekte ist aus, die Positionen kommen aus dem Netz.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class Sync
    {
        delegate bool QueuePose(GAT.Handle handle, Matrix4x4 matrix, bool movement, bool collision);

        const int EntrySize = 26;
        const int MaxEntriesPerPacket = 4000;
        const byte FlagFull = 1, FlagFirst = 2, FlagLast = 4;

        // Sender
        static readonly Vector3[] lastSent = new Vector3[65536];
        static readonly bool[] sentOnce = new bool[65536];
        static readonly MemoryStream outStream = new MemoryStream(MaxEntriesPerPacket * EntrySize + 16);
        static readonly BinaryWriter outWriter = new BinaryWriter(outStream);

        // Spiegel
        static QueuePose queue; static object queueOwner;
        static readonly Dictionary<ushort, GAT.Handle> netToLocal = new Dictionary<ushort, GAT.Handle>();
        static readonly Dictionary<ushort, ushort> localToNet = new Dictionary<ushort, ushort>();
        static readonly Dictionary<ushort, bool> moveFlags = new Dictionary<ushort, bool>();
        static readonly Dictionary<ushort, float> createdAt = new Dictionary<ushort, float>();
        static readonly HashSet<ushort> seen = new HashSet<ushort>();
        static readonly List<GAT.Handle> deleteList = new List<GAT.Handle>();
        static bool collecting;
        static int playerTemplate = -2;
        static bool chunkManagerOff;

        public static int SentLast, MirroredLast, CreatedTotal, DeletedTotal, Tracked;
        /// Nur Objekte in diesem Umkreis um Mitspieler werden geschickt (spart Leitung bei vielen Welpen).
        public const float InterestRadius = 120f;
        public static readonly List<Vector3> Centers = new List<Vector3>();   // Sim: Positionen der Mitspieler
        public static Vector3 MyPos; public static bool HasMyPos;               // Spiegel: eigene Position

        public static bool Near(Vector3 p)
        {
            if (Centers.Count == 0) return true;
            const float r2 = InterestRadius * InterestRadius;
            for (int i = 0; i < Centers.Count; i++)
            {
                float dx = p.x - Centers[i].x, dz = p.z - Centers[i].z;
                if (dx * dx + dz * dz <= r2) return true;
            }
            return false;
        }

        /// Spiegel: nur dort aufräumen, wo der Simulierende auch sicher alles schickt.
        public static bool InMyArea(Vector3 p)
        {
            if (!HasMyPos) return true;
            float r = InterestRadius - 20f, dx = p.x - MyPos.x, dz = p.z - MyPos.z;
            return dx * dx + dz * dz <= r * r;
        }
        static readonly Smoother<ushort> smooth = new Smoother<ushort>();
        public const byte EditGatHold = 22, EditGatRelease = 23;
        static readonly HashSet<ushort> heldLocal = new HashSet<ushort>(), heldBefore = new HashSet<ushort>();
        static readonly Dictionary<ushort, Matrix4x4> heldPose = new Dictionary<ushort, Matrix4x4>();
        static readonly HashSet<ushort> remoteHeld = new HashSet<ushort>();     // Sim: von Mitspielern gehaltene Welpen
        static FieldInfo fHandSlot, fCarrySlots;
        static readonly MemoryStream editMs = new MemoryStream(64);
        static readonly BinaryWriter editW = new BinaryWriter(editMs);

        // Wolfsmama
        public const byte FlagWolf = 0x40;
        static readonly Smoother<int> wolfSmooth = new Smoother<int>();
        static bool wolfReadPending;
        public static string WolfInfo = "";
        /// Ein Spieler spielt Wolf Mama: keine Kollision (er steht ja in ihr).
        public static bool WolfPlayerControlled;
        // Welpen, die ein Spieler steuert (Nummern beim Simulierenden): keine Kollision, sonst schieben sie ihn weg
        static readonly HashSet<ushort> noCollideNet = new HashSet<ushort>();
        public static void SetNoCollide(Dictionary<int, PupRole.Link> links)
        {
            noCollideNet.Clear();
            foreach (var l in links.Values) noCollideNet.Add(l.Sim);
        }
        /// Sim: hält jemand (ich oder ein Mitspieler) diesen Welpen?
        public static bool IsHeldOnSim(ushort id) { return heldLocal.Contains(id) || remoteHeld.Contains(id); }
        /// Spiegel: lokale Nummer zu einer Nummer des Simulierenden.
        public static GAT.Handle LocalHandleFor(ushort net) { GAT.Handle h; return netToLocal.TryGetValue(net, out h) ? h : GAT.Handle.Null; }
        public static int Moving { get { return smooth.Moving; } }
        public static string LastError = "";

        static int fakeTemplate = -2;
        static int FakeTemplate(GAT.GAT gat)
        {
            if (fakeTemplate != -2) return fakeTemplate;
            fakeTemplate = -1;
            try
            {
                var fm = GAT.World.fakeGATManager;
                var f = typeof(GAT.FakeGATManager).GetField("defaultTemplate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var t = f != null && fm != null ? f.GetValue(fm) as GAT.Template : null;
                if (t != null) fakeTemplate = gat.GetTemplateIndex(t);
            }
            catch (Exception e) { Log.Write("Hilfs-Vorlage nicht gefunden: " + e.Message); }
            return fakeTemplate;
        }

        static bool Excluded(GAT.GAT gat, int t)
        {
            return t == PlayerTemplate(gat) || t == gat.ghostTemplateIndex || (t >= 0 && t == FakeTemplate(gat));
        }

        static int PlayerTemplate(GAT.GAT gat)
        {
            if (playerTemplate != -2) return playerTemplate;
            playerTemplate = -1;
            try
            {
                var sp = GAT.World.singleplayer;
                var f = typeof(Singleplayer).GetField("playerTemplate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var t = f != null && sp != null ? f.GetValue(sp) as GAT.Template : null;
                if (t != null) playerTemplate = gat.GetTemplateIndex(t);
            }
            catch (Exception e) { Log.Write("Spieler-Vorlage nicht gefunden: " + e.Message); }
            Log.Write("Spieler-Vorlage: Index " + playerTemplate);
            return playerTemplate;
        }

        static GAT.Handle MyHandle()
        {
            var pc = GAT.World.playerController;
            return pc != null ? pc.PossessedHandle : GAT.Handle.Null;
        }

        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f) && f > -1e6f && f < 1e6f; }

        // ------------------------------------------------------------ Senden (simulierender Spieler)

        /// Liest alle Objekte aus und übergibt fertige Pakete an send. full = alle Objekte, sonst nur bewegte.
        public static void Capture(bool full, Action<byte[], int> send)
        {
            var gat = GAT.World.gat;
            if (gat == null) return;
            int n = gat.instanceCount;
            if (n <= 0 || n > 65535) return;
            Matrix4x4[] mats = gat.GetInstanceMatricesImmediate(0, n, false);
            if (mats == null || mats.Length < n) n = mats == null ? 0 : mats.Length;
            int playerT = PlayerTemplate(gat), ghostT = gat.ghostTemplateIndex;

            int count = 0, total = 0; bool first = true;
            BeginPacket();
            for (int phys = 0; phys < n; phys++)
            {
                GAT.Handle h = gat.GetHandle((ushort)phys);
                if (h.isNull) continue;
                int t = gat.GetTemplateIndexFromPhysical((ushort)phys);
                if (t < 0 || t > 254 || Excluded(gat, t)) continue;
                Matrix4x4 m = mats[phys];
                var pos = new Vector3(m.m03, m.m13, m.m23);
                if (!Finite(pos.x) || !Finite(pos.y) || !Finite(pos.z)) continue;
                if (!Near(pos)) continue;
                ushort id = h.stableIndex;
                if (!full && sentOnce[id] && (pos - lastSent[id]).sqrMagnitude < 0.0004f) continue;
                sentOnce[id] = true; lastSent[id] = pos;

                var right = new Vector3(m.m00, m.m10, m.m20);
                var up = new Vector3(m.m01, m.m11, m.m21);
                var fwd = new Vector3(m.m02, m.m12, m.m22);
                float scale = right.magnitude;
                Quaternion q = Quaternion.identity;
                if (scale > 1e-4f && fwd.sqrMagnitude > 1e-8f && up.sqrMagnitude > 1e-8f) q = Quaternion.LookRotation(fwd, up);
                else scale = 1f;

                outWriter.Write(id);
                outWriter.Write((byte)t);
                outWriter.Write((byte)(m.m30 > 0.5f ? 1 : 0));
                outWriter.Write(pos.x); outWriter.Write(pos.y); outWriter.Write(pos.z);
                outWriter.Write((short)(q.x * 32767f)); outWriter.Write((short)(q.y * 32767f));
                outWriter.Write((short)(q.z * 32767f)); outWriter.Write((short)(q.w * 32767f));
                outWriter.Write((ushort)Mathf.Clamp(scale * 1000f, 1f, 65535f));
                count++; total++;
                if (count >= MaxEntriesPerPacket)
                {
                    EndPacket(count, (byte)((full ? FlagFull : 0) | (full && first ? FlagFirst : 0)), send);
                    first = false; count = 0; BeginPacket();
                }
            }
            if (full) EndPacket(count, (byte)(FlagFull | (first ? FlagFirst : 0) | FlagLast), send);
            else if (count > 0) EndPacket(count, 0, send);
            SentLast = total;
        }

        static void BeginPacket()
        {
            outStream.Position = 0;
            outWriter.Write((byte)0); outWriter.Write((ushort)0);
        }

        static void EndPacket(int count, byte flags, Action<byte[], int> send)
        {
            outWriter.Flush();
            byte[] buf = outStream.GetBuffer();
            buf[0] = flags; buf[1] = (byte)count; buf[2] = (byte)(count >> 8);
            send(buf, (int)outStream.Position);
        }

        // ------------------------------------------------------------ Empfangen (Spiegel)

        static bool EnsureQueue(GAT.GAT gat)
        {
            if (queue != null && ReferenceEquals(queueOwner, gat)) return true;
            queue = null;
            MethodInfo mi = typeof(GAT.GAT).GetMethod("QueueInstanceMatrix", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi != null)
            {
                try { queue = (QueuePose)Delegate.CreateDelegate(typeof(QueuePose), gat, mi); }
                catch (Exception e) { Log.Write("QueueInstanceMatrix nicht nutzbar: " + e.Message); }
            }
            if (queue == null) queue = (h, m, mov, col) => gat.SetInstanceMatrix(h, m, mov, col); // langsamer, aber öffentlich
            queueOwner = gat;
            return true;
        }

        public static void Apply(byte[] data, float now)
        {
            var gat = GAT.World.gat;
            if (gat == null || data == null || data.Length < 3) return;
            EnsureQueue(gat);
            byte flags = data[0];
            if ((flags & RigidSync.FlagRigid) != 0) { RigidSync.Apply(data, now); return; }
            if ((flags & FlagWolf) != 0) { EnsureQueue(gat); ApplyWolf(data, now); return; }
            int count = data[1] | (data[2] << 8);
            if (data.Length < 3 + count * EntrySize) return;
            bool full = (flags & FlagFull) != 0;
            if ((flags & FlagFirst) != 0) { seen.Clear(); collecting = true; }
            int playerT = PlayerTemplate(gat), ghostT = gat.ghostTemplateIndex;
            GAT.Handle mine = MyHandle();
            int createBudget = 400;

            using (var r = new BinaryReader(new MemoryStream(data, 3, data.Length - 3)))
            {
                for (int i = 0; i < count; i++)
                {
                    ushort id = r.ReadUInt16(); int t = r.ReadByte(); bool move = r.ReadByte() != 0;
                    var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var q = new Quaternion(r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f);
                    float scale = r.ReadUInt16() / 1000f;
                    if (Excluded(gat, t)) continue;
                    if (!Finite(pos.x) || !Finite(pos.y) || !Finite(pos.z)) continue;
                    float ql = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
                    if (ql < 0.5f || ql > 1.5f) q = Quaternion.identity;
                    Matrix4x4 m = Matrix4x4.TRS(pos, q, new Vector3(scale, scale, scale));

                    GAT.Handle local = Resolve(gat, id, t, m, mine, full, ref createBudget, now);
                    if (local.isNull) continue;
                    if (full && collecting) seen.Add(local.stableIndex);
                    moveFlags[local.stableIndex] = move;
                    if (heldLocal.Contains(local.stableIndex)) { smooth.Remove(local.stableIndex); continue; }   // hält der eigene Spieler
                    // Glättung: neue Ziele werden pro Bild in Tick() angesteuert; nur neue/weit gesprungene sofort setzen
                    if (smooth.Push(local.stableIndex, pos, q, scale, now)) queue(local, m, false, !noCollideNet.Contains(id));
                }
            }
            MirroredLast = count;
            Tracked = netToLocal.Count;
            if (full && collecting && (flags & FlagLast) != 0) { collecting = false; Reconcile(gat, playerT, ghostT, mine, now); }
        }

        static GAT.Handle Resolve(GAT.GAT gat, ushort id, int template, Matrix4x4 m, GAT.Handle mine, bool full, ref int createBudget, float now)
        {
            GAT.Handle h;
            if (netToLocal.TryGetValue(id, out h))
            {
                if (gat.IsHandleValid(h))
                {
                    if (gat.GetTemplateIndexFromHandle(h) == template) return h;
                }
                else
                {
                    float born;
                    if (createdAt.TryGetValue(h.stableIndex, out born) && now - born < 3f) return GAT.Handle.Null; // wird gerade erzeugt
                }
                netToLocal.Remove(id); localToNet.Remove(h.stableIndex); moveFlags.Remove(h.stableIndex);
            }
            // Gleiche Nummer wie beim Sender? Das gilt für alles, was schon im geladenen Spielstand war.
            var same = new GAT.Handle { stableIndex = id };
            if (same != mine && !localToNet.ContainsKey(id) && gat.IsHandleValid(same) && gat.GetTemplateIndexFromHandle(same) == template)
            {
                netToLocal[id] = same; localToNet[id] = id;
                return same;
            }
            if (!full || createBudget <= 0) return GAT.Handle.Null;
            createBudget--;
            h = gat.CreateInstance(m, template, null);
            if (h.isNull) return h;
            netToLocal[id] = h; localToNet[h.stableIndex] = id; createdAt[h.stableIndex] = now;
            CreatedTotal++;
            return h;
        }

        /// Nach einem vollständigen Abbild: alles entfernen, was es beim simulierenden Spieler nicht mehr gibt.
        static void Reconcile(GAT.GAT gat, int playerT, int ghostT, GAT.Handle mine, float now)
        {
            deleteList.Clear();
            // Positionen nur einmal pro Aufräumen lesen (vollständiges Abbild kommt alle 3 s)
            Matrix4x4[] mats = HasMyPos ? gat.GetInstanceMatricesImmediate(0, gat.instanceCount, false) : null;
            int templates = gat.GetTemplateEntries().Count;
            for (int t = 0; t < templates; t++)
            {
                if (Excluded(gat, t)) continue;
                GAT.Handle[] handles = gat.GetAllHandlesByTemplate(t);
                for (int i = 0; i < handles.Length; i++)
                {
                    GAT.Handle h = handles[i];
                    if (h.isNull || h == mine || seen.Contains(h.stableIndex) || heldLocal.Contains(h.stableIndex)) continue;
                    if (mats != null)
                    {
                        ushort phys = gat.HandleToPhysical(h);
                        if (phys < mats.Length && !InMyArea(new Vector3(mats[phys].m03, mats[phys].m13, mats[phys].m23))) continue;
                    }
                    float born;
                    if (createdAt.TryGetValue(h.stableIndex, out born) && now - born < 3f) continue;
                    deleteList.Add(h);
                }
            }
            if (deleteList.Count > 0)
            {
                gat.DeleteInstances(deleteList.ToArray());
                foreach (var h in deleteList)
                {
                    ushort net;
                    if (localToNet.TryGetValue(h.stableIndex, out net)) { netToLocal.Remove(net); localToNet.Remove(h.stableIndex); }
                    moveFlags.Remove(h.stableIndex); createdAt.Remove(h.stableIndex); smooth.Remove(h.stableIndex);
                }
                DeletedTotal += deleteList.Count;
            }
            if (createdAt.Count > 2000) createdAt.Clear();
        }


        // ------------------------------------------------------------ Halten (wie bei Luna: wer hält, steuert)

        static void ReadHeld()
        {
            heldLocal.Clear();
            try
            {
                var hs = GAT.PlayerController.hand;
                if (hs == null) return;
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                if (fHandSlot == null) fHandSlot = typeof(GAT.HandService).GetField("handSlot", bf);
                if (fCarrySlots == null) fCarrySlots = typeof(GAT.HandService).GetField("carrySlots", bf);
                var h = fHandSlot != null ? fHandSlot.GetValue(hs) as GAT.HandService.CarrySlot : null;
                if (h != null && !h.activeInstance.isNull) heldLocal.Add(h.activeInstance.stableIndex);
                var slots = fCarrySlots != null ? fCarrySlots.GetValue(hs) as GAT.HandService.CarrySlot[] : null;
                if (slots != null) foreach (var sl in slots) if (sl != null && !sl.activeInstance.isNull) heldLocal.Add(sl.activeInstance.stableIndex);
            }
            catch { }
        }

        /// Spiegel, 10x pro Sekunde: selbst gehaltene Welpen an den Simulierenden melden.
        public static void TickHolder(Action<byte[], int> sendEdit)
        {
            var gat = GAT.World.gat;
            if (gat == null) return;
            ReadHeld();
            foreach (ushort id in heldLocal)
            {
                ushort net;
                if (!localToNet.TryGetValue(id, out net)) continue;
                var h = new GAT.Handle { stableIndex = id };
                ushort netCopy = net, idCopy = id;
                gat.GetInstanceMatrixAsync(h, m =>
                {
                    if (!m.HasValue) return;
                    heldPose[idCopy] = m.Value;
                    SendHoldEdit(EditGatHold, netCopy, m.Value, sendEdit);
                });
            }
            foreach (ushort id in heldBefore)
            {
                if (heldLocal.Contains(id)) continue;
                ushort net; Matrix4x4 m;
                if (localToNet.TryGetValue(id, out net) && heldPose.TryGetValue(id, out m)) SendHoldEdit(EditGatRelease, net, m, sendEdit);
                heldPose.Remove(id);
            }
            heldBefore.Clear();
            foreach (ushort id in heldLocal) heldBefore.Add(id);
        }

        static void SendHoldEdit(byte kind, ushort net, Matrix4x4 m, Action<byte[], int> sendEdit)
        {
            editMs.Position = 0;
            editW.Write(kind); editW.Write(net);
            editW.Write(m.m00); editW.Write(m.m01); editW.Write(m.m02); editW.Write(m.m03);
            editW.Write(m.m10); editW.Write(m.m11); editW.Write(m.m12); editW.Write(m.m13);
            editW.Write(m.m20); editW.Write(m.m21); editW.Write(m.m22); editW.Write(m.m23);
            editW.Flush();
            sendEdit(editMs.GetBuffer(), (int)editMs.Position);
        }

        /// Sim: ein Mitspieler hält einen Welpen bzw. lässt ihn los.
        public static void ApplyHolderEdit(byte kind, BinaryReader r)
        {
            var gat = GAT.World.gat;
            if (gat == null) return;
            ushort id = r.ReadUInt16();
            var m = Matrix4x4.identity;
            m.m00 = r.ReadSingle(); m.m01 = r.ReadSingle(); m.m02 = r.ReadSingle(); m.m03 = r.ReadSingle();
            m.m10 = r.ReadSingle(); m.m11 = r.ReadSingle(); m.m12 = r.ReadSingle(); m.m13 = r.ReadSingle();
            m.m20 = r.ReadSingle(); m.m21 = r.ReadSingle(); m.m22 = r.ReadSingle(); m.m23 = r.ReadSingle();
            m.m30 = 0; m.m31 = 0; m.m32 = 0; m.m33 = 1;
            if (!Finite(m.m03) || !Finite(m.m13) || !Finite(m.m23)) return;
            var h = new GAT.Handle { stableIndex = id };
            if (!gat.IsHandleValid(h) || h == MyHandle()) return;
            if (kind == EditGatHold) { remoteHeld.Add(id); gat.SetInstanceMatrix(h, m, false, true); }
            else { remoteHeld.Remove(id); gat.SetInstanceMatrix(h, m, true, true); }
        }

        // ------------------------------------------------------------ Wolfsmama

        /// Sim: Position der Wolfsmama (ihr Navigations-Agent) mitschicken.
        public static void CaptureWolf(Action<byte[], int> send)
        {
            var wm = GAT.WolfMama.ActiveInstance; var gat = GAT.World.gat;
            if (wm == null || gat == null || wolfReadPending) return;
            GAT.Handle fh = wm.FakeGATHandle;
            if (fh.isNull || !gat.IsHandleValid(fh)) return;
            wolfReadPending = true;
            gat.GetInstanceMatrixAsync(fh, m =>
            {
                wolfReadPending = false;
                if (!m.HasValue) return;
                Matrix4x4 v = m.Value;
                editMs.Position = 0;
                editW.Write(FlagWolf); editW.Write((ushort)0);
                editW.Write(v.m03); editW.Write(v.m13); editW.Write(v.m23);
                Quaternion q = Quaternion.LookRotation(new Vector3(v.m02, v.m12, v.m22), new Vector3(v.m01, v.m11, v.m21));
                editW.Write(q.x); editW.Write(q.y); editW.Write(q.z); editW.Write(q.w);
                editW.Write(new Vector3(v.m00, v.m10, v.m20).magnitude);
                editW.Flush();
                send(editMs.GetBuffer(), (int)editMs.Position);
            });
        }

        static void ApplyWolf(byte[] data, float now)
        {
            var wm = GAT.WolfMama.ActiveInstance; var gat = GAT.World.gat;
            if (wm == null || gat == null || data.Length < 3 + 32) return;
            var r = new BinaryReader(new MemoryStream(data, 3, data.Length - 3));
            Vector3 p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Quaternion q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float sc = r.ReadSingle();
            if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z) || !Finite(sc) || sc <= 0f) return;
            GAT.Handle fh = wm.FakeGATHandle;
            if (fh.isNull || !gat.IsHandleValid(fh)) return;
            if (wolfSmooth.Push(0, p, q, sc, now)) queue(fh, Matrix4x4.TRS(p, q, new Vector3(sc, sc, sc)), false, !WolfPlayerControlled);
            WolfInfo = "Wolfsmama abgeglichen";
        }

        public static void TickWolf(float now)
        {
            if (wolfSmooth.Moving == 0 || queue == null) return;
            var wm = GAT.WolfMama.ActiveInstance; var gat = GAT.World.gat;
            if (wm == null || gat == null) return;
            GAT.Handle fh = wm.FakeGATHandle;
            wolfSmooth.Tick(now, (k, p, q, sc) =>
            {
                if (fh.isNull || !gat.IsHandleValid(fh)) return false;
                queue(fh, Matrix4x4.TRS(p, q, new Vector3(sc, sc, sc)), false, !WolfPlayerControlled);
                return true;
            });
        }

        /// Spiegel: pro Bild die geglätteten Positionen schreiben.
        public static void Tick(float now)
        {
            var gat = GAT.World.gat;
            if (gat == null || queue == null || smooth.Moving == 0) return;
            smooth.Tick(now, (id, p, q, sc) =>
            {
                if (heldLocal.Contains(id)) return false;
                var h = new GAT.Handle { stableIndex = id };
                if (!gat.IsHandleValid(h)) return false;
                queue(h, Matrix4x4.TRS(p, q, new Vector3(sc, sc, sc)), false, true);
                return true;
            });
        }

        // ------------------------------------------------------------ Rollenwechsel

        static void SetChunkManager(bool on)
        {
            try
            {
                var cm = GAT.World.gatChunkManager;
                if (cm == null) return;
                if (!on && cm.enabled) { cm.enabled = false; chunkManagerOff = true; }
                else if (on && chunkManagerOff) { cm.enabled = true; chunkManagerOff = false; }
            }
            catch (Exception e) { Log.Write("Tier-Verwaltung umschalten: " + e.Message); }
        }

        static readonly List<Behaviour> pausedAi = new List<Behaviour>();

        /// Spiegel: Tier-KI (Fressen, Jagen, Fliehen) und Befehlsausführung pausieren.
        /// Sonst verändert der Spiegel die Welt selbst (z. B. Welpen heben Bretter auf) und läuft auseinander.
        static void PauseAi(bool pause)
        {
            try
            {
                if (pause)
                {
                    var list = typeof(GAT.Autonomy).GetField("ActiveAutonomies", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    var autos = list != null ? list.GetValue(null) as System.Collections.IList : null;
                    if (autos != null) foreach (object o in autos) { var b = o as Behaviour; if (b != null && b.enabled) { b.enabled = false; pausedAi.Add(b); } }
                    var cm = GAT.World.gatCommandManager;
                    if (cm != null && cm.enabled) { cm.enabled = false; pausedAi.Add(cm); }
                    Log.Write("Spiegel: " + pausedAi.Count + " KI-Komponenten pausiert");
                }
                else
                {
                    foreach (var b in pausedAi) if (b != null) b.enabled = true;
                    if (pausedAi.Count > 0) Log.Write(pausedAi.Count + " KI-Komponenten wieder aktiv");
                    pausedAi.Clear();
                }
            }
            catch (Exception e) { Log.Write("KI umschalten: " + e.Message); }
        }

        public static void BecomeMirror()
        {
            ClearMaps();
            PauseAi(true);
            // Der Spiegel soll nicht selbst wilde Tiere ein- und auspacken; das bestimmt der simulierende Spieler.
            SetChunkManager(false);
            Log.Write("Rolle: Spiegel (Positionen kommen vom simulierenden Spieler)");
        }

        /// Dieser Spieler simuliert ab jetzt selbst: Bewegung wieder einschalten.
        public static void BecomeSimulator()
        {
            try
            {
                var gat = GAT.World.gat;
                if (gat != null)
                {
                    int n = 0;
                    foreach (var kv in moveFlags)
                    {
                        if (!kv.Value) continue;
                        var h = new GAT.Handle { stableIndex = kv.Key };
                        if (gat.IsHandleValid(h)) { gat.SetInstanceFlag(h, GAT.GAT.InstanceFlags.Movement, true); n++; }
                    }
                    if (n > 0) Log.Write("Bewegung für " + n + " Objekte wieder eingeschaltet");
                }
            }
            catch (Exception e) { Log.Write("Übernahme der Simulation: " + e.Message); }
            ClearMaps();
            PauseAi(false);
            SetChunkManager(true);
            Log.Write("Rolle: simuliert selbst");
        }

        static void ClearMaps()
        {
            netToLocal.Clear(); localToNet.Clear(); moveFlags.Clear(); createdAt.Clear(); seen.Clear(); collecting = false;
            smooth.Clear(); wolfSmooth.Clear();
            heldLocal.Clear(); heldBefore.Clear(); heldPose.Clear(); remoteHeld.Clear(); wolfReadPending = false;
            Array.Clear(sentOnce, 0, sentOnce.Length);
            SentLast = 0; MirroredLast = 0; Tracked = 0;
        }

        /// Nach einem Weltwechsel passen die alten Zuordnungen nicht mehr.
        public static void WorldChanged() { ClearMaps(); playerTemplate = -2; fakeTemplate = -2; queue = null; chunkManagerOff = false; RigidSync.Clear(); }
    }
}
