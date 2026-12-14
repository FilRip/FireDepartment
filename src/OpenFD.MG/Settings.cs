using System.Text.Json;

namespace OpenFD.MG;

/// <summary>Réglages du joueur, enregistrés dans options.json (dossier de l'utilisateur : %APPDATA%\FD3_CSharp).</summary>
public sealed class Settings
{
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
    public bool EdgeScroll { get; set; }            // souris au bord de l'écran : la caméra se déplace (comme les flèches)
    public int Volume { get; set; } = 100;          // % (volume général)
    public int VolumeVoice { get; set; } = 100;     // % interface et voix (VOCAL_…)
    public int VolumeEffects { get; set; } = 80;    // % effets (tout le reste)
    public int VolumeMusic { get; set; } = 50;      // % ambiance (musiques)
    public int Brightness { get; set; } = 100;      // % (100 : comme le jeu d'origine)
    public int HudScale { get; set; } = AppPlatform.Mobile ? 60 : 100;   // taille du HUD et des menus, en % (10 à 200 ; Android, iOS : 60 au premier démarrage)
    public bool BrightnessNeutral { get; set; }     // réglage déjà passé de l'ancienne valeur par défaut (150 %) à 100 %
    public string Resolution { get; set; } = "";    // « 1920x1080 » ; vide : fenêtre à la taille de l'écran
    public bool Fullscreen { get; set; }
    /// <summary>Android : hauteur (en lignes) de l'image 3D, à la largeur gardant les proportions de l'écran ; 0 : celle de l'écran.</summary>
    public int MobileResolution { get; set; }
    /// <summary>Résolution de rendu : part (en %, 25 à 100) de la résolution à laquelle la scène 3D est calculée, puis agrandie à l'écran.</summary>
    public int RenderScale { get; set; } = 100;
    /// <summary>Charge de la batterie (téléphone, tablette, PC portable), en haut à droite pendant la partie.</summary>
    public bool ShowBattery { get; set; } = AppPlatform.Mobile;
    /// <summary>Réglages du jeu sans place dans le menu : modifiables à la main dans ce fichier.</summary>
    public GameplaySettings Gameplay { get; set; } = new();
    public string Textures { get; set; } = "high";  // high, med, low
    public bool TreeWind { get; set; } = true;   // arbres qui bougent un peu, comme dans une petite brise (DrawTrees)
    public bool NightMode { get; set; }   // missions de jour jouées de nuit (choix « Normal / Nuit » de l'écran des missions, OpenFDGame.Night.cs)
    public bool TouchScreen { get; set; } = true;   // jouer avec l'écran tactile, s'il y en a un (onglet « Commandes », OpenFDGame.Touch.cs)
    public bool Gamepad { get; set; } = true;       // jouer avec la manette (onglet « Commandes », OpenFDGame.Gamepad.cs)
    public bool? ShowOrders { get; set; }   // ordres en cours des unités choisies, en haut à droite ; vide : oui, sauf avec l'écran tactile
    public bool FireParticles { get; set; } = true;   // feu en particules (OpenFDGame.FireParticles.cs) ; non : flammes en images posées
    public bool ShowMinimap { get; set; } = true;   // mini-carte montrée au début de chaque mission (touche M : la montrer / cacher)
    public bool Preview { get; set; } = true;       // caméra aperçu : petite vue 3D de l'unité choisie, en bas à droite (touche P)
    public bool Shadows { get; set; } = true;       // ombres du soleil (au sol, et sur les objets et unités dans l'ombre du décor)
    public int Antialiasing { get; set; } = 8;      // anticrénelage : 0 (non), 2, 4, 8 échantillons (limité par la carte) ; au démarrage du jeu
    public string Language { get; set; } = "";      // vide : celle des voix installées ; sinon FRA, ENG…
    public string Nationality { get; set; } = "";   // vide : celle de la mission ; sinon us, fr, gb, gr, ua, lp (« Special Unit »), xmas (celles de la mission, en tenue de Noël)
    public string PlayerName { get; set; } = "";    // pseudo en multijoueur
    public string NetId { get; set; } = "";         // identifiant de ce jeu en multijoueur (tiré une fois) : un serveur privé peut le bloquer
    /// <summary>Relais par défaut des parties sur Internet (OpenFD.MasterServer).</summary>
    public const string DefaultMasterServer = "filrip.coolbytes.fr:28000";
    public string MasterServer { get; set; } = DefaultMasterServer;  // relais des parties sur Internet (« hôte » ou « hôte:port ») ; vide : celui par défaut ; « - » : aucun
    public int NetTab { get; set; } = 2;            // onglet de la liste des serveurs : 0 LAN, 1 IP (page web), 2 Internet (relais)
    public string LastMission { get; set; } = "";   // dernière mission jouée : page affichée en ouvrant la campagne
    public string LastDifficulty { get; set; } = "";   // sa difficulté (EASY, NORMAL, HARD) : choisie d'office dans les menus
    public bool Reflections { get; set; } = true;   // reflets des vitres et carrosseries (réglage caché : seulement dans le fichier)
    /// <summary>
    /// Touches redéfinies (écran « Redéfinir les touches », KeyBindings) : nom de la commande → clavier, souris, manette
    /// (« Ctrl+Left », « Left x2 », « B long »… ; vide : aucune). Absent : les touches par défaut.
    /// </summary>
    public Dictionary<string, string[]>? Controls { get; set; }

    /// <summary>Dossier « Save » du jeu (à côté de Data) : OpenFD_options.json y est enregistré.</summary>
    public static string SaveDir = "";
    public const string FileName = "OpenFD_options.json";
    /// <summary>Ancien nom du fichier (avant la version 217) : renommé une fois.</summary>
    private const string OldFileName = "FD3_CSharp_options.json";
    private static string PathOf() => System.IO.Path.Combine(SaveDir, FileName);

    public static Settings Load(string dataDir)
    {
        string root = Directory.GetParent(dataDir)?.FullName ?? dataDir;
        SaveDir = Directory.Exists(root) ? Directory.EnumerateDirectories(root).FirstOrDefault(d => System.IO.Path.GetFileName(d).Equals("Save", StringComparison.OrdinalIgnoreCase)) ?? System.IO.Path.Combine(root, "Save") : System.IO.Path.Combine(root, "Save");
        // anciennes options (%APPDATA%\FD3_CSharp\options.json) : reprises une fois
        string old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FD3_CSharp", "options.json");
        // ancien nom dans le même dossier (Save\FD3_CSharp_options.json) : renommé, rien n'est perdu
        string oldName = System.IO.Path.Combine(SaveDir, OldFileName);
        try
        {
            if (!File.Exists(PathOf()) && File.Exists(oldName))
                File.Move(oldName, PathOf());
        }
        catch (Exception e) { Console.WriteLine("Options : " + e.Message); }
        try
        {
            if (!File.Exists(PathOf()) && File.Exists(old))
            {
                Directory.CreateDirectory(SaveDir);
                File.Copy(old, PathOf());
            }
        }
        catch { }
        try
        {
            if (File.Exists(PathOf()))
            {
                Settings s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathOf())) ?? new();
                // vide (anciens fichiers, avant le relais par défaut) : celui par défaut
                if (string.IsNullOrWhiteSpace(s.MasterServer))
                    s.MasterServer = DefaultMasterServer;
                return s;
            }
        }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOf())!);
            File.WriteAllText(PathOf(), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { Console.WriteLine("Options : " + e.Message); }
    }
}
