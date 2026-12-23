using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeOnline
{
    /// Spielt Geräusche aus dem Spiel selbst ab (Donner, Regen, Schafe ...). Eigene Klänge lassen sich
    /// nicht erzeugen (AudioClip.Create fehlt im Spiel), deshalb werden die vorhandenen Clips per Name gesucht.
    public static class Sfx
    {
        static Dictionary<string, List<AudioClip>> groups;
        static float scannedAt = -100f;
        static readonly System.Random rnd = new System.Random();

        static void Scan()
        {
            groups = new Dictionary<string, List<AudioClip>>();
            scannedAt = Time.unscaledTime;
            try
            {
                Object[] all = Resources.FindObjectsOfTypeAll(typeof(AudioClip));
                foreach (Object o in all)
                {
                    var c = o as AudioClip;
                    if (c == null) continue;
                    string n = c.name;
                    // "thunder_close3" -> Gruppe "thunder_close"
                    int end = n.Length;
                    while (end > 0 && char.IsDigit(n[end - 1])) end--;
                    while (end > 1 && (n[end - 1] == '_' || n[end - 1] == ' ' || n[end - 1] == '-')) end--;   // "uppie_3" -> "uppie"
                    string key = n.Substring(0, end);
                    List<AudioClip> list;
                    if (!groups.TryGetValue(key, out list)) { list = new List<AudioClip>(); groups[key] = list; }
                    list.Add(c);
                }
                Log.Write("Geräusche gefunden: " + all.Length);
            }
            catch (System.Exception e) { Log.Write("Geräusche suchen: " + e.Message); }
        }

        public static AudioClip Pick(string group)
        {
            if (groups == null || (groups.Count == 0 && Time.unscaledTime - scannedAt > 5f)) Scan();
            List<AudioClip> list;
            if (!groups.TryGetValue(group, out list) || list.Count == 0) return null;
            return list[rnd.Next(list.Count)];
        }

        static AudioSource Make(AudioClip clip, Vector3 pos, bool spatial, float volume, float pitch, float maxDist)
        {
            var go = new GameObject("FTO_Ton");
            Object.DontDestroyOnLoad(go);
            go.transform.position = pos;
            var s = go.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.clip = clip;
            s.volume = volume;
            s.pitch = pitch;
            s.spatialBlend = spatial ? 1f : 0f;
            s.minDistance = 4f;
            s.maxDistance = maxDist;
            s.dopplerLevel = 0f;
            return s;
        }

        /// Einmal abspielen. spatial = im Raum hörbar (leiser mit Abstand), sonst direkt im Ohr.
        public static void Play(string group, Vector3 pos, bool spatial, float volume = 0.8f, float pitch = 1f, float maxDist = 80f)
        {
            try
            {
                AudioClip clip = Pick(group);
                if (clip == null) return;
                AudioSource s = Make(clip, pos, spatial, volume, pitch, maxDist);
                s.Play();
                Object.Destroy(s.gameObject, clip.length / Mathf.Max(0.1f, pitch) + 0.2f);
            }
            catch (System.Exception e) { Log.Write("Ton " + group + ": " + e.Message); }
        }

        /// Dauerton (z. B. Regen). Rückgabe zum Lautstärke-Regeln und Stoppen.
        public static AudioSource Loop(string group, Vector3 pos, bool spatial, float volume, float maxDist = 60f)
        {
            try
            {
                AudioClip clip = Pick(group);
                if (clip == null) return null;
                AudioSource s = Make(clip, pos, spatial, volume, 1f, maxDist);
                s.loop = true;
                s.Play();
                return s;
            }
            catch (System.Exception e) { Log.Write("Ton " + group + ": " + e.Message); return null; }
        }
    }
}
