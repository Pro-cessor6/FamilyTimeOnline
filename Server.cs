// Family Time Online - Hub-Server nach dem Vorbild von Luna Multiplayer (KSP).
// Ein Hub beherbergt viele Räume. Jeder Raum hat seine eigene Welt, eigene Sperren und eigene Spieler.
// Der Hub simuliert nichts: Er bewahrt Welten auf, vergibt Sperren und leitet Änderungen weiter.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace FamilyTimeOnline
{
    class Room
    {
        public int Id;
        public string Name = "", Password = "", AdminKey = "", CreatorIp = "";
        public readonly Dictionary<int, Client> Clients = new Dictionary<int, Client>();
        public readonly Dictionary<string, int> Locks = new Dictionary<string, int>();
        public DateTime LastUsed = DateTime.UtcNow;
        public bool Deleted;

        // Universum (die aufbewahrte Welt dieses Raums)
        public readonly object UniGate = new object();
        public string Dir, File, Meta;
        public int Version; public string Info = ""; public bool Exists;
        public readonly List<int> Pending = new List<int>();
        public bool UploadRequested; public DateTime UploadRequestedAt;
        public DateTime LastAutosave = DateTime.UtcNow;

        // Verlauf (Weltstände zum Zurücksetzen), erste Beitritte, Sperren
        public readonly List<Snap> History = new List<Snap>();
        public readonly Dictionary<string, KeyValuePair<string, long>> FirstJoin = new Dictionary<string, KeyValuePair<string, long>>(); // klein -> (Name, Ticks)
        public readonly Dictionary<string, string> Bans = new Dictionary<string, string>();   // IP -> Name
        public string NextNote;
        // Wolf Mama als Spieler: wer sie spielt (0 = niemand), wer gerade eingeladen ist
        public int WolfPlayer, WolfInvite;
        // Spieler als Welpe (mehrere möglich)
        public readonly HashSet<int> PupPlayers = new HashSet<int>(), PupInvites = new HashSet<int>();
        public int PupCap = Proto.DefaultPupCap;
        public string HistoryDir { get { return Path.Combine(Dir, "verlauf"); } }
    }

    class Snap { public int Version; public long Ticks; public string By = "", Info = ""; public int Size; }

    class Client
    {
        public int Id;
        public string Name = "?", Build = "", Remote = "", Ip = "";
        public TcpClient Tcp;
        public NetworkStream Stream;
        public Room Room;
        public bool Admin;
        public volatile bool Closed;
        public BlockingCollection<byte[]> Queue = new BlockingCollection<byte[]>(1024);
        public PlayerState State; public bool HasState;
        public MemoryStream Upload; public int UploadSize; public string UploadInfo = "";
        public volatile bool Muted;
        public int ProtoVer;   // Protokoll-Version der Mod dieses Spielers   // wird gerade mit Effekt entfernt: nichts mehr von ihm weiterleiten
        public DateTime ChatWindow; public int ChatCount;
        public bool InWorld { get { return HasState && (State.Flags & Proto.FlagInWorld) != 0; } }
    }

    static class Server
    {
        static string serverName = "Family Time Hub";
        static int port = Proto.DefaultPort;
        static int maxPlayers = 8;          // pro Raum
        static int maxRooms = 50;
        static int roomsPerIp = 3;
        static int connectionsPerIp = 12;
        static int maxWorldMb = 64;
        static int autosaveMinutes = 5;
        static int roomDays = 30;
        static bool freeTake = false;
        static int historyCount = 20;
        static int minProto = Proto.MinCompatible;
        static string alphaPassword = "", alphaDir = null, hubDir = ".";
        static readonly Dictionary<string, KeyValuePair<int, DateTime>> alphaFails = new Dictionary<string, KeyValuePair<int, DateTime>>();
        static string donateUrl = "", donateText = "";
        static bool snapshotOnJoin = true;
        static string baseUni;

        static readonly object gate = new object();
        static readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        static readonly Dictionary<string, int> ipConnections = new Dictionary<string, int>();
        static int nextClientId = 1, nextRoomId = 1;
        static readonly Random random = new Random();

        static void Log(string msg) { Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg); }

        static void LoadConfig(string path)
        {
            if (!File.Exists(path)) return;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                Apply(line.Substring(0, eq).Trim().ToLowerInvariant(), line.Substring(eq + 1).Trim());
            }
        }

        static void Apply(string key, string value)
        {
            int n;
            switch (key)
            {
                case "name": if (value.Length > 0) serverName = Proto.CleanText(value, 48); break;
                case "port": if (int.TryParse(value, out n) && n > 0 && n < 65536) port = n; break;
                case "maxplayers": if (int.TryParse(value, out n) && n > 0 && n <= 64) maxPlayers = n; break;
                case "maxrooms": if (int.TryParse(value, out n) && n > 0 && n <= 5000) maxRooms = n; break;
                case "roomsperip": if (int.TryParse(value, out n) && n > 0 && n <= 1000) roomsPerIp = n; break;
                case "maxworldmb": if (int.TryParse(value, out n) && n > 0 && n <= 512) maxWorldMb = n; break;
                case "autosave": if (int.TryParse(value, out n) && n >= 0 && n <= 600) autosaveMinutes = n; break;
                case "roomdays": if (int.TryParse(value, out n) && n > 0 && n <= 3650) roomDays = n; break;
                case "freetake": freeTake = value == "1" || value.ToLowerInvariant() == "true"; break;
                case "spenden":
                    if (value.StartsWith("https://") && value.Length <= 200 && value.IndexOf(' ') < 0) donateUrl = value;
                    else if (value.Length > 0) Log("WARNUNG: spenden= muss mit https:// beginnen");
                    break;
                case "spendentext": donateText = value.Length > 160 ? value.Substring(0, 160) : value; break;
                case "alphapasswort": alphaPassword = value; break;
                case "alphaordner": if (value.Length > 0) alphaDir = value; break;
                case "minprotocol": if (int.TryParse(value, out n) && n >= 1 && n <= Proto.Version) minProto = n; break;
                case "history": if (int.TryParse(value, out n) && n >= 1 && n <= 500) historyCount = n; break;
                case "snapshotonjoin": snapshotOnJoin = value != "0" && value.ToLowerInvariant() != "false"; break;
                case "universe": if (value.Length > 0) baseUni = value; break;
            }
        }

        static string RoomsFile { get { return Path.Combine(baseUni, "raeume.txt"); } }

        static void SetPaths(Room r)
        {
            r.Dir = Path.Combine(baseUni, "raum" + r.Id);
            r.File = Path.Combine(r.Dir, "welt.family");
            r.Meta = Path.Combine(r.Dir, "welt.txt");
        }

        static string Esc(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
        static string Unesc(string s) { try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return ""; } }

        /// Aufrufer hält gate.
        static void SaveRooms()
        {
            try
            {
                var lines = new List<string>();
                foreach (var r in rooms.Values)
                    lines.Add(r.Id + "\t" + Esc(r.Name) + "\t" + Esc(r.Password) + "\t" + r.AdminKey + "\t" + r.LastUsed.Ticks + "\t" + r.CreatorIp);
                Directory.CreateDirectory(baseUni);
                File.WriteAllLines(RoomsFile, lines.ToArray());
            }
            catch (Exception e) { Log("WARNUNG: Raumliste nicht gespeichert: " + e.Message); }
        }

        static void LoadRooms()
        {
            try
            {
                Directory.CreateDirectory(baseUni);
                if (!File.Exists(RoomsFile)) return;
                foreach (string line in File.ReadAllLines(RoomsFile))
                {
                    string[] p = line.Split('\t');
                    int id; long ticks;
                    if (p.Length < 5 || !int.TryParse(p[0], out id) || !long.TryParse(p[4], out ticks)) continue;
                    var r = new Room { Id = id, Name = Unesc(p[1]), Password = Unesc(p[2]), AdminKey = p[3], LastUsed = new DateTime(ticks, DateTimeKind.Utc) };
                    if (p.Length > 5) r.CreatorIp = p[5];
                    SetPaths(r);
                    if (File.Exists(r.File) && new FileInfo(r.File).Length > 0)
                    {
                        r.Exists = true; r.Version = 1;
                        if (File.Exists(r.Meta))
                        {
                            string[] meta = File.ReadAllLines(r.Meta);
                            if (meta.Length > 0) int.TryParse(meta[0], out r.Version);
                            if (meta.Length > 1) r.Info = meta[1];
                            if (r.Version < 1) r.Version = 1;
                        }
                    }
                    LoadRoomExtras(r);
                    rooms[id] = r;
                    if (id >= nextRoomId) nextRoomId = id + 1;
                }
            }
            catch (Exception e) { Log("WARNUNG: Raumliste nicht lesbar: " + e.Message); }
        }

        static void LoadRoomExtras(Room r)
        {
            try
            {
                string idx = Path.Combine(r.HistoryDir, "index.txt");
                if (File.Exists(idx))
                    foreach (string line in File.ReadAllLines(idx))
                    {
                        string[] p = line.Split('\t'); int v, size; long t;
                        if (p.Length < 5 || !int.TryParse(p[0], out v) || !long.TryParse(p[1], out t) || !int.TryParse(p[4], out size)) continue;
                        if (File.Exists(Path.Combine(r.HistoryDir, "v" + v + ".family")))
                            r.History.Add(new Snap { Version = v, Ticks = t, By = Unesc(p[2]), Info = Unesc(p[3]), Size = size });
                    }
                string joins = Path.Combine(r.Dir, "beitritte.txt");
                if (File.Exists(joins))
                    foreach (string line in File.ReadAllLines(joins))
                    {
                        string[] p = line.Split('\t'); long t;
                        if (p.Length >= 2 && long.TryParse(p[1], out t)) { string nm = Unesc(p[0]); r.FirstJoin[nm.ToLowerInvariant()] = new KeyValuePair<string, long>(nm, t); }
                    }
                string bans = Path.Combine(r.Dir, "sperren.txt");
                if (File.Exists(bans))
                    foreach (string line in File.ReadAllLines(bans))
                    {
                        string[] p = line.Split('\t');
                        if (p.Length >= 2) r.Bans[p[0]] = Unesc(p[1]);
                    }
            }
            catch (Exception e) { Log("WARNUNG: Verlauf von Raum " + r.Id + " nicht lesbar: " + e.Message); }
            try
            {
                string set = Path.Combine(r.Dir, "einstellungen.txt");
                if (File.Exists(set))
                    foreach (string line in File.ReadAllLines(set))
                    {
                        string[] p = line.Split('='); int v;
                        if (p.Length == 2 && p[0] == "pupcap" && int.TryParse(p[1], out v) && v >= 0 && v <= Proto.MaxPupCap) r.PupCap = v;
                    }
            }
            catch { }
            // Räume aus älteren Hub-Versionen: aktuellen Stand als ersten Verlaufseintrag übernehmen
            try
            {
                if (r.History.Count == 0 && r.Exists && File.Exists(r.File))
                {
                    byte[] data = File.ReadAllBytes(r.File);
                    lock (r.UniGate) AddHistory(r, data, "Hub", r.Info);
                }
            }
            catch (Exception e) { Log("WARNUNG: Verlauf von Raum " + r.Id + " nicht angelegt: " + e.Message); }
        }

        /// Aufrufer hält room.UniGate.
        static void SaveHistoryIndex(Room r)
        {
            var lines = new List<string>();
            foreach (var h in r.History) lines.Add(h.Version + "\t" + h.Ticks + "\t" + Esc(h.By) + "\t" + Esc(h.Info) + "\t" + h.Size);
            Directory.CreateDirectory(r.HistoryDir);
            File.WriteAllLines(Path.Combine(r.HistoryDir, "index.txt"), lines.ToArray());
        }

        /// Aufrufer hält gate.
        static void SaveRoomList(Room r, string file, IEnumerable<string> lines)
        {
            try { Directory.CreateDirectory(r.Dir); File.WriteAllLines(Path.Combine(r.Dir, file), new List<string>(lines).ToArray()); }
            catch (Exception e) { Log("WARNUNG: " + file + " nicht gespeichert: " + e.Message); }
        }

        static IEnumerable<string> JoinLines(Room r) { foreach (var kv in r.FirstJoin) yield return Esc(kv.Value.Key) + "\t" + kv.Value.Value; }
        static IEnumerable<string> BanLines(Room r) { foreach (var kv in r.Bans) yield return kv.Key + "\t" + Esc(kv.Value); }

        static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cfg = Path.Combine(baseDir, "server.cfg");
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--config") cfg = args[i + 1];
            LoadConfig(cfg);
            for (int i = 0; i + 1 < args.Length; i += 2)
                if (args[i].StartsWith("--") && args[i] != "--config") Apply(args[i].Substring(2).ToLowerInvariant(), args[i + 1]);
            if (baseUni == null) baseUni = Path.Combine(baseDir, "Universum");
            if (alphaDir == null) alphaDir = Path.Combine(baseDir, "alpha");
            hubDir = baseDir;
            LoadRooms();

            TcpListener listener;
            try { listener = new TcpListener(IPAddress.Any, port); listener.Start(); }
            catch (Exception e) { Log("FEHLER: Port " + port + " kann nicht geöffnet werden: " + e.Message); return 1; }

            Log("Family Time Online Hub (Protokoll " + Proto.Version + ")");
            Log("Name: " + serverName + " | Port: " + port + " (TCP) | Räume: " + rooms.Count + "/" + maxRooms + " | Spieler pro Raum: " + maxPlayers);
            try
            {
                foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                        Log("Adresse: " + ip + ":" + port);
            }
            catch { }
            Log("Auf diesem PC beitreten mit: 127.0.0.1:" + port);
            Log("Zum Beenden dieses Fenster schliessen oder Strg+C druecken.");

            var timer = new Thread(TimerLoop); timer.IsBackground = true; timer.Start();

            while (true)
            {
                TcpClient tcp;
                try { tcp = listener.AcceptTcpClient(); }
                catch (Exception e) { Log("Accept-Fehler: " + e.Message); continue; }
                var c = new Client();
                c.Tcp = tcp;
                try
                {
                    tcp.NoDelay = true; tcp.ReceiveTimeout = 30000; tcp.SendTimeout = 10000;
                    c.Stream = tcp.GetStream();
                    var ep = (IPEndPoint)tcp.Client.RemoteEndPoint;
                    c.Remote = ep.ToString(); c.Ip = ep.Address.ToString();
                    bool tooMany;
                    lock (gate)
                    {
                        int n; ipConnections.TryGetValue(c.Ip, out n);
                        tooMany = n >= connectionsPerIp;
                        if (!tooMany) ipConnections[c.Ip] = n + 1;
                    }
                    if (tooMany) { tcp.Close(); continue; }
                }
                catch { try { tcp.Close(); } catch { } continue; }
                var rt = new Thread(() => ReadLoop(c)); rt.IsBackground = true; rt.Start();
                var st = new Thread(() => SendLoop(c)); st.IsBackground = true; st.Start();
            }
        }

        // ---------------------------------------------------------------- Grundfunktionen

        static void SendLoop(Client c)
        {
            try { foreach (byte[] frame in c.Queue.GetConsumingEnumerable()) c.Stream.Write(frame, 0, frame.Length); }
            catch { }
            Drop(c, "Sendefehler");
        }

        static bool Send(Client c, byte[] frame, bool reliable)
        {
            if (c == null || c.Closed) return false;
            try
            {
                if (reliable)
                {
                    if (!c.Queue.TryAdd(frame, 10000)) { Drop(c, "zu langsam"); return false; }
                    return true;
                }
                return c.Queue.TryAdd(frame);
            }
            catch { return false; }
        }

        static void Broadcast(Room room, byte[] frame, int exceptId, bool reliable)
        {
            List<Client> targets = new List<Client>();
            lock (gate) foreach (var c in room.Clients.Values) if (c.Id != exceptId) targets.Add(c);
            foreach (var c in targets) Send(c, frame, reliable);
        }

        static Client Find(Room room, int id) { lock (gate) { Client c; return room.Clients.TryGetValue(id, out c) ? c : null; } }
        static int LockOwner(Room room, string name) { lock (gate) { int o; return room.Locks.TryGetValue(name, out o) ? o : 0; } }
        static byte[] ProtoFrame(Client o) { int id = o.Id, p = o.ProtoVer; return Proto.Build(Proto.S_PlayerProto, w => { w.Write(id); w.Write(p); }); }
        static byte[] PupFrame(Room room)
        {
            int[] ids; lock (gate) { ids = new int[room.PupPlayers.Count]; room.PupPlayers.CopyTo(ids); }
            return Proto.Build(Proto.S_PupState, w => { w.Write(ids.Length); foreach (int i in ids) w.Write(i); });
        }
        static byte[] WolfFrame(Room room) { int id = room.WolfPlayer; return Proto.Build(Proto.S_WolfState, w => w.Write(id)); }
        static byte[] SettingsFrame(Room room) { int cap = room.PupCap; return Proto.Build(Proto.S_RoomSettings, w => { w.Write(cap); });  }
        static void SaveRoomSettings(Room room) { SaveRoomList(room, "einstellungen.txt", new[] { "pupcap=" + room.PupCap }); }
        static void BroadcastPups(Room room) { Broadcast(room, PupFrame(room), -1, true); }
        static string NameOf(Room room, int id) { Client o = Find(room, id); return o != null ? o.Name : "#" + id; }
        static void SystemChat(Client to, string text) { Send(to, Proto.Build(Proto.S_Chat, w => { w.Write(0); w.Write(text); }), true); }

        static byte[] LockFrame(string name, int owner) { return Proto.Build(Proto.S_Lock, w => { w.Write(name); w.Write(owner); }); }
        static string Tag(Room r) { return "[" + r.Name + "] "; }

        static byte[] UniverseFrame(Room room)
        {
            int v; bool has; string info;
            lock (room.UniGate) { v = room.Version; has = room.Exists; info = room.Info; }
            return Proto.Build(Proto.S_Universe, w => { w.Write(v); w.Write(has); w.Write(info); });
        }

        static void Drop(Client c, string reason)
        {
            Room room; bool wasJoined = false; var freed = new List<string>();
            lock (gate)
            {
                if (c.Closed) return;
                c.Closed = true;
                int n; if (ipConnections.TryGetValue(c.Ip, out n)) { if (n <= 1) ipConnections.Remove(c.Ip); else ipConnections[c.Ip] = n - 1; }
                room = c.Room;
                if (room != null)
                {
                    wasJoined = room.Clients.Remove(c.Id);
                    foreach (var kv in room.Locks) if (kv.Value == c.Id) freed.Add(kv.Key);
                    foreach (string l in freed) room.Locks.Remove(l);
                    room.LastUsed = DateTime.UtcNow;
                }
            }
            try { c.Queue.CompleteAdding(); } catch { }
            try { c.Tcp.Close(); } catch { }
            if (!wasJoined) return;
            Log(Tag(room) + c.Name + " hat den Raum verlassen (" + reason + ")");
            Broadcast(room, Proto.Build(Proto.S_PlayerLeave, w => w.Write(c.Id)), c.Id, true);
            bool wolfGone = false, pupGone = false;
            lock (gate)
            {
                if (room.WolfInvite == c.Id) room.WolfInvite = 0;
                if (room.WolfPlayer == c.Id) { room.WolfPlayer = 0; wolfGone = true; }
                room.PupInvites.Remove(c.Id);
                if (room.PupPlayers.Remove(c.Id)) pupGone = true;
            }
            if (pupGone) BroadcastPups(room);
            if (wolfGone) Broadcast(room, WolfFrame(room), -1, true);
            foreach (string l in freed) Broadcast(room, LockFrame(l, 0), -1, true);
            if (freed.Contains(Proto.SimLock)) ServePending(room, "simulierender Spieler ist gegangen");
            lock (room.UniGate) room.Pending.Remove(c.Id);
        }

        static void Reject(Client c, string reason)
        {
            Send(c, Proto.Build(Proto.S_Reject, w => w.Write(reason)), true);
            Thread.Sleep(200);
            Drop(c, reason);
        }

        static byte[] RoomListFrame()
        {
            var list = new List<object[]>();
            int total = 0;
            lock (gate)
            {
                foreach (var r in rooms.Values)
                {
                    string sim = ""; int o; Client h;
                    if (r.Locks.TryGetValue(Proto.SimLock, out o) && r.Clients.TryGetValue(o, out h)) sim = h.Name;
                    list.Add(new object[] { r.Id, r.Name, r.Clients.Count, r.Password.Length > 0, r.Exists, sim });
                    total += r.Clients.Count;
                }
            }
            return Proto.Build(Proto.S_RoomList, w =>
            {
                // erstes Feld: Mindestversion (ältere Mods prüfen es auf Gleichheit mit ihrer eigenen)
                w.Write(minProto); w.Write(serverName); w.Write(total); w.Write(maxPlayers); w.Write(maxRooms); w.Write(list.Count);
                foreach (var r in list)
                {
                    w.Write((int)r[0]); w.Write((string)r[1]); w.Write((int)r[2]); w.Write((bool)r[3]); w.Write((bool)r[4]); w.Write((string)r[5]);
                }
                // Anhang (ältere Mods lesen ihn nicht): Unterstützer-Link des Hub-Betreibers
                w.Write(donateUrl); w.Write(donateText);
                // Anhang 2: neueste Protokoll- und Mod-Version (für den Hinweis "neue Version verfügbar")
                w.Write(Proto.Version); w.Write(Proto.ReleaseVersion);
                // Anhang 3: Alpha-Version zum Herunterladen (mit Passwort)
                string av; bool aon = AlphaAvailable(out av);
                w.Write(aon); w.Write(av);
            });
        }

        static void ReadLoop(Client c)
        {
            string reason = "getrennt";
            try
            {
                while (!c.Closed)
                {
                    BinaryReader r;
                    byte type = Proto.ReadFrame(c.Stream, out r);
                    if (c.Room == null)
                    {
                        if (type == Proto.C_RoomList) { Send(c, RoomListFrame(), true); continue; }
                        if (type == Proto.C_AlphaReq) { HandleAlpha(c, r.ReadString()); continue; }
                        if (type == Proto.C_Join || type == Proto.C_Create) { if (!HandleEnter(c, r, type == Proto.C_Create)) return; continue; }
                        throw new InvalidDataException("Nachricht vor dem Beitritt");
                    }
                    Handle(c, c.Room, type, r);
                }
            }
            catch (IOException e) { if (e.InnerException is SocketException) reason = "Zeitüberschreitung/Verbindung verloren"; }
            catch (Exception e) { reason = e.GetType().Name + ": " + e.Message; }
            Drop(c, reason);
        }

        static string NewKey()
        {
            var sb = new StringBuilder();
            // Kryptografischer Zufall: der Schlüssel ist das einzige, was die Raum-Leitung ausweist
            var bytes = new byte[32];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            foreach (byte b in bytes) sb.Append("abcdefghijklmnopqrstuvwxyz0123456789"[b % 36]);
            return sb.ToString();
        }

        static bool HandleEnter(Client c, BinaryReader r, bool create)
        {
            int proto = r.ReadInt32();
            string name = Proto.CleanName(r.ReadString());
            string build = Proto.CleanText(r.ReadString(), 40);
            if (proto > Proto.Version) { Reject(c, "Der Hub ist älter als deine Mod (Hub: " + Proto.Version + ", du: " + proto + ")"); return false; }
            if (proto < minProto) { Reject(c, "Deine Mod ist veraltet - bitte auf Version " + Proto.ReleaseVersion + " aktualisieren"); return false; }
            c.ProtoVer = proto;
            string roomName = "", password = "", adminKey = ""; int roomId = 0;
            if (create) { roomName = Proto.CleanText(r.ReadString(), Proto.MaxRoomNameLength); password = Proto.CleanText(r.ReadString(), 32); }
            else { roomId = r.ReadInt32(); password = r.ReadString(); adminKey = r.ReadString(); }

            string error = null; byte[] welcome = null; Room room = null;
            lock (gate)
            {
                if (create)
                {
                    int mine = 0;
                    foreach (var o in rooms.Values) if (o.CreatorIp == c.Ip) mine++;
                    if (roomName.Length < 2) error = "Raumname zu kurz";
                    else if (rooms.Count >= maxRooms) error = "Der Hub hat keine freien Räume mehr";
                    else if (mine >= roomsPerIp) error = "Du hast schon " + mine + " Räume auf diesem Hub";
                    else
                    {
                        foreach (var o in rooms.Values) if (string.Equals(o.Name, roomName, StringComparison.OrdinalIgnoreCase)) error = "Diesen Raumnamen gibt es schon";
                    }
                    if (error == null)
                    {
                        room = new Room { Id = nextRoomId++, Name = roomName, Password = password, AdminKey = NewKey(), CreatorIp = c.Ip };
                        SetPaths(room);
                        rooms[room.Id] = room;
                        adminKey = room.AdminKey;
                        SaveRooms();
                    }
                }
                else
                {
                    if (!rooms.TryGetValue(roomId, out room) || room.Deleted) error = "Diesen Raum gibt es nicht mehr";
                    else if (room.Password.Length > 0 && password != room.Password && adminKey != room.AdminKey) error = "Falsches Passwort";
                    else if (room.Clients.Count >= maxPlayers) error = "Raum ist voll";
                    else if (room.Bans.ContainsKey(c.Ip) && adminKey != room.AdminKey) error = "Du bist aus diesem Raum verbannt";
                }
                if (error == null)
                {
                    string baseName = name; int n = 2; bool taken = true;
                    while (taken)
                    {
                        taken = false;
                        foreach (var o in room.Clients.Values)
                            if (string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) { taken = true; break; }
                        if (taken) name = baseName + " (" + (n++) + ")";
                    }
                    c.Id = nextClientId++; c.Name = name; c.Build = build;
                    c.Admin = adminKey.Length > 0 && adminKey == room.AdminKey;
                    c.Room = room; room.Clients[c.Id] = c; room.LastUsed = DateTime.UtcNow;
                    string low = baseName.ToLowerInvariant();
                    if (!room.FirstJoin.ContainsKey(low))
                    {
                        room.FirstJoin[low] = new KeyValuePair<string, long>(baseName, DateTime.UtcNow.Ticks);
                        SaveRoomList(room, "beitritte.txt", JoinLines(room));
                    }
                    var list = new List<Client>(room.Clients.Values);
                    var lockList = new List<KeyValuePair<string, int>>(room.Locks);
                    Room rr = room; string key = create ? adminKey : "";
                    welcome = Proto.Build(Proto.S_Welcome, w =>
                    {
                        w.Write(c.Id); w.Write(serverName); w.Write(rr.Id); w.Write(rr.Name); w.Write(c.Admin); w.Write(key); w.Write(freeTake);
                        w.Write(list.Count);
                        foreach (var o in list)
                        {
                            w.Write(o.Id); w.Write(o.Name); w.Write(o.Build); w.Write(o.Admin);
                            w.Write(o.HasState); if (o.HasState) o.State.Write(w);
                        }
                        w.Write(lockList.Count);
                        foreach (var kv in lockList) { w.Write(kv.Key); w.Write(kv.Value); }
                    });
                }
            }
            if (error != null) { Reject(c, error); return false; }
            Send(c, welcome, true);
            Send(c, UniverseFrame(room), true);
            Send(c, WolfFrame(room), true);
            if (c.ProtoVer >= 7) Send(c, PupFrame(room), true);
            Send(c, SettingsFrame(room), true);
            List<Client> others;
            lock (gate) others = new List<Client>(room.Clients.Values);
            if (c.ProtoVer >= 6) foreach (var o in others) Send(c, ProtoFrame(o), true);
            byte[] myProto = ProtoFrame(c);
            foreach (var o in others) if (o.Id != c.Id && o.ProtoVer >= 6) Send(o, myProto, true);
            if (c.ProtoVer < Proto.Version)
                SystemChat(c, "Neue Mod-Version " + Proto.ReleaseVersion + " verfuegbar - bitte aktualisieren! / New mod version " + Proto.ReleaseVersion + " available - please update!");
            Broadcast(room, Proto.Build(Proto.S_PlayerJoin, w => { w.Write(c.Id); w.Write(c.Name); w.Write(c.Build); w.Write(c.Admin); }), c.Id, true);
            Log(Tag(room) + c.Name + (create ? " hat den Raum erstellt" : " ist beigetreten") + " (" + c.Ip + ")" + (c.Admin ? " - Raum-Leitung" : ""));
            // Sicherung, bevor der Neue etwas anstellen kann (zum späteren Zurücksetzen)
            if (snapshotOnJoin && !create && !c.Admin) RequestUpload(room, Proto.UploadJoinSnapshot, null, "join:" + c.Name);
            return true;
        }

        static void Handle(Client c, Room room, byte type, BinaryReader r)
        {
            if (c.Muted && type != Proto.C_Ping) return;
            switch (type)
            {
                case Proto.C_State:
                {
                    var s = PlayerState.Read(r);
                    if (!s.IsFinite()) return;
                    c.State = s; c.HasState = true;
                    Broadcast(room, Proto.Build(Proto.S_PlayerState, w => { w.Write(c.Id); s.Write(w); }), c.Id, false);
                    break;
                }
                case Proto.C_Chat:
                {
                    string text = Proto.CleanText(r.ReadString(), Proto.MaxChatLength);
                    if (text.Length == 0) return;
                    if ((DateTime.UtcNow - c.ChatWindow).TotalSeconds > 5) { c.ChatWindow = DateTime.UtcNow; c.ChatCount = 0; }
                    if (++c.ChatCount > 6) return; // Schutz vor Chat-Flut
                    Broadcast(room, Proto.Build(Proto.S_Chat, w => { w.Write(c.Id); w.Write(text); }), -1, true);
                    break;
                }
                case Proto.C_Ping:
                {
                    long t = r.ReadInt64();
                    Send(c, Proto.Build(Proto.S_Pong, w => w.Write(t)), false);
                    break;
                }
                case Proto.C_Lock: HandleLock(c, room, Proto.CleanText(r.ReadString(), 32), r.ReadByte(), c.Id); break;
                case Proto.C_LockGive:
                {
                    string name = Proto.CleanText(r.ReadString(), 32); int target = r.ReadInt32();
                    if (c.Admin && Find(room, target) != null) HandleLock(c, room, name, Proto.LockTake, target);
                    break;
                }
                case Proto.C_Kick:
                {
                    Client t = Find(room, r.ReadInt32());
                    bool effect = r.ReadBoolean(), ban = r.ReadBoolean();
                    if (!c.Admin) { Log(Tag(room) + "ABGELEHNT: " + c.Name + " (" + c.Ip + ") wollte jemanden entfernen, ist aber nicht die Raum-Leitung"); return; }
                    if (t == null || t.Id == c.Id || t.Muted) return;
                    if (t.Admin) { Log(Tag(room) + "ABGELEHNT: Raum-Leitung kann nicht entfernt werden (" + t.Name + ")"); return; }
                    t.Muted = true;
                    if (ban)
                        lock (gate) { room.Bans[t.Ip] = t.Name; SaveRoomList(room, "sperren.txt", BanLines(room)); }
                    // Was er gerade hält oder simuliert, ist nicht mehr seins
                    var freed = new List<string>();
                    lock (gate) { foreach (var kv in room.Locks) if (kv.Value == t.Id) freed.Add(kv.Key); foreach (string l in freed) room.Locks.Remove(l); }
                    foreach (string l in freed) Broadcast(room, LockFrame(l, 0), -1, true);
                    Log(Tag(room) + t.Name + " wird von " + c.Name + " entfernt" + (effect ? " (mit Effekt)" : "") + (ban ? " und gesperrt" : ""));
                    if (!effect) { Reject(t, "Du wurdest von der Raum-Leitung entfernt"); break; }
                    int tid = t.Id;
                    Broadcast(room, Proto.Build(Proto.S_PlayerFx, w => { w.Write(tid); w.Write(Proto.FxPunish); }), -1, true);
                    var th = new Thread(() => { Thread.Sleep((int)(Proto.PunishTotal() * 1000f) + 500); Reject(t, "Du wurdest von der Raum-Leitung entfernt"); });
                    th.IsBackground = true; th.Start();
                    break;
                }
                case Proto.C_WolfInvite:
                {
                    Client t = Find(room, r.ReadInt32());
                    if (!c.Admin) { Log(Tag(room) + "ABGELEHNT: " + c.Name + " wollte jemanden als Wolf Mama einladen"); return; }
                    if (t == null || t.Muted) return;
                    if (t.ProtoVer < 6) { SystemChat(c, "wolf_oldversion:" + t.Name); return; }
                    bool isPup; lock (gate) isPup = room.PupPlayers.Contains(t.Id);
                    if (isPup) { SystemChat(c, "role_busy:" + t.Name); return; }
                    if (t.Id == c.Id)
                    {
                        // Leitung übernimmt sie selbst: keine Rückfrage nötig
                        lock (gate) { room.WolfPlayer = c.Id; room.WolfInvite = 0; }
                        Log(Tag(room) + c.Name + " spielt jetzt Wolf Mama");
                        Broadcast(room, WolfFrame(room), -1, true);
                        break;
                    }
                    lock (gate) room.WolfInvite = t.Id;
                    int from = c.Id; string fromName = c.Name;
                    Send(t, Proto.Build(Proto.S_WolfInvite, w => { w.Write(from); w.Write(fromName); }), true);
                    Log(Tag(room) + c.Name + " lädt " + t.Name + " ein, Wolf Mama zu spielen");
                    break;
                }
                case Proto.C_WolfAnswer:
                {
                    bool yes = r.ReadBoolean();
                    bool ok;
                    lock (gate)
                    {
                        ok = room.WolfInvite == c.Id;
                        if (ok) { room.WolfInvite = 0; if (yes) room.WolfPlayer = c.Id; }
                    }
                    if (!ok) return;
                    Log(Tag(room) + c.Name + (yes ? " spielt jetzt Wolf Mama" : " hat die Wolf-Mama-Einladung abgelehnt"));
                    if (yes) Broadcast(room, WolfFrame(room), -1, true);
                    else
                    {
                        List<Client> admins = new List<Client>();
                        lock (gate) foreach (var o in room.Clients.Values) if (o.Admin) admins.Add(o);
                        string nm = c.Name;
                        foreach (var a in admins) SystemChat(a, "wolf_declined:" + nm);
                    }
                    break;
                }
                case Proto.C_WolfEnd:
                {
                    bool ok;
                    lock (gate) { ok = room.WolfPlayer != 0 && (c.Admin || room.WolfPlayer == c.Id); if (ok) room.WolfPlayer = 0; }
                    if (!ok) return;
                    Log(Tag(room) + c.Name + " hat die Wolf-Mama-Rolle beendet");
                    Broadcast(room, WolfFrame(room), -1, true);
                    break;
                }
                case Proto.C_PupInvite:
                {
                    Client t = Find(room, r.ReadInt32());
                    if (!c.Admin) { Log(Tag(room) + "ABGELEHNT: " + c.Name + " wollte jemanden als Welpen einladen"); return; }
                    if (t == null || t.Muted) return;
                    if (t.ProtoVer < 7) { SystemChat(c, "pup_oldversion:" + t.Name); return; }
                    bool busy; lock (gate) busy = room.WolfPlayer == t.Id || room.PupPlayers.Contains(t.Id);
                    if (busy) { SystemChat(c, "role_busy:" + t.Name); return; }
                    if (t.Id == c.Id)
                    {
                        lock (gate) { room.PupPlayers.Add(c.Id); room.PupInvites.Remove(c.Id); }
                        Log(Tag(room) + c.Name + " spielt jetzt einen Welpen");
                        BroadcastPups(room);
                        break;
                    }
                    lock (gate) room.PupInvites.Add(t.Id);
                    int from = c.Id; string fromName = c.Name;
                    Send(t, Proto.Build(Proto.S_PupInvite, w => { w.Write(from); w.Write(fromName); }), true);
                    Log(Tag(room) + c.Name + " lädt " + t.Name + " ein, einen Welpen zu spielen");
                    break;
                }
                case Proto.C_PupAnswer:
                {
                    bool yes = r.ReadBoolean(), ok;
                    lock (gate)
                    {
                        ok = room.PupInvites.Remove(c.Id);
                        if (ok && yes) { if (room.WolfPlayer == c.Id) ok = false; else room.PupPlayers.Add(c.Id); }
                    }
                    if (!ok) return;
                    Log(Tag(room) + c.Name + (yes ? " spielt jetzt einen Welpen" : " hat die Welpen-Einladung abgelehnt"));
                    if (yes) BroadcastPups(room);
                    else
                    {
                        var admins = new List<Client>();
                        lock (gate) foreach (var o in room.Clients.Values) if (o.Admin) admins.Add(o);
                        string nm = c.Name;
                        foreach (var a in admins) SystemChat(a, "pup_declined:" + nm);
                    }
                    break;
                }
                case Proto.C_PupEnd:
                {
                    int id = r.ReadInt32(); bool ok;
                    lock (gate) ok = (c.Admin || id == c.Id) && room.PupPlayers.Remove(id);
                    if (!ok) return;
                    Log(Tag(room) + c.Name + " beendet die Welpen-Rolle von " + NameOf(room, id));
                    BroadcastPups(room);
                    break;
                }
                case Proto.C_RoomSetting:
                {
                    string key = r.ReadString(); int value = r.ReadInt32();
                    if (!c.Admin) return;
                    if (key == "pupcap" && value >= 0 && value <= Proto.MaxPupCap)
                    {
                        lock (gate) { room.PupCap = value; SaveRoomSettings(room); }
                        Broadcast(room, SettingsFrame(room), -1, true);
                    }
                    break;
                }
                case Proto.C_HistoryReq:
                {
                    if (!c.Admin) return;
                    var snaps = new List<Snap>(); var joins = new List<KeyValuePair<string, long>>();
                    lock (room.UniGate) snaps.AddRange(room.History);
                    lock (gate) joins.AddRange(room.FirstJoin.Values);
                    long now = DateTime.UtcNow.Ticks; int cur = room.Version;
                    Send(c, Proto.Build(Proto.S_History, w =>
                    {
                        w.Write(now); w.Write(cur); w.Write(snaps.Count);
                        foreach (var h in snaps) { w.Write(h.Version); w.Write(h.Ticks); w.Write(h.By); w.Write(h.Info); w.Write(h.Size); }
                        w.Write(joins.Count);
                        foreach (var j in joins) { w.Write(j.Key); w.Write(j.Value); }
                    }), true);
                    break;
                }
                case Proto.C_Restore:
                {
                    int v = r.ReadInt32();
                    if (!c.Admin) { Log(Tag(room) + "ABGELEHNT: " + c.Name + " (" + c.Ip + ") wollte die Welt zurücksetzen"); return; }
                    Restore(c, room, v);
                    break;
                }
                case Proto.C_DeleteRoom:
                {
                    if (!c.Admin) return;
                    List<Client> all;
                    lock (gate) { room.Deleted = true; rooms.Remove(room.Id); all = new List<Client>(room.Clients.Values); SaveRooms(); }
                    Log(Tag(room) + "Raum gelöscht von " + c.Name);
                    foreach (var t in all) { Send(t, Proto.Build(Proto.S_Reject, w => w.Write("Der Raum wurde gelöscht")), true); }
                    Thread.Sleep(200);
                    foreach (var t in all) Drop(t, "Raum gelöscht");
                    try { if (Directory.Exists(room.Dir)) Directory.Delete(room.Dir, true); } catch { }
                    break;
                }
                case Proto.C_Entities:
                {
                    if (LockOwner(room, Proto.SimLock) != c.Id) return;
                    int len = r.ReadInt32();
                    if (len <= 0 || len > Proto.MaxEntityBytes) return;
                    byte[] data = r.ReadBytes(len);
                    if (data.Length != len) return;
                    Broadcast(room, Proto.Build(Proto.S_Entities, w => { w.Write(c.Id); w.Write(len); w.Write(data); }), c.Id, false);
                    break;
                }
                case Proto.C_Edit:
                {
                    // Weltänderungen (Bauteile, Baupläne): jeder darf senden, der Hub reicht sie an alle anderen im Raum weiter
                    int len = r.ReadInt32();
                    if (len <= 0 || len > Proto.MaxEntityBytes) return;
                    byte[] data = r.ReadBytes(len);
                    if (data.Length != len) return;
                    Broadcast(room, Proto.Build(Proto.S_Edit, w => { w.Write(c.Id); w.Write(len); w.Write(data); }), c.Id, true);
                    break;
                }
                case Proto.C_UniDownload: HandleDownload(c, room); break;
                case Proto.C_UniUploadBegin:
                {
                    int size = r.ReadInt32(); string info = Proto.CleanText(r.ReadString(), 200);
                    int owner = LockOwner(room, Proto.SimLock);
                    if ((owner != 0 && owner != c.Id) || size <= 0 || size > Proto.MaxWorldBytes || size > maxWorldMb * 1024L * 1024L) { c.Upload = null; return; }
                    c.Upload = new MemoryStream(size); c.UploadSize = size; c.UploadInfo = info;
                    break;
                }
                case Proto.C_UniUploadChunk:
                {
                    int len = r.ReadInt32();
                    if (c.Upload == null || len <= 0 || len > Proto.ChunkSize * 2 || c.Upload.Length + len > c.UploadSize) { c.Upload = null; return; }
                    byte[] data = r.ReadBytes(len);
                    c.Upload.Write(data, 0, data.Length);
                    break;
                }
                case Proto.C_UniUploadEnd:
                {
                    bool ok = r.ReadBoolean();
                    var buf = c.Upload; c.Upload = null;
                    if (ok && buf != null && buf.Length == c.UploadSize) StoreUniverse(c, room, buf.ToArray(), c.UploadInfo);
                    else if (LockOwner(room, Proto.SimLock) == c.Id) ServePending(room, c.Name + " konnte gerade nicht speichern");
                    break;
                }
            }
        }

        // ---------------------------------------------------------------- Sperren

        /// forId = wer die Sperre bekommen soll (bei "Geben" durch die Raum-Leitung ein anderer Spieler).
        static void HandleLock(Client c, Room room, string name, byte op, int forId)
        {
            if (name.Length == 0) return;
            bool changed = false; int owner = 0;
            lock (gate)
            {
                int cur; room.Locks.TryGetValue(name, out cur);
                if (op == Proto.LockRelease) { if (cur == c.Id) { room.Locks.Remove(name); changed = true; owner = 0; } }
                else if (op == Proto.LockAcquire) { if (cur == 0 && room.Locks.Count < 4096) { room.Locks[name] = forId; changed = true; owner = forId; } }
                else if (op == Proto.LockTake)
                {
                    // Übernehmen darf die Raum-Leitung; alle anderen nur, wenn der Hub es erlaubt (freetake=1)
                    if (cur != forId && (c.Admin || freeTake || cur == 0) && room.Locks.Count < 4096) { room.Locks[name] = forId; changed = true; owner = forId; }
                }
                if (!changed) owner = cur;
            }
            if (changed)
            {
                Broadcast(room, LockFrame(name, owner), -1, true);
                if (name == Proto.SimLock)
                {
                    Client o = Find(room, owner);
                    Log(Tag(room) + (o == null ? "Simulation freigegeben" : o.Name + " simuliert jetzt die Welt"));
                }
            }
            else Send(c, LockFrame(name, owner), true);
        }

        // ---------------------------------------------------------------- Universum

        static void StoreUniverse(Client c, Room room, byte[] data, string info)
        {
            lock (room.UniGate)
            {
                try
                {
                    Directory.CreateDirectory(room.Dir);
                    string tmp = room.File + ".tmp";
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(room.File)) File.Delete(room.File);
                    File.Move(tmp, room.File);
                    room.Version++; room.Info = info; room.Exists = true;
                    string note = room.NextNote; room.NextNote = null;
                    AddHistory(room, data, c.Name, note ?? info);
                    File.WriteAllLines(room.Meta, new[] { room.Version.ToString(), info, c.Name, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                    room.LastAutosave = DateTime.UtcNow;
                    Log(Tag(room) + "Welt gespeichert von " + c.Name + " (Stand " + room.Version + ", " + (data.Length / 1024) + " KB)");
                }
                catch (Exception e) { Log(Tag(room) + "FEHLER beim Speichern der Welt: " + e.Message); }
            }
            lock (gate) { room.LastUsed = DateTime.UtcNow; SaveRooms(); }
            Broadcast(room, UniverseFrame(room), -1, true);
            ServePending(room, null);
        }

        /// Aufrufer hält room.UniGate. Legt eine Kopie im Verlauf ab und löscht die ältesten.
        static void AddHistory(Room room, byte[] data, string by, string info)
        {
            try
            {
                Directory.CreateDirectory(room.HistoryDir);
                File.WriteAllBytes(Path.Combine(room.HistoryDir, "v" + room.Version + ".family"), data);
                room.History.Add(new Snap { Version = room.Version, Ticks = DateTime.UtcNow.Ticks, By = by, Info = info, Size = data.Length });
                while (room.History.Count > historyCount)
                {
                    try { File.Delete(Path.Combine(room.HistoryDir, "v" + room.History[0].Version + ".family")); } catch { }
                    room.History.RemoveAt(0);
                }
                SaveHistoryIndex(room);
            }
            catch (Exception e) { Log(Tag(room) + "WARNUNG: Verlauf nicht gespeichert: " + e.Message); }
        }

        /// Raum-Leitung setzt die Welt auf einen früheren Stand zurück; alle laden neu.
        static void Restore(Client c, Room room, int version)
        {
            byte[] data = null;
            lock (room.UniGate)
            {
                Snap snap = null;
                foreach (var h in room.History) if (h.Version == version) snap = h;
                if (snap == null) { Send(c, Proto.Build(Proto.S_Chat, w => { w.Write(0); w.Write("Diesen Stand gibt es nicht mehr."); }), true); return; }
                try { data = File.ReadAllBytes(Path.Combine(room.HistoryDir, "v" + version + ".family")); }
                catch (Exception e) { Log(Tag(room) + "FEHLER beim Zurücksetzen: " + e.Message); return; }
                // Laufende Uploads verwerfen, damit niemand den alten (z. B. zerstörten) Stand darüber speichert
                room.Pending.Clear(); room.UploadRequested = false; room.NextNote = null;
                File.WriteAllBytes(room.File + ".tmp", data);
                if (File.Exists(room.File)) File.Delete(room.File);
                File.Move(room.File + ".tmp", room.File);
                room.Version++; room.Info = snap.Info; room.Exists = true;
                File.WriteAllLines(room.Meta, new[] { room.Version.ToString(), room.Info, c.Name, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                AddHistory(room, data, c.Name, "restore:" + version);
            }
            List<Client> all;
            var freed = new List<string>();
            lock (gate)
            {
                all = new List<Client>(room.Clients.Values);
                foreach (var cl in all) cl.Upload = null;
                foreach (var kv in room.Locks) freed.Add(kv.Key);
                room.Locks.Clear();
            }
            foreach (string l in freed) Broadcast(room, LockFrame(l, 0), -1, true);
            Log(Tag(room) + c.Name + " hat die Welt auf Stand " + version + " zurückgesetzt");
            Broadcast(room, UniverseFrame(room), -1, true);
            int nv = room.Version; string by = c.Name;
            Broadcast(room, Proto.Build(Proto.S_Reload, w => { w.Write(nv); w.Write(by); w.Write(version); }), -1, true);
        }

        /// Fragt den simulierenden Spieler nach dem aktuellen Stand. forClient: wartet auf die Welt.
        static void RequestUpload(Room room, byte reason, Client forClient, string note = null)
        {
            Client sim = Find(room, LockOwner(room, Proto.SimLock));
            if (sim == null || !sim.InWorld || (forClient != null && sim.Id == forClient.Id)) { if (forClient != null) SendUniverse(forClient, room); return; }
            bool ask = false;
            lock (room.UniGate)
            {
                if (forClient != null && !room.Pending.Contains(forClient.Id)) room.Pending.Add(forClient.Id);
                if (note != null) room.NextNote = note;
                if (!room.UploadRequested) { room.UploadRequested = true; room.UploadRequestedAt = DateTime.UtcNow; ask = true; }
            }
            if (ask) Send(sim, Proto.Build(Proto.S_UploadRequest, w => w.Write(reason)), true);
        }

        // ------------------------------------------------------------ Alpha-Versionen zum Herunterladen

        static List<string> AlphaFiles()
        {
            var list = new List<string>();
            try
            {
                if (alphaDir == null || !Directory.Exists(alphaDir)) return list;
                foreach (string f in Directory.GetFiles(alphaDir))
                {
                    string n = Path.GetFileName(f);
                    if (n.ToLowerInvariant() == "version.txt" || !Proto.SafeAlphaName(n)) continue;
                    if (new FileInfo(f).Length > Proto.MaxAlphaFileBytes) continue;
                    list.Add(f);
                    if (list.Count >= Proto.MaxAlphaFiles) break;
                }
            }
            catch { }
            return list;
        }

        static bool AlphaAvailable(out string version)
        {
            version = "";
            if (alphaPassword.Length == 0) return false;
            bool dll = false;
            foreach (string f in AlphaFiles()) if (Path.GetFileName(f) == "FamilyTimeOnline.dll") dll = true;
            if (!dll) return false;
            try
            {
                string vf = Path.Combine(alphaDir, "version.txt");
                if (File.Exists(vf)) { string[] l = File.ReadAllLines(vf); if (l.Length > 0) version = Proto.CleanText(l[0].Trim(), 24); }
            }
            catch { }
            if (version.Length == 0) version = "alpha";
            return true;
        }

        static bool SameSecret(string a, string b)
        {
            // gleich lange Laufzeit, egal wo der erste Unterschied ist
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++) diff |= (i < a.Length ? a[i] : 0) ^ (i < b.Length ? b[i] : 0);
            return diff == 0;
        }

        static void HandleAlpha(Client c, string password)
        {
            string version; bool on = AlphaAvailable(out version);
            string error = null;
            lock (gate)
            {
                KeyValuePair<int, DateTime> f;
                if (alphaFails.TryGetValue(c.Ip, out f) && (DateTime.UtcNow - f.Value).TotalMinutes > 10) { alphaFails.Remove(c.Ip); f = default(KeyValuePair<int, DateTime>); }
                if (!on) error = "Auf diesem Hub gibt es keine Alpha-Version";
                else if (f.Key >= 5) error = "Zu viele falsche Versuche, bitte in 10 Minuten nochmal";
                else if (!SameSecret(password ?? "", alphaPassword))
                {
                    alphaFails[c.Ip] = new KeyValuePair<int, DateTime>(f.Key + 1, f.Key == 0 ? DateTime.UtcNow : f.Value);
                    error = "Falsches Alpha-Passwort";
                }
            }
            if (error != null)
            {
                Log("Alpha-Download abgelehnt (" + c.Ip + "): " + error);
                string e2 = error;
                Send(c, Proto.Build(Proto.S_AlphaBegin, w => { w.Write(false); w.Write(e2); w.Write(0); }), true);
                return;
            }
            var files = AlphaFiles();
            var datas = new List<KeyValuePair<string, byte[]>>();
            foreach (string f in files) { try { datas.Add(new KeyValuePair<string, byte[]>(Path.GetFileName(f), File.ReadAllBytes(f))); } catch { } }
            string ver = version;
            Send(c, Proto.Build(Proto.S_AlphaBegin, w => { w.Write(true); w.Write(ver); w.Write(datas.Count); }), true);
            foreach (var kv in datas)
            {
                var d = kv;
                Send(c, Proto.Build(Proto.S_AlphaFile, w => { w.Write(d.Key); w.Write(Proto.Sha256Hex(d.Value)); w.Write(d.Value.Length); w.Write(d.Value); }), true);
            }
            Log("Alpha " + ver + " an " + c.Ip + " geschickt (" + datas.Count + " Dateien)");
        }

        static void HandleDownload(Client c, Room room)
        {
            RequestUpload(room, Proto.UploadForJoin, c);
        }

        static void ServePending(Room room, string why)
        {
            List<int> ids;
            lock (room.UniGate) { ids = new List<int>(room.Pending); room.Pending.Clear(); room.UploadRequested = false; room.NextNote = null; }
            if (ids.Count > 0 && why != null) Log(Tag(room) + "Sende zuletzt gespeicherte Welt (" + why + ")");
            foreach (int id in ids) { Client t = Find(room, id); if (t != null) SendUniverse(t, room); }
        }

        static void SendUniverse(Client c, Room room)
        {
            var th = new Thread(() =>
            {
                byte[] data = null; string info;
                lock (room.UniGate)
                {
                    info = room.Info;
                    try { if (room.Exists) data = File.ReadAllBytes(room.File); } catch (Exception e) { Log(Tag(room) + "FEHLER beim Lesen der Welt: " + e.Message); }
                }
                if (data == null || data.Length == 0) { Send(c, Proto.Build(Proto.S_WorldEnd, w => w.Write(false)), true); return; }
                Log(Tag(room) + "Welt wird an " + c.Name + " gesendet (" + (data.Length / 1024) + " KB)");
                if (!Send(c, Proto.Build(Proto.S_WorldBegin, w => { w.Write(data.Length); w.Write(info); }), true)) return;
                for (int off = 0; off < data.Length; off += Proto.ChunkSize)
                {
                    int len = Math.Min(Proto.ChunkSize, data.Length - off), o = off;
                    if (!Send(c, Proto.Build(Proto.S_WorldChunk, w => { w.Write(len); w.Write(data, o, len); }), true)) return;
                }
                Send(c, Proto.Build(Proto.S_WorldEnd, w => w.Write(true)), true);
            });
            th.IsBackground = true; th.Start();
        }

        static void TimerLoop()
        {
            int tick = 0;
            while (true)
            {
                Thread.Sleep(1000);
                tick++;
                try
                {
                    List<Room> all;
                    lock (gate) all = new List<Room>(rooms.Values);
                    foreach (Room room in all)
                    {
                        bool timedOut;
                        lock (room.UniGate) timedOut = room.UploadRequested && (DateTime.UtcNow - room.UploadRequestedAt).TotalSeconds > 40;
                        if (timedOut) ServePending(room, "keine Antwort vom simulierenden Spieler");

                        if (autosaveMinutes > 0 && (DateTime.UtcNow - room.LastAutosave).TotalMinutes >= autosaveMinutes)
                        {
                            room.LastAutosave = DateTime.UtcNow;
                            Client sim = Find(room, LockOwner(room, Proto.SimLock));
                            bool ask = false;
                            if (sim != null && sim.InWorld)
                                lock (room.UniGate) if (!room.UploadRequested) { room.UploadRequested = true; room.UploadRequestedAt = DateTime.UtcNow; ask = true; }
                            if (ask) Send(sim, Proto.Build(Proto.S_UploadRequest, w => w.Write(Proto.UploadAutosave)), true);
                        }
                    }
                    if (tick % 2 == 0) CheckAnnouncements();
                    if (tick % 60 == 0) Cleanup();
                }
                catch (Exception e) { Log("Timer-Fehler: " + e.Message); }
            }
        }

        /// Durchsagen des Betreibers: Datei ansage.txt neben dem Hub (z. B. über "sudo ft-ansage ...").
        /// Jede Zeile geht als Server-Nachricht an alle Räume; "/speichern" lässt alle Welten jetzt speichern.
        static void CheckAnnouncements()
        {
            string f = Path.Combine(hubDir, "ansage.txt");
            if (!File.Exists(f)) return;
            string[] lines;
            try { lines = File.ReadAllLines(f); File.Delete(f); }
            catch (Exception e) { Log("Durchsage nicht lesbar: " + e.Message); return; }
            foreach (string raw in lines)
            {
                string line = Proto.CleanText(raw.Trim(), 300);
                if (line.Length == 0) continue;
                if (line.ToLowerInvariant() == "/speichern") { SaveAllWorlds(); continue; }
                Log("Durchsage: " + line);
                string text = "[SERVER] " + line;
                List<Room> all;
                lock (gate) all = new List<Room>(rooms.Values);
                foreach (var room in all) Broadcast(room, Proto.Build(Proto.S_Chat, w => { w.Write(0); w.Write(text); }), -1, true);
            }
        }

        /// Alle simulierenden Spieler sofort um ihren Stand bitten (kurzer Ladebildschirm bei ihnen).
        static void SaveAllWorlds()
        {
            List<Room> all;
            lock (gate) all = new List<Room>(rooms.Values);
            int asked = 0;
            foreach (var room in all)
            {
                Client sim = Find(room, LockOwner(room, Proto.SimLock));
                if (sim == null || !sim.InWorld) continue;
                RequestUpload(room, Proto.UploadJoinSnapshot, null, "save:Server");
                Broadcast(room, Proto.Build(Proto.S_Chat, w => { w.Write(0); w.Write("[SERVER] Die Welt wird jetzt gespeichert / Saving the world now ..."); }), -1, true);
                asked++;
            }
            Log("Durchsage: alle Welten speichern (" + asked + " Räume mit simulierendem Spieler)");
        }

        /// Entfernt verlassene Räume: ohne Welt nach 10 Minuten, mit Welt nach roomdays Tagen.
        static void Cleanup()
        {
            var gone = new List<Room>();
            lock (gate)
            {
                foreach (var r in rooms.Values)
                {
                    if (r.Clients.Count > 0) continue;
                    double idleMin = (DateTime.UtcNow - r.LastUsed).TotalMinutes;
                    if ((!r.Exists && idleMin > 10) || idleMin > roomDays * 1440.0) gone.Add(r);
                }
                foreach (var r in gone) { r.Deleted = true; rooms.Remove(r.Id); }
                if (gone.Count > 0) SaveRooms();
            }
            foreach (var r in gone)
            {
                Log(Tag(r) + "Verlassener Raum entfernt");
                try { if (Directory.Exists(r.Dir)) Directory.Delete(r.Dir, true); } catch { }
            }
        }
    }
}
