using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Xml.Linq;
using Nyx;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }
bool Wait(Func<bool> f, int ms = 5000) { var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(5); } return false; }

var collected = new Dictionary<NyxSession, List<(NyxPeer peer, Packet packet)>>();
List<(NyxPeer peer, Packet packet)> Bag(NyxSession s) { if (!collected.TryGetValue(s, out var l)) collected[s] = l = new(); while (s.Inbox.TryDequeue(out var i)) l.Add(i); return l; }
(NyxPeer peer, Packet packet) Next(NyxSession s, PacketType t, int ms = 5000)
{
    (NyxPeer, Packet) r = default;
    Wait(() => { var l = Bag(s); int i = l.FindIndex(x => x.packet.Type == t); if (i < 0) return false; r = l[i]; l.RemoveAt(i); return true; }, ms);
    return r;
}

const int Port = 25611;
var world = new byte[300_000];
new Random(7).NextBytes(world);
string worldHash = Convert.ToHexString(SHA256.HashData(world));

var host = new NyxSession(true, "Host");
int port = host.StartHost(Port);
Check(port == Port, "host abre a porta pedida");

var blocker = new NyxSession(true, "Outro");
int port2 = blocker.StartHost(Port);
Check(port2 == Port + 1, "segunda sessão usa a próxima porta livre");
blocker.Dispose();

var a = new NyxSession(false, "Ana");
a.StartClient("127.0.0.1", port);
var reqA = Next(host, PacketType.JoinRequest);
Check(reqA.packet.Type == PacketType.JoinRequest && reqA.packet.Text == "Ana", "host recebe pedido de entrada com o nome");

host.AcceptPeer(reqA.peer, "mundo-1", "Meu Mundo", world, 12.25);
host.Broadcast(new Packet { Type = PacketType.BlockChange, Cx = 1, Cy = 2, Cz = 3, Value = 9 });

var order = new List<PacketType>();
var received = new MemoryStream();
Packet welcome = default;
Wait(() =>
{
    while (a.Inbox.TryDequeue(out var i))
    {
        order.Add(i.packet.Type);
        if (i.packet.Type == PacketType.Welcome) welcome = i.packet;
        if (i.packet.Type == PacketType.WorldChunk) received.Write(i.packet.Data);
    }
    return order.Contains(PacketType.BlockChange) && order.Contains(PacketType.PlayerJoin);
});
Check(welcome.Type == PacketType.Welcome && welcome.Id > 0 && welcome.Text == "mundo-1" && welcome.Text2 == "Meu Mundo" && welcome.Total == world.Length && welcome.Day == 12.25, "Welcome traz id, mundo, tamanho e hora");
Check(Convert.ToHexString(SHA256.HashData(received.ToArray())) == worldHash, "mundo chega íntegro (SHA-256 igual)");
int iEnd = order.IndexOf(PacketType.WorldEnd), iBlock = order.IndexOf(PacketType.BlockChange), iFirst = order.IndexOf(PacketType.Welcome);
Check(iFirst == 0 && iEnd > 0 && iBlock > iEnd, "ordem: Welcome, mundo, WorldEnd, depois alterações");
a.LocalId = welcome.Id; a.Connected = true;

var b = new NyxSession(false, "Beto");
b.StartClient("127.0.0.1", port);
var reqB = Next(host, PacketType.JoinRequest);
host.AcceptPeer(reqB.peer, "mundo-1", "Meu Mundo", world, 1);
var wB = Next(b, PacketType.Welcome);
Check(wB.packet.Id > 0 && wB.packet.Id != welcome.Id, "ids distintos para cada cliente");
b.LocalId = wB.packet.Id; b.Connected = true;
var joinOnA = Next(a, PacketType.PlayerJoin);
Wait(() => Bag(a).Exists(x => x.packet.Type == PacketType.PlayerJoin && x.packet.Id == wB.packet.Id) || joinOnA.packet.Id == wB.packet.Id);
Check(joinOnA.packet.Id == wB.packet.Id || Bag(a).Exists(x => x.packet.Type == PacketType.PlayerJoin && x.packet.Id == wB.packet.Id), "cliente antigo é avisado da entrada do novo");

a.SendToServer(new Packet { Type = PacketType.BlockChange, Cx = 10, Cy = 64, Cz = -5, Value = 77 });
var hostGot = Next(host, PacketType.BlockChange);
Check(hostGot.packet.Cx == 10 && hostGot.packet.Value == 77 && hostGot.peer.Id == welcome.Id, "host recebe BlockChange identificando o remetente");
host.Broadcast(hostGot.packet, hostGot.peer.Id);
var bGot = Next(b, PacketType.BlockChange);
Check(bGot.packet.Value == 77 && bGot.packet.Cz == -5, "host retransmite ao outro cliente");

b.SendToServer(new Packet { Type = PacketType.PlayerState, Id = 999, X = 1.5f, Y = 2.5f, Z = 3.5f, Yaw = 0.7f, Pitch = -0.2f, Flags = 3 });
var ps = Next(host, PacketType.PlayerState);
Check(ps.packet.X == 1.5f && ps.packet.Yaw == 0.7f && ps.packet.Pitch == -0.2f && ps.packet.Flags == 3 && ps.peer.Id == wB.packet.Id, "PlayerState chega íntegro");

b.SendToServer(new Packet { Type = PacketType.Chat, Id = wB.packet.Id, Text = "olá, mundo ção" });
var chat = Next(host, PacketType.Chat);
Check(chat.packet.Text == "olá, mundo ção", "chat preserva acentos");

b.SendToServer(new Packet { Type = PacketType.PlayerInfo, Text = "Beto", Text2 = "$Female2", Value = 1 });
var info = Next(host, PacketType.PlayerInfo);
Check(info.packet.Text2 == "$Female2" && info.packet.Value == 1, "PlayerInfo chega íntegro");

using (var raw = new TcpClient("127.0.0.1", port))
{
    var s = raw.GetStream();
    var hello = PacketIO.Encode(new Packet { Type = PacketType.Hello, Value = 1, Text = "Velho" });
    s.Write(hello);
    raw.ReceiveTimeout = 5000;
    bool ok = PacketIO.TryRead(s, out var rej);
    Check(ok && rej.Type == PacketType.Disconnect && rej.Text.Contains("versão"), "versão de protocolo diferente é recusada com motivo");
}

var c = new NyxSession(false, "Caio");
c.StartClient("127.0.0.1", port);
var reqC = Next(host, PacketType.JoinRequest);
host.RejectPeer(reqC.peer, "teste de recusa");
var discC = Next(c, PacketType.Disconnect);
Check(discC.packet.Text == "teste de recusa", "recusa chega ao cliente com o motivo");
c.Dispose();

b.Dispose();
var leave = Next(host, PacketType.PlayerLeave);
Check(leave.packet.Id == wB.packet.Id, "host detecta saída do cliente");
var leaveOnA = Next(a, PacketType.PlayerLeave);
Check(leaveOnA.packet.Id == wB.packet.Id, "outro cliente é avisado da saída");

var nobody = new NyxSession(false, "Ninguém");
nobody.StartClient("127.0.0.1", Port + 50);
var fail = Next(nobody, PacketType.Disconnect);
Check(fail.packet.Type == PacketType.Disconnect && fail.packet.Id == -1, "falha de conexão vira evento Disconnect local");
nobody.Dispose();

host.Dispose("O host fechou o mundo.");
var closed = Next(a, PacketType.Disconnect);
Check(closed.packet.Text == "O host fechou o mundo.", "cliente recebe o motivo quando o host fecha");
a.Dispose();

Check(NyxWorld.TryParseAddress("192.168.0.10:25566", 25565, out var h1, out var p1) && h1 == "192.168.0.10" && p1 == 25566, "endereço com porta");
Check(NyxWorld.TryParseAddress(" 10.0.0.2 ", 25565, out var h2, out var p2) && h2 == "10.0.0.2" && p2 == 25565, "endereço sem porta usa a padrão");
Check(!NyxWorld.TryParseAddress("192.168.0.10:abc", 25565, out _, out _), "porta inválida é recusada");
Check(!NyxWorld.TryParseAddress("", 25565, out _, out _), "endereço vazio é recusado");
Check(!NyxWorld.TryParseAddress("192.0.2.2:25565192.0.2.2:25565", 25565, out _, out _), "endereço colado duas vezes é recusado");
Check(NyxWorld.TryParseAddress("[fe80::1]:25570", 25565, out var h3, out var p3) && h3 == "fe80::1" && p3 == 25570, "IPv6 entre colchetes");
Check(NyxWorld.TryParseAddress("fe80::1", 25565, out var h4, out var p4) && h4 == "fe80::1" && p4 == 25565, "IPv6 sem porta");

XElement Project(int nextId, params XElement[] entities) => new XElement("Project",
    new XElement("Subsystems",
        new XElement("Values", new XAttribute("Name", "GameInfo")),
        new XElement("Values", new XAttribute("Name", "Players"),
            new XElement("Value", new XAttribute("Name", "NextPlayerIndex"), new XAttribute("Type", "int"), new XAttribute("Value", "2")),
            new XElement("Values", new XAttribute("Name", "Players"),
                new XElement("Values", new XAttribute("Name", "1"), new XElement("Value", new XAttribute("Name", "Name"), new XAttribute("Type", "string"), new XAttribute("Value", "Dono")))))),
    new XElement("Entities", new XAttribute("NextID", nextId), entities));
XElement PlayerEntity(int id, string tag) => new XElement("Entity", new XAttribute("Id", id), new XAttribute("Name", "MalePlayer"), new XAttribute("Tag", tag),
    new XElement("Values", new XAttribute("Name", "Player"), new XElement("Value", new XAttribute("Name", "PlayerIndex"), new XAttribute("Type", "int"), new XAttribute("Value", "1"))));
XElement Creature(int id) => new XElement("Entity", new XAttribute("Id", id), new XAttribute("Name", "Wolf"));

var hostProject = Project(50, PlayerEntity(5, "host"), Creature(6), Creature(40));
var fresh = NyxWorld.MergeForClient(hostProject, null);
Check(NyxWorld.PlayerEntities(fresh).Count == 0, "primeira entrada: personagem do host removido");
Check(!NyxWorld.FindNamedValues(NyxWorld.FindPlayersSubsystem(fresh), "Players").Elements().Any(), "primeira entrada: lista de jogadores vazia (cria personagem)");
Check(fresh.Element("Entities").Elements("Entity").Count() == 2, "primeira entrada: criaturas preservadas");
Check(NyxWorld.PlayerEntities(hostProject).Count == 1, "projeto do host não é alterado");

var previous = Project(10, PlayerEntity(3, "cliente"));
NyxWorld.FindNamedValues(NyxWorld.FindPlayersSubsystem(previous), "Players").Element("Values").Element("Value").SetAttributeValue("Value", "Ana");
var merged = NyxWorld.MergeForClient(hostProject, previous);
var mergedPlayers = NyxWorld.PlayerEntities(merged);
Check(mergedPlayers.Count == 1 && (string)mergedPlayers[0].Attribute("Tag") == "cliente", "reentrada: personagem do cliente volta");
Check((int)mergedPlayers[0].Attribute("Id") == 50 && (int)merged.Element("Entities").Attribute("NextID") == 51, "reentrada: id novo sem colisão");
var names = NyxWorld.FindNamedValues(NyxWorld.FindPlayersSubsystem(merged), "Players").Descendants("Value").Select(v => (string)v.Attribute("Value")).ToList();
Check(names.Contains("Ana") && !names.Contains("Dono"), "reentrada: dados do jogador são os do cliente");

Console.WriteLine(fails == 0 ? "TODOS OS TESTES PASSARAM" : "FALHAS: " + fails);
Environment.Exit(fails == 0 ? 0 : 1);
