using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace OpenFD.Multiplayer;

/// <summary>
/// Point d'échange UDP : une prise, un fil qui reçoit les paquets, et les liaisons avec les autres joueurs.
/// Paquet : « OF », type (1 message fiable, 2 accusé seul, 3 présence, 4 question « qui es-tu ? » de la liste des
/// serveurs, 5 réponse du serveur, 6 morceau d'un gros message), numéro, accusé (prochain numéro attendu), message.
/// Un message plus gros que Chunk part en morceaux (type 6), le dernier en type 1 : ils arrivent dans l'ordre, et sont
/// recollés à l'arrivée.
/// </summary>
public sealed class NetTransport : IDisposable
{
    private const byte KindData = 1, KindAck = 2, KindPing = 3, KindQuery = 4, KindInfo = 5, KindFragment = 6;
    private const int Header = 11, Window = 128;
    private const double Timeout = 15, PingEvery = 1;
    /// <summary>Renvoi sans accusé : ping × 1,5 + 50 ms (entre 0,1 et 1 s ; 0,2 s tant que le ping n'est pas mesuré), doublé à chaque renvoi (au plus MaxResend).</summary>
    private const double FirstResend = 0.2, MinResend = 0.1, MaxResend = 1.0;
    /// <summary>
    /// Serveur : liaisons au plus avec des inconnus qui n'ont pas encore été acceptés (Hello) ; un inconnu non accepté
    /// au bout de PendingTimeout est retiré.
    /// </summary>
    private const int MaxPending = 16;
    private const double PendingTimeout = 10;
    /// <summary>
    /// Taille d'un morceau : un paquet d'au plus 1 200 octets avec l'en-tête du relais (il passe aussi sur les liaisons
    /// à MTU réduite : VPN, 4G). Un message plus gros part en plusieurs morceaux.
    /// </summary>
    public const int Chunk = 1200 - RelayProtocol.Header - 8 - Header;
    /// <summary>Taille maximale d'un message recollé : au-delà, la liaison est coupée (mémoire bornée).</summary>
    private const int MaxReassembled = 1 << 20;
    /// <summary>Question « qui es-tu ? » : complétée par des zéros jusqu'à cette taille (la réponse, une fiche, n'est jamais plus grosse).</summary>
    private const int QuerySize = Header + RelayProtocol.MaxInfo;

    private readonly Socket _socket;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<(IPEndPoint from, byte[] data)> _inbox = new();
    private readonly Dictionary<IPEndPoint, Connection> _links = [];
    /// <summary>Reçu pendant Flush : rendu par le Poll suivant.</summary>
    private readonly List<(Connection from, byte[] message)> _held = [];
    private readonly List<Connection> _heldLost = [];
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
    private uint _room, _peer;
    /// <summary>Jetons donnés par le relais : celui de la partie (créateur), celui de la place (joueur).</summary>
    private ulong _token, _peerToken;
    /// <summary>Biscuit donné par le relais (Challenge), renvoyé dans Register et Join ; 0 : pas encore.</summary>
    private ulong _cookie;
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
                    case RelayProtocol.Challenge:
                        // le relais vérifie notre adresse : on recommence tout de suite avec son biscuit
                        _cookie = r.ReadUInt64();
                        _relayNext = 0;
                        break;
                    case RelayProtocol.Registered when _relayHost:
                        _room = r.ReadUInt32();
                        _token = r.ReadUInt64();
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
                        _peerToken = r.ReadUInt64();
                        RelayReady = true;
                        break;
                    case RelayProtocol.Error:
                        {
                            byte code = r.ReadByte();
                            uint room = r.ReadUInt32();
                            if (room != _room && room != 0)
                                break;
                            if (code == RelayProtocol.ErrRoomGone && (_relayHost || _peer != 0))
                            {
                                // relais redémarré (ou box qui a changé de port) : on se réinscrit, ou on redemande sa
                                // place, avec son jeton ; la partie et les places sont rendues sous les mêmes numéros
                                RelayReady = false;
                                _relayNext = 0;
                                break;
                            }
                            RelayError = code;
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
                w.Write(_cookie);
                w.Write(info);
            }));
        }
        else if (!_relayHost && !RelayReady && RelayError == 0)
        {
            _relayNext = now + 0.5;
            SendTo(_relay, RelayProtocol.Build(RelayProtocol.Join, w =>
            {
                w.Write(_room);
                w.Write(_cookie);
                w.Write(_peer);
                w.Write(_peerToken);
            }));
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

    /// <summary>
    /// Ferme une liaison sans attendre : ce qui lui est déjà envoyé (un refus) part encore, puis elle est retirée dès que
    /// tout est acquitté, ou au bout de seconds. Ses messages ne sont plus lus, et sa perte n'est pas signalée.
    /// </summary>
    public void CloseAfter(Connection c, double seconds)
    {
        if (c.Closing == 0)
            c.Closing = Now + seconds;
    }

    /// <summary>Délai avant de renvoyer un paquet sans accusé, d'après le ping et le nombre de renvois déjà faits.</summary>
    private static double ResendDelay(Connection c, int tries)
    {
        double d = c.PingKnown ? Math.Clamp(c.Ping * 1.5 + 0.05, MinResend, MaxResend) : FirstResend;
        return Math.Min(d * (1 << Math.Min(tries, 4)), MaxResend);
    }

    public void Drop(Connection c)
    {
        // créateur sur le relais : la place du joueur y est libérée (et son adresse bannie de la salle si Ban)
        if (_relayHost && _relay != null && RelayReady && IsVirtual(c.EndPoint) && _links.ContainsKey(c.EndPoint))
        {
            uint peer = PeerOf(c.EndPoint);
            ulong key = _peerKeys.TryGetValue(peer, out ulong k) ? k : 0;
            SendTo(_relay, RelayProtocol.Build(RelayProtocol.Kick, w =>
            {
                w.Write(_room);
                w.Write(_token);
                w.Write(peer);
                w.Write((byte)(c.Ban ? 1 : 0));
                w.Write(key);
            }));
            _peerKeys.Remove(peer);
        }
        _links.Remove(c.EndPoint);
        c.Lost = true;
    }

    /// <summary>Envoie un message (fiable et ordonné) ; un gros message part en morceaux.</summary>
    public void Send(Connection c, byte[] message)
    {
        if (c.Lost)
            return;
        if (message.Length <= Chunk)
        {
            Queue(c, message, KindData);
            return;
        }
        for (int at = 0; at < message.Length; at += Chunk)
        {
            int len = Math.Min(Chunk, message.Length - at);
            Queue(c, message.AsSpan(at, len).ToArray(), at + len < message.Length ? KindFragment : KindData);
        }
    }

    private void Queue(Connection c, byte[] message, byte kind)
    {
        if (c.Unacked.Count >= Window)
        {
            c.Waiting.Enqueue((message, kind));
            return;
        }
        SendNow(c, message, kind);
    }

    private void SendNow(Connection c, byte[] message, byte kind)
    {
        uint seq = c.NextSend++;
        byte[] p = new byte[Header + message.Length];
        Buffer.BlockCopy(message, 0, p, Header, message.Length);
        p[0] = (byte)'O';
        p[1] = (byte)'F';
        p[2] = kind;
        BitConverter.TryWriteBytes(p.AsSpan(3), seq);
        double now = Now;
        c.Unacked[seq] = (p, now, 0);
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
        byte[] p = new byte[QuerySize];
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
        List<(Connection, byte[])> received = [.. _held];
        List<Connection> lost = [.. _heldLost];
        _held.Clear();
        _heldLost.Clear();
        double now = Now;
        RelayPoll(now);
        while (_inbox.TryDequeue(out (IPEndPoint from, byte[] data) item))
        {
            if (item.data[2] == KindQuery)
            {
                // liste des serveurs : réponse directe, sans liaison ; seulement à une question au moins aussi grosse
                // que la réponse (une adresse UDP se falsifie : on ne doit pas servir à inonder quelqu'un d'autre)
                if (Info != null)
                {
                    byte[] info = Info();
                    if (item.data.Length >= Header + info.Length)
                        SendRaw(item.from, KindInfo, info);
                }
                continue;
            }
            if (!_links.TryGetValue(item.from, out Connection? c))
            {
                // inconnu : seulement un premier message (numéro 0) vers un serveur
                if (!AcceptNew || item.data[2] != KindData || BitConverter.ToUInt32(item.data, 3) != 0)
                    continue;
                // trop d'inconnus pas encore acceptés : les nouveaux attendent qu'une place se libère
                if (_links.Values.Count(x => x.PlayerId == 0) >= MaxPending)
                    continue;
                c = Connect(item.from);
            }
            c.LastHeard = now;
            uint ack = BitConverter.ToUInt32(item.data, 7);
            foreach (uint s in c.Unacked.Keys.Where(k => k < ack).ToList())
            {
                // ping : seulement sur un paquet jamais renvoyé (sinon, on ne sait pas lequel des envois est arrivé)
                if (c.Unacked[s].tries == 0)
                {
                    double rtt = now - c.Unacked[s].sent;
                    c.Ping = c.PingKnown ? c.Ping * 0.8 + rtt * 0.2 : rtt;
                    c.PingKnown = true;
                }
                c.Unacked.Remove(s);
            }
            while (c.Unacked.Count < Window && c.Waiting.Count > 0)
            {
                (byte[] message, byte kind) w = c.Waiting.Dequeue();
                SendNow(c, w.message, w.kind);
            }
            if (item.data[2] != KindData && item.data[2] != KindFragment)
                continue;
            uint seq = BitConverter.ToUInt32(item.data, 3);
            c.AckPending = true;
            // au-delà de la fenêtre d'envoi : jamais envoyé par un vrai joueur, ignoré (la mémoire reste bornée)
            if (seq < c.NextRecv || seq >= c.NextRecv + Window || c.Early.ContainsKey(seq))
                continue;
            if (c.Closing != 0)
            {
                c.NextRecv = seq + 1;   // liaison en fermeture : accusé, mais rien n'est lu
                continue;
            }
            // gardé avec son type (morceau ou message entier)
            byte[] kept = new byte[1 + item.data.Length - Header];
            kept[0] = item.data[2];
            item.data.AsSpan(Header).CopyTo(kept.AsSpan(1));
            c.Early[seq] = kept;
            while (c.Early.Remove(c.NextRecv, out byte[]? part))
            {
                c.NextRecv++;
                if (part[0] == KindFragment)
                {
                    // morceau : recollé avec les suivants, jusqu'au dernier (message entier)
                    c.Partial.AddRange(part.AsSpan(1).ToArray());
                    if (c.Partial.Count > MaxReassembled)
                    {
                        Drop(c);
                        lost.Add(c);
                        break;
                    }
                    continue;
                }
                byte[] msg;
                if (c.Partial.Count > 0)
                {
                    c.Partial.AddRange(part.AsSpan(1).ToArray());
                    msg = [.. c.Partial];
                    c.Partial.Clear();
                }
                else
                    msg = part.AsSpan(1).ToArray();
                received.Add((c, msg));
            }
        }
        foreach (Connection c in _links.Values.ToList())
        {
            // en fermeture : retirée quand le refus est acquitté, ou à l'heure dite ; sans le signaler
            if (c.Closing != 0 && (c.Unacked.Count == 0 || now > c.Closing))
            {
                Drop(c);
                continue;
            }
            // serveur : un inconnu qui ne s'est pas présenté (Hello accepté) à temps est retiré
            if (AcceptNew && c.PlayerId == 0 && c.Closing == 0 && now - c.Created > PendingTimeout)
            {
                Drop(c);
                continue;
            }
            if (now - c.LastHeard > Timeout)
            {
                Drop(c);
                lost.Add(c);
                continue;
            }
            foreach (KeyValuePair<uint, (byte[] packet, double sent, int tries)> u in c.Unacked.ToList())
                if (now - u.Value.sent > ResendDelay(c, u.Value.tries))
                {
                    c.Unacked[u.Key] = (u.Value.packet, now, u.Value.tries + 1);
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
            // ce qui arrive pendant l'attente est gardé pour le Poll suivant (rien n'est perdu)
            (List<(Connection from, byte[] message)> received, List<Connection> lost) = Poll();
            _held.AddRange(received);
            _heldLost.AddRange(lost);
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
