// Gemeinsames Netzwerkprotokoll für Server und Mod.
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace FamilyTimeOnline
{
    public static class Proto
    {
        public const int Version = 7;
        /// Älteste Mod-Version, mit der dieser Hub noch spielen lässt (Alpha: alte Mods dürfen mitspielen).
        public const int MinCompatible = 5;
        public const string ModVersion = "0.7.8";
        /// Neueste veröffentlichte Version (der Hub kündigt sie an). Alphas sind neuer, werden aber nicht angekündigt.
        public const string ReleaseVersion = "0.7.8";

        /// "0.6.1" gegen "0.6": positiv, wenn a neuer ist.
        public static int CompareVersions(string a, string b)
        {
            string[] x = (a ?? "").Split('.'), y = (b ?? "").Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = 0, q = 0;
                if (i < x.Length) int.TryParse(x[i], out p);
                if (i < y.Length) int.TryParse(y[i], out q);
                if (p != q) return p - q;
            }
            return 0;
        }
        public const int DefaultPort = 7777;
        public const int MaxFrame = 1024 * 1024;
        public const int ChunkSize = 32 * 1024;
        public const int MaxWorldBytes = 512 * 1024 * 1024;
        public const int MaxNameLength = 24;
        public const int MaxChatLength = 200;

        // Client -> Server
        public const byte C_RoomList = 1, C_Join = 2, C_State = 3, C_Chat = 4, C_UniDownload = 5,
                          C_UniUploadBegin = 6, C_UniUploadChunk = 7, C_UniUploadEnd = 8, C_Ping = 9,
                          C_Lock = 10, C_Entities = 11, C_Create = 12, C_Kick = 13, C_DeleteRoom = 14, C_LockGive = 15, C_Edit = 16, C_HistoryReq = 17, C_Restore = 18, C_WolfInvite = 19, C_WolfAnswer = 20, C_WolfEnd = 21, C_RoomSetting = 22, C_AlphaReq = 23,
 // 24-28 frei (früher eigene Avatare, entfernt)
            C_PupInvite = 29, C_PupAnswer = 30, C_PupEnd = 31;
        // Server -> Client
        public const byte S_RoomList = 50, S_Welcome = 51, S_Reject = 52, S_PlayerJoin = 53, S_PlayerLeave = 54,
                          S_PlayerState = 55, S_Chat = 56, S_UploadRequest = 58,
                          S_WorldBegin = 59, S_WorldChunk = 60, S_WorldEnd = 61, S_Pong = 62,
                          S_Lock = 63, S_Entities = 64, S_Universe = 65, S_Edit = 66, S_History = 67, S_Reload = 68, S_PlayerFx = 69, S_WolfInvite = 70, S_WolfState = 71, S_RoomSettings = 72, S_PlayerProto = 73, S_AlphaBegin = 74, S_AlphaFile = 75, S_PupInvite = 79, S_PupState = 80;
        public const int MaxAlphaFiles = 10, MaxAlphaFileBytes = 900 * 1024;

        /// Nur einfache Dateinamen aus dem Alpha-Paket annehmen (keine Ordner, nur .dll und .txt).
        public static bool SafeAlphaName(string n)
        {
            if (string.IsNullOrEmpty(n) || n.Length > 64) return false;
            foreach (char ch in n) if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.')) return false;
            if (n.StartsWith(".") || n.Contains("..")) return false;
            string low = n.ToLowerInvariant();
            return low.EndsWith(".dll") || low.EndsWith(".txt");
        }

        public static string Sha256Hex(byte[] data)
        {
            using (var h = System.Security.Cryptography.SHA256.Create())
            {
                byte[] d = h.ComputeHash(data);
                var sb = new StringBuilder(64);
                foreach (byte b in d) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // Raum-Einstellungen
        public const int DefaultPupCap = 20000, MaxPupCap = 65000;
        public const float GrowthPerPlayer = 0.3f * 1.6f;   // Welpen-Zuwachs pro Nacht und Spieler (Spiel allein: 0,3)

        // Gründe für eine Upload-Anfrage des Hubs
        public const byte UploadForJoin = 0, UploadAutosave = 1, UploadJoinSnapshot = 2;
        public const byte FxPunish = 1;
        // Ablauf des Rauswurf-Effekts (Hub und Mod rechnen gleich)
        public const int PunishCycles = 33;
        public const float PunishIntro = 2f, PunishOutro = 1.5f;
        public static float PunishCycleLength(int i)
        {
            float k = 1f - i / (float)(PunishCycles - 1);
            return 0.45f + 1.15f * k * k;
        }
        public static float PunishTotal()
        {
            float t = PunishIntro + PunishOutro;
            for (int i = 0; i < PunishCycles; i++) t += PunishCycleLength(i);
            return t;
        }

        public const int MaxRoomNameLength = 32;
        public const byte LockRelease = 0, LockAcquire = 1, LockTake = 2;
        /// Wer diese Sperre hält, simuliert Welpen, Tiere und Gegenstände; alle anderen spiegeln.
        public const string SimLock = "sim";
        public const int MaxEntityBytes = 512 * 1024;

        public const byte FlagInWorld = 1, FlagCarryHand = 2, FlagCarryLeft = 4, FlagCarryRight = 8, FlagSleeping = 16;

        public static byte[] Build(byte type, Action<BinaryWriter> write)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(0);
                w.Write(type);
                if (write != null) write(w);
                w.Flush();
                byte[] data = ms.ToArray();
                int len = data.Length - 4;
                data[0] = (byte)len; data[1] = (byte)(len >> 8); data[2] = (byte)(len >> 16); data[3] = (byte)(len >> 24);
                return data;
            }
        }

        static void ReadExact(Stream s, byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int n = s.Read(buf, off, count - off);
                if (n <= 0) throw new EndOfStreamException("Verbindung geschlossen");
                off += n;
            }
        }

        /// Liest einen Frame; gibt den Typ zurück und einen Reader für die Nutzdaten.
        public static byte ReadFrame(Stream s, out BinaryReader reader)
        {
            byte[] head = new byte[4];
            ReadExact(s, head, 4);
            int len = head[0] | (head[1] << 8) | (head[2] << 16) | (head[3] << 24);
            if (len < 1 || len > MaxFrame) throw new InvalidDataException("Ungültige Frame-Länge " + len);
            byte[] body = new byte[len];
            ReadExact(s, body, len);
            reader = new BinaryReader(new MemoryStream(body, 1, len - 1), Encoding.UTF8);
            return body[0];
        }

        public static string CleanName(string name)
        {
            if (name == null) name = "";
            var sb = new StringBuilder();
            foreach (char c in name.Trim())
            {
                if (char.IsControl(c) || c == '<' || c == '>') continue;
                sb.Append(c);
                if (sb.Length >= MaxNameLength) break;
            }
            return sb.Length == 0 ? "Spieler" : sb.ToString();
        }

        public static string CleanText(string text, int max)
        {
            if (text == null) return "";
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsControl(c)) continue;
                sb.Append(c);
                if (sb.Length >= max) break;
            }
            return sb.ToString().Trim();
        }

        public static bool ParseAddress(string address, out string host, out int port)
        {
            host = null; port = DefaultPort;
            if (address == null || address.Trim().Length == 0) return false;
            address = address.Trim();
            int idx = address.LastIndexOf(':');
            if (idx > 0 && address.IndexOf(':') == idx)
            {
                if (!int.TryParse(address.Substring(idx + 1), out port) || port < 1 || port > 65535) return false;
                host = address.Substring(0, idx);
            }
            else host = address;
            return host.Length > 0;
        }
    }

    public struct PlayerState
    {
        public float X, Y, Z, Yaw, Pitch, HeadOffset;
        public byte Flags;
        public int Seed;

        public void Write(BinaryWriter w)
        {
            w.Write(X); w.Write(Y); w.Write(Z); w.Write(Yaw); w.Write(Pitch); w.Write(HeadOffset);
            w.Write(Flags); w.Write(Seed);
        }
        public static PlayerState Read(BinaryReader r)
        {
            var s = new PlayerState();
            s.X = r.ReadSingle(); s.Y = r.ReadSingle(); s.Z = r.ReadSingle();
            s.Yaw = r.ReadSingle(); s.Pitch = r.ReadSingle(); s.HeadOffset = r.ReadSingle();
            s.Flags = r.ReadByte(); s.Seed = r.ReadInt32();
            return s;
        }
        public bool IsFinite()
        {
            return Ok(X) && Ok(Y) && Ok(Z) && Ok(Yaw) && Ok(Pitch) && Ok(HeadOffset);
        }
        static bool Ok(float f) { return !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 1e7f; }
    }
}
