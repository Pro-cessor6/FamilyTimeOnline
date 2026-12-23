using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    /// Gewitter über dem Rauswurf: dunkle Wolke, Regen, Blitze mit Lichtblitz und Donner.
    /// Nur Optik und Ton, keine Collider, die Spielwelt (auch ihr Wetter) bleibt unverändert.
    public class Storm
    {
        const float CloudHeight = 13f, Area = 9f, RainHeight = 14f;
        static Material cloudMat, rainMat, boltMat, glowMat;

        readonly Vector3 ground;
        readonly bool local;
        readonly System.Random rnd;
        GameObject root, cloud, rain;
        Light flashLight;
        AudioSource rainSound;
        readonly List<GameObject> bolts = new List<GameObject>();
        readonly List<float> boltEnd = new List<float>();
        readonly List<Mesh> meshes = new List<Mesh>();
        readonly Dictionary<GameObject, Mesh[]> boltMeshes = new Dictionary<GameObject, Mesh[]>();
        float lastThunder = -10f;

        /// Helligkeit des letzten Blitzes (0..1), für das Aufhellen des Bildschirms.
        public float Flash { get; private set; }
        float flashAt = -10f;

        static bool Ensure()
        {
            if (cloudMat != null) return true;
            if (!Avatar.EnsureAssets() || Avatar.UsedShader == null) return false;
            Shader sh = Avatar.UsedShader;
            cloudMat = Avatar.MakeMaterial(sh, new Color(0.16f, 0.17f, 0.21f), 2);
            rainMat = Avatar.MakeMaterial(sh, new Color(0.7f, 0.78f, 0.9f, 0.35f), 0);
            Blend(rainMat, 5, 10);              // durchscheinend
            boltMat = Avatar.MakeMaterial(sh, new Color(0.92f, 0.95f, 1f), 0);
            glowMat = Avatar.MakeMaterial(sh, new Color(0.45f, 0.6f, 1f, 0.45f), 0);
            Blend(glowMat, 5, 1);               // leuchtend (addiert)
            return true;
        }

        static void Blend(Material m, int src, int dst)
        {
            m.SetInt("_SrcBlend", src); m.SetInt("_DstBlend", dst); m.SetInt("_ZWrite", 0);
            m.renderQueue = 3000;
        }

        public Storm(Vector3 ground, bool local, int seed)
        {
            this.ground = ground; this.local = local;
            rnd = new System.Random(seed * 7919 + 17);
            if (!Ensure()) return;
            root = new GameObject("FTO_Gewitter");
            Object.DontDestroyOnLoad(root);
            root.transform.position = ground;

            // Wolke aus dunklen Ballen
            cloud = new GameObject("wolke"); cloud.transform.SetParent(root.transform, false);
            cloud.transform.localPosition = new Vector3(0, CloudHeight, 0);
            for (int i = 0; i < 16; i++)
            {
                float a = i / 16f * 6.2831853f, r = i % 2 == 0 ? 5.5f : 2.5f;
                float s = 4.5f + (float)rnd.NextDouble() * 3.5f;
                Vector3 p = new Vector3(Mathf.Cos(a) * r, (float)rnd.NextDouble() * 1.2f, Mathf.Sin(a) * r);
                Mesh bm = Avatar.ToMesh(Shapes.Ellipsoid(s, s * 0.5f, s), true); meshes.Add(bm);
                Avatar.AddRenderer(cloud.transform, "ballen", bm, cloudMat, p, Vector3.zero);
            }
            cloud.transform.localScale = new Vector3(0.01f, 0.01f, 0.01f);

            // Regen: dünne Striche, doppelt so hoch wie nötig, damit das Herunterschieben nahtlos wirkt
            var verts = new List<Vector3>(); var tris = new List<int>(); var norms = new List<Vector3>(); var cols = new List<Color32>();
            for (int i = 0; i < 500; i++)
            {
                float x = ((float)rnd.NextDouble() * 2f - 1f) * Area, z = ((float)rnd.NextDouble() * 2f - 1f) * Area;
                float y = (float)rnd.NextDouble() * RainHeight * 2f, len = 0.5f + (float)rnd.NextDouble() * 0.4f;
                for (int k = 0; k < 2; k++)
                {
                    // zwei gekreuzte Streifen, damit man sie aus jeder Richtung sieht
                    Vector3 side = k == 0 ? new Vector3(0.012f, 0, 0) : new Vector3(0, 0, 0.012f);
                    int b = verts.Count;
                    Vector3 c = new Vector3(x, y, z);
                    verts.Add(c - side); verts.Add(c + side); verts.Add(c + side + new Vector3(0, len, 0)); verts.Add(c - side + new Vector3(0, len, 0));
                    for (int q = 0; q < 4; q++) { norms.Add(Vector3.up); cols.Add(new Color32(255, 255, 255, 255)); }
                    tris.Add(b); tris.Add(b + 1); tris.Add(b + 2); tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
                }
            }
            var rm = new Mesh(); meshes.Add(rm); rm.SetVertices(verts); rm.SetNormals(norms); rm.SetColors(cols); rm.SetTriangles(tris, 0); rm.RecalculateBounds();
            rain = new GameObject("regen"); rain.transform.SetParent(root.transform, false);
            rain.AddComponent<MeshFilter>().sharedMesh = rm;
            rain.AddComponent<MeshRenderer>().sharedMaterial = rainMat;
            rain.SetActive(false);

            // Lichtblitz
            try
            {
                var lg = new GameObject("blitzlicht"); lg.transform.SetParent(root.transform, false);
                lg.transform.localPosition = new Vector3(0, 6f, 0);
                flashLight = lg.AddComponent<Light>();
                flashLight.color = new Color(0.8f, 0.87f, 1f);
                flashLight.intensity = 0f;
            }
            catch (System.Exception e) { Log.Write("Blitzlicht: " + e.Message); }

            Sfx.Play("thunder", ground + new Vector3(0, CloudHeight, 0), !local, 0.9f);
        }

        /// grow: 0..1 Aufziehen bzw. Abziehen des Gewitters.
        public void Tick(float now, float grow)
        {
            if (root == null) return;
            float s = Mathf.Max(0.01f, grow);
            cloud.transform.localScale = new Vector3(s, s, s);
            cloud.transform.localRotation = Quaternion.Euler(0, now * 6f, 0);
            bool raining = grow > 0.4f;
            if (rain.activeSelf != raining) rain.SetActive(raining);
            if (raining) rain.transform.localPosition = new Vector3(0, -((now * 16f) % RainHeight), 0);
            if (raining && rainSound == null) rainSound = Sfx.Loop("rain_outdoor_loop", ground + new Vector3(0, 3, 0), !local, 0.5f);
            if (rainSound != null) rainSound.volume = 0.55f * Mathf.Clamp01(grow);

            Flash = Mathf.Clamp01(1f - (now - flashAt) / 0.25f);
            // Flackern wie bei echten Blitzen
            float flicker = Flash > 0f && ((int)(now * 30f) % 3) != 1 ? Flash : Flash * 0.3f;
            if (flashLight != null) flashLight.intensity = flicker * 25f;
            for (int i = bolts.Count - 1; i >= 0; i--)
            {
                if (now >= boltEnd[i]) { DestroyBolt(bolts[i]); bolts.RemoveAt(i); boltEnd.RemoveAt(i); }
                else bolts[i].SetActive(((int)(now * 40f) + i) % 4 != 0);
            }
        }

        /// Blitz aus der Wolke in den Punkt target. thunder: Donner dazu (bei Dauerfeuer nicht jedes Mal).
        public void Strike(Vector3 target, float now, bool thunder)
        {
            if (root == null) return;
            Vector3 from = ground + new Vector3(((float)rnd.NextDouble() * 2f - 1f) * 4f, CloudHeight - 0.5f, ((float)rnd.NextDouble() * 2f - 1f) * 4f);
            var go = new GameObject("blitz");
            go.transform.SetParent(root.transform, false);
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.identity;
            var core = new List<Vector3>(); var glow = new List<Vector3>(); var coreT = new List<int>(); var glowT = new List<int>();
            Zigzag(from, target, 9, 0.9f, 0.05f, 0.35f, core, coreT, glow, glowT);
            // zwei Seitenäste
            for (int b = 0; b < 2; b++)
            {
                Vector3 mid = Vector3.Lerp(from, target, 0.3f + 0.25f * b);
                Vector3 end = mid + new Vector3(((float)rnd.NextDouble() * 2f - 1f) * 4f, -2.5f - (float)rnd.NextDouble() * 2f, ((float)rnd.NextDouble() * 2f - 1f) * 4f);
                Zigzag(mid, end, 5, 0.6f, 0.03f, 0.2f, core, coreT, glow, glowT);
            }
            boltMeshes[go] = new[] { AddMesh(go, core, coreT, boltMat), AddMesh(go, glow, glowT, glowMat) };
            bolts.Add(go); boltEnd.Add(now + 0.22f);
            flashAt = now;
            if (thunder && now - lastThunder > 0.35f) { lastThunder = now; Sfx.Play("thunder_close", target, !local, 1f, 0.9f + (float)rnd.NextDouble() * 0.25f, 120f); }
            Sfx.Play("sizzle", target, !local, 0.5f, 1.4f);
        }

        void Zigzag(Vector3 a, Vector3 b, int steps, float jitter, float w, float gw, List<Vector3> cv, List<int> ct, List<Vector3> gv, List<int> gt)
        {
            Vector3 prev = a;
            for (int i = 1; i <= steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / (float)steps);
                if (i < steps) p += new Vector3(((float)rnd.NextDouble() * 2f - 1f) * jitter, 0, ((float)rnd.NextDouble() * 2f - 1f) * jitter);
                Segment(prev, p, w, cv, ct);
                Segment(prev, p, gw, gv, gt);
                prev = p;
            }
        }

        // Vierkant-Stab zwischen zwei Punkten
        static void Segment(Vector3 a, Vector3 b, float w, List<Vector3> v, List<int> t)
        {
            Vector3 d = (b - a).normalized;
            Vector3 s1 = Vector3.Cross(d, Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right).normalized * w;
            Vector3 s2 = Vector3.Cross(d, s1).normalized * w;
            Vector3[] c = { s1 + s2, s1 - s2, -s1 - s2, -s1 + s2 };
            int baseI = v.Count;
            for (int i = 0; i < 4; i++) { v.Add(a + c[i]); v.Add(b + c[i]); }
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                int a0 = baseI + i * 2, a1 = a0 + 1, b0 = baseI + j * 2, b1 = b0 + 1;
                t.Add(a0); t.Add(b0); t.Add(b1); t.Add(a0); t.Add(b1); t.Add(a1);
                t.Add(a0); t.Add(b1); t.Add(b0); t.Add(a0); t.Add(a1); t.Add(b1);   // beidseitig
            }
        }

        void DestroyBolt(GameObject go)
        {
            Mesh[] ms;
            if (boltMeshes.TryGetValue(go, out ms)) { foreach (var m in ms) if (m != null) Object.Destroy(m); boltMeshes.Remove(go); }
            Object.Destroy(go);
        }

        static Mesh AddMesh(GameObject parent, List<Vector3> v, List<int> t, Material mat)
        {
            var m = new Mesh();
            var n = new List<Vector3>(); var c = new List<Color32>();
            for (int i = 0; i < v.Count; i++) { n.Add(Vector3.up); c.Add(new Color32(255, 255, 255, 255)); }
            m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetTriangles(t, 0); m.RecalculateBounds();
            var go = new GameObject("teil"); go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = m;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return m;
        }

        public void Dispose()
        {
            if (rainSound != null) { try { Object.Destroy(rainSound.gameObject); } catch { } rainSound = null; }
            foreach (var b in new List<GameObject>(bolts)) DestroyBolt(b);
            foreach (var m in meshes) if (m != null) Object.Destroy(m);
            meshes.Clear();
            if (root != null) Object.Destroy(root);
            root = null; bolts.Clear(); boltEnd.Clear();
        }
    }
}
