// Alpha-Version vom Hub installieren.
// Die laufende Mod-Datei lässt sich nicht ersetzen (das Spiel hat sie geöffnet). Deshalb wird die neue Datei
// daneben gespeichert (FamilyTimeOnline_<Version>.dll) und in doorstop_config.ini als Startdatei eingetragen.
// Beim nächsten Spielstart lädt das Spiel die neue Version, und die alte Datei wird aufgeräumt.
using System;
using System.IO;
using System.Text;

namespace FamilyTimeOnline
{
    public static class AlphaUpdate
    {
        const string DllName = "FamilyTimeOnline.dll";

        static void WriteBytes(string path, byte[] data)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write)) fs.Write(data, 0, data.Length);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        /// Gibt einen Satz für die Statuszeile zurück.
        public static string Install(NetClient.AlphaResult res)
        {
            string folder = Log.ModFolder;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return L.T("Mod-Ordner nicht gefunden.", "Mod folder not found.");
            NetClient.AlphaFile dll = null;
            int texts = 0;
            foreach (var f in res.Files)
            {
                string low = f.Name.ToLowerInvariant();
                if (f.Name == DllName) { dll = f; continue; }
                // Anleitungen aktualisieren, aber nie Einstellungen, Hub-Liste oder Log überschreiben
                if (low.EndsWith(".txt") && low != "hub.txt" && low != "log.txt")
                {
                    try { WriteBytes(Path.Combine(folder, f.Name), f.Data); texts++; }
                    catch (Exception e) { Log.Write("Alpha: " + f.Name + ": " + e.Message); }
                }
            }
            if (dll == null) return L.T("Im Alpha-Paket fehlt die Mod-Datei.", "The alpha package has no mod file.");
            if (dll.Data.Length < 1024 || dll.Data[0] != (byte)'M' || dll.Data[1] != (byte)'Z') return L.T("Die Mod-Datei im Alpha-Paket ist beschädigt.", "The mod file in the alpha package is damaged.");

            // Dateiname aus der Version, nur sichere Zeichen
            var sb = new StringBuilder();
            foreach (char ch in res.Version) sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
            string own = "";
            try { own = Path.GetFileName(typeof(AlphaUpdate).Assembly.Location); } catch { }
            string name = "FamilyTimeOnline_" + (sb.Length > 0 ? sb.ToString() : "alpha") + ".dll";
            if (string.Equals(name, own, StringComparison.OrdinalIgnoreCase)) name = "FamilyTimeOnline_" + sb + "_neu.dll";
            try { WriteBytes(Path.Combine(folder, name), dll.Data); }
            catch (Exception e) { return L.T("Konnte die neue Mod nicht speichern: ", "Could not save the new mod: ") + e.Message; }

            // Startdatei umstellen
            string ini = Path.Combine(Path.GetDirectoryName(folder) ?? "", "doorstop_config.ini");
            string dirName = Path.GetFileName(folder);
            try
            {
                if (!File.Exists(ini)) throw new Exception("doorstop_config.ini fehlt");
                string[] lines = File.ReadAllLines(ini);
                bool found = false;
                for (int i = 0; i < lines.Length; i++)
                    if (lines[i].TrimStart().StartsWith("target_assembly", StringComparison.OrdinalIgnoreCase))
                    { lines[i] = "target_assembly=" + dirName + "\\" + name; found = true; }
                if (!found) throw new Exception("target_assembly nicht gefunden");
                File.WriteAllText(ini, string.Join("\r\n", lines) + "\r\n");
            }
            catch (Exception e)
            {
                Log.Write("Alpha: Startdatei nicht umgestellt: " + e.Message);
                return L.T("Gespeichert als ", "Saved as ") + name + L.T(". Bitte Spiel schließen und die Datei in FamilyTimeOnline.dll umbenennen.", ". Please close the game and rename it to FamilyTimeOnline.dll.");
            }
            Log.Write("Alpha " + res.Version + " installiert als " + name + " (" + texts + " Textdateien)");
            return L.T("Alpha ", "Alpha ") + res.Version + L.T(" installiert. Starte das Spiel neu, um sie zu benutzen.", " installed. Restart the game to use it.");
        }

        /// Beim Start: alte Mod-Dateien neben der gerade geladenen aufräumen.
        public static void CleanupOld()
        {
            try
            {
                string folder = Log.ModFolder;
                string own = Path.GetFileName(typeof(AlphaUpdate).Assembly.Location);
                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(own)) return;
                DateTime ownTime = File.GetLastWriteTime(Path.Combine(folder, own));
                foreach (string f in Directory.GetFiles(folder, "FamilyTimeOnline*.dll*"))
                {
                    string n = Path.GetFileName(f);
                    if (string.Equals(n, own, StringComparison.OrdinalIgnoreCase)) continue;
                    // nur ältere Dateien: eine von Hand neu hineinkopierte Mod nie löschen
                    if (File.GetLastWriteTime(f) >= ownTime) continue;
                    try { File.Delete(f); Log.Write("Alte Mod-Datei entfernt: " + n); } catch { }
                }
            }
            catch (Exception e) { Log.Write("Aufräumen: " + e.Message); }
        }
    }
}
