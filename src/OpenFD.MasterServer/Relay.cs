using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

using OpenFD.Multiplayer;

namespace OpenFD.MasterServer;

/// <summary>
/// Le relais : une prise UDP, les parties inscrites, et la boucle qui répond aux paquets (voir RelayProtocol).
/// Un seul fil : chaque paquet est traité tout de suite, les parties et joueurs muets sont retirés deux fois par seconde.
/// Le relais ne lit jamais le contenu des paquets du jeu : il vérifie seulement qui les envoie, puis les fait suivre.
/// </summary>
public sealed class Relay : IDisposable
{
    private readonly RelayOptions _opt;
    private readonly Socket _socket;
    private readonly Dictionary<uint, Room> _rooms = [];
    private readonly RateLimiter _rate;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile bool _stop;
    private long _forwarded, _dropped;
    /// <summary>Sel des clés d'adresse (PeerKey) : tiré au démarrage, il ne quitte jamais le relais.</summary>
    private readonly byte[] _salt;
    /// <summary>
    /// Clé du relais (RelayOptions.KeyFile) : elle signe les jetons des créateurs et des joueurs. Après un redémarrage,
    /// un jeton bien signé rend la même partie, ou la même place, sans rien avoir enregistré.
    /// </summary>
    private readonly byte[] _key;
    /// <summary>Clé des biscuits (Challenge) : tirée au démarrage, elle ne quitte jamais le relais.</summary>
    private readonly byte[] _cookieKey = RandomNumberGenerator.GetBytes(32);

    public Relay(RelayOptions opt)
    {
        _opt = opt;
        _key = LoadKey(opt.KeyFile);
        _salt = Sign("sel", 0, 0).AsSpan(0, 16).ToArray();
        _rate = new RateLimiter(opt.RatePerSecond, opt.RateBurst);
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
        _socket.Bind(new IPEndPoint(IPAddress.Any, opt.Port));
        _socket.ReceiveTimeout = 500;
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>Clé du relais : lue dans son fichier, ou tirée (et écrite si un fichier est donné).</summary>
    private static byte[] LoadKey(string file)
    {
        if (file.Length == 0)
        {
            Console.WriteLine("Clé du relais tirée pour ce démarrage (--key-file : les parties en cours survivent à un redémarrage)");
            return RandomNumberGenerator.GetBytes(32);
        }
        try
        {
            if (File.Exists(file))
            {
                byte[] k = File.ReadAllBytes(file);
                if (k.Length >= 32)
                    return k;
            }
            byte[] key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(file, key);
            Console.WriteLine($"Clé du relais créée : {file}");
            return key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Clé du relais illisible ou impossible à écrire ({file} : {e.Message}) : clé tirée pour ce démarrage");
            return RandomNumberGenerator.GetBytes(32);
        }
    }

    /// <summary>Signature (HMAC avec la clé du relais) d'un genre de jeton, d'une partie et d'un joueur.</summary>
    private byte[] Sign(string kind, uint room, uint peer)
    {
        byte[] kindBytes = System.Text.Encoding.ASCII.GetBytes(kind);
        byte[] data = new byte[kindBytes.Length + 8];
        kindBytes.CopyTo(data, 0);
        BitConverter.TryWriteBytes(data.AsSpan(kindBytes.Length), room);
        BitConverter.TryWriteBytes(data.AsSpan(kindBytes.Length + 4), peer);
        return HMACSHA256.HashData(_key, data);
    }

    /// <summary>Jeton du créateur de la partie room.</summary>
    private ulong HostToken(uint room) => BitConverter.ToUInt64(Sign("hote", room, 0), 0);

    /// <summary>Jeton du joueur peer de la partie room.</summary>
    private ulong PeerToken(uint room, uint peer) => BitConverter.ToUInt64(Sign("joueur", room, peer), 0);

    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public void Stop() => _stop = true;

    /// <summary>Boucle principale, jusqu'à Stop.</summary>
    public void Run()
    {
        byte[] buf = new byte[65536];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        double nextClean = 0, nextStats = 60;
        Log($"Relais OpenFD à l'écoute sur le port UDP {LocalPort}");
        while (!_stop)
        {
            int n = 0;
            try
            {
                n = _socket.ReceiveFrom(buf, ref any);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            double now = Now;
            if (n > 0)
                try
                {
                    Handle((IPEndPoint)any, buf, n, now);
                }
                catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException)
                {
                    _dropped++;   // paquet mal formé
                }
            if (now >= nextClean)
            {
                nextClean = now + 0.5;
                Cleanup(now);
            }
            if (now >= nextStats)
            {
                nextStats = now + 60;
                Log($"{_rooms.Count} partie(s), {_rooms.Values.Sum(r => r.Peers.Count)} joueur(s) relayé(s), {_forwarded} paquet(s) transmis, {_dropped} ignoré(s)");
            }
        }
    }

    private void Handle(IPEndPoint from, byte[] buf, int n, double now)
    {
        if (n > RelayProtocol.MaxPacket || !RelayProtocol.Is(buf.AsSpan(0, n)) || !_rate.Allow(from.Address, now))
        {
            _dropped++;
            return;
        }
        byte type = buf[2];
        if (_opt.Verbose)
            Log($"{from} : type {type}, {n} octets");
        switch (type)
        {
            case RelayProtocol.Data:
                Forward(from, buf, n, now);
                break;
            case RelayProtocol.Register:
                Register(from, buf, n, now);
                break;
            case RelayProtocol.ListQuery:
                {
                    // demande trop courte : ignorée (la réponse serait plus grosse qu'elle)
                    if (n < RelayProtocol.MinListQuery)
                    {
                        _dropped++;
                        break;
                    }
                    using BinaryReader r = RelayProtocol.Reader(buf, n);
                    SendList(from, r.ReadUInt16(), now);
                    break;
                }
            case RelayProtocol.Join:
                {
                    using BinaryReader r = RelayProtocol.Reader(buf, n);
                    uint room = r.ReadUInt32();
                    ulong cookie = r.ReadUInt64();
                    uint peer = r.ReadUInt32();
                    ulong peerToken = r.ReadUInt64();
                    if (CheckCookie(from, cookie))
                        JoinRoom(from, room, peer, peerToken, now);
                    break;
                }
            case RelayProtocol.Kick:
                {
                    using BinaryReader r = RelayProtocol.Reader(buf, n);
                    uint room = r.ReadUInt32();
                    ulong token = r.ReadUInt64();
                    uint peer = r.ReadUInt32();
                    bool ban = r.ReadByte() != 0;
                    ulong key = r.ReadUInt64();
                    if (!_rooms.TryGetValue(room, out Room? rm) || rm.Token != token || !rm.Host.Equals(from))
                        break;
                    // le joueur a pu déjà sortir (Leave) : la clé donnée par le créateur suffit pour le bannir
                    if (rm.Peers.Remove(peer, out RelayPeer? p))
                    {
                        key = KeyOf(p.EndPoint.Address);
                        Log($"Partie {room} : joueur {peer} expulsé par le créateur");
                    }
                    if (ban && key != 0 && rm.Banned.Count < 1000 && rm.Banned.Add(key))
                        Log($"Partie {room} : une adresse bannie (mot de passe faux trop de fois)");
                    break;
                }
            case RelayProtocol.Leave:
                {
                    using BinaryReader r = RelayProtocol.Reader(buf, n);
                    uint room = r.ReadUInt32(), peer = r.ReadUInt32();
                    if (_rooms.TryGetValue(room, out Room? rm) && rm.Peers.TryGetValue(peer, out RelayPeer? p) && p.EndPoint.Equals(from))
                        rm.Peers.Remove(peer);
                    break;
                }
            case RelayProtocol.Close:
                {
                    using BinaryReader r = RelayProtocol.Reader(buf, n);
                    uint room = r.ReadUInt32();
                    ulong token = r.ReadUInt64();
                    if (_rooms.TryGetValue(room, out Room? rm) && rm.Token == token)
                    {
                        _rooms.Remove(room);
                        Log($"Partie {room} fermée par son créateur");
                    }
                    break;
                }
            default:
                _dropped++;
                break;
        }
    }

    /// <summary>
    /// Inscription ou mise à jour d'une partie. Partie inconnue (relais redémarré, ou retirée) avec un jeton bien signé :
    /// recréée sous le même numéro (ses joueurs y retrouvent leur place) ; sinon, une nouvelle partie.
    /// </summary>
    private void Register(IPEndPoint from, byte[] buf, int n, double now)
    {
        using BinaryReader r = RelayProtocol.Reader(buf, n);
        uint id = r.ReadUInt32();
        ulong token = r.ReadUInt64();
        if (!CheckCookie(from, r.ReadUInt64()))
            return;
        int infoLen = n - RelayProtocol.Header - 20;
        if (infoLen > RelayProtocol.MaxInfo)
        {
            Send(from, RelayProtocol.Build(RelayProtocol.Error, w =>
            {
                w.Write(RelayProtocol.ErrInfoTooLarge);
                w.Write(id);
            }));
            return;
        }
        byte[] info = buf.AsSpan(RelayProtocol.Header + 20, infoLen).ToArray();
        if (!_rooms.TryGetValue(id, out Room? room) || room.Token != token)
        {
            if (_rooms.Count >= _opt.MaxRooms || _rooms.Values.Count(x => x.Host.Address.Equals(from.Address)) >= _opt.MaxRoomsPerIp)
            {
                Send(from, RelayProtocol.Build(RelayProtocol.Error, w =>
                {
                    w.Write(RelayProtocol.ErrTooManyRooms);
                    w.Write(id);
                }));
                return;
            }
            bool resume = id != 0 && !_rooms.ContainsKey(id) && token == HostToken(id);
            uint newId = resume ? id : NewRoomId();
            room = new Room { Id = newId, Token = HostToken(newId), Host = from };
            _rooms[room.Id] = room;
            Log(resume ? $"Partie {room.Id} reprise par {from} (relais redémarré, ou partie retirée)" : $"Partie {room.Id} créée par {from}");
        }
        room.Host = from;   // le créateur a pu changer d'adresse (réseau mobile)
        room.Info = info;
        room.LastSeen = now;
        Send(from, RelayProtocol.Build(RelayProtocol.Registered, w =>
        {
            w.Write(room.Id);
            w.Write(room.Token);
        }));
    }

    /// <summary>
    /// Biscuit de l'adresse : signé avec la clé du relais, il change chaque minute (celui de la minute d'avant est encore
    /// bon). Faux ou absent : le relais envoie le bon (Challenge) et ne fait rien d'autre.
    /// </summary>
    private bool CheckCookie(IPEndPoint from, ulong cookie)
    {
        long minute = (long)(_clock.Elapsed.TotalSeconds / 60);
        if (cookie != 0 && (cookie == CookieOf(from, minute) || cookie == CookieOf(from, minute - 1)))
            return true;
        ulong fresh = CookieOf(from, minute);
        Send(from, RelayProtocol.Build(RelayProtocol.Challenge, w => w.Write(fresh)));
        return false;
    }

    private ulong CookieOf(IPEndPoint ep, long minute)
    {
        byte[] ip = ep.Address.GetAddressBytes();
        byte[] data = new byte[ip.Length + 4 + 8];
        ip.CopyTo(data, 0);
        BitConverter.TryWriteBytes(data.AsSpan(ip.Length), ep.Port);
        BitConverter.TryWriteBytes(data.AsSpan(ip.Length + 4), minute);
        ulong c = BitConverter.ToUInt64(HMACSHA256.HashData(_cookieKey, data), 0);
        return c == 0 ? 1 : c;
    }

    private uint NewRoomId()
    {
        uint id;
        do
            id = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
        while (_rooms.ContainsKey(id));
        return id;
    }

    /// <summary>Liste des parties, par pages qui tiennent dans un paquet.</summary>
    private void SendList(IPEndPoint to, ushort page, double now)
    {
        List<Room> rooms = [.. _rooms.Values.Where(x => now - x.LastSeen < RelayProtocol.RoomTimeout && x.Info.Length > 0).OrderBy(x => x.Id)];
        List<List<Room>> pages = [[]];
        int size = 0;
        const int Budget = 1100;
        foreach (Room x in rooms)
        {
            int one = 6 + x.Info.Length;
            if (size + one > Budget && pages[^1].Count > 0)
            {
                pages.Add([]);
                size = 0;
            }
            pages[^1].Add(x);
            size += one;
        }
        int p = Math.Min(page, pages.Count - 1);
        Send(to, RelayProtocol.Build(RelayProtocol.List, w =>
        {
            w.Write((ushort)p);
            w.Write((ushort)pages.Count);
            w.Write((byte)pages[p].Count);
            foreach (Room x in pages[p])
            {
                w.Write(x.Id);
                w.Write((ushort)x.Info.Length);
                w.Write(x.Info);
            }
        }));
    }

    /// <summary>Un joueur entre dans une salle : il reçoit son numéro (le même s'il redemande depuis la même adresse).</summary>
    private void JoinRoom(IPEndPoint from, uint id, uint peerId, ulong peerToken, double now)
    {
        if (!_rooms.TryGetValue(id, out Room? room))
        {
            SendError(from, RelayProtocol.ErrRoomGone, id);
            return;
        }
        if (room.Banned.Contains(KeyOf(from.Address)))
        {
            SendError(from, RelayProtocol.ErrBanned, id);
            return;
        }
        RelayPeer? peer = room.Peers.Values.FirstOrDefault(p => p.EndPoint.Equals(from));
        if (peer == null && peerId != 0 && peerToken == PeerToken(id, peerId) && (room.Peers.ContainsKey(peerId) || room.Peers.Count < RelayProtocol.MaxPeers))
        {
            // jeton bien signé : le joueur retrouve sa place (relais redémarré, ou sa box a changé de port)
            if (!room.Peers.TryGetValue(peerId, out peer))
            {
                peer = new RelayPeer { Id = peerId, EndPoint = from };
                room.Peers[peerId] = peer;
                room.NextPeer = Math.Max(room.NextPeer, peerId + 1);
            }
            peer.EndPoint = from;
            Log($"Partie {id} : joueur {peerId} ({from}) a retrouvé sa place");
        }
        if (peer == null)
        {
            // salle pleine, ou trop de places prises depuis cette adresse
            if (room.Peers.Count >= RelayProtocol.MaxPeers || room.Peers.Values.Count(p => p.EndPoint.Address.Equals(from.Address)) >= RelayProtocol.MaxPeersPerIp)
            {
                SendError(from, RelayProtocol.ErrRoomFull, id);
                return;
            }
            peer = new RelayPeer { Id = room.NextPeer++, EndPoint = from };
            room.Peers[peer.Id] = peer;
            Log($"Partie {id} : joueur {peer.Id} ({from}) entré");
        }
        peer.LastSeen = now;
        // le créateur apprend d'abord la clé de l'adresse du joueur, puis le joueur peut parler
        Send(room.Host, RelayProtocol.Build(RelayProtocol.PeerKey, w =>
        {
            w.Write(id);
            w.Write(peer.Id);
            w.Write(KeyOf(from.Address));
        }));
        ulong token = PeerToken(id, peer.Id);
        Send(from, RelayProtocol.Build(RelayProtocol.Joined, w =>
        {
            w.Write(id);
            w.Write(peer.Id);
            w.Write(token);
        }));
    }

    /// <summary>Clé d'une adresse Internet : empreinte salée (la même adresse donne la même clé tant que le relais tourne).</summary>
    private ulong KeyOf(IPAddress address)
    {
        byte[] ip = address.GetAddressBytes();
        byte[] data = new byte[_salt.Length + ip.Length];
        _salt.CopyTo(data, 0);
        ip.CopyTo(data, _salt.Length);
        return BitConverter.ToUInt64(SHA256.HashData(data), 0);
    }

    /// <summary>Paquet du jeu : du créateur vers un joueur, ou d'un joueur vers le créateur (le numéro dit lequel).</summary>
    private void Forward(IPEndPoint from, byte[] buf, int n, double now)
    {
        if (n < RelayProtocol.Header + 8)
        {
            _dropped++;
            return;
        }
        uint id = BitConverter.ToUInt32(buf, 3), peerId = BitConverter.ToUInt32(buf, 7);
        if (!_rooms.TryGetValue(id, out Room? room))
        {
            SendError(from, RelayProtocol.ErrRoomGone, id);
            return;
        }
        ReadOnlySpan<byte> payload = buf.AsSpan(RelayProtocol.Header + 8, n - RelayProtocol.Header - 8);
        if (room.Host.Equals(from))
        {
            // créateur → joueur peerId : le joueur reçoit le paquet comme venant du numéro 0 (le créateur)
            room.LastSeen = now;
            if (room.Peers.TryGetValue(peerId, out RelayPeer? to))
            {
                Send(to.EndPoint, RelayProtocol.DataPacket(id, 0, payload));
                _forwarded++;
            }
            return;
        }
        if (!room.Peers.TryGetValue(peerId, out RelayPeer? p) || !p.EndPoint.Equals(from))
        {
            // ni le créateur ni ce joueur à cette adresse (relais redémarré, box qui a changé de port) : il le saura,
            // et redemandera sa place avec son jeton
            _dropped++;
            SendError(from, RelayProtocol.ErrRoomGone, id);
            return;
        }
        p.LastSeen = now;
        Send(room.Host, RelayProtocol.DataPacket(id, peerId, payload));
        _forwarded++;
    }

    private void SendError(IPEndPoint to, byte code, uint room) => Send(to, RelayProtocol.Build(RelayProtocol.Error, w =>
    {
        w.Write(code);
        w.Write(room);
    }));

    private void Send(IPEndPoint to, byte[] p)
    {
        try
        {
            _socket.SendTo(p, to);
        }
        catch (SocketException)
        {
        }
    }

    /// <summary>Parties dont le créateur ne donne plus de nouvelles, joueurs muets.</summary>
    private void Cleanup(double now)
    {
        foreach (Room room in _rooms.Values.Where(x => now - x.LastSeen > RelayProtocol.RoomKeep).ToList())
        {
            _rooms.Remove(room.Id);
            Log($"Partie {room.Id} retirée (créateur sans nouvelles)");
        }
        foreach (Room room in _rooms.Values)
            foreach (RelayPeer p in room.Peers.Values.Where(p => now - p.LastSeen > RelayProtocol.PeerTimeout).ToList())
                room.Peers.Remove(p.Id);
        _rate.Cleanup(now);
    }

    private static void Log(string text) => Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}");

    public void Dispose()
    {
        _stop = true;
        try
        {
            _socket.Close();
        }
        catch
        {
        }
    }
}
