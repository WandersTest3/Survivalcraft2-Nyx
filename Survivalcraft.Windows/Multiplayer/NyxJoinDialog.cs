using System.Globalization;
using Engine;
using Game;

namespace Nyx
{
    public class NyxJoinDialog : CancellableBusyDialog
    {
        enum State { Connecting, Downloading, Preparing, Finished }

        readonly NyxSession m_session;
        readonly string m_address;
        readonly MemoryStream m_data = new MemoryStream();
        State m_state = State.Connecting;
        string m_worldId;
        string m_worldName;
        long m_total;
        int m_preparingFrames;

        public NyxJoinDialog(string host, int port, string joinName = null) : base(NyxNet.T("Connecting", joinName ?? (host + ":" + port.ToString(CultureInfo.InvariantCulture))), true)
        {
            m_address = joinName ?? (host + ":" + port.ToString(CultureInfo.InvariantCulture));
            ShowProgressMessage = false;
            string name = string.IsNullOrWhiteSpace(NyxConfig.Current.Name) ? "Jogador" : NyxConfig.Current.Name;
            NyxLog.Add("entrando em " + m_address);
            m_session = new NyxSession(false, name);
            if (joinName == null) m_session.StartClient(host, port);
            else m_session.StartClientByName(host, port, joinName);
        }

        public override void Update()
        {
            base.Update();
            if (m_state == State.Finished) return;
            if (Progress.CancellationToken.IsCancellationRequested)
            {
                m_state = State.Finished;
                m_session.Dispose();
                return;
            }
            if (m_state == State.Preparing)
            {
                if (++m_preparingFrames >= 2) Finish();
                return;
            }
            int budget = 256;
            while (budget-- > 0 && m_state != State.Preparing && m_session.Inbox.TryDequeue(out var item))
            {
                var packet = item.packet;
                switch (packet.Type)
                {
                    case PacketType.Disconnect:
                        Fail(packet.Text);
                        return;
                    case PacketType.Welcome:
                        m_session.LocalId = packet.Id;
                        m_session.Connected = true;
                        m_worldId = packet.Text;
                        m_worldName = packet.Text2;
                        m_total = packet.Total;
                        m_session.Backlog.Enqueue((null, new Packet { Type = PacketType.TimeSync, Day = packet.Day }));
                        m_state = State.Downloading;
                        LargeMessage = NyxNet.T("Downloading", m_worldName);
                        break;
                    case PacketType.WorldChunk:
                        if (m_state == State.Downloading && packet.Data != null) m_data.Write(packet.Data, 0, packet.Data.Length);
                        break;
                    case PacketType.WorldEnd:
                        m_state = State.Preparing;
                        LargeMessage = NyxNet.T("Preparing");
                        SmallMessage = string.Empty;
                        IsCancelButtonEnabled = false;
                        break;
                    default:
                        m_session.Backlog.Enqueue(item);
                        break;
                }
            }
            if (m_state == State.Downloading)
            {
                SmallMessage = FormatSize(m_data.Length) + " / " + FormatSize(m_total);
                Progress.Total = m_total;
                Progress.Completed = m_data.Length;
            }
        }

        static string FormatSize(long bytes)
        {
            return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        void Finish()
        {
            m_state = State.Finished;
            try
            {
                if (m_data.Length != m_total) throw new InvalidOperationException("download incompleto");
                string directory = NyxNet.PrepareClientWorld(m_worldId, m_data.ToArray());
                var worldInfo = WorldsManager.GetWorldInfo(directory);
                if (worldInfo == null) throw new InvalidOperationException("mundo inválido");
                NyxNet.AttachClient(m_session, directory, m_worldName);
                DialogsManager.HideDialog(this);
                ScreensManager.SwitchScreen("GameLoading", worldInfo, null);
            }
            catch (Exception e)
            {
                Log.Error("Nyx: falha ao preparar o mundo: " + e);
                Fail(e.GetBaseException().Message);
            }
        }

        void Fail(string reason)
        {
            m_state = State.Finished;
            NyxLog.Add("entrada falhou em " + m_address + ": " + reason);
            m_session.Dispose();
            var parent = ParentWidget;
            DialogsManager.HideDialog(this);
            bool copied = NyxLog.CopyToClipboard();
            DialogsManager.ShowDialog(parent, new MessageDialog(NyxNet.T("JoinFailed"), NyxNet.T("JoinFailedReason", m_address, (reason ?? "") + (copied ? "\n" + NyxNet.T("LogCopied") : "")), LanguageControl.Ok, null, null));
        }
    }
}
