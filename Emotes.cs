// Emote-Panel (F3): Welpen-Spieler rufen mit den Stimmen aus dem Spiel ("uppie", "mama", ...) und ihr
// Welpe spielt dazu eine passende Animation. Wolf-Mama-Spieler bekommen ihre eigenen Rufe.
// Übertragung als Edit 41 (vom Spieler selbst): jeder spielt Ton und Animation bei sich ab.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FamilyTimeOnline
{
    public partial class OnlineMod
    {
        const byte EditEmote = 41;

        struct Emote
        {
            public string De, En, Sound; public int Anim;   // Anim: GAT.AnimationEnum, -1 = keine
            public Emote(string de, string en, string sound, int anim) { De = de; En = en; Sound = sound; Anim = anim; }
        }

        // Werte aus GAT.AnimationEnum
        const int A_WANT = 3, A_EAT = 4, A_IDLE = 14, A_ALERT = 17, A_WATER_SHAKE = 19, A_STARTLE = 20, A_SIT_START = 26,
                  A_JUMP = 38, A_STANDING_BURP = 40, A_STANDING_FRENZY = 49, A_OOH = 51, A_DISAPPROVE = 53, A_HUNGER = 0;

        static readonly Emote[] PupEmotes =
        {
            new Emote("Uppie!", "Uppie!", "uppie", A_WANT),
            new Emote("Mama!", "Mama!", "mama", A_WANT),
            new Emote("Papa!", "Papa!", "papa", A_WANT),
            new Emote("Awoo!", "Awoo!", "awoo", A_ALERT),
            new Emote("Wuff!", "Woof!", "bark", A_ALERT),
            new Emote("Kichern", "Giggle", "giggle", A_OOH),
            new Emote("Lachen", "Laugh", "laugh", A_STANDING_FRENZY),
            new Emote("Wahoo!", "Wahoo!", "wahoo", A_JUMP),
            new Emote("Ooh!", "Ooh!", "ooh", A_OOH),
            new Emote("Oh!", "Oh!", "oh", A_STARTLE),
            new Emote("Woah!", "Woah!", "woah", A_STARTLE),
            new Emote("Hmpf!", "Hmph!", "disapproval", A_DISAPPROVE),
            new Emote("Verspielt", "Playful", "playful", A_STANDING_FRENZY),
            new Emote("Süß", "Cute", "adorable", A_OOH),
            new Emote("Quiek", "Squeak", "squeak", A_STARTLE),
            new Emote("Schnüffeln", "Sniff", "sniff", A_IDLE),
            new Emote("Hunger", "Hungry", "stomach", A_HUNGER),
            new Emote("Mampf", "Nom", "nom", A_EAT),
            new Emote("Rülpser", "Burp", "burp", A_STANDING_BURP),
            new Emote("Chicky!", "Chicky!", "chicky", A_ALERT),
            new Emote("Piggy!", "Piggy!", "piggy", A_ALERT),
            new Emote("Lamb!", "Lamb!", "lamb", A_ALERT),
            new Emote("Hinsetzen", "Sit", null, A_SIT_START),
            new Emote("Schütteln", "Shake", "water_shake", A_WATER_SHAKE),
        };

        static readonly Emote[] WolfEmotes =
        {
            new Emote("Brüllen", "Roar", "wolf_mama_roar", -1),
            new Emote("Wow!", "Wow!", "wolf_mama_wow", -1),
            new Emote("Suchen", "Search", "wolf_mama_search", -1),
            new Emote("Gefunden", "Found", "wolf_mama_search_end", -1),
            new Emote("Staunen", "Gasp", "mama_gasp", -1),
            new Emote("Verwirrt", "Confused", "mama_confused", -1),
            new Emote("Schrei", "Scream", "mama_scream", -1),
        };

        bool emoteOpen;
        float lastEmote = -10f;

        const byte KindPup = 1, KindWolf = 2;

        /// Was darf ich gerade auslösen? Liste aus (Art, Nummer).
        List<KeyValuePair<byte, int>> EmoteList()
        {
            var l = new List<KeyValuePair<byte, int>>();
            if (!net.Connected || !synced) return l;
            if (net.IsPupPlayer(net.MyId)) { for (int i = 0; i < PupEmotes.Length; i++) l.Add(new KeyValuePair<byte, int>(KindPup, i)); return l; }
            if (net.WolfPlayer == net.MyId) for (int i = 0; i < WolfEmotes.Length; i++) l.Add(new KeyValuePair<byte, int>(KindWolf, i));
            return l;
        }

        string EmoteName(byte kind, int i)
        {
            if (kind == KindPup) return L.T(PupEmotes[i].De, PupEmotes[i].En);
            if (kind == KindWolf) return L.T(WolfEmotes[i].De, WolfEmotes[i].En);
            return "";
        }

        void SetEmoteOpen(bool on)
        {
            if (emoteOpen == on) return;
            emoteOpen = on;
            Bridge.SetUiMode(open || emoteOpen);
        }

        void TickEmotes()
        {
            if (emoteOpen && EmoteList().Count == 0) SetEmoteOpen(false);
        }

        void DoEmote(int kind, int index)
        {
            float now = Time.unscaledTime;
            if (now - lastEmote < 0.6f) return;   // nicht zuspammen
            lastEmote = now;
            byte variant = (byte)UnityEngine.Random.Range(0, 255);
            PlayEmote(net.MyId, (byte)kind, (byte)index, variant, true);
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(EditEmote); w.Write((byte)kind); w.Write((byte)index); w.Write(variant);
                w.Flush();
                net.SendEdit(ms.GetBuffer(), (int)ms.Length);
            }
        }

        /// Ein Mitspieler hat gerufen.
        void ApplyEmoteEdit(int from, byte[] data)
        {
            if (data.Length < 4 || from == net.MyId) return;
            byte kind = data[1], index = data[2], variant = data[3];
            // nur wer die Rolle wirklich hat, darf so rufen
            if (kind == KindPup && !net.IsPupPlayer(from)) return;
            if (kind == KindWolf && net.WolfPlayer != from) return;
            Remote r;
            if (!remotes.TryGetValue(from, out r) || !r.Info.HasState || r.Info.State.Seed != Bridge.Seed()) return;
            PlayEmote(from, kind, index, variant, false);
        }

        void PlayEmote(int player, byte kind, byte index, byte variant, bool mine)
        {
            Emote[] list = kind == 1 ? PupEmotes : kind == 2 ? WolfEmotes : null;
            if (list == null || index >= list.Length) return;
            Emote e = list[index];
            // Ort: Welpe bzw. Wolf Mama, sonst die gemeldete Position des Spielers
            Vector3 pos = Vector3.zero; bool hasPos = false;
            if (kind == 2) { Vector3 f; hasPos = WolfRole.TryGetPosition(out pos, out f); if (hasPos) pos += new Vector3(0, 1.2f, 0); }
            if (!hasPos)
            {
                if (mine) { Camera cam = null; try { cam = Camera.main; } catch { } if (cam != null) { pos = cam.transform.position; hasPos = true; } }
                else
                {
                    Remote r;
                    if (remotes.TryGetValue(player, out r) && r.Info.HasState)
                    {
                        var st = r.Info.State; float eye = st.HeadOffset > 0.2f && st.HeadOffset < 4f ? st.HeadOffset : PupRole.EyeHeight;
                        pos = new Vector3(st.X, st.Y - eye + 0.5f, st.Z); hasPos = true;
                    }
                }
            }
            if (e.Sound != null && hasPos)
            {
                float pitch = 0.95f + (variant % 16) / 100f;   // etwas Abwechslung, bei allen gleich
                Sfx.Play(e.Sound, pos, !mine, 0.9f, pitch, 45f);
            }
            if (kind == 1 && e.Anim >= 0) PlayPupAnimation(player, e.Anim);
            if (!mine && kind == 1) AddChat("* " + NameOf(player) + ": " + L.T(e.De, e.En));
        }

        static void PlayPupAnimation(int player, int anim)
        {
            try
            {
                PupRole.Link l;
                if (!PupRole.Links.TryGetValue(player, out l)) return;
                var gat = GAT.World.gat; var am = GAT.World.gatAnimationManager;
                if (gat == null || am == null) return;
                GAT.Handle h = PupRole.IsSimLocal ? new GAT.Handle { stableIndex = l.Sim } : Sync.LocalHandleFor(l.Sim);
                if (h.isNull || !gat.IsHandleValid(h)) return;
                am.PlayAnimations(new[] { h }, (GAT.AnimationEnum)anim);
            }
            catch (Exception e) { Log.Write("Welpen-Animation: " + e.Message); }
        }

        // ---------------------------------------------------------------- Anzeige

        void DrawEmotePanel(float sw, float sh)
        {
            if (!emoteOpen) return;
            var list = EmoteList();
            if (list.Count == 0) return;
            const int cols = 4; const float bw = 150f, bh = 32f, gap = 6f;
            int rows = (list.Count + cols - 1) / cols;
            float w = cols * bw + (cols - 1) * gap + 24f, h = rows * (bh + gap) + 54f;
            Rect p = new Rect(sw * 0.5f - w * 0.5f, sh - h - 40f, w, h);
            Ui.Panel(p, new Color(0.1f, 0.09f, 0.14f, 1f));
            string title = list[0].Key == KindPup ? L.T("Welpen-Rufe", "Pup calls") : list[0].Key == KindWolf ? L.T("Wolf-Mama-Rufe", "Wolf Mama calls") : L.T("Avatar-Emotes", "Avatar emotes");
            Ui.Label(new Rect(p.x + 12, p.y + 8, p.width - 24, 20), title + L.T("   (F3 = schließen, Tasten 1-9 und 0 für die ersten zehn)", "   (F3 = close, keys 1-9 and 0 for the first ten)"), new Color(1f, 0.85f, 0.65f));
            for (int i = 0; i < list.Count; i++)
            {
                Rect br = new Rect(p.x + 12 + (i % cols) * (bw + gap), p.y + 34 + (i / cols) * (bh + gap), bw, bh);
                string key = i < 9 ? (i + 1) + "  " : i == 9 ? "0  " : "";
                if (Ui.Button(br, key + EmoteName(list[i].Key, list[i].Value), Time.unscaledTime - lastEmote >= 0.6f)) DoEmote(list[i].Key, list[i].Value);
            }
        }

        /// Tasten im Panel (aus OnGUI).
        bool HandleEmoteKeys(Event ev)
        {
            if (ev.type != EventType.KeyDown) return false;
            var list = EmoteList();
            if (ev.keyCode == KeyCode.F3 && list.Count > 0) { SetEmoteOpen(!emoteOpen); ev.Use(); return true; }
            if (!emoteOpen || list.Count == 0) return false;
            if (ev.keyCode == KeyCode.Escape) { SetEmoteOpen(false); ev.Use(); return true; }
            int n = -1;
            if (ev.keyCode >= KeyCode.Alpha1 && ev.keyCode <= KeyCode.Alpha9) n = ev.keyCode - KeyCode.Alpha1;
            else if (ev.keyCode == KeyCode.Alpha0) n = 9;
            else if (ev.keyCode >= KeyCode.Keypad1 && ev.keyCode <= KeyCode.Keypad9) n = ev.keyCode - KeyCode.Keypad1;
            else if (ev.keyCode == KeyCode.Keypad0) n = 9;
            if (n >= 0 && n < list.Count) { DoEmote(list[n].Key, list[n].Value); ev.Use(); return true; }
            return false;
        }
    }
}
