using System.Net;

namespace OpenFD.MasterServer;

/// <summary>
/// Débit par adresse IP (seau de jetons) : PerSecond paquets par seconde en moyenne, Burst d'un coup au plus ; au-delà
/// les paquets sont ignorés. Une partie à 8 joueurs envoie quelques dizaines de paquets par seconde.
/// </summary>
public sealed class RateLimiter(double perSecond, double burst)
{
    private readonly Dictionary<IPAddress, (double tokens, double time)> _buckets = [];

    public bool Allow(IPAddress ip, double now)
    {
        (double tokens, double time) b = _buckets.TryGetValue(ip, out (double tokens, double time) v) ? v : (burst, now);
        double tokens = Math.Min(burst, b.tokens + (now - b.time) * perSecond);
        bool ok = tokens >= 1;
        _buckets[ip] = (ok ? tokens - 1 : tokens, now);
        return ok;
    }

    /// <summary>Oublie les adresses dont le seau est plein depuis longtemps (la table ne grossit pas sans fin).</summary>
    public void Cleanup(double now)
    {
        foreach (IPAddress ip in _buckets.Where(kv => now - kv.Value.time > 60).Select(kv => kv.Key).ToList())
            _buckets.Remove(ip);
    }
}
