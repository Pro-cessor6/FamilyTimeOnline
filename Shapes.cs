// Erzeugt die Grundformen für die Spielerfigur (nur Mathematik, einzeln testbar).
using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    public class ShapeData
    {
        public List<Vector3> Vertices = new List<Vector3>();
        public List<Vector3> Normals = new List<Vector3>();
        public List<int> Triangles = new List<int>();
        public List<float> Tone = new List<float>();   // Helligkeits-Faktor pro Punkt (Fellmuster)
    }

    public static class Shapes
    {
        const float Pi = 3.14159265f;

        static float Sqrt(float v) { return (float)System.Math.Sqrt(v); }

        /// Ring-Gitter von oben nach unten; liefert nach außen zeigende Dreiecke.
        static void Rings(ShapeData d, List<float> ys, List<float> rad, List<Vector3> nrm, int seg)
        {
            int rows = ys.Count, row = seg + 1;
            for (int r = 0; r < rows; r++)
                for (int s = 0; s <= seg; s++)
                {
                    float u = 2f * Pi * s / seg, cu = (float)System.Math.Cos(u), su = (float)System.Math.Sin(u);
                    d.Vertices.Add(new Vector3(cu * rad[r], ys[r], su * rad[r]));
                    Vector3 n = nrm[r];
                    Vector3 nn = new Vector3(cu * n.x, n.y, su * n.x);
                    float l = Sqrt(nn.x * nn.x + nn.y * nn.y + nn.z * nn.z);
                    d.Normals.Add(l > 1e-6f ? nn / l : new Vector3(0, n.y >= 0 ? 1 : -1, 0));
                    d.Tone.Add(1f);
                }
            for (int r = 0; r < rows - 1; r++)
                for (int s = 0; s < seg; s++)
                {
                    int a = r * row + s, b = a + 1, c = a + row, e = c + 1;
                    if (rad[r] > 1e-6f) { d.Triangles.Add(a); d.Triangles.Add(b); d.Triangles.Add(c); }
                    if (rad[r + 1] > 1e-6f) { d.Triangles.Add(b); d.Triangles.Add(e); d.Triangles.Add(c); }
                }
        }

        /// Ellipsoid mit Durchmessern dx, dy, dz um den Ursprung.
        public static ShapeData Ellipsoid(float dx, float dy, float dz, int seg = 16, int rings = 10)
        {
            var d = new ShapeData();
            float a = dx / 2, b = dy / 2, c = dz / 2;
            var ys = new List<float>(); var rad = new List<float>(); var nrm = new List<Vector3>();
            for (int r = 0; r <= rings; r++)
            {
                float v = Pi * r / rings, cy = (float)System.Math.Cos(v), sy = (float)System.Math.Sin(v);
                ys.Add(cy * b); rad.Add(sy); nrm.Add(new Vector3(sy, cy, 0));
            }
            Rings(d, ys, rad, nrm, seg);
            // in Ellipsoid verformen; Normalen passend umrechnen
            for (int i = 0; i < d.Vertices.Count; i++)
            {
                Vector3 p = d.Vertices[i];
                d.Vertices[i] = new Vector3(p.x * a, p.y, p.z * c);
                Vector3 n = new Vector3(p.x / a, p.y / (b * b) * b, p.z / c);
                float l = Sqrt(n.x * n.x + n.y * n.y + n.z * n.z);
                if (l > 1e-6f) d.Normals[i] = n / l;
            }
            return d;
        }

        /// Kapsel entlang y, mittig, Gesamtlänge len (mindestens 2*radius).
        public static ShapeData Capsule(float radius, float len, int seg = 14, int capRings = 5)
        {
            var d = new ShapeData();
            float half = System.Math.Max(0f, len / 2 - radius);
            var ys = new List<float>(); var rad = new List<float>(); var nrm = new List<Vector3>();
            for (int r = 0; r <= capRings; r++)
            {
                float v = Pi / 2 * r / capRings, cy = (float)System.Math.Cos(v), sy = (float)System.Math.Sin(v);
                ys.Add(half + cy * radius); rad.Add(sy * radius); nrm.Add(new Vector3(sy, cy, 0));
            }
            for (int r = 0; r <= capRings; r++)
            {
                float v = Pi / 2 + Pi / 2 * r / capRings, cy = (float)System.Math.Cos(v), sy = (float)System.Math.Sin(v);
                ys.Add(-half + cy * radius); rad.Add(sy * radius); nrm.Add(new Vector3(sy, cy, 0));
            }
            Rings(d, ys, rad, nrm, seg);
            return d;
        }

        /// Kasten, unten (y=0) bw x bd, oben (y=h) tw x td. Mit div > 1 werden die Seiten
        /// in Felder geteilt, die zufällig heller und dunkler sind (Fellmuster).
        public static ShapeData FurBox(float bw, float bd, float tw, float td, float h, int div, int seed)
        {
            var d = new ShapeData();
            Vector3[] p =
            {
                new Vector3(-bw / 2, 0, -bd / 2), new Vector3(bw / 2, 0, -bd / 2),
                new Vector3(bw / 2, 0, bd / 2), new Vector3(-bw / 2, 0, bd / 2),
                new Vector3(-tw / 2, h, -td / 2), new Vector3(tw / 2, h, -td / 2),
                new Vector3(tw / 2, h, td / 2), new Vector3(-tw / 2, h, td / 2),
            };
            uint state = (uint)seed * 2654435761u + 1u;
            Face(d, p[0], p[4], p[5], p[1], div, ref state); // hinten (-z)
            Face(d, p[2], p[6], p[7], p[3], div, ref state); // vorne (+z)
            Face(d, p[3], p[7], p[4], p[0], div, ref state); // links
            Face(d, p[1], p[5], p[6], p[2], div, ref state); // rechts
            Face(d, p[4], p[7], p[6], p[5], div, ref state); // oben
            Face(d, p[3], p[0], p[1], p[2], div, ref state); // unten
            return d;
        }

        static void Face(ShapeData d, Vector3 a, Vector3 b, Vector3 c, Vector3 e, int div, ref uint state)
        {
            Vector3 n = Vector3.Cross(b - a, c - a).normalized;
            if (div < 1) div = 1;
            for (int i = 0; i < div; i++)
                for (int j = 0; j < div; j++)
                {
                    float u0 = (float)i / div, u1 = (float)(i + 1) / div, v0 = (float)j / div, v1 = (float)(j + 1) / div;
                    // Punkt im Viereck a-b-c-e: u von a nach e, v von a nach b
                    Vector3 q00 = Lerp4(a, b, c, e, u0, v0), q01 = Lerp4(a, b, c, e, u0, v1);
                    Vector3 q11 = Lerp4(a, b, c, e, u1, v1), q10 = Lerp4(a, b, c, e, u1, v0);
                    float tone = 1f;
                    if (div > 1)
                    {
                        state = state * 1664525u + 1013904223u;
                        float rnd = (state >> 8) / 16777216f;
                        tone = rnd < 0.20f ? 0.58f + rnd * 0.5f : (rnd > 0.92f ? 1.0f : 0.80f + (rnd - 0.2f) * 0.12f);
                    }
                    int k = d.Vertices.Count;
                    d.Vertices.Add(q00); d.Vertices.Add(q01); d.Vertices.Add(q11); d.Vertices.Add(q10);
                    for (int t = 0; t < 4; t++) { d.Normals.Add(n); d.Tone.Add(tone); }
                    d.Triangles.Add(k); d.Triangles.Add(k + 1); d.Triangles.Add(k + 2);
                    d.Triangles.Add(k); d.Triangles.Add(k + 2); d.Triangles.Add(k + 3);
                }
        }

        static Vector3 Lerp4(Vector3 a, Vector3 b, Vector3 c, Vector3 e, float u, float v)
        {
            Vector3 left = a + (e - a) * u, right = b + (c - b) * u;
            return left + (right - left) * v;
        }

        /// Abgerundeter Körper aus Querschnitten (von oben nach unten), z. B. ein Mantel.
        /// rows: (y, halbe Breite, halbe Tiefe). Querschnitt ist ein abgerundetes Rechteck (Superellipse).
        /// Mit fur = true bekommt jeder Punkt einen zufälligen Farbton (weiche Fellflecken).
        public static ShapeData Loft(List<Vector3> rows, float grow, int seg, float power, bool fur, int seed)
        {
            var d = new ShapeData();
            int n = rows.Count, row = seg + 1;
            uint state = (uint)seed * 2654435761u + 7u;
            var tones = new float[n * row];
            for (int r = 0; r < n; r++)
            {
                float y = rows[r].x, a = rows[r].y, b = rows[r].z;
                if (a > 0) { a += grow; b += grow; }
                if (r == 0) y += grow;
                if (r == n - 1) y -= grow;
                for (int s = 0; s <= seg; s++)
                {
                    float u = 2f * Pi * (s % seg) / seg;
                    float cu = (float)System.Math.Cos(u), su = (float)System.Math.Sin(u);
                    float ex = 2f / power;
                    float px = System.Math.Sign(cu) * (float)System.Math.Pow(System.Math.Abs(cu), ex) * a;
                    float pz = System.Math.Sign(su) * (float)System.Math.Pow(System.Math.Abs(su), ex) * b;
                    d.Vertices.Add(new Vector3(px, y, pz));
                    d.Normals.Add(Vector3.zero);
                    float tone = 1f;
                    if (fur && s < seg)
                    {
                        state = state * 1664525u + 1013904223u;
                        float rnd = (state >> 8) / 16777216f;
                        tone = rnd < 0.22f ? 0.62f + rnd * 0.6f : (rnd > 0.93f ? 1.0f : 0.84f + (rnd - 0.22f) * 0.12f);
                    }
                    tones[r * row + s] = s == seg ? tones[r * row] : tone;
                }
            }
            for (int i = 0; i < tones.Length; i++) d.Tone.Add(tones[i]);
            for (int r = 0; r < n - 1; r++)
                for (int s = 0; s < seg; s++)
                {
                    int a = r * row + s, b = a + 1, c = a + row, e = c + 1;
                    if (rows[r].y > 0) { d.Triangles.Add(a); d.Triangles.Add(b); d.Triangles.Add(c); }
                    if (rows[r + 1].y > 0) { d.Triangles.Add(b); d.Triangles.Add(e); d.Triangles.Add(c); }
                }
            // Glatte Normalen: Flächennormalen aufsummieren, Naht und Pole zusammenführen
            var acc = new Vector3[d.Vertices.Count];
            for (int t = 0; t < d.Triangles.Count; t += 3)
            {
                int i0 = d.Triangles[t], i1 = d.Triangles[t + 1], i2 = d.Triangles[t + 2];
                Vector3 fn = Vector3.Cross(d.Vertices[i1] - d.Vertices[i0], d.Vertices[i2] - d.Vertices[i0]);
                acc[i0] += fn; acc[i1] += fn; acc[i2] += fn;
            }
            for (int r = 0; r < n; r++)
            {
                if (rows[r].y <= 0)
                {
                    Vector3 sum = Vector3.zero;
                    for (int s = 0; s <= seg; s++) sum += acc[r * row + s];
                    for (int s = 0; s <= seg; s++) acc[r * row + s] = sum;
                }
                else { Vector3 sum = acc[r * row] + acc[r * row + seg]; acc[r * row] = sum; acc[r * row + seg] = sum; }
            }
            for (int i = 0; i < acc.Length; i++)
            {
                float l = Sqrt(acc[i].x * acc[i].x + acc[i].y * acc[i].y + acc[i].z * acc[i].z);
                d.Normals[i] = l > 1e-9f ? acc[i] / l : Vector3.up;
            }
            return d;
        }
    }
}
