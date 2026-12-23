// Kleiner JSON-Leser für glTF-Dateien (unabhängig von Bibliotheken im Spiel).
// Ergebnis: Dictionary<string, object>, List<object>, double, string, bool oder null.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FamilyTimeOnline
{
    public static class Json
    {
        public static object Parse(string s)
        {
            int i = 0;
            object v = Value(s, ref i);
            return v;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON zu kurz");
            char c = s[i];
            if (c == '{') return Obj(s, ref i);
            if (c == '[') return Arr(s, ref i);
            if (c == '"') return Str(s, ref i);
            if (c == 't' && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (c == 'f' && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (c == 'n' && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            return Num(s, ref i);
        }

        static Dictionary<string, object> Obj(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                string k = Str(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON: ':' fehlt");
                i++;
                d[k] = Value(s, ref i);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("JSON: '}' fehlt");
            }
        }

        static List<object> Arr(string s, ref int i)
        {
            var l = new List<object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(Value(s, ref i));
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l; }
                throw new FormatException("JSON: ']' fehlt");
            }
        }

        static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("JSON: Text erwartet");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u': sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("JSON: Text nicht beendet");
        }

        static object Num(string s, ref int i)
        {
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == st) throw new FormatException("JSON: unerwartetes Zeichen '" + s[i] + "'");
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // ---- bequemer Zugriff ----
        public static Dictionary<string, object> O(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }
        public static List<object> A(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v as List<object> : null;
        }
        public static double N(object o, string key, double def)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) && v is double ? (double)v : def;
        }
        public static int I(object o, string key, int def) { return (int)N(o, key, def); }
        public static string S(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v as string : null;
        }
        public static bool Has(object o, string key) { var d = o as Dictionary<string, object>; return d != null && d.ContainsKey(key); }
        public static float[] Floats(List<object> l)
        {
            if (l == null) return null;
            var r = new float[l.Count];
            for (int k = 0; k < l.Count; k++) r[k] = l[k] is double ? (float)(double)l[k] : 0f;
            return r;
        }
    }
}
