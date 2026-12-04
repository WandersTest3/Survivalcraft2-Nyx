using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Nyx
{
    public sealed class RelayClient : IDisposable
    {
        public const int DefaultPort = 25570;
        const int ConnectTimeoutMs = 8000;
        const int ReplyTimeoutMs = 12000;
        const int ControlTimeoutMs = 35000;
        static readonly Regex NameRegex = new Regex("^[A-Za-z0-9_]{3,16}$");

        readonly string m_host;
        readonly int m_port;
        readonly string m_name;
        readonly string m_hash;
        readonly Action<TcpClient> m_onConnection;
        TcpClient m_control;
        volatile bool m_disposed;

        public string AccountName { get; private set; }

        public event Action<string> Lost;

        public static bool IsValidName(string name) => name != null && NameRegex.IsMatch(name);

        public static string HashPassword(string name, string password)
        {
            var bytes = Encoding.UTF8.GetBytes("nyx:" + name.ToLowerInvariant() + ":" + password);
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        public RelayClient(string host, int port, string name, string password, Action<TcpClient> onConnection)
        {
            m_host = host;
            m_port = port;
            m_name = name;
            m_hash = HashPassword(name, password ?? "");
            m_onConnection = onConnection;
        }

        public static TcpClient Connect(string host, int port)
        {
            var tcp = new TcpClient { NoDelay = true };
            var task = tcp.ConnectAsync(host, port);
            if (!task.Wait(ConnectTimeoutMs))
            {
                try { tcp.Close(); } catch { }
                throw new TimeoutException("o servidor não respondeu");
            }
            if (task.Exception != null) throw task.Exception.GetBaseException();
            return tcp;
        }

        public static string ReadLine(NetworkStream stream)
        {
            var bytes = new MemoryStream();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0) throw new EndOfStreamException("conexão encerrada pelo servidor");
                if (b == '\n') break;
                if (bytes.Length > 300) throw new InvalidOperationException("resposta inválida do servidor");
                bytes.WriteByte((byte)b);
            }
            return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
        }

        public static void WriteLine(NetworkStream stream, string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        static void Expect(string line)
        {
            if (line == "OK" || line.StartsWith("OK ", StringComparison.Ordinal)) return;
            if (line.StartsWith("ERR ", StringComparison.Ordinal)) throw new InvalidOperationException(line.Substring(4));
            throw new InvalidOperationException("resposta inesperada do servidor");
        }

        public static TcpClient JoinByName(string host, int port, string name)
        {
            var tcp = Connect(host, port);
            try
            {
                var stream = tcp.GetStream();
                tcp.ReceiveTimeout = ReplyTimeoutMs;
                WriteLine(stream, "JOIN " + name);
                Expect(ReadLine(stream));
                return tcp;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
        }

        public void Open()
        {
            var tcp = Connect(m_host, m_port);
            try
            {
                var stream = tcp.GetStream();
                tcp.ReceiveTimeout = ReplyTimeoutMs;
                WriteLine(stream, "HOST " + m_name + " " + m_hash);
                string line = ReadLine(stream);
                Expect(line);
                AccountName = line.Length > 3 ? line.Substring(3) : m_name;
                tcp.ReceiveTimeout = ControlTimeoutMs;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
            m_control = tcp;
            new Thread(Listen) { IsBackground = true, Name = "Nyx-Relay" }.Start();
        }

        void Listen()
        {
            string reason = null;
            try
            {
                var stream = m_control.GetStream();
                while (!m_disposed)
                {
                    string line = ReadLine(stream);
                    if (line.StartsWith("CONN ", StringComparison.Ordinal))
                    {
                        string id = line.Substring(5);
                        new Thread(() => Forward(id)) { IsBackground = true, Name = "Nyx-Relay-Conn" }.Start();
                    }
                    else if (line.StartsWith("ERR ", StringComparison.Ordinal))
                    {
                        reason = line.Substring(4);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                reason = e.GetBaseException().Message;
            }
            if (!m_disposed)
            {
                try { m_control.Close(); } catch { }
                Lost?.Invoke(reason ?? "conexão encerrada");
            }
        }

        void Forward(string id)
        {
            TcpClient tcp = null;
            try
            {
                tcp = Connect(m_host, m_port);
                WriteLine(tcp.GetStream(), "ACCEPT " + id);
                tcp.ReceiveTimeout = 0;
                if (m_disposed) throw new ObjectDisposedException(nameof(RelayClient));
                m_onConnection(tcp);
            }
            catch
            {
                try { tcp?.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            if (m_disposed) return;
            m_disposed = true;
            try { m_control?.Close(); } catch { }
        }
    }
}
