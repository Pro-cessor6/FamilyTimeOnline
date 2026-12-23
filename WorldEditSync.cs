// Abgleich von Landschafts-Änderungen in beide Richtungen: Bäume fällen und Gras ausreißen (Props entfernen)
// und Graben (Bodenhöhe). Jeder Spieler schickt seine eigenen Änderungen, alle anderen übernehmen sie.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class WorldEditSync
    {
        public const byte EditPropRemove = 30, EditHeight = 31;
        const float EchoWindow = 3f;

        static object hookedHf, hookedProps;
        static Action<Unity.Mathematics.int2, byte> onHeight;
        static Action<uint> onProp;
        static readonly List<uint> outProps = new List<uint>();
        static readonly Dictionary<int, byte> outHeights = new Dictionary<int, byte>();
        static readonly Dictionary<uint, float> appliedProps = new Dictionary<uint, float>();      // Echo-Schutz
        static readonly Dictionary<int, KeyValuePair<byte, float>> appliedHeights = new Dictionary<int, KeyValuePair<byte, float>>();
        static readonly MemoryStream ms = new MemoryStream(4096);
        static readonly BinaryWriter w = new BinaryWriter(ms);
        static float now;
        public static bool Active;
        public static int SentProps, SentHeights, AppliedProps, AppliedHeights;

        static int Key(int x, int z) { return (x << 16) ^ (z & 0xFFFF); }

        static void Hook()
        {
            var hf = GAT.World.heightfield; var pm = GAT.World.propChunkManager;
            if (hf != null && !ReferenceEquals(hf, hookedHf))
            {
                if (onHeight == null) onHeight = OnHeight;
                hf.OnHeightfieldPointModified += onHeight;
                hookedHf = hf;
            }
            if (pm != null && !ReferenceEquals(pm, hookedProps))
            {
                if (onProp == null) onProp = OnProp;
                pm.onPropChanged += onProp;
                hookedProps = pm;
            }
        }

        static void OnHeight(Unity.Mathematics.int2 c, byte h)
        {
            if (!Active) return;
            int k = Key(c.x, c.y);
            KeyValuePair<byte, float> a;
            if (appliedHeights.TryGetValue(k, out a) && a.Key == h && now - a.Value < EchoWindow) return;   // kam von außen
            outHeights[k] = h;
        }

        static void OnProp(uint packedCell)
        {
            if (!Active) return;
            float t;
            if (appliedProps.TryGetValue(packedCell, out t) && now - t < EchoWindow) return;
            outProps.Add(packedCell);
        }

        /// Pro Bild: eigene Änderungen gebündelt verschicken.
        public static void Tick(float t, bool active, Action<byte[], int> send)
        {
            now = t; Active = active;
            if (!active) { outProps.Clear(); outHeights.Clear(); return; }
            try { Hook(); } catch (Exception e) { Log.Write("Landschaft einhängen: " + e.Message); }
            if (outProps.Count > 0)
            {
                for (int start = 0; start < outProps.Count; start += 4000)
                {
                    int n = Math.Min(4000, outProps.Count - start);
                    ms.Position = 0; w.Write(EditPropRemove); w.Write(n);
                    for (int i = 0; i < n; i++)
                    {
                        Vector3Int c = GAT.Cell.Unpack(outProps[start + i]);
                        w.Write(c.x); w.Write(c.z);
                    }
                    w.Flush(); send(ms.GetBuffer(), (int)ms.Position);
                }
                SentProps += outProps.Count; outProps.Clear();
            }
            if (outHeights.Count > 0)
            {
                ms.Position = 0; w.Write(EditHeight); w.Write(outHeights.Count);
                foreach (var kv in outHeights) { w.Write((short)(kv.Key >> 16)); w.Write((short)(kv.Key & 0xFFFF)); w.Write(kv.Value); }
                w.Flush();
                if (ms.Position <= Proto.MaxEntityBytes) send(ms.GetBuffer(), (int)ms.Position);
                SentHeights += outHeights.Count; outHeights.Clear();
            }
            if (appliedProps.Count > 20000) appliedProps.Clear();
            if (appliedHeights.Count > 20000) appliedHeights.Clear();
        }

        /// Änderung eines anderen Spielers übernehmen.
        public static void Apply(byte kind, BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 100000) return;
            if (kind == EditPropRemove)
            {
                var pm = GAT.World.propChunkManager;
                if (pm == null) return;
                for (int i = 0; i < n; i++)
                {
                    int x = r.ReadInt32(), z = r.ReadInt32();
                    if (x < 0 || z < 0) continue;
                    appliedProps[GAT.Cell.Pack(new Vector3Int(x, 0, z))] = now;
                    pm.RemoveProp(new Unity.Mathematics.uint2((uint)x, (uint)z));
                    AppliedProps++;
                }
            }
            else if (kind == EditHeight)
            {
                var hf = GAT.World.heightfield;
                if (hf == null) return;
                for (int i = 0; i < n; i++)
                {
                    int x = r.ReadInt16(), z = r.ReadInt16(); byte h = r.ReadByte();
                    appliedHeights[Key(x, z)] = new KeyValuePair<byte, float>(h, now);
                    hf.SetRawHeight(x, z, h);
                    AppliedHeights++;
                }
            }
        }

        public static void Reset() { outProps.Clear(); outHeights.Clear(); appliedProps.Clear(); appliedHeights.Clear(); hookedHf = null; hookedProps = null; }
    }
}
