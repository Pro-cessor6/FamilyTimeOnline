// Netzwerk-Client der Mod. Enthält keinen Unity-Code, damit er einzeln testbar ist.
// Nutzt nur Funktionen, die in den abgespeckten Systembibliotheken des Spiels vorhanden sind.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace FamilyTimeOnline
{
    public class RoomInfo
    {
        public int Id, Players;
        public string Name = "", SimName = "";
        public bool Password, HasWorld;
    }

    public class HubStatus
    {
        public bool Online;
        public string Error = "";
        public string Name = "";
        public int TotalPlayers, MaxPlayers, MaxRooms, PingMs, ProtoVersion;
        public List<RoomInfo> Rooms = new List<RoomInfo>();
        public string DonateUrl = "", DonateText = "";
        /// Hub lässt Mods von ProtoVersion (Mindestversion) bis MaxProto mitspielen; ModVersion = neueste Mod.
        public int MaxProto; public string ModVersion = "";
        public bool AlphaAvailable; public string AlphaVersion = "";
        public bool Compatible { get { int max = MaxProto > 0 ? MaxProto : ProtoVersion; return Proto.Version >= ProtoVersion && Proto.Version <= max; } }
        public bool NewerModAvailable { get { return ModVersion.Length > 0 && Proto.CompareVersions(ModVersion, Proto.ModVersion) > 0; } }
    }

    public class RemoteInfo
    {
        public int Id;
        public string Name = "";
        public string Build = "";
        public bool Admin;
        public bool HasState;
        public PlayerState State;
    }

    public enum NetEventType { Connected, Disconnected, PlayerJoin, PlayerLeave, PlayerState, Chat, Lock, Universe, UploadRequest, Entities, Edit, WorldProgress, WorldDone, History, Reload, PlayerFx, WolfInvite, WolfState, RoomSettings, PlayerProto, PupInvite, PupState }

    public class HistoryEntry { public int Version; public long Ticks; public string By = "", Info = ""; public int Size; }
    public class HistoryData
    {
        public long ServerNow; public int Current;
        public List<HistoryEntry> Entries = new List<HistoryEntry>();
        public List<KeyValuePair<string, long>> FirstJoins = new List<KeyValuePair<string, long>>();
    }

    public class NetEvent
    {
        public NetEventType Type;
        public int Id;
        public string Text;
        public RemoteInfo Info;
        public PlayerState State;
        public List<RemoteInfo> Players;
        public HistoryData History;
        public bool Ok;
        public byte[] Data;
        public string Extra;
        public float Progress;
    }

    public class NetClient
    {
        public readonly ConcurrentQueue<NetEvent> Events = new ConcurrentQueue<NetEvent>();
        public volatile bool Connecting;
        public volatile bool Connected;
        public int MyId;
        public string ServerName = "";
        public int RoomId;
        public string RoomName = "", AdminKey = "";
        public volatile bool IsAdmin, FreeTake;
        /// Wer gerade Welpen, Tiere und Gegenstände simuliert (0 = niemand).
        public volatile int SimOwner;
        public volatile int UniverseVersion;
        public volatile bool UniverseExists;
        public string UniverseInfo = "";
        public volatile int PingMs = -1;
        /// Nur für die Hub-Tests: als ältere/neuere Mod auftreten.
        public int TestProtoOverride;
        /// Wer gerade Wolf Mama spielt (0 = niemand, sie läuft selbst).
        public volatile int WolfPlayer;
        public volatile int PupCap = Proto.DefaultPupCap;
        /// Spieler, die gerade einen Welpen spielen.
        public volatile int[] PupPlayers = new int[0];
        public bool IsPupPlayer(int id) { foreach (int p in PupPlayers) if (p == id) return true; return false; }

        Socket socket;
        NetworkStream stream;
        readonly object sendLock = new object();
        int generation;
        static readonly Stopwatch clock = NewClock();

        MemoryStream worldBuffer;
        int worldSize;
        string worldInfo;

        public bool IsSim { get { return Connected && MyId == SimOwner; } }

        static Stopwatch NewClock() { var s = new Stopwatch(); s.Start(); return s; }

        static Socket Open(string host, int port, int timeoutMs)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip))
            {
                ip = null;
                foreach (var a in Dns.GetHostAddresses(host))
                    if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
                if (ip == null) throw new Exception("Adresse nicht gefunden");
            }
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                var ar = s.BeginConnect(new IPEndPoint(ip, port), null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new Exception("Keine Antwort (Zeitüberschreitung)");
                s.EndConnect(ar);
                s.NoDelay = true;
                // Kleiner Sendepuffer: Sonst verstecken sich Megabytes im Betriebssystem, und Chat oder
                // Bau-Ereignisse müssten hinter alten Positionsdaten warten.
                try { s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.SendBuffer, 32 * 1024); } catch { }
                return s;
            }
            catch { try { s.Close(); } catch { } throw; }
        }

        static string Describe(SocketException e)
        {
            return e.SocketErrorCode == SocketError.ConnectionRefused ? "Kein Server unter dieser Adresse" : e.Message;
        }

        /// Fragt die Raumliste eines Hubs ab. Blockierend - nur aus einem Hintergrund-Thread aufrufen.
        public static HubStatus QueryRooms(string address)
        {
            var st = new HubStatus();
            string host; int port;
            if (!Proto.ParseAddress(address, out host, out port)) { st.Error = "Ungültige Adresse"; return st; }
            Socket c = null;
            try
            {
                c = Open(host, port, 3000);
                var s = new NetworkStream(c, false);
                s.ReadTimeout = 3000; s.WriteTimeout = 3000;
                byte[] req = Proto.Build(Proto.C_RoomList, null);
                var sw = NewClock();
                s.Write(req, 0, req.Length);
                BinaryReader r;
                byte type = Proto.ReadFrame(s, out r);
                st.PingMs = (int)sw.ElapsedMilliseconds;
                if (type != Proto.S_RoomList) throw new Exception("Unerwartete Antwort (alte Server-Version?)");
                st.ProtoVersion = r.ReadInt32(); st.Name = r.ReadString(); st.TotalPlayers = r.ReadInt32();
                st.MaxPlayers = r.ReadInt32(); st.MaxRooms = r.ReadInt32();
                int n = r.ReadInt32();
                for (int i = 0; i < n && i < 5000; i++)
                {
                    var ri = new RoomInfo();
                    ri.Id = r.ReadInt32(); ri.Name = r.ReadString(); ri.Players = r.ReadInt32();
                    ri.Password = r.ReadBoolean(); ri.HasWorld = r.ReadBoolean(); ri.SimName = r.ReadString();
                    st.Rooms.Add(ri);
                }
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    string url = r.ReadString(), txt = r.ReadString();
                    // nur echte Webseiten-Links annehmen
                    if (url.StartsWith("https://") && url.Length <= 200 && url.IndexOf(' ') < 0) { st.DonateUrl = url; st.DonateText = txt; }
                }
                if (r.BaseStream.Position < r.BaseStream.Length) { st.MaxProto = r.ReadInt32(); st.ModVersion = r.ReadString(); }
                if (r.BaseStream.Position < r.BaseStream.Length) { st.AlphaAvailable = r.ReadBoolean(); st.AlphaVersion = r.ReadString(); }
                st.Online = true;
            }
            catch (SocketException e) { st.Error = Describe(e); }
            catch (IOException) { st.Error = "Keine Antwort vom Server"; }
            catch (Exception e) { st.Error = e.Message; }
            try { if (c != null) c.Close(); } catch { }
            return st;
        }

        public class AlphaFile { public string Name, Sha; public byte[] Data; }
        public class AlphaResult { public bool Ok; public string Error = "", Version = ""; public List<AlphaFile> Files = new List<AlphaFile>(); }

        /// Lädt die Alpha-Version vom Hub (mit Passwort). Blockierend - nur aus einem Hintergrund-Thread aufrufen.
        /// Jede Datei wird gegen ihre Prüfsumme kontrolliert; Namen nur einfache .dll/.txt.
        public static AlphaResult DownloadAlpha(string address, string password)
        {
            var res = new AlphaResult();
            string host; int port;
            if (!Proto.ParseAddress(address, out host, out port)) { res.Error = "Ungültige Adresse"; return res; }
            Socket c = null;
            try
            {
                c = Open(host, port, 5000);
                var s = new NetworkStream(c, false);
                s.ReadTimeout = 15000; s.WriteTimeout = 5000;
                byte[] req = Proto.Build(Proto.C_AlphaReq, w => w.Write(password ?? ""));
                s.Write(req, 0, req.Length);
                BinaryReader r;
                if (Proto.ReadFrame(s, out r) != Proto.S_AlphaBegin) throw new Exception("Unerwartete Antwort (alte Server-Version?)");
                bool ok = r.ReadBoolean(); string text = r.ReadString(); int n = r.ReadInt32();
                if (!ok) { res.Error = text; return res; }
                res.Version = text;
                for (int i = 0; i < n && i < Proto.MaxAlphaFiles; i++)
                {
                    if (Proto.ReadFrame(s, out r) != Proto.S_AlphaFile) throw new Exception("Unerwartete Antwort beim Herunterladen");
                    var f = new AlphaFile { Name = r.ReadString(), Sha = r.ReadString() };
                    int len = r.ReadInt32();
                    if (len < 0 || len > Proto.MaxAlphaFileBytes) throw new Exception("Datei zu groß: " + f.Name);
                    f.Data = r.ReadBytes(len);
                    if (f.Data.Length != len) throw new Exception("Datei unvollständig: " + f.Name);
                    if (!Proto.SafeAlphaName(f.Name)) throw new Exception("Unzulässiger Dateiname: " + f.Name);
                    if (Proto.Sha256Hex(f.Data) != f.Sha) throw new Exception("Prüfsumme falsch: " + f.Name);
                    res.Files.Add(f);
                }
                res.Ok = true;
            }
            catch (SocketException e) { res.Error = Describe(e); }
            catch (IOException) { res.Error = "Keine Antwort vom Server"; }
            catch (Exception e) { res.Error = e.Message; }
            try { if (c != null) c.Close(); } catch { }
            return res;
        }

        /// Tritt einem bestehenden Raum bei.
        public void Join(string address, string name, string build, int roomId, string password, string adminKey)
        {
            Start(address, Proto.Build(Proto.C_Join, w =>
            {
                w.Write(TestProtoOverride > 0 ? TestProtoOverride : Proto.Version); w.Write(Proto.CleanName(name)); w.Write(build ?? "");
                w.Write(roomId); w.Write(password ?? ""); w.Write(adminKey ?? "");
            }));
        }

        /// Legt einen neuen Raum an und tritt ihm bei.
        public void Create(string address, string name, string build, string roomName, string password)
        {
            Start(address, Proto.Build(Proto.C_Create, w =>
            {
                w.Write(TestProtoOverride > 0 ? TestProtoOverride : Proto.Version); w.Write(Proto.CleanName(name)); w.Write(build ?? "");
                w.Write(roomName ?? ""); w.Write(password ?? "");
            }));
        }

        void Start(string address, byte[] hello)
        {
            Disconnect(null);
            int gen = ++generation;
            Connecting = true;
            var t = new Thread(() => Run(gen, address, hello));
            t.IsBackground = true; t.Start();
        }

        void Run(int gen, string address, byte[] hello)
        {
            string reason = "Verbindung getrennt";
            Socket c = null;
            try
            {
                string host; int port;
                if (!Proto.ParseAddress(address, out host, out port)) throw new Exception("Ungültige Adresse");
                c = Open(host, port, 5000);
                var s = new NetworkStream(c, false);
                s.ReadTimeout = 30000; s.WriteTimeout = 10000;
                lock (sendLock)
                {
                    if (gen != generation) { c.Close(); return; }
                    ClearQueues();
                    socket = c; stream = s;
                }
                var sender = new Thread(() => SendLoop(gen, s, c));
                sender.IsBackground = true; sender.Start();
                SendRaw(hello);
                while (gen == generation)
                {
                    BinaryReader r;
                    byte type = Proto.ReadFrame(s, out r);
                    if (type == Proto.S_Reject) { reason = r.ReadString(); break; }
                    HandleFrame(type, r);
                }
            }
            catch (SocketException e) { reason = Describe(e); }
            catch (IOException) { reason = "Verbindung zum Server verloren"; }
            catch (Exception e) { reason = e.Message; }
            try { if (c != null) c.Close(); } catch { }
            if (gen == generation)
            {
                lock (sendLock) { socket = null; stream = null; }
                Connected = false; Connecting = false; worldBuffer = null;
                Events.Enqueue(new NetEvent { Type = NetEventType.Disconnected, Text = reason });
            }
        }

        static RemoteInfo ReadInfo(BinaryReader r, bool withState)
        {
            var i = new RemoteInfo();
            i.Id = r.ReadInt32(); i.Name = r.ReadString(); i.Build = r.ReadString(); i.Admin = r.ReadBoolean();
            if (withState) { i.HasState = r.ReadBoolean(); if (i.HasState) i.State = PlayerState.Read(r); }
            return i;
        }

        void HandleFrame(byte type, BinaryReader r)
        {
            switch (type)
            {
                case Proto.S_Welcome:
                {
                    MyId = r.ReadInt32(); ServerName = r.ReadString();
                    RoomId = r.ReadInt32(); RoomName = r.ReadString(); IsAdmin = r.ReadBoolean(); AdminKey = r.ReadString(); FreeTake = r.ReadBoolean();
                    int n = r.ReadInt32();
                    var list = new List<RemoteInfo>();
                    for (int i = 0; i < n; i++) list.Add(ReadInfo(r, true));
                    int locks = r.ReadInt32(); SimOwner = 0;
                    for (int i = 0; i < locks; i++) { string ln = r.ReadString(); int lo = r.ReadInt32(); if (ln == Proto.SimLock) SimOwner = lo; }
                    Connected = true; Connecting = false;
                    Events.Enqueue(new NetEvent { Type = NetEventType.Connected, Players = list, Id = MyId });
                    break;
                }
                case Proto.S_PlayerJoin:
                    Events.Enqueue(new NetEvent { Type = NetEventType.PlayerJoin, Info = ReadInfo(r, false) });
                    break;
                case Proto.S_PlayerLeave:
                    Events.Enqueue(new NetEvent { Type = NetEventType.PlayerLeave, Id = r.ReadInt32() });
                    break;
                case Proto.S_PlayerState:
                {
                    int id = r.ReadInt32();
                    Events.Enqueue(new NetEvent { Type = NetEventType.PlayerState, Id = id, State = PlayerState.Read(r) });
                    break;
                }
                case Proto.S_Chat:
                {
                    int id = r.ReadInt32();
                    Events.Enqueue(new NetEvent { Type = NetEventType.Chat, Id = id, Text = r.ReadString() });
                    break;
                }
                case Proto.S_Lock:
                {
                    string name = r.ReadString(); int owner = r.ReadInt32();
                    if (name == Proto.SimLock) SimOwner = owner;
                    Events.Enqueue(new NetEvent { Type = NetEventType.Lock, Text = name, Id = owner });
                    break;
                }
                case Proto.S_Universe:
                    UniverseVersion = r.ReadInt32(); UniverseExists = r.ReadBoolean(); UniverseInfo = r.ReadString();
                    Events.Enqueue(new NetEvent { Type = NetEventType.Universe, Id = UniverseVersion, Ok = UniverseExists });
                    break;
                case Proto.S_UploadRequest:
                {
                    byte reason = r.BaseStream.Position < r.BaseStream.Length ? r.ReadByte() : Proto.UploadForJoin;
                    Events.Enqueue(new NetEvent { Type = NetEventType.UploadRequest, Id = reason });
                    break;
                }
                case Proto.S_WolfInvite:
                {
                    int from = r.ReadInt32(); string name = r.ReadString();
                    Events.Enqueue(new NetEvent { Type = NetEventType.WolfInvite, Id = from, Text = name });
                    break;
                }
                case Proto.S_WolfState:
                {
                    int id = r.ReadInt32(); WolfPlayer = id;
                    Events.Enqueue(new NetEvent { Type = NetEventType.WolfState, Id = id });
                    break;
                }
                case Proto.S_PupInvite:
                {
                    int from = r.ReadInt32(); string name = r.ReadString();
                    Events.Enqueue(new NetEvent { Type = NetEventType.PupInvite, Id = from, Text = name });
                    break;
                }
                case Proto.S_PupState:
                {
                    int n = r.ReadInt32();
                    var ids = new int[Math.Max(0, Math.Min(n, 64))];
                    for (int i = 0; i < ids.Length; i++) ids[i] = r.ReadInt32();
                    PupPlayers = ids;
                    Events.Enqueue(new NetEvent { Type = NetEventType.PupState });
                    break;
                }
                case Proto.S_PlayerProto:
                {
                    int id = r.ReadInt32(), p = r.ReadInt32();
                    Events.Enqueue(new NetEvent { Type = NetEventType.PlayerProto, Id = id, Progress = p });
                    break;
                }
                case Proto.S_RoomSettings:
                {
                    int cap = r.ReadInt32(); PupCap = cap;
                    Events.Enqueue(new NetEvent { Type = NetEventType.RoomSettings, Id = cap });
                    break;
                }
                case Proto.S_History:
                {
                    var h = new HistoryData { ServerNow = r.ReadInt64(), Current = r.ReadInt32() };
                    int n = r.ReadInt32();
                    for (int i = 0; i < n && i < 1000; i++)
                        h.Entries.Add(new HistoryEntry { Version = r.ReadInt32(), Ticks = r.ReadInt64(), By = r.ReadString(), Info = r.ReadString(), Size = r.ReadInt32() });
                    n = r.ReadInt32();
                    for (int i = 0; i < n && i < 10000; i++) { string nm = r.ReadString(); long t = r.ReadInt64(); h.FirstJoins.Add(new KeyValuePair<string, long>(nm, t)); }
                    Events.Enqueue(new NetEvent { Type = NetEventType.History, History = h });
                    break;
                }
                case Proto.S_Reload:
                {
                    int nv = r.ReadInt32(); string by = r.ReadString(); int from = r.ReadInt32();
                    Events.Enqueue(new NetEvent { Type = NetEventType.Reload, Id = from, Text = by });
                    break;
                }
                case Proto.S_PlayerFx:
                {
                    int id = r.ReadInt32(); byte fx = r.ReadByte();
                    Events.Enqueue(new NetEvent { Type = NetEventType.PlayerFx, Id = id, Ok = fx == Proto.FxPunish });
                    break;
                }
                case Proto.S_Entities:
                {
                    int from = r.ReadInt32(); int len = r.ReadInt32();
                    if (len <= 0 || len > Proto.MaxEntityBytes) break;
                    // Stau vermeiden: wenn das Spiel hängt, alte Positionspakete verwerfen
                    if (Events.Count > 400) break;
                    Events.Enqueue(new NetEvent { Type = NetEventType.Entities, Id = from, Data = r.ReadBytes(len) });
                    break;
                }
                case Proto.S_Edit:
                {
                    int from = r.ReadInt32(); int len = r.ReadInt32();
                    if (len <= 0 || len > Proto.MaxEntityBytes) break;
                    Events.Enqueue(new NetEvent { Type = NetEventType.Edit, Id = from, Data = r.ReadBytes(len) });
                    break;
                }
                case Proto.S_WorldBegin:
                {
                    worldSize = r.ReadInt32(); worldInfo = r.ReadString();
                    if (worldSize <= 0 || worldSize > Proto.MaxWorldBytes) { worldBuffer = null; break; }
                    worldBuffer = new MemoryStream(worldSize);
                    Events.Enqueue(new NetEvent { Type = NetEventType.WorldProgress, Progress = 0f });
                    break;
                }
                case Proto.S_WorldChunk:
                {
                    int len = r.ReadInt32();
                    if (worldBuffer == null || len <= 0 || worldBuffer.Length + len > worldSize) break;
                    byte[] data = r.ReadBytes(len);
                    worldBuffer.Write(data, 0, data.Length);
                    Events.Enqueue(new NetEvent { Type = NetEventType.WorldProgress, Progress = (float)worldBuffer.Length / worldSize });
                    break;
                }
                case Proto.S_WorldEnd:
                {
                    bool ok = r.ReadBoolean();
                    var buf = worldBuffer; worldBuffer = null;
                    bool complete = ok && buf != null && buf.Length == worldSize;
                    Events.Enqueue(new NetEvent { Type = NetEventType.WorldDone, Ok = complete, Data = complete ? buf.ToArray() : null, Text = worldInfo });
                    break;
                }
                case Proto.S_Pong:
                    PingMs = (int)Math.Max(0L, clock.ElapsedMilliseconds - r.ReadInt64());
                    break;
            }
        }

        // Senden läuft in einem eigenen Thread, damit das Spiel nie auf die Leitung warten muss.
        // Wichtige Nachrichten (Chat, Bau, Halten, Welt) werden nie verworfen.
        // Positionsdaten werden verworfen, wenn sich mehr als EntityBudget Bytes stauen: Neuere Daten ersetzen sie ohnehin.
        const int EntityBudget = 96 * 1024;
        readonly ConcurrentQueue<byte[]> reliableOut = new ConcurrentQueue<byte[]>();
        readonly ConcurrentQueue<byte[]> entityOut = new ConcurrentQueue<byte[]>();
        int entityQueued;
        readonly AutoResetEvent outSignal = new AutoResetEvent(false);
        public volatile int DroppedEntityFrames;
        public volatile int SendRateKBs;
        long sentBytesWindow, rateWindowStart;

        bool SendRaw(byte[] frame)
        {
            if (stream == null) return false;
            reliableOut.Enqueue(frame);
            outSignal.Set();
            return true;
        }

        bool SendDroppable(byte[] frame)
        {
            if (stream == null) return false;
            if (Interlocked.Add(ref entityQueued, 0) + frame.Length > EntityBudget) { DroppedEntityFrames++; return false; }
            Interlocked.Add(ref entityQueued, frame.Length);
            entityOut.Enqueue(frame);
            outSignal.Set();
            return true;
        }

        void SendLoop(int gen, NetworkStream s, Socket c)
        {
            try
            {
                while (gen == generation)
                {
                    byte[] f;
                    if (reliableOut.TryDequeue(out f)) { s.Write(f, 0, f.Length); Count(f.Length); continue; }
                    if (entityOut.TryDequeue(out f)) { Interlocked.Add(ref entityQueued, -f.Length); s.Write(f, 0, f.Length); Count(f.Length); continue; }
                    outSignal.WaitOne(100);
                }
            }
            catch { try { c.Close(); } catch { } }
        }

        void Count(int n)
        {
            sentBytesWindow += n;
            long now = clock.ElapsedMilliseconds, ms = now - rateWindowStart;
            if (ms >= 1000) { SendRateKBs = (int)(sentBytesWindow * 1000 / ms / 1024); sentBytesWindow = 0; rateWindowStart = now; }
        }

        void ClearQueues()
        {
            byte[] f;
            while (reliableOut.TryDequeue(out f)) { }
            while (entityOut.TryDequeue(out f)) { }
            Interlocked.Exchange(ref entityQueued, 0);
        }

        /// Wie viele Bytes Positionsdaten gerade auf das Senden warten (zur Anpassung der Rate).
        public int QueuedEntityBytes { get { return Interlocked.Add(ref entityQueued, 0); } }

        public void Disconnect(string reason)
        {
            bool was = Connected || Connecting;
            generation++;
            lock (sendLock)
            {
                try { if (socket != null) socket.Close(); } catch { }
                socket = null; stream = null;
            }
            ClearQueues(); outSignal.Set();
            if (was && reason != null) Events.Enqueue(new NetEvent { Type = NetEventType.Disconnected, Text = reason });
        }

        public void SendState(PlayerState s) { if (Connected) SendDroppable(Proto.Build(Proto.C_State, w => s.Write(w))); }
        public void SendChat(string text) { if (Connected) SendRaw(Proto.Build(Proto.C_Chat, w => w.Write(Proto.CleanText(text, Proto.MaxChatLength)))); }
        public void SendPing() { if (Connected) SendRaw(Proto.Build(Proto.C_Ping, w => w.Write(clock.ElapsedMilliseconds))); }
        public void RequestWorld() { if (Connected) SendRaw(Proto.Build(Proto.C_UniDownload, null)); }
        public void Kick(int id, bool effect, bool ban) { if (Connected) SendRaw(Proto.Build(Proto.C_Kick, w => { w.Write(id); w.Write(effect); w.Write(ban); })); }
        public void WolfInvite(int id) { if (Connected) SendRaw(Proto.Build(Proto.C_WolfInvite, w => w.Write(id))); }
        public void WolfAnswer(bool yes) { if (Connected) SendRaw(Proto.Build(Proto.C_WolfAnswer, w => w.Write(yes))); }
        public void WolfEnd() { if (Connected) SendRaw(Proto.Build(Proto.C_WolfEnd, null)); }
        public void SetPupCap(int cap) { if (Connected) SendRaw(Proto.Build(Proto.C_RoomSetting, w => { w.Write("pupcap"); w.Write(cap); })); }
        public void PupInvite(int id) { if (Connected) SendRaw(Proto.Build(Proto.C_PupInvite, w => w.Write(id))); }
        public void PupAnswer(bool yes) { if (Connected) SendRaw(Proto.Build(Proto.C_PupAnswer, w => w.Write(yes))); }
        public void PupEnd(int id) { if (Connected) SendRaw(Proto.Build(Proto.C_PupEnd, w => w.Write(id))); }
        public void RequestHistory() { if (Connected) SendRaw(Proto.Build(Proto.C_HistoryReq, null)); }
        public void Restore(int version) { if (Connected) SendRaw(Proto.Build(Proto.C_Restore, w => w.Write(version))); }
        public void DeleteRoom() { if (Connected) SendRaw(Proto.Build(Proto.C_DeleteRoom, null)); }
        public void GiveLock(string name, int target) { if (Connected) SendRaw(Proto.Build(Proto.C_LockGive, w => { w.Write(name); w.Write(target); })); }
        public void SendEdit(byte[] data, int length)
        {
            if (Connected && length > 0 && length <= Proto.MaxEntityBytes)
                SendRaw(Proto.Build(Proto.C_Edit, w => { w.Write(length); w.Write(data, 0, length); }));
        }
        public void SendLock(string name, byte op) { if (Connected) SendRaw(Proto.Build(Proto.C_Lock, w => { w.Write(name); w.Write(op); })); }
        public void SendEntities(byte[] data, int length)
        {
            if (Connected && length > 0 && length <= Proto.MaxEntityBytes)
                SendDroppable(Proto.Build(Proto.C_Entities, w => { w.Write(length); w.Write(data, 0, length); }));
        }

        /// Lädt die Welt auf den Server hoch. Blockierend - im Hintergrund-Thread aufrufen.
        public bool UploadWorld(byte[] data, string info)
        {
            if (!Connected) return false;
            if (data == null || data.Length == 0 || data.Length > Proto.MaxWorldBytes) { UploadFailed(); return false; }
            if (!SendRaw(Proto.Build(Proto.C_UniUploadBegin, w => { w.Write(data.Length); w.Write(info ?? ""); }))) return false;
            for (int off = 0; off < data.Length; off += Proto.ChunkSize)
            {
                int len = Math.Min(Proto.ChunkSize, data.Length - off);
                int o = off;
                if (!SendRaw(Proto.Build(Proto.C_UniUploadChunk, w => { w.Write(len); w.Write(data, o, len); }))) return false;
            }
            return SendRaw(Proto.Build(Proto.C_UniUploadEnd, w => w.Write(true)));
        }

        public void UploadFailed() { if (Connected) SendRaw(Proto.Build(Proto.C_UniUploadEnd, w => w.Write(false))); }
    }
}
