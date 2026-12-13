using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace OpenFD.Multiplayer;

/// <summary>
/// Point d'échange UDP : une prise, un fil qui reçoit les paquets, et les liaisons avec les autres joueurs.
/// Paquet : « OF », type (1 message fiable, 2 accusé seul, 3 présence, 4 question « qui es-tu ? » de la liste des
/// serveurs, 5 réponse du serveur), numéro, accusé (prochain numéro attendu), message.
/// </summary>
public sealed class NetTransport : IDisposable
{
    private const byte KindData = 1, KindAck = 2, KindPing = 3, KindQuery = 4, KindInfo = 5;
    private const int Header = 11, Window = 128;
    private const double Resend = 0.2, Timeout = 15, PingEvery = 1;

    private readonly Socket _socket;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<(IPEndPoint from, byte[] data)> _inbox = new();
    private readonly Dictionary<IPEndPoint, Connection> _links = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile bool _closed;

    /// <summary>Accepter les paquets d'inconnus (serveur) ou seulement ceux des liaisons ouvertes (client).</summary>
    public bool AcceptNew;

    /// <summary>Serveur : sa partie, renvoyée à qui la demande (liste des serveurs) ; null : pas de réponse.</summary>
    public Func<byte[]>? Info;

    // ---- relais (OpenFD.MasterServer, voir RelayProtocol) : les autres joueurs y sont des adresses « virtuelles »
    // (240.x.y.z, port 1 : jamais une vraie adresse), une par numéro de joueur dans la salle ; ce qui leur est envoyé
    // part au relais, emballé (Data) ----
    private IPEndPoint? _relay;
    private readonly ConcurrentQueue<byte[]> _relayInbox = new();
    private bool _relayHost;
    private uint _room, _token, _peer;
    private double _relayNext;
    /// <summary>Créateur : clé de l'adresse Internet de chaque joueur de la salle (PeerKey).</summary>
    private readonly Dictionary<uint, ulong> _peerKeys = [];

    /// <summary>Relais : partie inscrite (créateur) ou entrée dans la salle (joueur).</summary>
    public bool RelayReady { get; private set; }
    /// <summary>Relais : la dernière erreur donnée (RelayProtocol.Err…), 0 si aucune.</summary>
    public byte RelayError { get; private set; }
    /// <summary>Relais : numéro de la salle (créateur : donné par le relais).</summary>
    public uint RelayRoom => _room;
    public double Now => _clock.Elapsed.TotalSeconds;
    public IReadOnlyCollection<Connection> Links => _links.Values;
    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public NetTransport(int port)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        // Windows : un paquet vers un port fermé fait échouer la réception suivante (« connexion réinitialisée ») ; on l'ignore
        if (OperatingSystem.IsWindows())
            try
            {
                _socket.IOControl(-1744830452, [0, 0, 0, 0], null);
            }
            catch
            {
            }
        _socket.Bind(new IPEndPoint(IPAddress.Any, port));
        _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "OpenFD réseau" };
        _thread.Start();
    }

    private void ReceiveLoop()
    {
        byte[] buf = new byte[65536];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!_closed)
        {
            try
            {
                int n = _socket.ReceiveFrom(buf, ref any);
                if (n >= Header && buf[0] == (byte)'O' && buf[1] == (byte)'F')
                    _inbox.Enqueue(((IPEndPoint)any, buf.AsSpan(0, n).ToArray()));
                else if (_relay != null && RelayProtocol.Is(buf.AsSpan(0, n)) && _relay.Equals(any))
                    FromRelay(buf, n);
            }
            catch (SocketException)
            {
                if (_closed)
                    return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    /// <summary>Paquet du relais : un paquet du jeu emballé (Data), ou une réponse (traitée dans Poll).</summary>
    private void FromRelay(byte[] buf, int n)
    {
        if (buf[2] != RelayProtocol.Data)
        {
            _relayInbox.Enqueue(buf.AsSpan(0, n).ToArray());
            return;
        }
        if (n < RelayProtocol.Header + 8 + Header)
            return;
        uint room = BitConverter.ToUInt32(buf, 3), peer = BitConverter.ToUInt32(buf, 7);
        int at = RelayProtocol.Header + 8;
        if (room != _room || buf[at] != (byte)'O' || buf[at + 1] != (byte)'F')
            return;
        _inbox.Enqueue((Virtual(peer), buf.AsSpan(at, n - at).ToArray()));
    }

    /// <summary>Adresse virtuelle du joueur numéro peer de la salle du relais (0 : le créateur, vu d'un joueur).</summary>
    public static IPEndPoint Virtual(uint peer) => new(new IPAddress([240, (byte)(peer >> 16), (byte)(peer >> 8), (byte)peer]), 1);

    public static bool IsVirtual(IPEndPoint ep) => ep.Port == 1 && ep.Address.AddressFamily == AddressFamily.InterNetwork && ep.Address.GetAddressBytes()[0] == 240;

    /// <summary>Créateur sur le relais : clé de l'adresse Internet du joueur à cette adresse virtuelle ; null : inconnue.</summary>
    public ulong? RelayKeyOf(IPEndPoint ep) => IsVirtual(ep) && _peerKeys.TryGetValue(PeerOf(ep), out ulong k) ? k : null;

    private static uint PeerOf(IPEndPoint ep)
    {
        byte[] b = ep.Address.GetAddressBytes();
        return (uint)(b[1] << 16 | b[2] << 8 | b[3]);
    }

    /// <summary>Créateur : la partie s'inscrit sur le relais (sa fiche : Info), et y reste tant que le transport vit.</summary>
    public void HostOnRelay(IPEndPoint relay)
    {
        _relay = relay;
        _relayHost = true;
        _relayNext = 0;
    }

    /// <summary>Joueur : entre dans la salle room du relais ; le créateur est alors l'adresse virtuelle Virtual(0).</summary>
    public void JoinOnRelay(IPEndPoint relay, uint room)
    {
        _relay = relay;
        _relayHost = false;
        _room = room;
        _relayNext = 0;
    }

    /// <summary>Réponses du relais, inscription renouvelée, demande d'entrée répétée jusqu'à la réponse.</summary>
    private void RelayPoll(double now)
    {
        if (_relay == null)
            return;
        while (_relayInbox.TryDequeue(out byte[]? p))
            try
            {
                using BinaryReader r = RelayProtocol.Reader(p, p.Length);
                switch (p[2])
                {
                    case RelayProtocol.Registered when _relayHost:
                        _room = r.ReadUInt32();
                        _token = r.ReadUInt32();
                        RelayReady = true;
                        RelayError = 0;
                        break;
                    case RelayProtocol.PeerKey when _relayHost && r.ReadUInt32() == _room:
                        {
                            uint peer = r.ReadUInt32();
                            _peerKeys[peer] = r.ReadUInt64();
                            break;
                        }
                    case RelayProtocol.Joined when !_relayHost && r.ReadUInt32() == _room:
                        _peer = r.ReadUInt32();
                        RelayReady = true;
                        break;
                    case RelayProtocol.Error:
                        {
                            byte code = r.ReadByte();
                            uint room = r.ReadUInt32();
                            if (room != _room && room != 0)
                                break;
                            RelayError = code;
                            if (_relayHost && code == RelayProtocol.ErrRoomGone)
                            {
                                // relais redémarré, ou partie retirée : elle se réinscrit (nouveau numéro)
                                _room = _token = 0;
                                RelayReady = false;
                                _relayNext = 0;
                            }
                            else if (!_relayHost)
                                RelayReady = false;
                            break;
                        }
                }
            }
            catch (Exception e) when (e is EndOfStreamException or IOException)
            {
            }
        if (now < _relayNext)
            return;
        if (_relayHost && Info != null)
        {
            _relayNext = now + RelayProtocol.RegisterEvery;
            byte[] info = Info();
            SendTo(_relay, RelayProtocol.Build(RelayProtocol.Register, w =>
            {
                w.Write(_room);
                w.Write(_token);
                w.Write(info);
            }));
        }
        else if (!_relayHost && !RelayReady && RelayError == 0)
        {
            _relayNext = now + 0.5;
            SendTo(_relay, RelayProtocol.Build(RelayProtocol.Join, w => w.Write(_room)));
        }
    }

    /// <summary>Envoi d'un paquet du jeu : directement, ou emballé pour le relais (adresse virtuelle).</summary>
    private void SendPacket(IPEndPoint to, byte[] p)
    {
        if (!IsVirtual(to))
        {
            SendTo(to, p);
            return;
        }
        if (_relay == null || !RelayReady)
            return;   // pas encore inscrit (ou entré) : le paquet fiable sera renvoyé
        SendTo(_relay, RelayProtocol.DataPacket(_room, _relayHost ? PeerOf(to) : _peer, p));
    }

    private void SendTo(IPEndPoint to, byte[] p)
    {
        try
        {
            _socket.SendTo(p, to);
        }
        catch (SocketException)
        {
        }
    }

    public Connection Connect(IPEndPoint ep)
    {
        if (!_links.TryGetValue(ep, out Connection? c))
            _links[ep] = c = new Connection(ep, Now);
        return c;
    }

    public void Drop(Connection c)
    {
        _links.Remove(c.EndPoint);
        c.Lost = true;
    }

    /// <summary>Envoie un message (fiable et ordonné).</summary>
    public void Send(Connection c, byte[] message)
    {
        if (c.Lost)
            return;
        if (c.Unacked.Count >= Window)
        {
            c.Waiting.Enqueue(message);
            return;
        }
        SendNow(c, message);
    }

    private void SendNow(Connection c, byte[] message)
    {
        uint seq = c.NextSend++;
        byte[] p = new byte[Header + message.Length];
        Buffer.BlockCopy(message, 0, p, Header, message.Length);
        p[0] = (byte)'O';
        p[1] = (byte)'F';
        p[2] = KindData;
        BitConverter.TryWriteBytes(p.AsSpan(3), seq);
        double now = Now;
        c.Unacked[seq] = (p, now, now);
        Transmit(c, p);
    }

    private void Transmit(Connection c, byte[] p)
    {
        BitConverter.TryWriteBytes(p.AsSpan(7), c.NextRecv);   // accusé : prochain numéro attendu
        c.AckPending = false;
        c.LastSent = Now;
        SendPacket(c.EndPoint, p);
    }

    private void SendRaw(IPEndPoint to, byte kind, byte[] body)
    {
        byte[] p = new byte[Header + body.Length];
        p[0] = (byte)'O';
        p[1] = (byte)'F';
        p[2] = kind;
        Buffer.BlockCopy(body, 0, p, Header, body.Length);
        SendPacket(to, p);
    }

    /// <summary>Question « qui es-tu ? » envoyée à un serveur de la liste.</summary>
    public static byte[] QueryPacket()
    {
        byte[] p = new byte[Header];
        p[0] = (byte)'O';
        p[1] = (byte)'F';
        p[2] = KindQuery;
        return p;
    }

    /// <summary>
    /// Réponse d'un serveur à la question (sa fiche : voir ServerInfo.Parse), quelle que soit sa version ; null si ce
    /// n'en est pas une.
    /// </summary>
    public static ServerInfo? ReadInfo(byte[] p)
    {
        if (p.Length <= Header || p[0] != (byte)'O' || p[1] != (byte)'F' || p[2] != KindInfo)
            return null;
        return ServerInfo.Parse(p, Header, p.Length - Header);
    }

    private void SendControl(Connection c, byte kind)
    {
        byte[] p = new byte[Header];
        p[0] = (byte)'O';
        p[1] = (byte)'F';
        p[2] = kind;
        Transmit(c, p);
    }

    /// <summary>
    /// À chaque image : paquets reçus, renvois, accusés, présence. Renvoie les messages arrivés (dans l'ordre) et les
    /// liaisons perdues.
    /// </summary>
    public (List<(Connection from, byte[] message)> received, List<Connection> lost) Poll()
    {
        List<(Connection, byte[])> received = [];
        List<Connection> lost = [];
        double now = Now;
        RelayPoll(now);
        while (_inbox.TryDequeue(out (IPEndPoint from, byte[] data) item))
        {
            if (item.data[2] == KindQuery)
            {
                // liste des serveurs : réponse directe, sans liaison
                if (Info != null)
                    SendRaw(item.from, KindInfo, Info());
                continue;
            }
            if (!_links.TryGetValue(item.from, out Connection? c))
            {
                // inconnu : seulement un premier message (numéro 0) vers un serveur
                if (!AcceptNew || item.data[2] != KindData || BitConverter.ToUInt32(item.data, 3) != 0)
                    continue;
                c = Connect(item.from);
            }
            c.LastHeard = now;
            uint ack = BitConverter.ToUInt32(item.data, 7);
            foreach (uint s in c.Unacked.Keys.Where(k => k < ack).ToList())
            {
                c.Ping = c.Ping * 0.8 + (now - c.Unacked[s].sent) * 0.2;
                c.Unacked.Remove(s);
            }
            while (c.Unacked.Count < Window && c.Waiting.Count > 0)
                SendNow(c, c.Waiting.Dequeue());
            if (item.data[2] != KindData)
                continue;
            uint seq = BitConverter.ToUInt32(item.data, 3);
            c.AckPending = true;
            if (seq < c.NextRecv || c.Early.ContainsKey(seq))
                continue;
            c.Early[seq] = item.data.AsSpan(Header).ToArray();
            while (c.Early.Remove(c.NextRecv, out byte[]? msg))
            {
                c.NextRecv++;
                received.Add((c, msg));
            }
        }
        foreach (Connection c in _links.Values.ToList())
        {
            if (now - c.LastHeard > Timeout)
            {
                Drop(c);
                lost.Add(c);
                continue;
            }
            foreach (KeyValuePair<uint, (byte[] packet, double sent, double first)> u in c.Unacked.ToList())
                if (now - u.Value.sent > Resend)
                {
                    c.Unacked[u.Key] = (u.Value.packet, now, u.Value.first);
                    Transmit(c, u.Value.packet);
                }
            if (c.AckPending)
                SendControl(c, KindAck);
            else if (now - c.LastSent > PingEvery)
                SendControl(c, KindPing);
        }
        return (received, lost);
    }

    /// <summary>Envoie tout ce qui attend encore (départ propre), au plus pendant le délai donné.</summary>
    public void Flush(double seconds)
    {
        double end = Now + seconds;
        while (Now < end && _links.Values.Any(c => c.Unacked.Count > 0))
        {
            Poll();
            Thread.Sleep(15);
        }
    }

    public void Dispose()
    {
        // relais : la partie est retirée de la liste tout de suite (le créateur), ou la place est libérée (le joueur)
        if (_relay != null && RelayReady)
            SendTo(_relay, _relayHost
                ? RelayProtocol.Build(RelayProtocol.Close, w =>
                {
                    w.Write(_room);
                    w.Write(_token);
                })
                : RelayProtocol.Build(RelayProtocol.Leave, w =>
                {
                    w.Write(_room);
                    w.Write(_peer);
                }));
        _closed = true;
        try
        {
            _socket.Close();
        }
        catch
        {
        }
    }
}
