using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Nyx
{
    public class NyxPeer
    {
        public int Id;
        public string Name;
        public TcpClient Tcp;
        public NetworkStream Stream;
        public volatile bool Alive = true;
        public bool Accepted;
        internal readonly BlockingCollection<byte[]> Outgoing = new BlockingCollection<byte[]>();
        internal long QueuedBytes;
    }

    public class NyxSession : IDisposable
    {
        public const int DefaultPort = 25565;
        public const int MaxClients = 8;
        const int ReadTimeoutMs = 30000;
        const int PingIntervalMs = 5000;
        const long MaxQueuedBytes = 256L * 1024 * 1024;

        public readonly bool IsHost;
        public string LocalName;
        public int LocalId;
        public int Port { get; private set; }
        public volatile bool Connected;
        public volatile string DisconnectReason;

        public readonly ConcurrentQueue<(NyxPeer peer, Packet packet)> Inbox = new ConcurrentQueue<(NyxPeer, Packet)>();
        public readonly Queue<(NyxPeer peer, Packet packet)> Backlog = new Queue<(NyxPeer, Packet)>();

        readonly Dictionary<int, NyxPeer> m_peers = new Dictionary<int, NyxPeer>();
        readonly object m_peersLock = new object();
        readonly HashSet<NyxPeer> m_pending = new HashSet<NyxPeer>();
        TcpListener m_listener;
        NyxPeer m_server;
        int m_nextId = 1;
        volatile bool m_disposed;
        Thread m_pingThread;

        public NyxSession(bool isHost, string localName)
        {
            IsHost = isHost;
            LocalName = string.IsNullOrWhiteSpace(localName) ? "Jogador" : localName.Trim();
        }

        public int PeerCount
        {
            get { lock (m_peersLock) return m_peers.Count; }
        }

        public List<NyxPeer> Peers
        {
            get { lock (m_peersLock) return new List<NyxPeer>(m_peers.Values); }
        }

        public int StartHost(int port, int attempts = 10)
        {
            Exception last = null;
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Any, port + i);
                    listener.Start();
                    m_listener = listener;
                    Port = port + i;
                    break;
                }
                catch (SocketException e)
                {
                    last = e;
                }
            }
            if (m_listener == null) throw last ?? new InvalidOperationException("Nenhuma porta livre.");
            LocalId = 0;
            Connected = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "Nyx-Accept" }.Start();
            StartPing();
            return Port;
        }

        string m_relayJoinName;

        public void StartClient(string address, int port)
        {
            Port = port;
            new Thread(() => ConnectLoop(address, port)) { IsBackground = true, Name = "Nyx-Connect" }.Start();
        }

        public void StartClientByName(string relayHost, int relayPort, string hostName)
        {
            Port = relayPort;
            m_relayJoinName = hostName;
            new Thread(() => ConnectLoop(relayHost, relayPort)) { IsBackground = true, Name = "Nyx-Connect" }.Start();
        }

        void StartPing()
        {
            m_pingThread = new Thread(() =>
            {
                var ping = PacketIO.Encode(new Packet { Type = PacketType.Ping });
                while (!m_disposed)
                {
                    Thread.Sleep(PingIntervalMs);
                    if (m_disposed) return;
                    if (IsHost)
                    {
                        List<NyxPeer> targets;
                        lock (m_peersLock)
                        {
                            targets = new List<NyxPeer>(m_peers.Values);
                            targets.AddRange(m_pending);
                        }
                        foreach (var peer in targets) Enqueue(peer, ping);
                    }
                    else if (m_server != null)
                    {
                        Enqueue(m_server, ping);
                    }
                }
            }) { IsBackground = true, Name = "Nyx-Ping" };
            m_pingThread.Start();
        }

        void ConnectLoop(string address, int port)
        {
            NyxPeer peer = null;
            try
            {
                TcpClient tcp;
                if (m_relayJoinName != null)
                {
                    tcp = RelayClient.JoinByName(address, port, m_relayJoinName);
                }
                else
                {
                    tcp = new TcpClient { NoDelay = true };
                    var task = tcp.ConnectAsync(address, port);
                    if (!task.Wait(8000))
                    {
                        try { tcp.Close(); } catch { }
                        throw new TimeoutException("o host não respondeu");
                    }
                    if (task.Exception != null) throw task.Exception.GetBaseException();
                }
                tcp.ReceiveTimeout = ReadTimeoutMs;
                peer = new NyxPeer { Id = 0, Name = "host", Tcp = tcp, Stream = tcp.GetStream(), Accepted = true };
                m_server = peer;
                StartWriter(peer);
                Send(peer, new Packet { Type = PacketType.Hello, Value = PacketIO.ProtocolVersion, Text = LocalName });
                StartPing();
                ReadLoop(peer);
            }
            catch (Exception e)
            {
                if (DisconnectReason == null) DisconnectReason = e.GetBaseException().Message;
            }
            if (peer != null) peer.Alive = false;
            Connected = false;
            if (!m_disposed)
            {
                Inbox.Enqueue((null, new Packet { Type = PacketType.Disconnect, Id = -1, Text = DisconnectReason ?? "conexão encerrada" }));
            }
        }

        void AcceptLoop()
        {
            while (!m_disposed)
            {
                try
                {
                    var tcp = m_listener.AcceptTcpClient();
                    AcceptExternal(tcp);
                }
                catch
                {
                    if (m_disposed) return;
                }
            }
        }

        public void AcceptExternal(TcpClient tcp)
        {
            if (m_disposed || !IsHost)
            {
                try { tcp.Close(); } catch { }
                return;
            }
            try
            {
                tcp.NoDelay = true;
                var peer = new NyxPeer { Tcp = tcp, Stream = tcp.GetStream(), Id = -1 };
                new Thread(() => HandshakeAndRead(peer)) { IsBackground = true, Name = "Nyx-Peer" }.Start();
            }
            catch
            {
                try { tcp.Close(); } catch { }
            }
        }

        void HandshakeAndRead(NyxPeer peer)
        {
            try
            {
                StartWriter(peer);
                peer.Tcp.ReceiveTimeout = 8000;
                if (!PacketIO.TryRead(peer.Stream, out var hello) || hello.Type != PacketType.Hello)
                {
                    return;
                }
                peer.Tcp.ReceiveTimeout = ReadTimeoutMs;
                if (hello.Value != PacketIO.ProtocolVersion)
                {
                    SendAndClose(peer, "versão do multiplayer diferente (host " + PacketIO.ProtocolVersion + ", você " + hello.Value + "). Atualize o jogo.");
                    return;
                }
                lock (m_peersLock)
                {
                    if (m_peers.Count >= MaxClients)
                    {
                        SendAndClose(peer, "o mundo está cheio.");
                        return;
                    }
                    peer.Id = m_nextId++;
                    m_pending.Add(peer);
                }
                peer.Name = string.IsNullOrWhiteSpace(hello.Text) ? "Jogador" + peer.Id : hello.Text.Trim();
                Inbox.Enqueue((peer, new Packet { Type = PacketType.JoinRequest, Id = peer.Id, Text = peer.Name }));
                ReadLoop(peer);
            }
            catch
            {
            }
            finally
            {
                RemovePeer(peer);
            }
        }

        void SendAndClose(NyxPeer peer, string reason)
        {
            Send(peer, new Packet { Type = PacketType.Disconnect, Text = reason });
            peer.Outgoing.CompleteAdding();
            Thread.Sleep(300);
        }

        public void AcceptPeer(NyxPeer peer, string worldId, string worldName, byte[] world, double day)
        {
            if (!peer.Alive) return;
            List<NyxPeer> others;
            lock (m_peersLock)
            {
                others = new List<NyxPeer>(m_peers.Values);
                m_pending.Remove(peer);
                m_peers[peer.Id] = peer;
                peer.Accepted = true;
            }
            Send(peer, new Packet { Type = PacketType.Welcome, Id = peer.Id, Text = worldId, Text2 = worldName, Total = world.Length, Day = day });
            for (int offset = 0; offset < world.Length; offset += PacketIO.ChunkSize)
            {
                int n = Math.Min(PacketIO.ChunkSize, world.Length - offset);
                var data = new byte[n];
                Buffer.BlockCopy(world, offset, data, 0, n);
                Send(peer, new Packet { Type = PacketType.WorldChunk, Data = data });
            }
            Send(peer, new Packet { Type = PacketType.WorldEnd });
            Send(peer, new Packet { Type = PacketType.PlayerJoin, Id = 0, Text = LocalName });
            foreach (var other in others)
            {
                Send(peer, new Packet { Type = PacketType.PlayerJoin, Id = other.Id, Text = other.Name });
                Send(other, new Packet { Type = PacketType.PlayerJoin, Id = peer.Id, Text = peer.Name });
            }
        }

        public void RejectPeer(NyxPeer peer, string reason)
        {
            SendAndClose(peer, reason);
            Kill(peer);
        }

        void ReadLoop(NyxPeer peer)
        {
            try
            {
                while (!m_disposed && peer.Alive && PacketIO.TryRead(peer.Stream, out var packet))
                {
                    if (packet.Type == PacketType.Ping) continue;
                    if (!IsHost && packet.Type == PacketType.Disconnect)
                    {
                        DisconnectReason = packet.Text;
                        break;
                    }
                    if (IsHost && (packet.Type == PacketType.Hello || packet.Type == PacketType.JoinRequest)) continue;
                    if (IsHost && !peer.Accepted) continue;
                    Inbox.Enqueue((peer, packet));
                }
            }
            catch
            {
            }
            peer.Alive = false;
        }

        void StartWriter(NyxPeer peer)
        {
            new Thread(() =>
            {
                try
                {
                    foreach (var bytes in peer.Outgoing.GetConsumingEnumerable())
                    {
                        peer.Stream.Write(bytes, 0, bytes.Length);
                        Interlocked.Add(ref peer.QueuedBytes, -bytes.Length);
                    }
                    peer.Stream.Flush();
                }
                catch
                {
                }
                Kill(peer);
            }) { IsBackground = true, Name = "Nyx-Writer" }.Start();
        }

        void Kill(NyxPeer peer)
        {
            peer.Alive = false;
            try { peer.Outgoing.CompleteAdding(); } catch { }
            try { peer.Tcp.Close(); } catch { }
        }

        void RemovePeer(NyxPeer peer)
        {
            Kill(peer);
            bool wasRegistered;
            lock (m_peersLock)
            {
                m_pending.Remove(peer);
                wasRegistered = peer.Id > 0 && m_peers.TryGetValue(peer.Id, out var current) && current == peer && m_peers.Remove(peer.Id);
            }
            if (wasRegistered && !m_disposed)
            {
                Inbox.Enqueue((peer, new Packet { Type = PacketType.PlayerLeave, Id = peer.Id }));
                Broadcast(new Packet { Type = PacketType.PlayerLeave, Id = peer.Id }, peer.Id);
            }
        }

        void Enqueue(NyxPeer peer, byte[] bytes)
        {
            if (peer == null || !peer.Alive) return;
            if (Interlocked.Add(ref peer.QueuedBytes, bytes.Length) > MaxQueuedBytes)
            {
                Kill(peer);
                return;
            }
            try
            {
                peer.Outgoing.Add(bytes);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Send(NyxPeer peer, Packet packet)
        {
            if (peer == null || !peer.Alive) return;
            Enqueue(peer, PacketIO.Encode(packet));
        }

        public void SendToServer(Packet packet)
        {
            Send(m_server, packet);
        }

        public void Broadcast(Packet packet, int exceptId = -1)
        {
            byte[] bytes = null;
            foreach (var peer in Peers)
            {
                if (peer.Id == exceptId || !peer.Accepted) continue;
                bytes ??= PacketIO.Encode(packet);
                Enqueue(peer, bytes);
            }
        }

        public void SendToAll(Packet packet)
        {
            if (IsHost) Broadcast(packet);
            else SendToServer(packet);
        }

        public void Kick(int id, string reason)
        {
            NyxPeer peer;
            lock (m_peersLock) m_peers.TryGetValue(id, out peer);
            if (peer == null) return;
            Send(peer, new Packet { Type = PacketType.Disconnect, Text = reason });
            try { peer.Outgoing.CompleteAdding(); } catch { }
        }

        public void Dispose()
        {
            Dispose(null);
        }

        public void Dispose(string reason)
        {
            if (m_disposed) return;
            var targets = Peers;
            if (IsHost && reason != null)
            {
                foreach (var peer in targets) Send(peer, new Packet { Type = PacketType.Disconnect, Text = reason });
                foreach (var peer in targets)
                {
                    try { peer.Outgoing.CompleteAdding(); } catch { }
                }
                var deadline = DateTime.UtcNow.AddMilliseconds(500);
                while (DateTime.UtcNow < deadline && targets.Exists(p => p.Alive && p.Outgoing.Count > 0)) Thread.Sleep(10);
            }
            m_disposed = true;
            try { m_listener?.Stop(); } catch { }
            lock (m_peersLock)
            {
                foreach (var peer in m_peers.Values) Kill(peer);
                m_peers.Clear();
            }
            if (m_server != null) Kill(m_server);
            Connected = false;
        }
    }
}
