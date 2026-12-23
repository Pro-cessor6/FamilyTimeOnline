using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    /// Fliegender Widder für den Rauswurf-Effekt: wolliger Körper, dunkler Kopf, gedrehte Hörner.
    /// Nur Meshes, keine Collider: er stößt nichts in der Welt um.
    public class Ram
    {
        static Material woolMat, faceMat, hornMat;
        static readonly Dictionary<string, Mesh> cache = new Dictionary<string, Mesh>();

        public GameObject Root;
        readonly List<Transform> legs = new List<Transform>();
        Transform head;

        static Mesh M(string key, ShapeData d, bool shaded)
        {
            Mesh m;
            if (!cache.TryGetValue(key, out m)) { m = Avatar.ToMesh(d, shaded); cache[key] = m; }
            return m;
        }

        static bool Ensure()
        {
            if (woolMat != null) return true;
            if (!Avatar.EnsureAssets() || Avatar.UsedShader == null) return false;
            woolMat = Avatar.MakeMaterial(Avatar.UsedShader, new Color(0.93f, 0.91f, 0.86f), 2);
            faceMat = Avatar.MakeMaterial(Avatar.UsedShader, new Color(0.22f, 0.2f, 0.19f), 2);
            hornMat = Avatar.MakeMaterial(Avatar.UsedShader, new Color(0.62f, 0.52f, 0.38f), 2);
            return true;
        }

        // Teil mit dunkler Kontur (Rückseiten etwas größer), wie bei der Spielerfigur
        static void Part(Transform parent, string key, ShapeData body, ShapeData line, Material mat, Vector3 pos, Vector3 rot)
        {
            Avatar.AddRenderer(parent, key, M(key, body, true), mat, pos, rot);
            if (line != null) Avatar.AddRenderer(parent, key + "o", M(key + "o", line, false), Avatar.OutlineMaterial, pos, rot);
        }

        public static Ram Create()
        {
            if (!Ensure()) return null;
            const float o = 0.035f;
            var r = new Ram();
            r.Root = new GameObject("FTO_Widder");
            Object.DontDestroyOnLoad(r.Root);
            Transform t = r.Root.transform;

            // Wolle: ein Haufen weicher Kugeln (Blickrichtung = +z)
            Part(t, "wool0", Shapes.Ellipsoid(0.75f, 0.62f, 1.05f), Shapes.Ellipsoid(0.75f + o, 0.62f + o, 1.05f + o), woolMat, new Vector3(0, 0.75f, 0), Vector3.zero);
            Vector3[] puffs = {
                new Vector3(0.2f, 0.98f, 0.25f), new Vector3(-0.2f, 0.98f, 0.2f), new Vector3(0.18f, 0.95f, -0.28f), new Vector3(-0.2f, 0.96f, -0.3f),
                new Vector3(0.32f, 0.72f, 0.05f), new Vector3(-0.32f, 0.74f, -0.05f), new Vector3(0f, 0.8f, -0.48f), new Vector3(0f, 0.85f, 0.45f) };
            for (int i = 0; i < puffs.Length; i++)
            {
                float s = 0.36f + 0.05f * (i % 3);
                Part(t, "puff" + i, Shapes.Ellipsoid(s, s * 0.9f, s), null, woolMat, puffs[i], Vector3.zero);
            }

            // Kopf mit Hörnern
            var hg = new GameObject("kopf"); hg.transform.SetParent(t, false);
            hg.transform.localPosition = new Vector3(0, 0.88f, 0.55f);
            r.head = hg.transform;
            Part(r.head, "head", Shapes.Ellipsoid(0.3f, 0.32f, 0.46f), Shapes.Ellipsoid(0.3f + o, 0.32f + o, 0.46f + o), faceMat, new Vector3(0, -0.02f, 0.16f), new Vector3(28, 0, 0));
            Part(r.head, "cap", Shapes.Ellipsoid(0.32f, 0.2f, 0.28f), null, woolMat, new Vector3(0, 0.13f, 0.02f), Vector3.zero);
            Part(r.head, "earL", Shapes.Ellipsoid(0.2f, 0.06f, 0.1f), null, faceMat, new Vector3(0.2f, 0.04f, -0.02f), new Vector3(0, 0, -20));
            Part(r.head, "earR", Shapes.Ellipsoid(0.2f, 0.06f, 0.1f), null, faceMat, new Vector3(-0.2f, 0.04f, -0.02f), new Vector3(0, 0, 20));
            Part(r.head, "eyeL", Shapes.Ellipsoid(0.05f, 0.05f, 0.03f), null, woolMat, new Vector3(0.13f, 0.06f, 0.2f), Vector3.zero);
            Part(r.head, "eyeR", Shapes.Ellipsoid(0.05f, 0.05f, 0.03f), null, woolMat, new Vector3(-0.13f, 0.06f, 0.2f), Vector3.zero);
            // Horn: Kugelkette auf einer Spirale nach hinten-unten-vorne, dünner werdend
            for (int side = -1; side <= 1; side += 2)
            {
                const int n = 11;
                for (int k = 0; k < n; k++)
                {
                    float a = k / (float)(n - 1) * 5.2f;              // ~300° Drehung
                    float rad = 0.15f * (1f - k / (float)n * 0.45f);
                    Vector3 p = new Vector3(side * (0.15f + k * 0.012f), 0.12f + Mathf.Sin(a) * rad, -0.02f - (1f - Mathf.Cos(a)) * rad * 0.5f + Mathf.Sin(a * 0.5f) * 0.05f);
                    float th = 0.13f - k * 0.008f;
                    Part(r.head, "horn" + k, Shapes.Ellipsoid(th, th, th), Shapes.Ellipsoid(th + o * 0.6f, th + o * 0.6f, th + o * 0.6f), hornMat, p, Vector3.zero);
                }
            }

            // Beine
            Vector3[] legPos = { new Vector3(0.2f, 0.55f, 0.32f), new Vector3(-0.2f, 0.55f, 0.32f), new Vector3(0.2f, 0.55f, -0.32f), new Vector3(-0.2f, 0.55f, -0.32f) };
            for (int i = 0; i < 4; i++)
            {
                var lg = new GameObject("bein" + i); lg.transform.SetParent(t, false); lg.transform.localPosition = legPos[i];
                Part(lg.transform, "leg", Shapes.Capsule(0.055f, 0.55f), Shapes.Capsule(0.055f + o * 0.5f, 0.55f + o), faceMat, new Vector3(0, -0.25f, 0), Vector3.zero);
                r.legs.Add(lg.transform);
            }
            r.Root.SetActive(false);
            return r;
        }

        /// Stellt den Widder hin: Rumpfmitte bei pos, Blick in Richtung dir, phase für das Strampeln.
        public void Pose(Vector3 pos, Vector3 dir, float phase, float scale)
        {
            if (Root == null) return;
            if (!Root.activeSelf) Root.SetActive(true);
            dir.y = 0; if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
            Root.transform.position = pos - new Vector3(0, 0.75f * scale, 0);
            Root.transform.rotation = Quaternion.LookRotation(dir.normalized) * Quaternion.Euler(8f + Mathf.Sin(phase * 0.5f) * 4f, 0, Mathf.Sin(phase * 0.37f) * 6f);
            Root.transform.localScale = new Vector3(scale, scale, scale);
            for (int i = 0; i < legs.Count; i++)
            {
                float s = Mathf.Sin(phase + (i == 0 || i == 3 ? 0f : 3.14159f)) * 40f;
                legs[i].localRotation = Quaternion.Euler(i < 2 ? -35f + s : 35f + s, 0, 0);   // im Flug: vorne nach vorn, hinten nach hinten gestreckt
            }
            if (head != null) head.localRotation = Quaternion.Euler(22f, 0, 0);   // Kopf gesenkt zum Rammen
        }

        public void Hide() { if (Root != null && Root.activeSelf) Root.SetActive(false); }
        public void Destroy() { if (Root != null) Object.Destroy(Root); Root = null; }
    }
}
