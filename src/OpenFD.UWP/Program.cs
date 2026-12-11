using Microsoft.Xna.Framework;
using MonoGame.Framework;
using OpenFD.Formats;
using OpenFD.MG;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
using Windows.Foundation.Collections;
using Windows.Storage;
using Windows.System.Profile;

namespace OpenFD.UWP;

/// <summary>
/// Point d'entrée UWP (Xbox en mode développeur, PC Windows). Au lancement :
///  1. les fichiers fournis avec OpenFD (langues, logos, arbres) sont lus sur place, dans le paquet installé ;
///  2. le jeu est cherché dans le dossier LocalState de l'application (sur Xbox : Device Portal, « File explorer »,
///     LocalAppData › Open Fire Department › LocalState) : un dossier de jeu (avec Data), ou un dossier par jeu
///     (Fire Department 2 et 3, chacun avec son Data). Le jeu y écrit aussi ses options et ses sauvegardes ;
///  3. sans jeu, la version de démonstration rangée dans le paquet est copiée dans LocalState\demo (une fois par
///     version d'OpenFD ; ses sauvegardes sont gardées) et c'est elle qui démarre ;
///  4. le jeu démarre (Fire Department 3 s'il est là), en plein écran. Sans jeu ni démo, un message explique quoi copier.
/// </summary>
public static class Program
{
    private const string PrefSwitchDir = "switchDir";         // changement de jeu : dossier Data à ouvrir au lancement
    private const string PrefSwitchScreen = "switchScreen";   // et écran (1 campagne, 5 autres missions)
    private const string HintFile = "Copiez ici le dossier de Fire Department 3.txt";
    private static OpenFDGame? _game;

    [MTAThread]
    private static void Main()
    {
        string local = ApplicationData.Current.LocalFolder.Path;
        AppDirs.Base = Package.Current.InstalledLocation.Path;
        // OpenFD.log et les rapports de plantage : dans LocalState (lisible par le Device Portal de la Xbox)
        AppDirs.LogDir = local;
        CrashLog.Start();
        AppPlatform.Console = AnalyticsInfo.VersionInfo.DeviceFamily == "Windows.Xbox";
        Console.WriteLine($"UWP : {AnalyticsInfo.VersionInfo.DeviceFamily}, données dans {local}");
        List<(string License, string DataDir)> games = FindGames(local);
        if (games.Count == 0)
            games = DemoGames(local);
        if (games.Count == 0)
        {
            WriteHint(local);
            CoreApplication.Run(new FactoryViewSource(() => new HintGame(local)));
            return;
        }
        CoreApplication.Run(new FactoryViewSource(() => MakeGame(games)));
    }

    /// <summary>Dossiers de jeu sous root (ou root lui-même) : ceux qui ont Data/design.pak, avec leur édition (FD3, FD2…).</summary>
    private static List<(string License, string DataDir)> FindGames(string root)
    {
        List<(string License, string DataDir)> games = new List<(string License, string DataDir)>();
        List<string> candidates = new List<string> { root };
        try
        {
            if (Directory.Exists(root))
                candidates.AddRange(Directory.EnumerateDirectories(root));
        }
        catch (Exception e)
        {
            Console.WriteLine("Dossier illisible : " + root + " (" + e.Message + ")");
        }
        foreach (string g in candidates)
        {
            if (g != root && Path.GetFileName(g).Equals(DemoDir, StringComparison.OrdinalIgnoreCase))
                continue;   // la démo copiée : seulement sans vrai jeu (DemoGames)
            string d = Directory.Exists(CasePath.Combine(g, "Data")) ? CasePath.Combine(g, "Data") : g;
            if (!File.Exists(CasePath.Combine(d, "design.pak")))
                continue;
            string lic = (OpenFD.Game.Localization.StartIni(d, "License") ?? "FD3").ToUpperInvariant();
            if (!games.Any(x => x.License == lic))
                games.Add((lic, d));
        }
        return games.OrderBy(x => x.License).ToList();
    }

    private const string DemoDir = "demo";

    /// <summary>
    /// La version de démonstration du paquet (demo\Data), copiée dans LocalState\demo la première fois et après chaque
    /// nouvelle version d'OpenFD (le paquet est en lecture seule, et le jeu écrit ses options et sauvegardes à côté de
    /// Data). Les sauvegardes de la démo (demo\Save) sont gardées ; ses options sont remplacées à chaque copie par
    /// celles du paquet (demo\OpenFD_options.json, préparées pour la Xbox).
    /// </summary>
    private static List<(string License, string DataDir)> DemoGames(string local)
    {
        string source = Path.Combine(AppDirs.Base, DemoDir, "Data");
        string demo = Path.Combine(local, DemoDir);
        if (!File.Exists(Path.Combine(source, "design.pak")))
            return new List<(string License, string DataDir)>();
        PackageVersion v = Package.Current.Id.Version;
        // les options de départ comptent aussi : modifiées, elles sont recopiées (avec la démo)
        string options = Path.Combine(AppDirs.Base, DemoDir, "OpenFD_options.json");
        string version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision} {File.GetLastWriteTimeUtc(Path.Combine(source, "design.pak")):O}"
            + (File.Exists(options) ? $" {File.GetLastWriteTimeUtc(options):O}" : "");
        string stamp = Path.Combine(demo, ".version");
        try
        {
            if (!File.Exists(stamp) || File.ReadAllText(stamp) != version || !File.Exists(Path.Combine(demo, "Data", "design.pak")))
            {
                Console.WriteLine("Démo : copie dans " + demo);
                string data = Path.Combine(demo, "Data");
                if (Directory.Exists(data))
                    Directory.Delete(data, true);
                CopyDir(source, data);
                if (File.Exists(options))
                {
                    string save = Path.Combine(demo, "Save");
                    Directory.CreateDirectory(save);
                    string copy = Path.Combine(save, "OpenFD_options.json");
                    File.Copy(options, copy, true);
                    // pas de « lecture seule » reprise du paquet : le jeu y enregistre les options
                    File.SetAttributes(copy, System.IO.FileAttributes.Normal);
                    Console.WriteLine("Démo : options de départ copiées dans " + save);
                }
                File.WriteAllText(stamp, version);
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Démo : copie impossible (" + e.Message + ")");
            return new List<(string License, string DataDir)>();
        }
        return FindGames(demo);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.EnumerateFiles(from))
            File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (string d in Directory.EnumerateDirectories(from))
            CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>Un mot d'explication dans LocalState, tant qu'aucun jeu n'y est copié.</summary>
    private static void WriteHint(string local)
    {
        try
        {
            File.WriteAllText(Path.Combine(local, HintFile),
                "Copiez ici le dossier de Fire Department 3 (celui qui contient « Data »), par le Device Portal de la Xbox\n"
                + "(File explorer › LocalAppData › Open Fire Department › LocalState). Les deux jeux peuvent être ici, un dossier\n"
                + "chacun (Fire Department 2 et Fire Department 3). Puis relancez Open FD.\n");
        }
        catch (Exception e)
        {
            Console.WriteLine("LocalState : " + e.Message);
        }
    }

    private static Microsoft.Xna.Framework.Game MakeGame(List<(string License, string DataDir)> games)
    {
        // relancé après un changement de jeu : celui-là, sur l'écran demandé ; sinon Fire Department 3 s'il est là
        IPropertySet prefs = ApplicationData.Current.LocalSettings.Values;
        string? switchDir = prefs.TryGetValue(PrefSwitchDir, out object? sd) ? sd as string : null;
        int screen = prefs.TryGetValue(PrefSwitchScreen, out object? ss) && ss is int s ? s : 0;
        prefs.Remove(PrefSwitchDir);
        prefs.Remove(PrefSwitchScreen);
        (string License, string DataDir) game = games.FirstOrDefault(g => g.DataDir == switchDir);
        if (game.DataDir == null)
        {
            game = games.FirstOrDefault(g => g.License == "FD3");
            screen = 0;
        }
        if (game.DataDir == null)
            game = games[0];
        _game = new OpenFDGame(new GameFiles(game.DataDir), "London", "EASY")
        {
            StartMenu = true,
            Games = games,
            StartScreen = screen,
            SwitchRequested = SwitchGame,
            QuitRequested = QuitApp,
        };
        return _game;
    }

    /// <summary>Le joueur passe à l'autre jeu : le choix est gardé, puis l'application se relance sur lui.</summary>
    private static async void SwitchGame()
    {
        if (_game?.SwitchTo is not { } sw)
            return;
        IPropertySet prefs = ApplicationData.Current.LocalSettings.Values;
        prefs[PrefSwitchDir] = sw.DataDir;
        prefs[PrefSwitchScreen] = sw.Screen;
        try
        {
            AppRestartFailureReason r = await CoreApplication.RequestRestartAsync("");
            Console.WriteLine("Relance refusée : " + r);
        }
        catch (Exception e)
        {
            Console.WriteLine("Relance : " + e.Message);
        }
        QuitApp();
    }

    /// <summary>« Quitter » : l'application se termine.</summary>
    private static void QuitApp() => CoreApplication.Exit();

    /// <summary>Aucun jeu trouvé : un message dit quoi copier et où, puis l'application se ferme.</summary>
    private sealed class HintGame : Microsoft.Xna.Framework.Game
    {
        private readonly string _local;
        private bool _shown;

        public HintGame(string local)
        {
            _local = local;
            _ = new GraphicsDeviceManager(this) { IsFullScreen = AppPlatform.Console };
        }

        protected override async void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (_shown)
                return;
            _shown = true;
            await Microsoft.Xna.Framework.Input.MessageBox.Show("Open Fire Department",
                "Aucun jeu trouvé.\n\nCopiez le dossier de Fire Department 3 (celui qui contient « Data ») dans :\n" + _local
                + "\n\nSur Xbox : Device Portal › File explorer › LocalAppData › Open Fire Department › LocalState.\nPuis relancez Open FD.",
                new[] { "OK" });
            CoreApplication.Exit();
        }

        protected override void Draw(GameTime gameTime)
        {
            GraphicsDevice.Clear(new Color(20, 10, 10));
            base.Draw(gameTime);
        }
    }
}
