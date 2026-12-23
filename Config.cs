using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FamilyTimeOnline
{
    public class SavedServer { public string Address = ""; }

    public class Config
    {
        public string PlayerName = "";
        public string ToggleKey = "F8";
        public bool BlockGameMenu = true;
        public bool FreshOnJoin = false;
        public bool SnapshotOnJoin = true;
        // eigener Avatar
        public string Language = "";   // "de", "en" oder leer = nach Windows-Sprache
        public List<SavedServer> Servers = new List<SavedServer>();
        /// Schlüssel, mit denen dieser Spieler seine eigenen Räume wieder als Leitung betritt: "adresse|raum" -> schlüssel
        public Dictionary<string, string> Keys = new Dictionary<string, string>();
        /// Adressen aus hub.txt (werden mit der Mod verteilt, nicht in den Einstellungen gespeichert)
        public List<string> Hubs = new List<string>();
        string path;

        public string GetKey(string address, int room) { string k; return Keys.TryGetValue(address + "|" + room, out k) ? k : ""; }
        public void SetKey(string address, int room, string key) { Keys[address + "|" + room] = key; Save(); }

        public static Config Load(string folder)
        {
            var c = new Config();
            c.path = Path.Combine(folder, "einstellungen.cfg");
            try
            {
                if (File.Exists(c.path))
                    foreach (string raw in File.ReadAllLines(c.path))
                    {
                        string line = raw.Trim();
                        int eq = line.IndexOf('=');
                        if (line.Length == 0 || line[0] == '#' || eq < 1) continue;
                        string key = line.Substring(0, eq).Trim().ToLowerInvariant(), val = line.Substring(eq + 1).Trim();
                        if (key == "name") c.PlayerName = Proto.CleanName(val);
                        else if (key == "taste" && val.Length > 0) c.ToggleKey = val;
                        else if (key == "spielmenue_sperren") c.BlockGameMenu = val != "0";
                        else if (key == "frischer_stand_beim_beitritt") c.FreshOnJoin = val == "1";
                        else if (key == "sicherung_beim_beitritt") c.SnapshotOnJoin = val != "0";
                        else if (key == "sprache" || key == "language") c.Language = val.ToLowerInvariant();
                        else if (key == "server" && val.Length > 0 && c.Servers.Count < 30) c.Servers.Add(new SavedServer { Address = val });
                        else if (key == "schluessel" && c.Keys.Count < 200)
                        {
                            int bar = val.LastIndexOf('|');
                            if (bar > 0) c.Keys[val.Substring(0, bar)] = val.Substring(bar + 1);
                        }
                    }
                string hubFile = Path.Combine(folder, "hub.txt");
                if (File.Exists(hubFile))
                    foreach (string raw in File.ReadAllLines(hubFile))
                    {
                        string line = raw.Trim();
                        if (line.Length > 0 && line[0] != '#' && c.Hubs.Count < 10) c.Hubs.Add(line);
                    }
            }
            catch (Exception e) { Log.Write("Einstellungen konnten nicht gelesen werden: " + e.Message); }
            return c;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("# Family Time Online - Einstellungen\r\n");
                sb.Append("name=").Append(PlayerName).Append("\r\n");
                sb.Append("# Taste zum Öffnen des Fensters (z. B. F8, F9, Insert)\r\n");
                sb.Append("taste=").Append(ToggleKey).Append("\r\n");
                sb.Append("# 1 = Spielmenü reagiert nicht auf Klicks, solange das Mod-Fenster offen ist\r\n");
                sb.Append("spielmenue_sperren=").Append(BlockGameMenu ? "1" : "0").Append("\r\n");
                sb.Append("# 1 = beim Beitritt eines Spielers die Welt frisch speichern (kurzer Ladebildschirm beim Simulierenden).\r\n");
                sb.Append("# 0 = Mitspieler bekommen den letzten Stand (nach dem Schlafen hochgeladen); Gebäude und Welpen gleichen sich live an.\r\n");
                sb.Append("frischer_stand_beim_beitritt=").Append(FreshOnJoin ? "1" : "0").Append("\r\n");
                sb.Append("# 1 = wenn ein neuer Spieler beitritt, sichert der simulierende Spieler die Welt auf dem Hub (kurzer Ladebildschirm).\r\n");
                sb.Append("#     Damit kann die Raum-Leitung später auf den Stand vor dem Beitritt zurücksetzen (z. B. nach einem Griefer).\r\n");
                sb.Append("sicherung_beim_beitritt=").Append(SnapshotOnJoin ? "1" : "0").Append("\r\n");
                sb.Append("# Eigener Avatar (wird in der Mod im Tab \"Avatar\" gewählt)\r\n");
                sb.Append("# 1 = eigene Avatare anderer Spieler anzeigen\r\n");
                sb.Append("# Sprache / language: de oder en (leer = nach Windows-Sprache)\r\n");
                sb.Append("sprache=").Append(Language).Append("\r\n");
                foreach (var s in Servers) sb.Append("server=").Append(s.Address).Append("\r\n");
                foreach (var k in Keys) sb.Append("schluessel=").Append(k.Key).Append('|').Append(k.Value).Append("\r\n");
                File.WriteAllText(path, sb.ToString());
            }
            catch (Exception e) { Log.Write("Einstellungen konnten nicht gespeichert werden: " + e.Message); }
        }
    }
}
