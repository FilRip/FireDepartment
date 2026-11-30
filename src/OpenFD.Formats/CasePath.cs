namespace OpenFD.Formats;

/// <summary>
/// Chemins sans tenir compte des majuscules : sous Linux (et macOS selon le disque), « Data », « data » et « DATA » sont
/// trois dossiers différents, alors que les jeux ont été faits pour Windows. Chaque morceau du chemin qui n'existe pas
/// tel quel est cherché dans son dossier sans tenir compte des majuscules ; un morceau introuvable reste tel qu'il est
/// écrit (fichier à créer). Sous Windows, le chemin est rendu sans changement.
/// </summary>
public static class CasePath
{
    private static readonly bool CaseSensitive = Path.DirectorySeparatorChar != '\\';

    /// <summary>
    /// Filtre « *.scp », « *.ini »… sans tenir compte des majuscules (sous Linux, « *.scp » ne trouverait pas « X.SCP ») ;
    /// fichiers cachés et système compris, comme Directory.EnumerateFiles(dossier, filtre).
    /// </summary>
    public static readonly EnumerationOptions NoCase = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Comme Path.Combine, puis Resolve : « Combine(dossierDuJeu, "Data", "design.pak") ».</summary>
    public static string Combine(params string[] parts) => Resolve(Path.Combine(parts));

    /// <summary>Le chemin tel qu'il existe sur le disque (mêmes dossiers et fichiers, majuscules comprises).</summary>
    public static string Resolve(string path)
    {
        if (!CaseSensitive || string.IsNullOrEmpty(path) || File.Exists(path) || Directory.Exists(path))
            return path;
        string root = Path.GetPathRoot(path) ?? "";
        string cur = root;
        string[] parts = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        bool found = true;
        foreach (string part in parts)
        {
            string next = cur.Length == 0 ? part : Path.Combine(cur, part);
            if (found && !File.Exists(next) && !Directory.Exists(next))
            {
                string? match = null;
                try
                {
                    string dir = cur.Length == 0 ? "." : cur;
                    if (Directory.Exists(dir))
                        match = Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).FirstOrDefault(n => string.Equals(n, part, StringComparison.OrdinalIgnoreCase));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                if (match != null)
                    next = cur.Length == 0 ? match : Path.Combine(cur, match);
                else
                    found = false;   // la suite n'existe pas : écrite telle quelle
            }
            cur = next;
        }
        return cur.Length == 0 ? path : cur;
    }

    /// <summary>
    /// Fichiers d'un dossier dont le nom se termine par « suffix » (« .pak », « _tex_high.bank »), sans tenir compte des
    /// majuscules (le filtre « *.pak » de .NET en tient compte sous Linux).
    /// </summary>
    public static IEnumerable<string> FilesEndingWith(string dir, string suffix)
    {
        dir = Resolve(dir);
        if (!Directory.Exists(dir))
            return Array.Empty<string>();
        return Directory.EnumerateFiles(dir).Where(f => Path.GetFileName(f).EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }
}
