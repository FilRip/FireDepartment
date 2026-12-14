using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace OpenFD.Multiplayer;

/// <summary>
/// Listes des serveurs (onglets de l'écran multijoueur) :
/// <list type="bullet">
/// <item>« LAN » : question en diffusion sur le réseau local ;</item>
/// <item>« IP » : une page web donne les adresses (« Liste : » puis une adresse IP par ligne) ; chaque adresse est
/// interrogée sur le port UDP du jeu, et seules celles qui répondent sont gardées. Un serveur créé s'inscrit sur la
/// liste par add.php ;</item>
/// <item>« Internet » : la liste tenue par le relais (OpenFD.MasterServer), qu'on rejoint par lui.</item>
/// </list>
/// </summary>
public static class ServerDirectory
{
    public const string ListUrl = "http://ptreille.free.fr/OpenFD";
    public const string AddUrl = "http://ptreille.free.fr/OpenFD/add.php?addressip=";
    private const string ListHead = "Liste :";

    /// <summary>
    /// Adresses de la liste ; error : la page n'a pas pu être lue, ou ne commence pas par « Liste : » (alors c'est son
    /// texte, un message d'erreur).
    /// </summary>
    public static async Task<(List<string> addresses, string? error)> FetchAsync()
    {
        string page;
        try
        {
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
            page = await http.GetStringAsync(ListUrl);
        }
        catch (Exception e)
        {
            return (new List<string>(), e.Message);
        }
        // la page peut être en texte simple ou en HTML : balises enlevées (<br> et <p> = fin de ligne)
        string text = Regex.Replace(page, @"<\s*(br|/p|p|/div|div|/li|li)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]*>", "");
        text = WebUtility.HtmlDecode(text).Replace("\r", "").TrimStart('﻿', ' ', '\t', '\n');
        if (!text.StartsWith(ListHead, StringComparison.OrdinalIgnoreCase))
            return (new List<string>(), page.Trim());
        List<string> res = [];
        foreach (string raw in text[ListHead.Length..].Split('\n', ' ', '\t'))
        {
            string a = raw.Trim().TrimEnd(';', ',');
            if (a.Length > 0 && IPAddress.TryParse(a, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetwork && !res.Contains(a))
                res.Add(a);
        }
        return (res, null);
    }

    /// <summary>
    /// Interroge le serveur sur le port UDP du jeu (le serveur répond par sa partie) ; null s'il ne répond pas à temps.
    /// </summary>
    public static async Task<ServerInfo?> QueryAsync(string address, int timeoutMs = 1500)
    {
        try
        {
            IPEndPoint ep = new(IPAddress.Parse(address), NetProtocol.Port);
            using UdpClient udp = new(AddressFamily.InterNetwork);
            if (OperatingSystem.IsWindows())
                try
                {
                    // Windows : un port fermé renvoie une erreur qui ferait échouer la réception ; on l'ignore
                    udp.Client.IOControl(-1744830452, [0, 0, 0, 0], null);
                }
                catch
                {
                }
            byte[] query = NetTransport.QueryPacket();
            Stopwatch sw = Stopwatch.StartNew();
            using CancellationTokenSource cts = new(timeoutMs);
            // deux envois (un paquet UDP peut se perdre)
            await udp.SendAsync(query, query.Length, ep);
            bool resent = false;
            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try
                {
                    // premier tiers du délai sans réponse : la question est renvoyée une fois
                    using CancellationTokenSource first = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    if (!resent)
                        first.CancelAfter(timeoutMs / 3);
                    r = await udp.ReceiveAsync(first.Token);
                }
                catch (OperationCanceledException)
                {
                    if (cts.IsCancellationRequested)
                        return null;
                    resent = true;
                    await udp.SendAsync(query, query.Length, ep);
                    continue;
                }
                catch (SocketException)
                {
                    continue;
                }
                if (!r.RemoteEndPoint.Address.Equals(ep.Address) || NetTransport.ReadInfo(r.Buffer) is not { } info)
                    continue;
                info.Address = address;
                info.Ping = (int)sw.ElapsedMilliseconds;
                return info;
            }
        }
        catch
        {
        }
        return null;
    }

    /// <summary>
    /// Onglet « IP » : les serveurs de la page web qui répondent, dans son ordre. error : la page n'a pas pu être lue.
    /// Une adresse de la page qui est notre propre adresse publique ne répond pas d'ici (la plupart des box ne renvoient
    /// pas vers l'intérieur ce qui est adressé à leur adresse publique) : à sa place viennent les serveurs du réseau
    /// local, avec leur adresse locale (celle qui sert à les rejoindre d'ici).
    /// </summary>
    public static async Task<(List<ServerInfo> servers, string? error)> IpListAsync()
    {
        Task<List<ServerInfo>> lan = LanAsync();
        Task<string?> wan = NetAddresses.WanAsync();
        (List<string> addresses, string? error) = await FetchAsync();
        ServerInfo?[] found = error != null ? [] : await Task.WhenAll(addresses.Select(a => QueryAsync(a)));
        string? mine = await wan;
        List<ServerInfo> local = await lan;
        List<ServerInfo> res = [];
        for (int i = 0; i < found.Length; i++)
            if (found[i] is { } s)
                res.Add(s);
            else if (mine != null && addresses[i] == mine)
                foreach (ServerInfo l in local.Where(l => !res.Any(r => r.Address == l.Address)))
                {
                    l.Lan = true;
                    res.Add(l);
                }
        return (res, error);
    }

    /// <summary>Onglet « LAN » : les serveurs du réseau local (jamais d'erreur : liste vide s'il n'y en a pas).</summary>
    public static async Task<(List<ServerInfo> servers, string? error)> LanListAsync() => (await LanAsync(), null);

    /// <summary>
    /// Onglet « Internet » : les parties inscrites sur le relais (address : « hôte » ou « hôte:port »), page par page.
    /// Ping : le temps de réponse du relais. error : relais introuvable ou muet.
    /// </summary>
    public static async Task<(List<ServerInfo> servers, string? error)> RelayListAsync(string address, int timeoutMs = 2500)
    {
        List<ServerInfo> res = [];
        IPEndPoint relay;
        try
        {
            relay = await Task.Run(() => NetSession.Resolve(address, RelayProtocol.Port));
        }
        catch (Exception e)
        {
            return (res, e.Message);
        }
        try
        {
            using UdpClient udp = new(AddressFamily.InterNetwork);
            if (OperatingSystem.IsWindows())
                try
                {
                    udp.Client.IOControl(-1744830452, [0, 0, 0, 0], null);
                }
                catch
                {
                }
            int pages = 1;
            for (int page = 0; page < pages && page < 64; page++)
            {
                // complétée par des zéros : le relais ne répond qu'à une demande au moins aussi grosse que la réponse
                byte[] query = RelayProtocol.Build(RelayProtocol.ListQuery, w =>
                {
                    w.Write((ushort)page);
                    w.Write(new byte[RelayProtocol.MinListQuery - RelayProtocol.Header - 2]);
                });
                byte[]? answer = null;
                Stopwatch sw = Stopwatch.StartNew();
                // la question est renvoyée deux fois au plus (un paquet UDP peut se perdre)
                for (int attempt = 0; attempt < 3 && answer == null; attempt++)
                {
                    await udp.SendAsync(query, query.Length, relay);
                    using CancellationTokenSource cts = new(timeoutMs / 3);
                    try
                    {
                        while (answer == null)
                        {
                            UdpReceiveResult r = await udp.ReceiveAsync(cts.Token);
                            if (r.RemoteEndPoint.Equals(relay) && r.Buffer.Length >= RelayProtocol.Header + 5 && RelayProtocol.Is(r.Buffer) && r.Buffer[2] == RelayProtocol.List
                                && BitConverter.ToUInt16(r.Buffer, 3) == page)
                                answer = r.Buffer;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (SocketException)
                    {
                    }
                }
                if (answer == null)
                    return (res, page == 0 ? "relais muet" : null);
                int ping = (int)sw.ElapsedMilliseconds;
                using BinaryReader rd = RelayProtocol.Reader(answer, answer.Length);
                rd.ReadUInt16();
                pages = rd.ReadUInt16();
                int count = rd.ReadByte();
                for (int i = 0; i < count; i++)
                {
                    uint room = rd.ReadUInt32();
                    int len = rd.ReadUInt16();
                    int at = (int)rd.BaseStream.Position + RelayProtocol.Header;
                    rd.BaseStream.Position += len;
                    if (ServerInfo.Parse(answer, at, len) is { } s)
                    {
                        s.RoomId = room;
                        s.Ping = ping;
                        res.Add(s);
                    }
                }
            }
        }
        catch (Exception e)
        {
            return (res, e.Message);
        }
        return (res, null);
    }

    /// <summary>
    /// Serveurs du réseau local : une seule question envoyée en diffusion (adresse de diffusion de chaque carte réseau,
    /// et 255.255.255.255) sur le port UDP du jeu ; tous les serveurs qui l'entendent répondent.
    /// </summary>
    public static async Task<List<ServerInfo>> LanAsync(int timeoutMs = 1000)
    {
        List<ServerInfo> res = [];
        try
        {
            using UdpClient udp = new(AddressFamily.InterNetwork) { EnableBroadcast = true };
            if (OperatingSystem.IsWindows())
                try
                {
                    udp.Client.IOControl(-1744830452, [0, 0, 0, 0], null);
                }
                catch
                {
                }
            byte[] query = NetTransport.QueryPacket();
            List<IPAddress> targets = BroadcastAddresses();
            Stopwatch sw = Stopwatch.StartNew();
            async Task SendAll()
            {
                foreach (IPAddress b in targets)
                    try
                    {
                        await udp.SendAsync(query, query.Length, new IPEndPoint(b, NetProtocol.Port));
                    }
                    catch
                    {
                    }
            }
            await SendAll();
            bool resent = false;
            using CancellationTokenSource cts = new(timeoutMs);
            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try
                {
                    // au tiers du délai : la question est renvoyée une fois (un paquet UDP peut se perdre)
                    using CancellationTokenSource first = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    if (!resent)
                        first.CancelAfter(timeoutMs / 3);
                    r = await udp.ReceiveAsync(first.Token);
                }
                catch (OperationCanceledException)
                {
                    if (cts.IsCancellationRequested)
                        break;
                    resent = true;
                    await SendAll();
                    continue;
                }
                catch (SocketException)
                {
                    continue;
                }
                if (NetTransport.ReadInfo(r.Buffer) is not { } info)
                    continue;
                string address = r.RemoteEndPoint.Address.ToString();
                if (res.Any(s => s.Address == address))
                    continue;
                info.Address = address;
                info.Ping = (int)sw.ElapsedMilliseconds;
                info.Lan = true;
                res.Add(info);
            }
        }
        catch
        {
        }
        return res;
    }

    /// <summary>Adresses de diffusion des cartes réseau en service (IPv4), puis 255.255.255.255.</summary>
    private static List<IPAddress> BroadcastAddresses()
    {
        List<IPAddress> res = [];
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (UnicastIPAddressInformation u in nic.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null)
                        continue;
                    byte[] ip = u.Address.GetAddressBytes(), mask = u.IPv4Mask.GetAddressBytes();
                    byte[] b = new byte[4];
                    for (int i = 0; i < 4; i++)
                        b[i] = (byte)(ip[i] | ~mask[i]);
                    IPAddress ba = new(b);
                    if (!res.Contains(ba))
                        res.Add(ba);
                }
            }
        }
        catch
        {
        }
        res.Add(IPAddress.Broadcast);
        return res;
    }

    /// <summary>Inscrit ce serveur sur la liste ; renvoie null si la page répond « OK », sinon ce qu'elle a répondu.</summary>
    public static async Task<string?> RegisterAsync(string wanAddress)
    {
        try
        {
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
            string answer = (await http.GetStringAsync(AddUrl + Uri.EscapeDataString(wanAddress))).Trim();
            string plain = Regex.Replace(answer, "<[^>]*>", "").Trim();
            return plain.Equals("OK", StringComparison.OrdinalIgnoreCase) ? null : (answer.Length > 0 ? answer : "(réponse vide)");
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }
}
