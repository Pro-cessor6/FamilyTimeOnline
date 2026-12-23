using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    /// Rauswurf-Effekt: Der Spieler schwebt hoch, wird von einer fliegenden Widder-Herde gerammt,
    /// prallt in einer unsichtbaren Kiste von den Wänden ab, landet wieder in der Mitte - 33 Mal.
    /// Läuft bei jedem Spieler lokal (gleicher Ablauf, nur die Startzeit kommt vom Hub). Nur Optik:
    /// keine Collider, nichts in der Welt wird verändert.
    public class PunishShow
    {
        const int HerdSize = 5;
        const float Box = 4.5f, Ceiling = 7f, Hover = 3f;

        public readonly Vector3 Ground;      // Füße des Spielers beim Start
        public readonly float Start;
        public int Cycle { get; private set; }     // 0 = Aufsteigen, 1..33 = Ladevorgänge
        public bool Done { get; private set; }
        public bool Ending { get; private set; }
        public float Flash { get; private set; }   // 0..1 kurz nach jedem Zurücksetzen
        public float LightningFlash { get { return storm != null ? storm.Flash : 0f; } }
        public Vector3 Pos { get; private set; }   // Füße der Figur
        public Quaternion Rot { get; private set; }
        public float Scale { get; private set; }

        readonly int seed;
        readonly List<Ram> herd = new List<Ram>();
        readonly float[] cycleStart = new float[Proto.PunishCycles + 1];
        int lastCycle = -1;
        bool bouncing;
        Vector3 vel, spinAxis = Vector3.right;
        float spin, spinSpeed, flashAt = -10f;
        readonly bool local;           // eigener Rauswurf: Töne direkt im Ohr statt im Raum
        Storm storm;
        bool herdSounded;
        float nextStrike, lastWall = -10f, lastHitVoice = -10f;

        public PunishShow(Vector3 ground, int seed, float now, bool local)
        {
            Ground = ground; this.seed = seed; Start = now; this.local = local;
            float t = Proto.PunishIntro;
            for (int i = 0; i < Proto.PunishCycles; i++) { cycleStart[i] = t; t += Proto.PunishCycleLength(i); }
            cycleStart[Proto.PunishCycles] = t;
            Pos = ground; Rot = Quaternion.identity; Scale = 1f;
            for (int i = 0; i < HerdSize; i++)
            {
                Ram r = null;
                try { r = Ram.Create(); } catch (System.Exception e) { Log.Write("Widder: " + e.Message); }
                if (r != null) herd.Add(r);
            }
            try { storm = new Storm(ground, local, seed); } catch (System.Exception e) { Log.Write("Gewitter: " + e.Message); storm = null; }
            Sfx.Play("woah", ground + new Vector3(0, 1.6f, 0), !local, 0.9f);
        }

        void Snd(string group, Vector3 pos, float vol = 0.8f, float pitch = 1f) { Sfx.Play(group, pos, !local, vol, pitch); }

        void Zap(float now, bool thunder)
        {
            if (storm != null) storm.Strike(Pos + new Vector3(0, 1f, 0), now, thunder);
        }

        public Vector3 Middle { get { return Ground + new Vector3(0, Hover, 0); } }

        float Hash(int i, int salt)
        {
            uint h = (uint)(seed * 73856093) ^ (uint)(i * 19349663) ^ (uint)(salt * 83492791);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xffffff) / (float)0xffffff;
        }

        Vector3 HerdDir(int i)
        {
            float a = Hash(i, 1) * 6.2831853f;
            return new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
        }

        public void Tick(float now, float dt)
        {
            if (Done) return;
            float t = now - Start;
            float end = cycleStart[Proto.PunishCycles];
            Flash = Mathf.Clamp01(1f - (now - flashAt) / 0.18f);
            dt = Mathf.Min(dt, 0.05f);

            if (t < Proto.PunishIntro)
            {
                // Hochschweben, langsam um sich selbst drehen
                float k = t / Proto.PunishIntro; k = k * k * (3f - 2f * k);
                Pos = Ground + new Vector3(0, Hover * k + Mathf.Sin(t * 6f) * 0.05f, 0);
                Rot = Quaternion.Euler(0, t * 90f, Mathf.Sin(t * 3f) * 8f);
                Cycle = 0; HideHerd();
                if (storm != null) storm.Tick(now, t / Proto.PunishIntro);
                return;
            }
            if (t >= end)
            {
                // Ende: schrumpft auf einen Punkt zusammen
                if (!Ending)
                {
                    Ending = true;
                    Zap(now, true); Zap(now, false); Zap(now, false);   // letzter Dreifach-Blitz
                    Snd("pop_out", Middle, 1f, 0.6f);
                }
                HideHerd();
                float k = Mathf.Clamp01((t - end) / Proto.PunishOutro);
                if (storm != null) storm.Tick(now, 1f - k);
                Scale = 1f - k; Pos = Middle; Rot = Quaternion.Euler(0, t * 720f, 0);
                if (k >= 1f) { Done = true; Dispose(); }
                return;
            }
            if (storm != null) storm.Tick(now, 1f);

            int i = 0;
            while (i + 1 < Proto.PunishCycles && t >= cycleStart[i + 1]) i++;
            float d = Proto.PunishCycleLength(i), u = t - cycleStart[i];
            float hit = d * 0.38f;
            Vector3 dir = HerdDir(i), side = new Vector3(-dir.z, 0f, dir.x);
            Cycle = i + 1;
            if (i != lastCycle)
            {
                // Zurück in die Mitte teleportiert
                lastCycle = i; bouncing = false; flashAt = now; herdSounded = false;
                Pos = Middle; Rot = Quaternion.LookRotation(-dir);
                // "Datei wird geladen" - mit jedem Mal etwas höher; dazu ein Blitz in die Mitte
                Snd("loading", Middle, 0.7f, 0.8f + i * 0.025f);
                Zap(now, true);
            }

            // Herde: fliegt durch die Mitte, der vorderste Widder trifft zum Zeitpunkt "hit"
            float run = 13f / Mathf.Max(hit, 0.08f);
            if (!herdSounded)
            {
                herdSounded = true;
                Vector3 from = Middle - dir * 8f;
                Snd("charging_feet", from, 0.9f, 1f + i * 0.01f);
                Snd("sheep_angry", from, 1f, 0.85f + Hash(i, 9) * 0.3f);
            }
            for (int h = 0; h < herd.Count; h++)
            {
                float back = h == 0 ? 0f : 1.1f + (h - 1) * 0.55f + Hash(i * 7 + h, 2) * 0.4f;
                float lat = h == 0 ? 0f : (h % 2 == 0 ? 1f : -1f) * (0.8f + Hash(i * 7 + h, 3) * 0.7f);
                float up = (Hash(i * 7 + h, 4) - 0.5f) * 0.9f;
                float s = (u - hit) * run - back;
                if (s > 16f) { herd[h].Hide(); continue; }
                Vector3 p = Middle + new Vector3(0, 0.75f + up, 0) + dir * s + side * lat;
                herd[h].Pose(p, dir, t * 18f + h, 1f);
            }

            if (u < hit)
            {
                // wartet zitternd in der Mitte
                float w = Mathf.Sin(t * 40f) * 0.04f;
                Pos = Middle + side * w;
                return;
            }
            if (!bouncing)
            {
                bouncing = true;
                float power = 11f + Hash(i, 5) * 6f;
                vel = dir * power + new Vector3(0, 4f + Hash(i, 6) * 3f, 0) + side * ((Hash(i, 7) - 0.5f) * 6f);
                spinAxis = Vector3.Cross(Vector3.up, dir).normalized; if (spinAxis.sqrMagnitude < 0.01f) spinAxis = Vector3.right;
                spinSpeed = 540f + Hash(i, 8) * 540f;
                // Aufprall
                Snd(Hash(i, 10) < 0.5f ? "wham" : "berserk_hit", Middle, 1f, 0.9f + Hash(i, 11) * 0.3f);
                Snd("sheep_angry", Middle, 0.8f, 1.1f);
                if (now - lastHitVoice > 1.2f) { lastHitVoice = now; Snd(Hash(i, 12) < 0.5f ? "woah" : "startle", Middle, 0.8f); }
                Zap(now, true);
                nextStrike = now + 0.12f;
            }
            // Blitze im Dauerfeuer, je später desto dichter
            if (now >= nextStrike)
            {
                Zap(now, Hash(i, (int)(now * 10f)) < 0.35f);
                nextStrike = now + Mathf.Max(0.07f, 0.4f - i * 0.011f);
            }
            // Abprallen in der unsichtbaren Kiste
            Vector3 p2 = Pos + vel * dt;
            vel += new Vector3(0, -9f, 0) * dt;
            Vector3 rel = p2 - Ground;
            if (rel.x > Box) { rel.x = Box; vel.x = -Mathf.Abs(vel.x) * 0.85f; spinSpeed = -spinSpeed; }
            if (rel.x < -Box) { rel.x = -Box; vel.x = Mathf.Abs(vel.x) * 0.85f; spinSpeed = -spinSpeed; }
            if (rel.z > Box) { rel.z = Box; vel.z = -Mathf.Abs(vel.z) * 0.85f; spinSpeed = -spinSpeed; }
            if (rel.z < -Box) { rel.z = -Box; vel.z = Mathf.Abs(vel.z) * 0.85f; spinSpeed = -spinSpeed; }
            if (rel.y < 0.2f) { rel.y = 0.2f; vel.y = Mathf.Abs(vel.y) * 0.8f + 2f; }
            if (rel.y > Ceiling) { rel.y = Ceiling; vel.y = -Mathf.Abs(vel.y) * 0.85f; }
            bool hitWall = Mathf.Abs(rel.x) >= Box || Mathf.Abs(rel.z) >= Box || rel.y >= Ceiling;
            if (hitWall && now - lastWall > 0.15f) { lastWall = now; Snd(Hash(i, (int)(now * 7f)) < 0.5f ? "berserk_wall_hit" : "land_hard", Ground + rel, 0.7f, 1.1f); }
            Pos = Ground + rel;
            spin += spinSpeed * dt;
            Rot = Quaternion.AngleAxis(spin, spinAxis) * Quaternion.LookRotation(-dir);
        }

        /// Figur auf den Effekt setzen (nach Avatar.Tick aufrufen).
        public void Apply(Avatar a)
        {
            if (a == null || a.Root == null) return;
            if (Done || Scale <= 0.01f) { if (a.Root.activeSelf) a.Root.SetActive(false); return; }
            if (!a.Root.activeSelf) a.Root.SetActive(true);
            // Figur dreht sich um ihre Körpermitte, nicht um die Füße
            Vector3 center = new Vector3(0, 0.95f, 0);
            a.Root.transform.rotation = Rot;
            a.Root.transform.position = Pos + center - Rot * center * Scale;
            a.Root.transform.localScale = new Vector3(Scale, Scale, Scale);
        }

        void HideHerd() { foreach (var r in herd) r.Hide(); }

        public void Dispose()
        {
            if (storm != null) storm.Dispose();
            storm = null;
            foreach (var r in herd) r.Destroy();
            herd.Clear();
        }
    }
}
