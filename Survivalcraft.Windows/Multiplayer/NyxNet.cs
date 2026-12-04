using System.Globalization;
using System.IO.Compression;
using ZipArchive = System.IO.Compression.ZipArchive;
using ZipArchiveEntry = System.IO.Compression.ZipArchiveEntry;
using ZipArchiveMode = System.IO.Compression.ZipArchiveMode;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Xml.Linq;
using Engine;
using Game;
using XmlUtilities;

namespace Nyx
{
    public static class NyxNet
    {
        public const string WorldIdFile = "NyxWorldId.txt";

        public static NyxSession Session { get; private set; }
        public static string ClientWorldDirectory { get; private set; }
        public static string HostWorldName { get; private set; }

        static RelayClient m_tunnel;
        static int m_tunnelGeneration;

        public static string PublicAddress { get; private set; }
        public static string TunnelError { get; private set; }
        public static bool TunnelConnecting { get; private set; }

        public static bool IsHosting => Session != null && Session.IsHost;
        public static bool IsClient => Session != null && !Session.IsHost;

        public static string ClientWorldsRoot => Storage.CombinePaths(ModsManager.DocPath, "NyxWorlds");

        static readonly string m_debugPath = Environment.GetEnvironmentVariable("NYX_DEBUG");

        public static bool DebugEnabled => !string.IsNullOrEmpty(m_debugPath);

        public static void Debug(string text)
        {
            NyxLog.Add(text);
            if (string.IsNullOrEmpty(m_debugPath)) return;
            try
            {
                File.AppendAllText(m_debugPath, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + text + "\n");
            }
            catch
            {
            }
        }

        public static string T(string key) => LanguageControl.Get("Nyx", key);

        public static string T(string key, params object[] args) => string.Format(LanguageControl.Get("Nyx", key), args);

        public static string LocalPlayerName()
        {
            var players = GameManager.Project?.FindSubsystem<SubsystemPlayers>(false);
            if (players != null && players.PlayersData.Count > 0) return players.PlayersData[0].Name;
            return string.IsNullOrWhiteSpace(NyxConfig.Current.Name) ? "Jogador" : NyxConfig.Current.Name;
        }

        public static int StartHost()
        {
            if (Session != null) return Session.Port;
            if (GameManager.Project == null) throw new InvalidOperationException("Nenhum mundo aberto.");
            var session = new NyxSession(true, LocalPlayerName());
            session.StartHost(NyxConfig.Current.Port);
            Session = session;
            ClientWorldDirectory = null;
            NyxLog.Add("host aberto na porta " + session.Port + " endereços=" + string.Join(",", LocalAddresses()) + " vpn=" + (VpnAddress() ?? "-"));
            StartTunnel();
            return session.Port;
        }

        public static bool AccountConfigured
        {
            get
            {
                var cfg = NyxConfig.Current;
                return RelayClient.IsValidName(cfg.AccountName) && !string.IsNullOrEmpty(cfg.AccountPassword) && ServerParsed(out _, out _);
            }
        }

        static bool ServerParsed(out string host, out int port)
        {
            host = null;
            port = 0;
            return NyxWorld.TryParseAddress(NyxConfig.Current.ServerAddress, RelayClient.DefaultPort, out host, out port);
        }

        public static string ShareCode()
        {
            if (PublicAddress == null || !ServerParsed(out string host, out int port)) return null;
            return PublicAddress + "@" + host + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        public static void StartTunnel()
        {
            var cfg = NyxConfig.Current;
            var session = Session;
            if (!cfg.UseRelay || session == null || !session.IsHost || TunnelConnecting || !AccountConfigured) return;
            ServerParsed(out string relay, out int relayPort);
            string name = cfg.AccountName;
            string password = cfg.AccountPassword;
            int generation = ++m_tunnelGeneration;
            TunnelConnecting = true;
            TunnelError = null;
            new Thread(() =>
            {
                string error = null;
                for (int attempt = 0; attempt < 4 && generation == m_tunnelGeneration && Session == session; attempt++)
                {
                    RelayClient tunnel = null;
                    try
                    {
                        tunnel = new RelayClient(relay, relayPort, name, password, tcp => session.AcceptExternal(tcp));
                        tunnel.Open();
                        if (generation != m_tunnelGeneration || Session != session)
                        {
                            tunnel.Dispose();
                            return;
                        }
                        m_tunnel = tunnel;
                        PublicAddress = tunnel.AccountName;
                        TunnelError = null;
                        TunnelConnecting = false;
                        Debug("relay online " + PublicAddress);
                        tunnel.Lost += reason =>
                        {
                            if (generation != m_tunnelGeneration) return;
                            Debug("relay perdido: " + reason);
                            PublicAddress = null;
                            m_tunnel = null;
                            TunnelConnecting = false;
                            Thread.Sleep(2000);
                            StartTunnel();
                        };
                        return;
                    }
                    catch (Exception e)
                    {
                        tunnel?.Dispose();
                        error = e.GetBaseException().Message;
                        Debug("relay falhou: " + error);
                        if (e is InvalidOperationException) break;
                        Thread.Sleep(2000);
                    }
                }
                if (generation == m_tunnelGeneration)
                {
                    TunnelError = error ?? "falha desconhecida";
                    TunnelConnecting = false;
                }
            }) { IsBackground = true, Name = "Nyx-RelayOpen" }.Start();
        }

        public static void ShowAccountSetup(ContainerWidget parent, Action done)
        {
            var cfg = NyxConfig.Current;
            DialogsManager.ShowDialog(parent, new TextBoxDialog(T("AskServer"), cfg.ServerAddress, 64, server =>
            {
                if (server == null) return;
                if (!NyxWorld.TryParseAddress(server, RelayClient.DefaultPort, out _, out _))
                {
                    DialogsManager.ShowDialog(parent, new MessageDialog(T("JoinFailed"), T("InvalidAddress"), LanguageControl.Ok, null, null));
                    return;
                }
                DialogsManager.ShowDialog(parent, new TextBoxDialog(T("AskName"), cfg.AccountName, 16, name =>
                {
                    if (name == null) return;
                    name = name.Trim();
                    if (!RelayClient.IsValidName(name))
                    {
                        DialogsManager.ShowDialog(parent, new MessageDialog(T("JoinFailed"), T("InvalidName"), LanguageControl.Ok, null, null));
                        return;
                    }
                    DialogsManager.ShowDialog(parent, new TextBoxDialog(T("AskPassword"), "", 32, password =>
                    {
                        if (string.IsNullOrEmpty(password)) return;
                        cfg.ServerAddress = server.Trim();
                        cfg.AccountName = name;
                        cfg.AccountPassword = password;
                        cfg.Save();
                        StopTunnel();
                        done?.Invoke();
                    }));
                }));
            }));
        }

        static void StopTunnel()
        {
            m_tunnelGeneration++;
            var tunnel = m_tunnel;
            m_tunnel = null;
            PublicAddress = null;
            TunnelError = null;
            TunnelConnecting = false;
            tunnel?.Dispose();
        }

        public static void Stop(string reason = null)
        {
            var session = Session;
            if (session != null)
            {
                var frames = new System.Diagnostics.StackTrace(1, false).ToString().Split('\n');
                NyxLog.Add("NyxNet.Stop motivo=" + (reason ?? "(nenhum)") + " chamado de: " + string.Join(" <- ", frames.Take(4).Select(f => f.Trim())));
            }
            Session = null;
            ClientWorldDirectory = null;
            StopTunnel();
            session?.Dispose(reason);
        }

        public static void AttachClient(NyxSession session, string worldDirectory, string worldName)
        {
            if (Session != null && Session != session) Session.Dispose();
            Session = session;
            ClientWorldDirectory = worldDirectory;
            HostWorldName = worldName;
            NyxLog.Add("cliente anexado ao mundo " + worldDirectory + " (" + worldName + ")");
        }

        public static List<string> LocalAddresses()
        {
            var result = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up && ni.OperationalStatus != OperationalStatus.Unknown) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        var ip = ua.Address;
                        if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                        string s = ip.ToString();
                        if (!result.Contains(s)) result.Add(s);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao listar interfaces: " + e.Message);
            }
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect("10.255.255.255", 9);
                if (socket.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address) && !ep.Address.Equals(IPAddress.Any))
                {
                    string s = ep.Address.ToString();
                    result.Remove(s);
                    result.Insert(0, s);
                }
            }
            catch
            {
            }
            result.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
            return result;
        }

        public static string VpnAddress()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up && ni.OperationalStatus != OperationalStatus.Unknown) continue;
                    string name = ni.Name ?? "";
                    string description = ni.Description ?? "";
                    bool vpn = name.StartsWith("zt", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("tun", StringComparison.OrdinalIgnoreCase)
                        || name.IndexOf("zerotier", StringComparison.OrdinalIgnoreCase) >= 0
                        || description.IndexOf("zerotier", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!vpn) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        var ip = ua.Address;
                        if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)) return ip.ToString();
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        static int Rank(string ip)
        {
            if (ip.StartsWith("192.168.", StringComparison.Ordinal)) return 0;
            if (ip.StartsWith("10.", StringComparison.Ordinal)) return 1;
            if (ip.StartsWith("172.", StringComparison.Ordinal)) return 2;
            if (ip.StartsWith("169.254.", StringComparison.Ordinal)) return 9;
            return 5;
        }

        public static string HostAddress()
        {
            if (!IsHosting) return null;
            var ips = LocalAddresses();
            string vpn = VpnAddress();
            if (vpn != null) return vpn + ":" + Session.Port.ToString(CultureInfo.InvariantCulture);
            if (ips.Count == 0) return null;
            return ips[0] + ":" + Session.Port.ToString(CultureInfo.InvariantCulture);
        }

        public static string GetOrCreateWorldId(string directory)
        {
            string path = Storage.CombinePaths(directory, WorldIdFile);
            try
            {
                if (Storage.FileExists(path))
                {
                    string id = Storage.ReadAllText(path).Trim();
                    if (id.Length > 0) return id;
                }
                string created = Guid.NewGuid().ToString("N");
                Storage.WriteAllText(path, created);
                return created;
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao gravar o id do mundo: " + e.Message);
                return directory.GetHashCode().ToString("X8", CultureInfo.InvariantCulture);
            }
        }

        public static byte[] BuildWorldSnapshot(out string worldId, out string worldName)
        {
            var gameInfo = GameManager.Project.FindSubsystem<SubsystemGameInfo>(true);
            string directory = gameInfo.DirectoryName;
            worldName = gameInfo.WorldSettings.Name;
            worldId = GetOrCreateWorldId(directory);
            GameManager.SaveProject(true, false);
            var terrain = GameManager.Project.FindSubsystem<SubsystemTerrain>(true);
            var files = new List<string>();
            WorldsManager.RecursiveEnumerateDirectory(directory, files, null, f =>
            {
                string ext = Storage.GetExtension(f).ToLowerInvariant();
                return ext != ".snapshot" && ext != ".bak" && ext != ".tmp";
            });
            using var ms = new MemoryStream();
            terrain.TerrainUpdater.UpdateEvent.WaitOne();
            try
            {
                using var zip = new ZipArchive(ms, ZipArchiveMode.Create, true);
                string prefix = directory.TrimEnd('/') + "/";
                foreach (string file in files)
                {
                    string name = file.StartsWith(prefix, StringComparison.Ordinal) ? file.Substring(prefix.Length) : Storage.GetFileName(file);
                    var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                    using var target = entry.Open();
                    using var source = new FileStream(Storage.GetSystemPath(file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    source.CopyTo(target);
                }
                AddEmbeddedContent(zip, gameInfo);
            }
            finally
            {
                terrain.TerrainUpdater.UpdateEvent.Set();
            }
            return ms.ToArray();
        }

        static void AddEmbeddedContent(ZipArchive zip, SubsystemGameInfo gameInfo)
        {
            var names = new List<(string file, string entry)>();
            string texture = gameInfo.WorldSettings.BlocksTextureName;
            if (!string.IsNullOrEmpty(texture) && !BlocksTexturesManager.IsBuiltIn(texture))
            {
                names.Add((BlocksTexturesManager.GetFileName(texture), "EmbeddedContent/" + Storage.GetFileNameWithoutExtension(texture) + ".scbtex"));
            }
            var players = GameManager.Project.FindSubsystem<SubsystemPlayers>(true);
            foreach (var player in players.PlayersData)
            {
                string skin = player.CharacterSkinName;
                if (!string.IsNullOrEmpty(skin) && !CharacterSkinsManager.IsBuiltIn(skin))
                {
                    names.Add((CharacterSkinsManager.GetFileName(skin), "EmbeddedContent/" + Storage.GetFileNameWithoutExtension(skin) + ".scskin"));
                }
            }
            foreach (var (file, entryName) in names)
            {
                try
                {
                    if (string.IsNullOrEmpty(file) || !Storage.FileExists(file)) continue;
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                    using var target = entry.Open();
                    using var source = Storage.OpenFile(file, OpenFileMode.Read);
                    source.CopyTo(target);
                }
                catch (Exception e)
                {
                    Log.Warning("Nyx: conteúdo externo não incluído (" + entryName + "): " + e.Message);
                }
            }
        }

        public static string PrepareClientWorld(string worldId, byte[] data)
        {
            Storage.CreateDirectory(ClientWorldsRoot);
            string directory = Storage.CombinePaths(ClientWorldsRoot, NyxWorld.SanitizeId(worldId));
            string projectPath = Storage.CombinePaths(directory, "Project.xml");
            XElement previous = null;
            if (Storage.DirectoryExists(directory))
            {
                try
                {
                    if (Storage.FileExists(projectPath))
                    {
                        using var stream = Storage.OpenFile(projectPath, OpenFileMode.Read);
                        previous = XmlUtils.LoadXmlFromStream(stream, null, true);
                    }
                }
                catch (Exception e)
                {
                    Log.Warning("Nyx: personagem anterior não pôde ser lido: " + e.Message);
                }
                WorldsManager.DeleteWorldContents(directory, null);
            }
            else
            {
                Storage.CreateDirectory(directory);
            }

            XElement hostProject = null;
            using (var ms = new MemoryStream(data))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (name.Contains("..") || name.StartsWith("/", StringComparison.Ordinal) || name.Contains(':')) continue;
                    if (name.StartsWith("EmbeddedContent/", StringComparison.Ordinal))
                    {
                        ImportEmbedded(entry);
                        continue;
                    }
                    if (name == "Project.xml")
                    {
                        using var s = entry.Open();
                        hostProject = XmlUtils.LoadXmlFromStream(s, null, true);
                        continue;
                    }
                    string target = Storage.CombinePaths(directory, name);
                    string parent = Storage.GetDirectoryName(target);
                    if (!Storage.DirectoryExists(parent)) Storage.CreateDirectory(parent);
                    using var source = entry.Open();
                    using var output = Storage.OpenFile(target, OpenFileMode.Create);
                    source.CopyTo(output);
                }
            }
            if (hostProject == null) throw new InvalidOperationException("o mundo recebido não tem Project.xml");
            var merged = NyxWorld.MergeForClient(hostProject, previous);
            using (var output = Storage.OpenFile(projectPath, OpenFileMode.Create))
            {
                XmlUtils.SaveXmlToStream(merged, output, null, true);
            }
            return directory;
        }

        static void ImportEmbedded(ZipArchiveEntry entry)
        {
            try
            {
                string extension = Storage.GetExtension(entry.Name);
                string name = Storage.GetFileNameWithoutExtension(entry.Name);
                var type = ExternalContentManager.ExtensionToType(extension);
                if (type == ExternalContentType.CharacterSkin && CharacterSkinsManager.CharacterSkinsNames.Contains(name + extension)) return;
                if (type == ExternalContentType.BlocksTexture && BlocksTexturesManager.BlockTexturesNames.Contains(name + extension)) return;
                using var source = entry.Open();
                using var ms = new MemoryStream();
                source.CopyTo(ms);
                ms.Position = 0;
                ExternalContentManager.ImportExternalContentSync(ms, type, name);
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao importar " + entry.FullName + ": " + e.Message);
            }
        }

        public static void ShowGameMenu(ContainerWidget parent, ComponentPlayer player)
        {
            if (Session == null)
            {
                try
                {
                    StartHost();
                }
                catch (Exception e)
                {
                    DialogsManager.ShowDialog(parent, new MessageDialog(T("HostFailedTitle"), T("HostFailed", e.GetBaseException().Message), LanguageControl.Ok, null, null));
                    return;
                }
            }
            var items = new List<Tuple<string, Action>>();
            string title;
            if (IsHosting)
            {
                string lan = HostAddress();
                string online = PublicAddress;
                string code = ShareCode();
                if (online != null && code != null)
                {
                    title = T("HostTitleOnline", online, Session.PeerCount);
                    items.Add(new Tuple<string, Action>(T("CopyOnlineAddress"), () =>
                    {
                        ClipboardManager.ClipboardString = code;
                        player?.ComponentGui.DisplaySmallMessage(T("Copied", code), Color.White, false, false);
                    }));
                }
                else if (lan != null)
                {
                    title = T("HostTitle", lan, Session.PeerCount);
                }
                else
                {
                    title = TunnelConnecting ? T("TunnelConnecting") : T("NoNetwork");
                }
                if (online == null && NyxConfig.Current.UseRelay)
                {
                    if (!AccountConfigured)
                    {
                        items.Add(new Tuple<string, Action>(T("SetupAccount"), () => ShowAccountSetup(parent, StartTunnel)));
                    }
                    else
                    {
                        items.Add(new Tuple<string, Action>(TunnelConnecting ? T("TunnelConnecting") : T("TunnelRetry"), () =>
                        {
                            if (!TunnelConnecting) StartTunnel();
                        }));
                        if (!TunnelConnecting && TunnelError != null)
                        {
                            items.Add(new Tuple<string, Action>(T("TunnelErrorItem"), () =>
                                DialogsManager.ShowDialog(parent, new MessageDialog(T("TunnelErrorItem"), TunnelError, LanguageControl.Ok, null, null))));
                        }
                        items.Add(new Tuple<string, Action>(T("ChangeAccount"), () => ShowAccountSetup(parent, StartTunnel)));
                    }
                }
                if (lan != null)
                {
                    items.Add(new Tuple<string, Action>(VpnAddress() != null ? T("CopyVpnAddress") : T("CopyAddress"), () =>
                    {
                        ClipboardManager.ClipboardString = lan;
                        player?.ComponentGui.DisplaySmallMessage(T("Copied", lan), Color.White, false, false);
                    }));
                    var others = LocalAddresses();
                    if (others.Count > 1)
                    {
                        items.Add(new Tuple<string, Action>(T("OtherAddresses"), () =>
                        {
                            string text = string.Join("\n", others.Select(ip => ip + ":" + Session.Port.ToString(CultureInfo.InvariantCulture)));
                            DialogsManager.ShowDialog(parent, new MessageDialog(T("OtherAddresses"), text, LanguageControl.Ok, null, null));
                        }));
                    }
                }
                items.Add(new Tuple<string, Action>(T("SendMessage"), () => ShowChat(parent)));
                items.Add(new Tuple<string, Action>(T("StopHost"), () =>
                {
                    Stop(T("HostClosed"));
                    player?.ComponentGui.DisplaySmallMessage(T("HostStopped"), Color.White, false, false);
                }));
            }
            else
            {
                title = T("ConnectedTo", HostWorldName ?? "");
                items.Add(new Tuple<string, Action>(T("SendMessage"), () => ShowChat(parent)));
            }
            items.Add(new Tuple<string, Action>(T("CopyLog"), () =>
            {
                bool ok = NyxLog.CopyToClipboard();
                player?.ComponentGui.DisplaySmallMessage(ok ? T("LogCopied") : T("LogFailed"), Color.White, false, false);
            }));
            DialogsManager.ShowDialog(parent, new ListSelectionDialog(title, items, 60f, o => ((Tuple<string, Action>)o).Item1, o => ((Tuple<string, Action>)o).Item2()));
        }

        public static void ShowChat(ContainerWidget parent)
        {
            DialogsManager.ShowDialog(parent, new TextBoxDialog(T("SendMessage"), "", 120, text =>
            {
                if (string.IsNullOrWhiteSpace(text) || Session == null) return;
                NyxLoader.Instance?.SendChat(text.Trim());
            }));
        }

        public static void ShowJoinDialog(ContainerWidget parent)
        {
            string suggestion = NyxWorld.TryParseAddress(NyxConfig.Current.LastAddress, NyxSession.DefaultPort, out _, out _) ? NyxConfig.Current.LastAddress : "";
            try
            {
                string clip = ClipboardManager.ClipboardString;
                if (NyxWorld.TryParseAddress(clip, NyxConfig.Current.Port, out _, out _) && clip.Trim().Length <= 64) suggestion = clip.Trim();
            }
            catch
            {
            }
            DialogsManager.ShowDialog(parent, new TextBoxDialog(T("JoinPrompt"), suggestion, 64, text =>
            {
                if (text == null) return;
                text = text.Trim();
                string joinName = null;
                int at = text.IndexOf('@');
                if (at > 0)
                {
                    string serverText = text.Substring(at + 1);
                    if (!RelayClient.IsValidName(text.Substring(0, at)) || !NyxWorld.TryParseAddress(serverText, RelayClient.DefaultPort, out _, out _))
                    {
                        DialogsManager.ShowDialog(parent, new MessageDialog(T("JoinFailed"), T("InvalidAddress"), LanguageControl.Ok, null, null));
                        return;
                    }
                    joinName = text.Substring(0, at);
                    NyxConfig.Current.ServerAddress = serverText;
                }
                else if (RelayClient.IsValidName(text))
                {
                    joinName = text;
                }
                if (joinName != null)
                {
                    if (!ServerParsed(out string relayHost, out int relayPort))
                    {
                        DialogsManager.ShowDialog(parent, new MessageDialog(T("JoinFailed"), T("NoServer"), LanguageControl.Ok, null, null));
                        return;
                    }
                    NyxConfig.Current.LastAddress = text;
                    NyxConfig.Current.Save();
                    Stop();
                    DialogsManager.ShowDialog(parent, new NyxJoinDialog(relayHost, relayPort, joinName));
                    return;
                }
                if (!NyxWorld.TryParseAddress(text, NyxSession.DefaultPort, out string host, out int port))
                {
                    DialogsManager.ShowDialog(parent, new MessageDialog(T("JoinFailed"), T("InvalidAddress"), LanguageControl.Ok, null, null));
                    return;
                }
                NyxConfig.Current.LastAddress = text;
                NyxConfig.Current.Save();
                Stop();
                DialogsManager.ShowDialog(parent, new NyxJoinDialog(host, port));
            }));
        }
    }
}
