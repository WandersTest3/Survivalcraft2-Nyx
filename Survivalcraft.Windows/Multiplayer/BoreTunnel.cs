using System;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Nyx
{
    public sealed class BoreTunnel : IDisposable
    {
        public const int ControlPort = 7835;
        const int MaxFrame = 256;
        const int ConnectTimeoutMs = 8000;
        const int ReplyTimeoutMs = 8000;
        const int HeartbeatTimeoutMs = 15000;

        readonly string m_host;
        readonly int m_controlPort;
        readonly byte[] m_key;
        readonly Action<TcpClient> m_onConnection;
        TcpClient m_control;
        volatile bool m_disposed;

        public int RemotePort { get; private set; }

        public event Action<string> Lost;

        public BoreTunnel(string host, string secret, Action<TcpClient> onConnection, int controlPort = ControlPort)
        {
            m_host = host;
            m_controlPort = controlPort;
            m_onConnection = onConnection;
            if (!string.IsNullOrEmpty(secret)) m_key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        }

        public int Open(int requestedPort = 0)
        {
            var tcp = Connect();
            try
            {
                var stream = tcp.GetStream();
                tcp.ReceiveTimeout = ReplyTimeoutMs;
                Handshake(stream);
                WriteFrame(stream, "{\"Hello\":" + requestedPort + "}");
                var (kind, value) = ReadMessage(stream);
                switch (kind)
                {
                    case "Hello":
                        RemotePort = int.Parse(value);
                        break;
                    case "Error":
                        throw new InvalidOperationException(value);
                    case "Challenge":
                        throw new InvalidOperationException("o servidor exige senha");
                    default:
                        throw new InvalidOperationException("resposta inesperada do servidor");
                }
                tcp.ReceiveTimeout = HeartbeatTimeoutMs;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
            m_control = tcp;
            new Thread(Listen) { IsBackground = true, Name = "Nyx-Tunnel" }.Start();
            return RemotePort;
        }

        TcpClient Connect()
        {
            var tcp = new TcpClient { NoDelay = true };
            var task = tcp.ConnectAsync(m_host, m_controlPort);
            if (!task.Wait(ConnectTimeoutMs))
            {
                try { tcp.Close(); } catch { }
                throw new TimeoutException("o servidor de túnel não respondeu");
            }
            if (task.Exception != null) throw task.Exception.GetBaseException();
            return tcp;
        }

        void Handshake(NetworkStream stream)
        {
            if (m_key == null) return;
            var (kind, value) = ReadMessage(stream);
            if (kind != "Challenge") throw new InvalidOperationException("o servidor não pediu senha");
            using var hmac = new HMACSHA256(m_key);
            var tag = hmac.ComputeHash(Convert.FromHexString(value.Replace("-", "")));
            WriteFrame(stream, "{\"Authenticate\":\"" + Convert.ToHexString(tag).ToLowerInvariant() + "\"}");
        }

        void Listen()
        {
            string reason = null;
            try
            {
                var stream = m_control.GetStream();
                while (!m_disposed)
                {
                    var (kind, value) = ReadMessage(stream);
                    if (kind == "Connection")
                    {
                        string id = value;
                        new Thread(() => Forward(id)) { IsBackground = true, Name = "Nyx-Tunnel-Conn" }.Start();
                    }
                    else if (kind == "Error")
                    {
                        reason = value;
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
                tcp = Connect();
                var stream = tcp.GetStream();
                tcp.ReceiveTimeout = ReplyTimeoutMs;
                Handshake(stream);
                WriteFrame(stream, "{\"Accept\":\"" + id + "\"}");
                tcp.ReceiveTimeout = 0;
                if (m_disposed) throw new ObjectDisposedException(nameof(BoreTunnel));
                m_onConnection(tcp);
            }
            catch
            {
                try { tcp?.Close(); } catch { }
            }
        }

        static void WriteFrame(NetworkStream stream, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            var buffer = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, buffer, 0, bytes.Length);
            stream.Write(buffer, 0, buffer.Length);
            stream.Flush();
        }

        static (string kind, string value) ReadMessage(NetworkStream stream)
        {
            var buffer = new byte[MaxFrame];
            int length = 0;
            var one = new byte[1];
            while (true)
            {
                int read = stream.Read(one, 0, 1);
                if (read <= 0) throw new System.IO.EndOfStreamException("conexão encerrada pelo servidor");
                if (one[0] == 0) break;
                if (length >= MaxFrame) throw new InvalidOperationException("mensagem grande demais");
                buffer[length++] = one[0];
            }
            using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(buffer, 0, length));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String) return (root.GetString(), null);
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    return (property.Name, property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText());
                }
            }
            throw new InvalidOperationException("mensagem inválida do servidor");
        }

        public void Dispose()
        {
            if (m_disposed) return;
            m_disposed = true;
            try { m_control?.Close(); } catch { }
        }
    }
}
