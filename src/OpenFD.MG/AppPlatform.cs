namespace OpenFD.MG;

/// <summary>
/// Le système sur lequel le jeu tourne, pour ce qui diffère entre PC et appareils mobiles (Android, iOS) : écran tactile
/// imposé, plein écran en paysage, taille du HUD, pas de fenêtre ni de curseur de souris, clavier du système pour le
/// texte…
/// </summary>
public static class AppPlatform
{
    /// <summary>Téléphone ou tablette : Android ou iOS (iPhone, iPad).</summary>
    public static bool Mobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>Console de salon (Xbox, version UWP) : plein écran sur le téléviseur, à la manette. Indiqué par OpenFD.UWP.</summary>
    public static bool Console { get; set; }
}
