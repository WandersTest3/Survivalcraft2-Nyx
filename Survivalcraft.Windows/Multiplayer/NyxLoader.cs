using Engine;
using Game;
using GameEntitySystem;

namespace Nyx
{
    public class NyxLoader : ModLoader
    {
        const float StateInterval = 1f / 15f;
        const float InfoInterval = 1f;
        const float TimeSyncInterval = 2f;
        const float LocationInterval = 1f;
        const int RemoteLocationBase = 1000;
        const float RemoteContentDistance = 48f;

        public static NyxLoader Instance { get; private set; }

        Project m_project;
        SubsystemTerrain m_terrain;
        SubsystemPlayers m_players;
        SubsystemGameInfo m_gameInfo;
        SubsystemTimeOfDay m_timeOfDay;
        NyxSession m_session;
        bool m_applyingRemote;
        bool m_lostShown;
        float m_stateTimer;
        float m_infoTimer;
        float m_timeTimer;
        float m_locationTimer;
        string m_lastInfo;
        readonly Dictionary<int, RemotePlayer> m_remote = new Dictionary<int, RemotePlayer>();
        readonly Dictionary<Point3, int> m_pendingBlocks = new Dictionary<Point3, int>();
        readonly HashSet<int> m_remoteLocations = new HashSet<int>();
        readonly NyxPuppetRenderer m_renderer = new NyxPuppetRenderer();

        public override void __ModInitialize()
        {
            Instance = this;
            ModsManager.RegisterHook("OnProjectLoaded", this);
            ModsManager.RegisterHook("OnProjectDisposed", this);
            ModsManager.RegisterHook("SubsystemUpdate", this);
            ModsManager.RegisterHook("TerrainChangeCell", this);
            ModsManager.RegisterHook("RenderModels", this);
        }

        public override void OnProjectLoaded(Project project)
        {
            Reset();
            m_project = project;
            m_terrain = project.FindSubsystem<SubsystemTerrain>(true);
            m_players = project.FindSubsystem<SubsystemPlayers>(true);
            m_gameInfo = project.FindSubsystem<SubsystemGameInfo>(true);
            m_timeOfDay = project.FindSubsystem<SubsystemTimeOfDay>(true);
            NyxLog.Add("mundo carregado: " + m_gameInfo.DirectoryName + " sessão=" + (NyxNet.Session == null ? "nenhuma" : NyxNet.IsHosting ? "host" : "cliente") + " esperado=" + NyxNet.ClientWorldDirectory);
            m_lastUpdateTick = Environment.TickCount64;
            if (NyxNet.Session != null && !(NyxNet.IsClient && NyxNet.ClientWorldDirectory == m_gameInfo.DirectoryName))
            {
                NyxNet.Stop();
            }
        }

        public override void OnProjectDisposed()
        {
            if (NyxNet.IsHosting) NyxNet.Stop(NyxNet.T("HostClosed"));
            else if (NyxNet.Session != null) NyxNet.Stop();
            Reset();
        }

        void Reset()
        {
            m_session = null;
            m_project = null;
            m_terrain = null;
            m_players = null;
            m_gameInfo = null;
            m_timeOfDay = null;
            m_remote.Clear();
            m_pendingBlocks.Clear();
            m_remoteLocations.Clear();
            m_lastInfo = null;
            m_lostShown = false;
            m_renderer.Dispose();
        }

        ComponentPlayer LocalPlayer => m_players != null && m_players.ComponentPlayers.Count > 0 ? m_players.ComponentPlayers[0] : null;

        void Notify(string text)
        {
            if (m_players == null) return;
            foreach (var player in m_players.ComponentPlayers)
            {
                player.ComponentGui.DisplaySmallMessage(text, Color.White, false, true);
            }
        }

        long m_lastUpdateTick;
        long m_lastLoggedStall;

        public override void SubsystemUpdate(float dt)
        {
            if (m_project == null) return;
            long now = Environment.TickCount64;
            long gap = now - m_lastUpdateTick;
            m_lastUpdateTick = now;
            if (gap > 700 && NyxNet.Session != null && now - m_lastLoggedStall > 200)
            {
                m_lastLoggedStall = now;
                NyxLog.Add("jogo travou por " + gap + " ms (entre dois updates)");
            }
            var session = NyxNet.Session;
            if (session != m_session)
            {
                if (session == null) DetachSession();
                m_session = session;
                m_lastInfo = null;
            }
            if (session == null) return;
            float realDt = MathUtils.Clamp(Time.FrameDuration, 0f, 0.25f);

            int budget = 4000;
            while (budget-- > 0 && session.Backlog.Count > 0)
            {
                var item = session.Backlog.Dequeue();
                SafeHandle(item.peer, item.packet);
                if (NyxNet.Session != session) return;
            }
            while (budget-- > 0 && session.Inbox.TryDequeue(out var queued))
            {
                SafeHandle(queued.peer, queued.packet);
                if (NyxNet.Session != session) return;
            }

            foreach (var remote in m_remote.Values) remote.Update(realDt);
            DebugHash(realDt);
            ApplyPendingBlocks();

            if (session.IsHost)
            {
                m_locationTimer += realDt;
                if (m_locationTimer >= LocationInterval)
                {
                    m_locationTimer = 0f;
                    UpdateRemoteLocations();
                }
                m_timeTimer += realDt;
                if (m_timeTimer >= TimeSyncInterval)
                {
                    m_timeTimer = 0f;
                    session.Broadcast(new Packet { Type = PacketType.TimeSync, Day = m_timeOfDay.Day });
                }
            }

            if (!session.Connected) return;

            m_infoTimer += realDt;
            if (m_infoTimer >= InfoInterval)
            {
                m_infoTimer = 0f;
                SendInfoIfChanged(false);
            }

            m_stateTimer += realDt;
            if (m_stateTimer >= StateInterval)
            {
                m_stateTimer = 0f;
                SendState();
            }
        }

        void DetachSession()
        {
            foreach (int index in m_remoteLocations) m_terrain?.TerrainUpdater.RemoveUpdateLocation(index);
            m_remoteLocations.Clear();
            m_remote.Clear();
            m_pendingBlocks.Clear();
        }

        Packet BuildInfo()
        {
            var data = m_players.PlayersData.Count > 0 ? m_players.PlayersData[0] : null;
            return new Packet
            {
                Type = PacketType.PlayerInfo,
                Id = m_session.LocalId,
                Text = data?.Name ?? NyxNet.LocalPlayerName(),
                Text2 = data?.CharacterSkinName ?? "",
                Value = data != null ? (int)data.PlayerClass : 0
            };
        }

        void SendInfoIfChanged(bool force)
        {
            var info = BuildInfo();
            string key = info.Text + "|" + info.Text2 + "|" + info.Value;
            if (!force && key == m_lastInfo) return;
            m_lastInfo = key;
            m_session.LocalName = info.Text;
            if (!string.IsNullOrWhiteSpace(info.Text) && NyxConfig.Current.Name != info.Text)
            {
                NyxConfig.Current.Name = info.Text;
                NyxConfig.Current.Save();
            }
            m_session.SendToAll(info);
        }

        void SendState()
        {
            var player = LocalPlayer;
            var packet = new Packet { Type = PacketType.PlayerState, Id = m_session.LocalId };
            if (player == null || player.ComponentHealth.Health <= 0f)
            {
                packet.Flags = RemotePlayer.FlagHidden;
            }
            else
            {
                var body = player.ComponentBody;
                packet.X = body.Position.X;
                packet.Y = body.Position.Y;
                packet.Z = body.Position.Z;
                packet.Yaw = body.Rotation.ToYawPitchRoll().X;
                packet.Pitch = player.ComponentLocomotion.LookAngles.Y;
                byte flags = 0;
                if (body.CrouchFactor > 0.5f) flags |= RemotePlayer.FlagCrouch;
                if (player.ComponentLocomotion.IsCreativeFlyEnabled) flags |= RemotePlayer.FlagFlying;
                if (player.ComponentSleep != null && player.ComponentSleep.IsSleeping) flags |= RemotePlayer.FlagSleeping;
                packet.Flags = flags;
            }
            if (NyxNet.DebugEnabled && m_debugStateCount++ % 75 == 0) NyxNet.Debug("send state pos=" + packet.X + "," + packet.Y + "," + packet.Z + " flags=" + packet.Flags + " connected=" + m_session.Connected);
            m_session.SendToAll(packet);
        }

        int m_debugStateCount;

        public void SendChat(string text)
        {
            if (m_session == null || !m_session.Connected) return;
            string name = m_session.LocalName;
            m_session.SendToAll(new Packet { Type = PacketType.Chat, Id = m_session.LocalId, Text = text });
            Notify(name + ": " + text);
        }

        void SafeHandle(NyxPeer peer, Packet packet)
        {
            try
            {
                Handle(peer, packet);
            }
            catch (Exception e)
            {
                NyxLog.Add("erro ao tratar pacote " + packet.Type + " de " + (peer?.Label ?? "-") + ": " + e);
                throw;
            }
        }

        void Handle(NyxPeer peer, Packet packet)
        {
            if (packet.Type != PacketType.PlayerState && packet.Type != PacketType.TimeSync && packet.Type != PacketType.BlockChange)
            {
                NyxLog.Add("recebido " + packet.Type + " de " + (peer?.Label ?? "-") + " id=" + packet.Id + (packet.Text != null ? " texto=" + packet.Text : ""));
            }
            if (NyxNet.DebugEnabled && (packet.Type != PacketType.PlayerState || !m_remote.ContainsKey(m_session.IsHost && peer != null ? peer.Id : packet.Id) || !m_remote[m_session.IsHost && peer != null ? peer.Id : packet.Id].HasState))
            {
                NyxNet.Debug("recv " + packet.Type + " peer=" + (peer?.Id.ToString() ?? "-") + " id=" + packet.Id + " pos=" + packet.X + "," + packet.Y + "," + packet.Z + " flags=" + packet.Flags + " text=" + packet.Text);
            }
            bool host = m_session.IsHost;
            int sender = host && peer != null ? peer.Id : packet.Id;
            switch (packet.Type)
            {
                case PacketType.JoinRequest:
                    if (host) AcceptJoin(peer);
                    break;
                case PacketType.PlayerJoin:
                    if (packet.Id != m_session.LocalId)
                    {
                        var joined = GetRemote(packet.Id);
                        if (!string.IsNullOrEmpty(packet.Text)) joined.Name = packet.Text;
                        Notify(NyxNet.T("PlayerJoined", joined.Name));
                    }
                    break;
                case PacketType.PlayerLeave:
                    if (m_remote.TryGetValue(packet.Id, out var left))
                    {
                        Notify(NyxNet.T("PlayerLeft", left.Name));
                        m_remote.Remove(packet.Id);
                    }
                    RemoveRemoteLocation(packet.Id);
                    break;
                case PacketType.PlayerInfo:
                    {
                        if (sender == m_session.LocalId) break;
                        var remote = GetRemote(sender);
                        if (!string.IsNullOrWhiteSpace(packet.Text)) remote.Name = packet.Text.Trim();
                        remote.Skin = packet.Text2 ?? "";
                        remote.Class = packet.Value == (int)PlayerClass.Female ? PlayerClass.Female : PlayerClass.Male;
                        if (host)
                        {
                            if (peer != null) peer.Name = remote.Name;
                            packet.Id = sender;
                            m_session.Broadcast(packet, sender);
                        }
                        break;
                    }
                case PacketType.PlayerState:
                    {
                        if (sender == m_session.LocalId) break;
                        var remote = GetRemote(sender);
                        remote.TargetPosition = new Vector3(packet.X, packet.Y, packet.Z);
                        remote.TargetYaw = packet.Yaw;
                        remote.Pitch = packet.Pitch;
                        bool wasHidden = !remote.Visible;
                        remote.Flags = packet.Flags;
                        remote.LastStateTime = Time.RealTime;
                        if (!remote.HasState || wasHidden)
                        {
                            remote.Position = remote.TargetPosition;
                            remote.Yaw = remote.TargetYaw;
                            remote.HasState = true;
                        }
                        if (host)
                        {
                            packet.Id = sender;
                            m_session.Broadcast(packet, sender);
                        }
                        break;
                    }
                case PacketType.BlockChange:
                    ApplyRemoteBlock(packet.Cx, packet.Cy, packet.Cz, packet.Value);
                    if (host && peer != null) m_session.Broadcast(packet, peer.Id);
                    break;
                case PacketType.TimeSync:
                    if (!host) ApplyTime(packet.Day);
                    break;
                case PacketType.Chat:
                    {
                        if (sender == m_session.LocalId) break;
                        string name = sender == 0 && !host ? NyxNet.HostWorldName : null;
                        name = m_remote.TryGetValue(sender, out var talker) ? talker.Name : name ?? ("Jogador" + sender);
                        string text = packet.Text ?? "";
                        if (text.Length > 200) text = text.Substring(0, 200);
                        Notify(name + ": " + text);
                        if (host)
                        {
                            packet.Id = sender;
                            m_session.Broadcast(packet, sender);
                        }
                        break;
                    }
                case PacketType.Disconnect:
                    if (!host) ConnectionLost(packet.Text);
                    break;
            }
        }

        void AcceptJoin(NyxPeer peer)
        {
            try
            {
                byte[] world = NyxNet.BuildWorldSnapshot(out string worldId, out string worldName);
                m_session.AcceptPeer(peer, worldId, worldName, world, m_timeOfDay.Day);
                var remote = GetRemote(peer.Id);
                remote.Name = peer.Name;
                Notify(NyxNet.T("PlayerJoined", remote.Name));
                m_session.Send(peer, BuildInfo());
                foreach (var other in m_remote.Values)
                {
                    if (other.Id == peer.Id) continue;
                    m_session.Send(peer, new Packet { Type = PacketType.PlayerInfo, Id = other.Id, Text = other.Name, Text2 = other.Skin, Value = (int)other.Class });
                }
            }
            catch (Exception e)
            {
                Log.Error("Nyx: falha ao enviar o mundo: " + e);
                m_session.RejectPeer(peer, NyxNet.T("SnapshotFailed", e.GetBaseException().Message));
            }
        }

        void ApplyTime(double hostDay)
        {
            if (m_timeOfDay == null || m_gameInfo == null) return;
            double elapsed = m_gameInfo.TotalElapsedGameTime;
            double current = m_timeOfDay.CalculateDay(elapsed);
            if (Math.Abs(current - hostDay) < 0.001) return;
            m_timeOfDay.TimeOfDayOffset = hostDay - elapsed / m_timeOfDay.DayDuration - m_timeOfDay.DayStart;
        }

        void ConnectionLost(string reason)
        {
            if (m_lostShown) return;
            m_lostShown = true;
            NyxLog.Add("conexão perdida: " + reason);
            NyxNet.Stop();
            DetachSession();
            bool copied = NyxLog.CopyToClipboard();
            DialogsManager.ShowDialog(null, new MessageDialog(NyxNet.T("Disconnected"), NyxNet.T("ConnectionLost", reason ?? "") + (copied ? "\n" + NyxNet.T("LogCopied") : ""), LanguageControl.Ok, null, _ =>
            {
                if (GameManager.Project == null) return;
                GameManager.SaveProject(true, true);
                GameManager.DisposeProject();
                ScreensManager.SwitchScreen("MainMenu");
            }));
        }

        RemotePlayer GetRemote(int id)
        {
            if (!m_remote.TryGetValue(id, out var remote))
            {
                remote = new RemotePlayer { Id = id, Name = id == 0 ? NyxNet.T("Host") : "Jogador" + id };
                m_remote[id] = remote;
            }
            return remote;
        }

        void UpdateRemoteLocations()
        {
            foreach (var remote in m_remote.Values)
            {
                if (!remote.Visible) continue;
                int index = RemoteLocationBase + remote.Id;
                m_terrain.TerrainUpdater.SetUpdateLocation(index, remote.Position.XZ, 0f, RemoteContentDistance);
                m_remoteLocations.Add(index);
            }
        }

        void RemoveRemoteLocation(int id)
        {
            int index = RemoteLocationBase + id;
            if (m_remoteLocations.Remove(index)) m_terrain?.TerrainUpdater.RemoveUpdateLocation(index);
        }

        bool IsChunkReady(int x, int z)
        {
            var chunk = m_terrain.Terrain.GetChunkAtCell(x, z);
            return chunk != null && chunk.State >= TerrainChunkState.InvalidLight;
        }

        void ApplyRemoteBlock(int x, int y, int z, int value)
        {
            var terrain = m_terrain.Terrain;
            if (y < 0 || y >= TerrainChunk.Height) return;
            if (!IsChunkReady(x, z))
            {
                m_pendingBlocks[new Point3(x, y, z)] = value;
                return;
            }
            m_pendingBlocks.Remove(new Point3(x, y, z));
            if (terrain.GetCellValueFast(x, y, z) == value) return;
            m_applyingRemote = true;
            try
            {
                m_terrain.ChangeCell(x, y, z, value, true, null);
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: bloco remoto não aplicado: " + e.Message);
            }
            finally
            {
                m_applyingRemote = false;
            }
        }

        void ApplyPendingBlocks()
        {
            if (m_pendingBlocks.Count == 0) return;
            List<KeyValuePair<Point3, int>> ready = null;
            foreach (var pair in m_pendingBlocks)
            {
                if (!IsChunkReady(pair.Key.X, pair.Key.Z)) continue;
                ready ??= new List<KeyValuePair<Point3, int>>();
                ready.Add(pair);
                if (ready.Count >= 512) break;
            }
            if (ready == null) return;
            foreach (var pair in ready) ApplyRemoteBlock(pair.Key.X, pair.Key.Y, pair.Key.Z, pair.Value);
        }

        public override void TerrainChangeCell(SubsystemTerrain subsystemTerrain, int x, int y, int z, int value, out bool Skip)
        {
            Skip = false;
            var session = m_session;
            if (session == null || m_applyingRemote || !session.Connected || subsystemTerrain != m_terrain) return;
            session.SendToAll(new Packet { Type = PacketType.BlockChange, Cx = x, Cy = y, Cz = z, Value = value });
        }

        int m_debugDrawCount;
        float m_debugHashTimer;

        void DebugHash(float dt)
        {
            if (!NyxNet.DebugEnabled) return;
            m_debugHashTimer += dt;
            if (m_debugHashTimer < 5f) return;
            m_debugHashTimer = 0f;
            var player = LocalPlayer;
            if (player == null) return;
            int cx = (int)MathF.Floor(m_players.GlobalSpawnPosition.X), cz = (int)MathF.Floor(m_players.GlobalSpawnPosition.Z);
            uint hash = 2166136261;
            int missing = 0;
            for (int x = cx - 16; x <= cx + 16; x++)
            {
                for (int z = cz - 16; z <= cz + 16; z++)
                {
                    if (!IsChunkReady(x, z)) { missing++; continue; }
                    for (int y = 40; y < 90; y++)
                    {
                        int v = m_terrain.Terrain.GetCellValueFast(x, y, z);
                        int key = Terrain.ExtractContents(v) | (Terrain.ExtractData(v) << 10);
                        hash = (hash ^ (uint)key) * 16777619;
                    }
                }
            }
            NyxNet.Debug("terrainhash " + hash.ToString("X8") + " missing=" + missing + " pending=" + m_pendingBlocks.Count);
        }

        public override void RenderModels(SubsystemModelsRenderer subsystemModelsRenderer, Camera camera, int drawOrder, bool skippedByOtherMods, out bool skip)
        {
            skip = false;
            if (m_session == null || m_remote.Count == 0 || skippedByOtherMods) return;
            if (drawOrder != subsystemModelsRenderer.DrawOrders[1]) return;
            try
            {
                if (NyxNet.DebugEnabled && m_debugDrawCount++ % 300 == 0) NyxNet.Debug("draw remotes=" + string.Join(";", m_remote.Values.Select(r => r.Id + ":" + r.Name + ":" + r.Visible + ":" + r.Position)) + " cam=" + camera.ViewPosition);
                m_renderer.Draw(subsystemModelsRenderer, camera, m_remote.Values);
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao desenhar jogadores: " + e.Message);
            }
        }
    }
}
