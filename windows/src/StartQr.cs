using System;
using System.Collections.Generic;
using System.Text;

namespace LpsBasic
{
    /// <summary>
    /// QR codes of the start screen in coloured cards: LPS Send (the FTP server as ftp://user:password@address[:port]/
    /// for the Live Photo Show Send app) and Settings (the settings page in the browser). Wi-Fi cards (the standard
    /// WIFI:T:WPA;S:name;P:password;; text) are drawn by the editions that create the Wi-Fi network (Raspberry Pi).
    /// Same texts as linux/lpsbasic/startqr.py.
    /// </summary>
    public static class StartQr
    {
        public const string Wifi = "wifi", Send = "send", Settings = "settings";

        public static string Title(string kind)
        {
            return kind == Wifi ? "Wi-Fi" : kind == Send ? "LPS Send" : "Settings";
        }

        /// <summary>Wi-Fi QR text as phone cameras read it; \ ; , : and " are escaped with a backslash.</summary>
        public static string WifiText(string ssid, string password)
        {
            if (password.Length > 0) return "WIFI:T:WPA;S:" + Escape(ssid) + ";P:" + Escape(password) + ";;";
            return "WIFI:T:nopass;S:" + Escape(ssid) + ";;";
        }

        private static string Escape(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if ("\\;,:\"".IndexOf(c) >= 0) sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>ftp://user:password@host[:port]/ with user and password percent-encoded (RFC 3986).</summary>
        public static string FtpText(string host, int port, string user, string password)
        {
            string auth = Uri.EscapeDataString(user);
            if (password.Length > 0) auth += ":" + Uri.EscapeDataString(password);
            return "ftp://" + auth + "@" + host + (port == 21 ? "" : ":" + port) + "/";
        }

        public sealed class Entry
        {
            public bool[,] Modules;
            public string Caption;
        }

        public sealed class Card
        {
            public string Kind;
            public string Title;
            public List<Entry> Entries = new List<Entry>();
        }

        /// <summary>The card with the entries (text, caption) that fit in a QR code, or null when none fits.</summary>
        public static Card Make(string kind, IList<KeyValuePair<string, string>> entries)
        {
            Card c = new Card { Kind = kind, Title = Title(kind) };
            foreach (KeyValuePair<string, string> e in entries)
            {
                try { c.Entries.Add(new Entry { Modules = QrCode.Encode(e.Key), Caption = e.Value }); }
                catch (ArgumentException) { }       // too long for a start screen QR code
            }
            return c.Entries.Count > 0 ? c : null;
        }
    }
}
