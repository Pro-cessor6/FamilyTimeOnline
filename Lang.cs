// Zweisprachige Oberfläche (Deutsch / Englisch).
namespace FamilyTimeOnline
{
    public static class L
    {
        public static bool En;

        public static string T(string de, string en) { return En ? en : de; }

        /// Meldungen des Hubs sind deutsch; für die englische Oberfläche übersetzen.
        public static string Hub(string msg)
        {
            if (!En || msg == null) return msg;
            if (msg.StartsWith("Falsche Mod-Version")) return msg.Replace("Falsche Mod-Version", "Wrong mod version").Replace("du:", "you:");
            if (msg.StartsWith("Du hast schon ")) return "You already have " + msg.Substring(14).Replace(" Räume auf diesem Hub", " rooms on this hub");
            switch (msg)
            {
                case "Falsches Passwort": return "Wrong password";
                case "Raum ist voll": return "Room is full";
                case "Du bist aus diesem Raum verbannt": return "You are banned from this room";
                case "Falsches Alpha-Passwort": return "Wrong alpha password";
                case "Auf diesem Hub gibt es keine Alpha-Version": return "This hub has no alpha version";
                case "Zu viele falsche Versuche, bitte in 10 Minuten nochmal": return "Too many wrong attempts, try again in 10 minutes";
                case "Diesen Stand gibt es nicht mehr.": return "That save no longer exists.";
                case "Server ist voll": return "Server is full";
                case "Diesen Raum gibt es nicht mehr": return "This room no longer exists";
                case "Raumname zu kurz": return "Room name too short";
                case "Diesen Raumnamen gibt es schon": return "A room with this name already exists";
                case "Der Hub hat keine freien Räume mehr": return "The hub has no free rooms left";
                case "Du wurdest von der Raum-Leitung entfernt": return "You were removed by the room owner";
                case "Der Raum wurde gelöscht": return "The room was deleted";
                case "Ungültige Adresse": return "Invalid address";
                case "Adresse nicht gefunden": return "Address not found";
                case "Keine Antwort (Zeitüberschreitung)": return "No answer (timeout)";
                case "Kein Server unter dieser Adresse": return "No server at this address";
                case "Kein Server unter dieser Adresse erreichbar": return "No server reachable at this address";
                case "Unerwartete Antwort (alte Server-Version?)": return "Unexpected answer (old server version?)";
                case "Keine Antwort vom Server": return "No answer from server";
                case "Verbindung getrennt": return "Disconnected";
                case "Verbindung zum Server verloren": return "Lost connection to server";
            }
            return msg;
        }
    }
}
