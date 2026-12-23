// Kleines eigenes Bedienelemente-Set. Das Spiel enthält von Unitys IMGUI nur noch Label und Box,
// deshalb werden Schaltflächen und Textfelder hier selbst gebaut.
using UnityEngine;

namespace FamilyTimeOnline
{
    public static class Ui
    {
        public static int Focus;          // ID des aktiven Textfelds, 0 = keins
        public static bool Submitted;     // Enter im aktiven Textfeld gedrückt
        static Vector2 mouse;
        static bool mouseDown, repaint, clickUnclaimed;
        static EventType type;

        public static void Begin()
        {
            Event e = Event.current;
            type = e.type;
            mouse = e.mousePosition;
            repaint = type == EventType.Repaint;
            mouseDown = type == EventType.MouseDown && e.button == 0;
            clickUnclaimed = mouseDown;
            Submitted = false;
        }

        public static void End()
        {
            if (clickUnclaimed) Focus = 0;
        }

        public static bool Hover(Rect r) { return r.Contains(mouse); }

        public static void Panel(Rect r, Color tint)
        {
            if (!repaint) return;
            Color old = GUI.backgroundColor;
            GUI.backgroundColor = tint;
            GUI.Box(r, "");
            GUI.Box(r, "");
            GUI.backgroundColor = old;
        }

        public static void Label(Rect r, string text) { if (repaint) GUI.Label(r, text ?? ""); }

        public static void Label(Rect r, string text, Color color, TextAnchor anchor = TextAnchor.UpperLeft)
        {
            if (!repaint) return;
            GUIStyle st = GUI.skin.label;
            TextAnchor oldA = st.alignment; Color oldC = GUI.contentColor;
            st.alignment = anchor; GUI.contentColor = color;
            GUI.Label(r, text ?? "");
            st.alignment = oldA; GUI.contentColor = oldC;
        }

        /// Text mit dunklem Schatten, gut lesbar über der Spielwelt.
        public static void Shadowed(Rect r, string text, Color color, TextAnchor anchor)
        {
            if (!repaint) return;
            Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, Color.black, anchor);
            Label(r, text, color, anchor);
        }

        public static bool Button(Rect r, string text, bool enabled = true, bool highlighted = false)
        {
            bool hover = enabled && r.Contains(mouse);
            if (repaint)
            {
                Color oldB = GUI.backgroundColor, oldC = GUI.contentColor;
                if (!enabled) { GUI.backgroundColor = new Color(0.5f, 0.5f, 0.5f, 0.6f); GUI.contentColor = new Color(1, 1, 1, 0.45f); }
                else if (highlighted) GUI.backgroundColor = hover ? new Color(0.55f, 0.95f, 0.6f) : new Color(0.4f, 0.8f, 0.45f);
                else if (hover) GUI.backgroundColor = new Color(0.75f, 0.9f, 1f);
                GUI.Box(r, new GUIContent(text), GUI.skin.button);
                GUI.backgroundColor = oldB; GUI.contentColor = oldC;
            }
            if (mouseDown && hover)
            {
                clickUnclaimed = false;
                Focus = 0;
                Event.current.Use();
                mouseDown = false;
                return true;
            }
            return false;
        }

        public static string TextField(Rect r, string text, int id, int maxLength, bool hidden = false)
        {
            if (text == null) text = "";
            if (mouseDown && r.Contains(mouse)) { Focus = id; clickUnclaimed = false; }
            bool focused = Focus == id;
            if (focused && type == EventType.KeyDown)
            {
                Event e = Event.current;
                char c = e.character;
                if (e.keyCode == KeyCode.Backspace) { if (text.Length > 0) text = text.Substring(0, text.Length - 1); e.Use(); }
                else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { Submitted = true; e.Use(); }
                else if (e.keyCode == KeyCode.Escape || e.keyCode == KeyCode.Tab) { Focus = 0; e.Use(); }
                else if (e.keyCode == KeyCode.V && e.control)
                {
                    string clip = null;
                    try { clip = GUIUtility.systemCopyBuffer; } catch { }
                    if (clip != null) foreach (char ch in clip) if (ch >= ' ' && text.Length < maxLength) text += ch;
                    e.Use();
                }
                else if (c >= ' ' && c != 127 && !e.control)
                {
                    if (text.Length < maxLength) text += c;
                    e.Use();
                }
                else if (e.keyCode != KeyCode.None) e.Use(); // Taste nicht ans Spiel durchlassen
            }
            if (repaint)
            {
                string shown = hidden ? new string('*', text.Length) : text;
                if (focused && (int)(Time.unscaledTime * 2f) % 2 == 0) shown += "|";
                Color old = GUI.backgroundColor;
                if (focused) GUI.backgroundColor = new Color(0.8f, 0.95f, 1f);
                GUI.Box(r, new GUIContent(shown), GUI.skin.textField);
                GUI.backgroundColor = old;
            }
            return text;
        }

        static GUIContent whitePixel;

        /// Volle Fläche in einer Farbe (Alpha zählt). Ohne GUI.DrawTexture (fehlt im Spiel):
        /// eine 4x4-Weißtextur als Bild ohne Rand, über die GUI-Matrix auf die Fläche gestreckt.
        public static void Fill(Rect r, Color c)
        {
            if (!repaint || r.width <= 0 || r.height <= 0) return;
            if (whitePixel == null) whitePixel = new GUIContent("", Texture2D.whiteTexture, "");
            Matrix4x4 oldM = GUI.matrix; Color oldC = GUI.color;
            GUI.matrix = oldM * Matrix4x4.TRS(new Vector3(r.x, r.y, 0), Quaternion.identity, new Vector3(r.width / 4f, r.height / 4f, 1f));
            GUI.color = c;
            GUI.Label(new Rect(0, 0, 4, 4), whitePixel, GUIStyle.none);
            GUI.color = oldC; GUI.matrix = oldM;
        }

        /// Großer Text: die Schriftgröße lässt sich im Spiel nicht setzen, daher wird über die Matrix vergrößert.
        public static void Big(Rect r, string text, Color color, int size, TextAnchor anchor = TextAnchor.MiddleCenter)
        {
            if (!repaint) return;
            float k = size / 13f;
            Matrix4x4 oldM = GUI.matrix;
            GUI.matrix = oldM * Matrix4x4.TRS(new Vector3(r.x, r.y, 0), Quaternion.identity, new Vector3(k, k, 1f));
            Shadowed(new Rect(0, 0, r.width / k, r.height / k), text, color, anchor);
            GUI.matrix = oldM;
        }

        /// Mausrad-Scrollen über einem Bereich. Gibt den neuen Versatz in Zeilen zurück.
        public static int Scroll(Rect area, int offset, int rows, int visibleRows)
        {
            if (type == EventType.ScrollWheel && area.Contains(mouse))
            {
                offset += Event.current.delta.y > 0 ? 1 : -1;
                Event.current.Use();
            }
            int max = rows - visibleRows;
            if (offset > max) offset = max;
            if (offset < 0) offset = 0;
            return offset;
        }
    }
}
