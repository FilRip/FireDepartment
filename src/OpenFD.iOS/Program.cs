using CoreAnimation;
using Foundation;
using OpenFD.Formats;
using OpenFD.MG;
using UIKit;

namespace OpenFD.iOS;

/// <summary>
/// Point d'entrée iOS (iPhone, iPad). Au lancement :
///  1. les fichiers fournis avec OpenFD (langues, logos, arbres) sont lus sur place, dans l'application ;
///  2. le jeu est cherché dans le dossier « Documents » de l'application (visible dans l'app Fichiers : « Sur mon
///     iPhone › Open FD ») : un dossier de jeu (avec Data), ou un dossier par jeu (Fire Department 2 et 3, chacun avec
///     son Data ; l'édition est lue dans Data/Config/Start.ini). Sans jeu, la version de démonstration fournie dans
///     l'application est utilisée (copiée la première fois) ;
///  3. le jeu démarre (Fire Department 3 s'il est là), en paysage et plein écran.
/// iOS ne permet pas à une application de se relancer : passer à l'autre jeu ferme l'application, qui s'ouvre sur lui
/// au lancement suivant.
/// </summary>
[Register("AppDelegate")]
public class Program : UIApplicationDelegate
{
    private const string PrefSwitchDir = "switchDir";         // changement de jeu : dossier Data à ouvrir au lancement
    private const string PrefSwitchScreen = "switchScreen";   // et écran (1 campagne, 5 autres missions)
    private const string HintFile = "Copiez ici le dossier de Fire Department 3.txt";
    private static OpenFDGame? _game;
    private UIWindow? _wait;

    private static void Main(string[] args) => UIApplication.Main(args, null, typeof(Program));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        string docs = Documents();
        AppDirs.Base = NSBundle.MainBundle.ResourcePath ?? AppContext.BaseDirectory;
        // OpenFD.log et les rapports de plantage : dans Documents (app Fichiers)
        AppDirs.LogDir = docs;
        CrashLog.Start();
        // l'écran reste allumé pendant le jeu
        application.IdleTimerDisabled = true;
        List<(string License, string DataDir)> games = FindGames(docs);
        if (games.Count > 0)
        {
            StartGame(games);
            return true;
        }
        WriteHint(docs);
        StartDemo();
        return true;
    }

    // ------------------------------------------------------------------ dossiers

    private static string Documents() => SystemDir(NSSearchPathDirectory.DocumentDirectory, Environment.SpecialFolder.MyDocuments);

    private static string SystemDir(NSSearchPathDirectory which, Environment.SpecialFolder fallback)
    {
        NSUrl[] urls = NSFileManager.DefaultManager.GetUrls(which, NSSearchPathDomain.User);
        string dir = urls.Length > 0 && urls[0].Path is { } p ? p : Environment.GetFolderPath(fallback);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Un mot d'explication dans Documents, tant qu'aucun jeu n'y est copié.</summary>
    private static void WriteHint(string docs)
    {
        try
        {
            File.WriteAllText(Path.Combine(docs, HintFile),
                "Copiez ici le dossier de Fire Department 3 (celui qui contient « Data »), avec l'app Fichiers ou depuis un\n"
                + "ordinateur (Finder sur Mac, iTunes ou l'app « Appareils Apple » sur Windows : partage de fichiers).\n"
                + "Les deux jeux peuvent être ici, un dossier chacun (Fire Department 2 et Fire Department 3).\n"
                + "Puis fermez Open FD et relancez-le. En attendant, c'est la version de démonstration qui est lancée.\n");
        }
        catch (Exception e)
        {
            Console.WriteLine("Documents : " + e.Message);
        }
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
            string d = Directory.Exists(CasePath.Combine(g, "Data")) ? CasePath.Combine(g, "Data") : g;
            if (!File.Exists(CasePath.Combine(d, "design.pak")))
                continue;
            string lic = (OpenFD.Game.Localization.StartIni(d, "License") ?? "FD3").ToUpperInvariant();
            if (!games.Any(x => x.License == lic))
                games.Add((lic, d));
        }
        return games.OrderBy(x => x.License).ToList();
    }

    // ------------------------------------------------------------------ démo

    /// <summary>
    /// La version de démonstration, rangée dans l'application (dossier « demo ») : copiée la première fois (et après
    /// chaque mise à jour de l'application) dans « Application Support », où le jeu peut écrire ses options et ses
    /// sauvegardes, puis lancée.
    /// </summary>
    private void StartDemo()
    {
        string demo = Path.Combine(SystemDir(NSSearchPathDirectory.ApplicationSupportDirectory, Environment.SpecialFolder.LocalApplicationData), "demo");
        string source = Path.Combine(NSBundle.MainBundle.ResourcePath ?? "", "demo");
        string stamp = Path.Combine(demo, ".version");
        string version = Installed();
        if (File.Exists(stamp) && File.ReadAllText(stamp) == version && FindGames(demo).Count > 0)
        {
            StartGame(FindGames(demo));
            return;
        }
        // la copie prend un moment (plusieurs centaines de Mo) : un écran l'indique, et la copie se fait à part (iOS
        // ferme une application qui ne répond pas au lancement)
        ShowWait("Préparation de la version de démonstration…");
        Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(demo))
                    Directory.Delete(demo, true);
                CopyDir(source, demo);
                File.WriteAllText(stamp, version);
            }
            catch (Exception e)
            {
                Console.WriteLine("Démo : " + e);
            }
            InvokeOnMainThread(() =>
            {
                HideWait();
                List<(string License, string DataDir)> games = FindGames(demo);
                if (games.Count > 0)
                    StartGame(games);
                else
                    ShowWait("La version de démonstration est introuvable dans l'application.\n\n"
                        + "Copiez le dossier de Fire Department 3 dans « Open FD » (app Fichiers), puis relancez l'application.");
            });
        });
    }

    /// <summary>Version de l'application installée (numéro et date) : la démo est recopiée quand elle change.</summary>
    private static string Installed()
    {
        string build = NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion")?.ToString() ?? "";
        string exe = NSBundle.MainBundle.ExecutablePath ?? "";
        return build + "|" + (File.Exists(exe) ? File.GetLastWriteTimeUtc(exe).Ticks : 0);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.EnumerateFiles(from))
            File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (string d in Directory.EnumerateDirectories(from))
            CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>Un écran noir avec un message, le temps de la copie de la démo.</summary>
    private void ShowWait(string text)
    {
        HideWait();
        UIViewController vc = new UIViewController();
        UIView view = vc.View!;
        view.BackgroundColor = UIColor.Black;
        UILabel label = new UILabel(view.Bounds.Inset(40, 40))
        {
            Text = text,
            TextColor = UIColor.White,
            TextAlignment = UITextAlignment.Center,
            Lines = 0,
            AutoresizingMask = UIViewAutoresizing.FlexibleDimensions,
        };
        view.AddSubview(label);
        _wait = new UIWindow(UIScreen.MainScreen.Bounds) { RootViewController = vc };
        _wait.MakeKeyAndVisible();
    }

    private void HideWait()
    {
        if (_wait == null)
            return;
        _wait.Hidden = true;
        _wait = null;
    }

    // ------------------------------------------------------------------ lancement du jeu

    private void StartGame(List<(string License, string DataDir)> games)
    {
        // relancé après un changement de jeu : celui-là, sur l'écran demandé ; sinon Fire Department 3 s'il est là
        NSUserDefaults prefs = NSUserDefaults.StandardUserDefaults;
        string? switchDir = prefs.StringForKey(PrefSwitchDir);
        int screen = (int)prefs.IntForKey(PrefSwitchScreen);
        prefs.RemoveObject(PrefSwitchDir);
        prefs.RemoveObject(PrefSwitchScreen);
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
            // écran de chargement : l'image dessinée en plein chargement est affichée tout de suite (sinon iOS attend
            // la fin du tour de boucle, c'est-à-dire la fin du chargement)
            AfterPresent = CATransaction.Flush,
        };
        _game.Run();
    }

    /// <summary>
    /// Le joueur passe à l'autre jeu : iOS ne permet pas de relancer l'application ; le choix est gardé, un message
    /// l'explique, puis l'application se ferme. Elle s'ouvrira sur l'autre jeu au prochain lancement.
    /// </summary>
    private void SwitchGame()
    {
        if (_game?.SwitchTo is not { } sw)
            return;
        NSUserDefaults prefs = NSUserDefaults.StandardUserDefaults;
        prefs.SetString(sw.DataDir, PrefSwitchDir);
        prefs.SetInt(sw.Screen, PrefSwitchScreen);
        prefs.Synchronize();
        UIViewController? top = UIApplication.SharedApplication.KeyWindow?.RootViewController;
        if (top == null)
        {
            QuitApp();
            return;
        }
        UIAlertController alert = UIAlertController.Create("Open Fire Department",
            "L'application va se fermer : relancez-la pour ouvrir l'autre jeu.", UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, _ => QuitApp()));
        top.PresentViewController(alert, true, null);
    }

    /// <summary>« Quitter » : l'application se termine (iOS n'a pas de bouton pour cela ; elle disparaît de l'écran).</summary>
    private static void QuitApp() => Environment.Exit(0);
}
