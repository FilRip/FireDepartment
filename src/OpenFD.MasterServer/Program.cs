namespace OpenFD.MasterServer;

/// <summary>
/// Relais et liste des parties d'OpenFD sur Internet.
/// OpenFD.MasterServer [--port 28000] [--key-file relais.key] [--max-rooms 1000] [--max-rooms-per-ip 4] [--rate 400] [--verbose]
/// Ctrl + C l'arrête proprement.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        RelayOptions opt = new();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            string? next = i + 1 < args.Length ? args[i + 1] : null;
            switch (a)
            {
                case "--port" when int.TryParse(next, out int port) && port is > 0 and < 65536:
                    opt.Port = port;
                    i++;
                    break;
                case "--max-rooms" when int.TryParse(next, out int max) && max > 0:
                    opt.MaxRooms = max;
                    i++;
                    break;
                case "--max-rooms-per-ip" when int.TryParse(next, out int perIp) && perIp > 0:
                    opt.MaxRoomsPerIp = perIp;
                    i++;
                    break;
                case "--rate" when double.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double rate) && rate > 0:
                    opt.RatePerSecond = rate;
                    opt.RateBurst = rate * 2;
                    i++;
                    break;
                case "--key-file" when !string.IsNullOrWhiteSpace(next):
                    opt.KeyFile = next;
                    i++;
                    break;
                case "--verbose":
                    opt.Verbose = true;
                    break;
                case "--help" or "-h" or "/?":
                    Console.WriteLine("OpenFD.MasterServer [--port 28000] [--key-file relais.key] [--max-rooms 1000] [--max-rooms-per-ip 4] [--rate 400] [--verbose]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Option inconnue ou valeur invalide : {args[i]} (--help pour l'aide)");
                    return 1;
            }
        }
        Relay relay;
        try
        {
            relay = new Relay(opt);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            Console.Error.WriteLine($"Port UDP {opt.Port} indisponible : {e.Message}");
            return 2;
        }
        using (relay)
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                relay.Stop();
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => relay.Stop();   // arrêt du service (systemd, Windows)
            relay.Run();
        }
        Console.WriteLine("Relais arrêté.");
        return 0;
    }
}
