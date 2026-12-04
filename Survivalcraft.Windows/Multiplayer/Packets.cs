using System;
using System.IO;
using System.Text;

namespace Nyx
{
    public enum PacketType : byte
    {
        Hello = 1,
        Welcome = 2,
        PlayerState = 3,
        BlockChange = 4,
        PlayerJoin = 5,
        PlayerLeave = 6,
        Disconnect = 7,
        WorldChunk = 8,
        WorldEnd = 9,
        PlayerInfo = 10,
        TimeSync = 11,
        Chat = 12,
        Ping = 13,
        JoinRequest = 100
    }

    public struct Packet
    {
        public PacketType Type;
        public int Id;
        public string Text;
        public string Text2;
        public int Value;
        public float X, Y, Z, Yaw, Pitch;
        public byte Flags;
        public int Cx, Cy, Cz;
        public double Day;
        public long Total;
        public byte[] Data;
    }

    public static class PacketIO
    {
        public const int ProtocolVersion = 2;
        public const int MaxPacketSize = 1 << 20;
        public const int ChunkSize = 32 * 1024;

        public static byte[] Encode(Packet p)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(0);
                w.Write((byte)p.Type);
                switch (p.Type)
                {
                    case PacketType.Hello:
                        w.Write(p.Value);
                        w.Write(p.Text ?? string.Empty);
                        break;
                    case PacketType.Welcome:
                        w.Write(p.Id);
                        w.Write(p.Text ?? string.Empty);
                        w.Write(p.Text2 ?? string.Empty);
                        w.Write(p.Total);
                        w.Write(p.Day);
                        break;
                    case PacketType.PlayerState:
                        w.Write(p.Id);
                        w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
                        w.Write(p.Yaw); w.Write(p.Pitch);
                        w.Write(p.Flags);
                        break;
                    case PacketType.BlockChange:
                        w.Write(p.Cx); w.Write(p.Cy); w.Write(p.Cz); w.Write(p.Value);
                        break;
                    case PacketType.PlayerJoin:
                        w.Write(p.Id);
                        w.Write(p.Text ?? string.Empty);
                        break;
                    case PacketType.PlayerLeave:
                        w.Write(p.Id);
                        break;
                    case PacketType.Disconnect:
                        w.Write(p.Text ?? string.Empty);
                        break;
                    case PacketType.WorldChunk:
                        var data = p.Data ?? Array.Empty<byte>();
                        w.Write(data.Length);
                        w.Write(data);
                        break;
                    case PacketType.WorldEnd:
                    case PacketType.Ping:
                        break;
                    case PacketType.PlayerInfo:
                        w.Write(p.Id);
                        w.Write(p.Text ?? string.Empty);
                        w.Write(p.Text2 ?? string.Empty);
                        w.Write(p.Value);
                        break;
                    case PacketType.TimeSync:
                        w.Write(p.Day);
                        break;
                    case PacketType.Chat:
                        w.Write(p.Id);
                        w.Write(p.Text ?? string.Empty);
                        break;
                    default:
                        throw new InvalidOperationException("Tipo de pacote não serializável: " + p.Type);
                }
            }
            var bytes = ms.ToArray();
            int length = bytes.Length - 4;
            if (length > MaxPacketSize) throw new InvalidOperationException("Pacote grande demais.");
            BitConverter.TryWriteBytes(new Span<byte>(bytes, 0, 4), length);
            return bytes;
        }

        [ThreadStatic] public static string LastEnd;
        [ThreadStatic] public static int LastLength;

        public static bool TryRead(Stream stream, out Packet p)
        {
            p = default;
            LastEnd = null;
            var header = new byte[4];
            if (!ReadExact(stream, header, 4))
            {
                LastEnd = "o outro lado fechou a conexão";
                return false;
            }
            int len = BitConverter.ToInt32(header, 0);
            LastLength = len + 4;
            if (len < 1 || len > MaxPacketSize)
            {
                LastEnd = "tamanho de pacote inválido (" + len + ")";
                return false;
            }
            var body = new byte[len];
            if (!ReadExact(stream, body, len))
            {
                LastEnd = "conexão fechada no meio de um pacote";
                return false;
            }
            try
            {
                if (Decode(body, out p)) return true;
                LastEnd = "pacote inválido (tipo " + body[0] + ", " + len + " bytes)";
                return false;
            }
            catch (EndOfStreamException)
            {
                LastEnd = "pacote truncado (tipo " + body[0] + ")";
                return false;
            }
        }

        public static bool Decode(byte[] body, out Packet p)
        {
            p = default;
            using var ms = new MemoryStream(body);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            p.Type = (PacketType)r.ReadByte();
            switch (p.Type)
            {
                case PacketType.Hello:
                    p.Value = r.ReadInt32();
                    p.Text = r.ReadString();
                    break;
                case PacketType.Welcome:
                    p.Id = r.ReadInt32();
                    p.Text = r.ReadString();
                    p.Text2 = r.ReadString();
                    p.Total = r.ReadInt64();
                    p.Day = r.ReadDouble();
                    break;
                case PacketType.PlayerState:
                    p.Id = r.ReadInt32();
                    p.X = r.ReadSingle(); p.Y = r.ReadSingle(); p.Z = r.ReadSingle();
                    p.Yaw = r.ReadSingle(); p.Pitch = r.ReadSingle();
                    p.Flags = r.ReadByte();
                    break;
                case PacketType.BlockChange:
                    p.Cx = r.ReadInt32(); p.Cy = r.ReadInt32(); p.Cz = r.ReadInt32(); p.Value = r.ReadInt32();
                    break;
                case PacketType.PlayerJoin:
                    p.Id = r.ReadInt32();
                    p.Text = r.ReadString();
                    break;
                case PacketType.PlayerLeave:
                    p.Id = r.ReadInt32();
                    break;
                case PacketType.Disconnect:
                    p.Text = r.ReadString();
                    break;
                case PacketType.WorldChunk:
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxPacketSize) return false;
                    p.Data = r.ReadBytes(n);
                    if (p.Data.Length != n) return false;
                    break;
                case PacketType.WorldEnd:
                case PacketType.Ping:
                    break;
                case PacketType.PlayerInfo:
                    p.Id = r.ReadInt32();
                    p.Text = r.ReadString();
                    p.Text2 = r.ReadString();
                    p.Value = r.ReadInt32();
                    break;
                case PacketType.TimeSync:
                    p.Day = r.ReadDouble();
                    break;
                case PacketType.Chat:
                    p.Id = r.ReadInt32();
                    p.Text = r.ReadString();
                    break;
                default:
                    return false;
            }
            return true;
        }

        static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }
    }
}
