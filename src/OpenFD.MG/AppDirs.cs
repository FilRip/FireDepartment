namespace OpenFD.MG;

/// <summary>
/// Dossier des fichiers fournis avec OpenFD (languages\*.ini, Assets\…) : à côté du programme. Android : ils sont dans
/// l'APK ; l'activité les copie au premier lancement dans les fichiers de l'application et indique ce dossier ici.
/// </summary>
public static class AppDirs
{
    public static string Base { get; set; } = AppContext.BaseDirectory;

    /// <summary>Dossier du journal OpenFD.log ; null : Base. Android : le dossier de l'application lisible depuis le PC (USB).</summary>
    public static string? LogDir { get; set; }
}
