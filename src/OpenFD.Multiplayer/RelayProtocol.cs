namespace OpenFD.Multiplayer;

/// <summary>
/// Protocole du serveur relais (OpenFD.MasterServer), sur UDP : paquet « OM », type, puis ses champs (entiers en
/// petit-boutiste). Le relais tient la liste des parties ouvertes et fait passer les paquets du jeu (« OF ») entre le
/// créateur d'une partie et ses joueurs : tout le monde se connecte vers lui, aucun port à ouvrir chez les joueurs.
/// <para>
/// Register (créateur → relais) : salle (0 : nouvelle), jeton, puis la fiche de la partie (même contenu que la réponse
/// à la question « qui es-tu ? » du réseau local) ; renvoyé toutes les RegisterEvery secondes.
/// Registered (relais → créateur) : salle, jeton.
/// ListQuery (joueur → relais) : page. List (relais → joueur) : page, nombre de pages, nombre de fiches, puis pour
/// chacune : salle, taille, fiche.
/// Join (joueur → relais) : salle. Joined (relais → joueur) : salle, numéro du joueur dans la salle.
/// Error (relais → créateur ou joueur) : code, salle.
/// Data (dans les deux sens) : salle, numéro du joueur (0 : le créateur, vu du joueur), puis le paquet du jeu.
/// Leave (joueur → relais) : salle, numéro. Close (créateur → relais) : salle, jeton.
/// PeerKey (relais → créateur, à chaque Join) : salle, numéro du joueur, clé de son adresse Internet (8 octets :
/// une empreinte, le créateur ne voit pas l'adresse) ; elle sert à bloquer un joueur qui se trompe de mot de passe.
/// </para>
/// </summary>
public static class RelayProtocol
{
    /// <summary>Port UDP du relais par défaut.</summary>
    public const int Port = 28000;

    public const byte Register = 1, Registered = 2, ListQuery = 3, List = 4, Join = 5, Joined = 6, Error = 7, Data = 8, Leave = 9, Close = 10, PeerKey = 11;

    /// <summary>Codes d'erreur (Error).</summary>
    public const byte ErrRoomGone = 1, ErrRoomFull = 2, ErrTooManyRooms = 3, ErrInfoTooLarge = 4;

    /// <summary>« OM » et le type.</summary>
    public const int Header = 3;

    /// <summary>Taille maximale d'un paquet accepté par le relais, et d'une fiche de partie.</summary>
    public const int MaxPacket = 1400, MaxInfo = 600;

    /// <summary>Le créateur renvoie sa fiche toutes les RegisterEvery secondes ; sans nouvelles pendant RoomTimeout, la partie disparaît.</summary>
    public const double RegisterEvery = 2, RoomTimeout = 12;

    /// <summary>Un joueur sans nouvelles pendant PeerTimeout est retiré de sa salle (le jeu, lui, le perd au bout de 15 s).</summary>
    public const double PeerTimeout = 30;

    /// <summary>Joueurs au plus par salle (créateur non compris).</summary>
    public const int MaxPeers = 8;

    /// <summary>Paquet du relais (« OM » et ce type) ?</summary>
    public static bool Is(ReadOnlySpan<byte> p) => p.Length >= Header && p[0] == (byte)'O' && p[1] == (byte)'M';

    /// <summary>Paquet du relais : « OM », type, puis les champs écrits par body.</summary>
    public static byte[] Build(byte type, Action<BinaryWriter>? body = null)
    {
        using MemoryStream ms = new();
        using (BinaryWriter w = new(ms, System.Text.Encoding.UTF8, true))
        {
            w.Write((byte)'O');
            w.Write((byte)'M');
            w.Write(type);
            body?.Invoke(w);
        }
        return ms.ToArray();
    }

    /// <summary>Lecteur placé après l'en-tête.</summary>
    public static BinaryReader Reader(byte[] p, int length) => new(new MemoryStream(p, Header, length - Header), System.Text.Encoding.UTF8);

    /// <summary>Data : salle, joueur, puis le paquet du jeu.</summary>
    public static byte[] DataPacket(uint room, uint peer, ReadOnlySpan<byte> payload)
    {
        byte[] p = new byte[Header + 8 + payload.Length];
        p[0] = (byte)'O';
        p[1] = (byte)'M';
        p[2] = Data;
        BitConverter.TryWriteBytes(p.AsSpan(3), room);
        BitConverter.TryWriteBytes(p.AsSpan(7), peer);
        payload.CopyTo(p.AsSpan(11));
        return p;
    }
}
