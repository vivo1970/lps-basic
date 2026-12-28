using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LpsBasic
{
    /// <summary>An FTP answer that is not the expected one (the text is the server's own).</summary>
    public sealed class FtpReplyException : Exception
    {
        public readonly int Code;
        public FtpReplyException(int code, string text) : base(text) { Code = code; }
    }

    /// <summary>
    /// Minimal FTP client (plain FTP, passive mode, binary): enough to list a folder and download photos from another
    /// FTP server such as a NAS. Data connections go to the address of the control connection (as most clients do),
    /// so a server behind NAT that announces a wrong address still works.
    /// </summary>
    public sealed class FtpClient : IDisposable
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private TcpClient control;
        private NetworkStream stream;
        private StreamReader reader;
        private IPAddress remote;
        private int timeoutMs;

        public bool Mlsd { get; private set; }

        public void Connect(string host, int port, int timeoutMs)
        {
            this.timeoutMs = timeoutMs;
            control = OpenTcp(host, port, timeoutMs);
            remote = ((IPEndPoint)control.Client.RemoteEndPoint).Address;
            stream = control.GetStream();
            reader = new StreamReader(stream, Utf8, false);
            Expect(ReadReply(), 2);
        }

        private static TcpClient OpenTcp(string host, int port, int timeoutMs)
        {
            TcpClient c = new TcpClient();
            try
            {
                IAsyncResult ar = c.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("no answer");
                c.EndConnect(ar);
                c.ReceiveTimeout = timeoutMs;
                c.SendTimeout = timeoutMs;
                return c;
            }
            catch (Exception)
            {
                c.Close();
                throw;
            }
        }

        /// <summary>Returns false when the server refuses the user or the password.</summary>
        public bool Login(string user, string password, out string answer)
        {
            KeyValuePair<int, string> r = Command("USER " + user);
            if (r.Key == 331 || r.Key == 332) r = Command("PASS " + password);
            answer = r.Value;
            if (r.Key == 230 || r.Key == 202) { AfterLogin(); return true; }
            if (r.Key / 100 == 5) return false;
            throw new FtpReplyException(r.Key, r.Value);
        }

        private void AfterLogin()
        {
            Command("OPTS UTF8 ON");
            KeyValuePair<int, string> f = Command("FEAT");
            Mlsd = f.Key == 211 && f.Value.ToUpperInvariant().Contains("MLST");
            Expect(Command("TYPE I"), 2);
        }

        public void DisableMlsd() { Mlsd = false; }   // tests: as with a server without MLSD

        public bool ChangeFolder(string path)
        {
            KeyValuePair<int, string> r = Command("CWD " + path);
            if (r.Key / 100 == 2) return true;
            if (r.Key / 100 == 5) return false;
            throw new FtpReplyException(r.Key, r.Value);
        }

        /// <summary>Lines of a LIST or MLSD answer ("LIST", "MLSD /path").</summary>
        public List<string> ListLines(string command)
        {
            byte[] data = Transfer(command, 16 * 1024 * 1024);
            List<string> lines = new List<string>();
            foreach (string l in Utf8.GetString(data).Split('\n'))
            {
                string s = l.TrimEnd('\r');
                if (s.Length > 0) lines.Add(s);
            }
            return lines;
        }

        public byte[] Download(string path, long maxBytes)
        {
            return Transfer("RETR " + path, maxBytes);
        }

        private byte[] Transfer(string command, long maxBytes)
        {
            TcpClient data = OpenPassive();
            try
            {
                KeyValuePair<int, string> r = Command(command);
                if (r.Key != 150 && r.Key != 125) throw new FtpReplyException(r.Key, r.Value);
                MemoryStream ms = new MemoryStream();
                using (NetworkStream ds = data.GetStream())
                {
                    byte[] buf = new byte[256 * 1024];
                    int n;
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > maxBytes) throw new IOException("file larger than " + (maxBytes / (1024 * 1024)) + " MB");
                    }
                }
                data.Close();
                Expect(ReadReply(), 2);
                return ms.ToArray();
            }
            finally { data.Close(); }
        }

        private TcpClient OpenPassive()
        {
            KeyValuePair<int, string> r = Command("PASV");
            int port = -1;
            if (r.Key == 227)
            {
                Match m = Regex.Match(r.Value, @"(\d+),(\d+),(\d+),(\d+),(\d+),(\d+)");
                if (m.Success) port = int.Parse(m.Groups[5].Value) * 256 + int.Parse(m.Groups[6].Value);
            }
            else
            {
                r = Command("EPSV");
                Match m = Regex.Match(r.Value, @"\|\|\|(\d+)\|");
                if (r.Key == 229 && m.Success) port = int.Parse(m.Groups[1].Value);
            }
            if (port <= 0 || port > 65535) throw new FtpReplyException(r.Key, "passive mode refused: " + r.Value);
            return OpenTcp(remote.ToString(), port, timeoutMs);
        }

        public KeyValuePair<int, string> Command(string line)
        {
            byte[] b = Utf8.GetBytes(line + "\r\n");
            stream.Write(b, 0, b.Length);
            return ReadReply();
        }

        private KeyValuePair<int, string> ReadReply()
        {
            string first = reader.ReadLine();
            if (first == null) throw new IOException("the server closed the connection");
            int code;
            if (first.Length < 3 || !int.TryParse(first.Substring(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out code))
                throw new IOException("not an FTP server (answer: " + first + ")");
            StringBuilder text = new StringBuilder(first);
            if (first.Length > 3 && first[3] == '-')
            {
                string end = first.Substring(0, 3) + " ";
                while (true)
                {
                    string l = reader.ReadLine();
                    if (l == null) throw new IOException("the server closed the connection");
                    text.Append('\n').Append(l);
                    if (l.StartsWith(end)) break;
                }
            }
            return new KeyValuePair<int, string>(code, text.ToString());
        }

        private static void Expect(KeyValuePair<int, string> r, int cls)
        {
            if (r.Key / 100 != cls) throw new FtpReplyException(r.Key, r.Value);
        }

        /// <summary>Closes the connection; also wakes a thread that waits for the server.</summary>
        public void Dispose()
        {
            TcpClient c = control;
            control = null;
            if (c == null) return;
            try
            {
                if (c.Connected)
                {
                    byte[] b = Encoding.ASCII.GetBytes("QUIT\r\n");
                    c.GetStream().Write(b, 0, b.Length);
                }
            }
            catch (Exception) { }
            try { c.Close(); } catch (Exception) { }
        }
    }
}
