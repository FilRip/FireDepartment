using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using Microsoft.Xna.Framework;
using OpenFD.Formats;
using OpenFD.MG;
using Uri = Android.Net.Uri;

namespace OpenFD.Droid;

/// <summary>
/// Point d'entrée Android. Au lancement :
///  1. les fichiers fournis avec OpenFD (langues, logos, arbres) sont copiés de l'APK dans les fichiers de l'application ;
///  2. le dossier du jeu déjà choisi est repris ; sinon le joueur le choisit (accès à tous les fichiers, puis sélecteur
///     de dossier d'Android). Ce dossier peut être celui d'un jeu, ou contenir les deux (Fire Department 2 et 3, un
///     sous-dossier chacun, avec son dossier Data ; l'édition est lue dans Data/Config/Start.ini). S'il annule, la
///     version de démonstration fournie dans l'APK est utilisée (copiée la première fois) ;
///  3. le jeu démarre (Fire Department 3 s'il est là), en paysage et plein écran. Passer à l'autre jeu relance
///     l'application sur ses données, comme le programme PC se relance.
/// </summary>
[Activity(Label = "@string/app_name", MainLauncher = true, Icon = "@drawable/icon", AlwaysRetainTaskState = true,
    LaunchMode = LaunchMode.SingleInstance, ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Navigation)]
public class MainActivity : AndroidGameActivity
{
    private const int PickFolder = 42;
    private const string PrefGameDir = "gameDir";
    private const string PrefSwitchDir = "switchDir";         // changement de jeu : dossier Data à ouvrir au lancement
    private const string PrefSwitchScreen = "switchScreen";   // et écran (1 campagne, 5 autres missions)
    private OpenFDGame? _game;
    private bool _waitingAllFiles;   // parti dans les réglages d'Android pour l'accès à tous les fichiers

    protected override void OnCreate(Bundle? bundle)
    {
        // (la boucle du jeu reste sur le fil de l'interface : RenderOnUIThread = false donne un écran noir)
        base.OnCreate(bundle);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        AppDirs.Base = Path.Combine(FilesDir!.AbsolutePath, "openfd");
        CopyAssets();
        // OpenFD.log : Android/data/org.openfd.game/files/ (lisible depuis le PC, par câble USB)
        AppDirs.LogDir = GetExternalFilesDir(null)?.AbsolutePath;
        CrashLog.Start();
        // dossier déjà choisi, toujours lisible : on le reprend
        string? saved = Prefs().GetString(PrefGameDir, null);
        if (saved != null && Android.OS.Environment.IsExternalStorageManager && FindGames(saved).Count > 0)
        {
            StartGame(FindGames(saved));
            return;
        }
        AskGameFolder();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (!_waitingAllFiles)
            return;
        // retour des réglages d'Android : accès accordé → choisir le dossier ; refusé → la démo
        _waitingAllFiles = false;
        if (Android.OS.Environment.IsExternalStorageManager)
            OpenFolderPicker();
        else
            StartDemo();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus && _game != null)
            HideSystemBars();
    }

    private ISharedPreferences Prefs() => GetSharedPreferences("openfd", FileCreationMode.Private)!;

    // ------------------------------------------------------------------ choix du dossier du jeu

    /// <summary>Le joueur choisit le dossier de Fire Department 3 (ou annule : la démo).</summary>
    private void AskGameFolder()
    {
        if (Android.OS.Environment.IsExternalStorageManager)
        {
            OpenFolderPicker();
            return;
        }
        // lire les fichiers du jeu là où ils sont demande l'accès à tous les fichiers (réglage d'Android)
        Ask("Choisissez le dossier de Fire Department 3 (celui qui contient « Data »).\n\n"
            + "OpenFD doit d'abord pouvoir lire les fichiers de l'appareil : autorisez « l'accès à tous les fichiers » "
            + "dans la page qui va s'ouvrir, puis revenez.\n\nAnnuler : la version de démonstration.",
            "Continuer", () =>
            {
                _waitingAllFiles = true;
                Intent settings = new Intent(Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, Uri.Parse("package:" + PackageName));
                try
                {
                    StartActivity(settings);
                }
                catch (ActivityNotFoundException)
                {
                    StartActivity(new Intent(Android.Provider.Settings.ActionManageAllFilesAccessPermission));
                }
            }, "Annuler", StartDemo);
    }

    private void OpenFolderPicker()
    {
        Intent pick = new Intent(Intent.ActionOpenDocumentTree);
        StartActivityForResult(pick, PickFolder);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PickFolder)
            return;
        if (resultCode != Result.Ok || data?.Data == null)
        {
            StartDemo();   // annulé : la démo
            return;
        }
        string? dir = TreeUriToPath(data.Data);
        List<(string License, string DataDir)> games = dir != null ? FindGames(dir) : new List<(string License, string DataDir)>();
        if (games.Count == 0)
        {
            Ask("Ce dossier ne contient pas Fire Department 3 (il faut le dossier qui contient « Data », avec design.pak)"
                + (dir != null ? " :\n\n" + dir : "."), "Choisir un autre dossier", OpenFolderPicker, "Démo", StartDemo);
            return;
        }
        Prefs().Edit()!.PutString(PrefGameDir, dir)!.Apply();
        StartGame(games);
    }

    /// <summary>
    /// Chemin de fichier d'un dossier choisi dans le sélecteur d'Android (« primary:Jeux/FD3 » → /storage/emulated/0/Jeux/FD3,
    /// carte SD « 1234-ABCD:… » → /storage/1234-ABCD/…), ou null si ce n'est pas un dossier de l'appareil.
    /// </summary>
    private static string? TreeUriToPath(Uri uri)
    {
        string id = DocumentsContract.GetTreeDocumentId(uri) ?? "";
        if (id.StartsWith("raw:"))
            return id[4..];
        if (uri.Authority != "com.android.externalstorage.documents")
            return null;
        int colon = id.IndexOf(':');
        if (colon < 0)
            return null;
        string volume = id[..colon], rest = id[(colon + 1)..];
        string root = volume == "primary" ? Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath : "/storage/" + volume;
        return rest.Length > 0 ? Path.Combine(root, rest) : root;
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

    /// <summary>La version de démonstration, rangée dans l'APK (assets/demo) : copiée la première fois, puis lancée.</summary>
    private void StartDemo()
    {
        string demo = Path.Combine(FilesDir!.AbsolutePath, "demo");
        string stamp = Path.Combine(demo, ".version");
        string version = Installed().ToString();
        if (File.Exists(stamp) && File.ReadAllText(stamp) == version && FindGames(demo).Count > 0)
        {
            StartGame(FindGames(demo));
            return;
        }
        // la copie prend un moment (plusieurs centaines de Mo) : une fenêtre l'indique
        AlertDialog wait = new AlertDialog.Builder(this).SetTitle("Open Fire Department")!.SetMessage("Préparation de la version de démonstration…")!
            .SetCancelable(false)!.Create()!;
        wait.Show();
        Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(demo))
                    Directory.Delete(demo, true);
                CopyAssetDir("demo", demo);
                File.WriteAllText(stamp, version);
            }
            catch (Exception e)
            {
                Console.WriteLine("Démo : " + e);
            }
            RunOnUiThread(() =>
            {
                wait.Dismiss();
                List<(string License, string DataDir)> games = FindGames(demo);
                if (games.Count > 0)
                    StartGame(games);
                else
                    Ask("La version de démonstration est introuvable dans l'application.", "Choisir un dossier", AskGameFolder, "Quitter", Finish);
            });
        });
    }

    // ------------------------------------------------------------------ lancement du jeu

    private void StartGame(List<(string License, string DataDir)> games)
    {
        // relancé après un changement de jeu : celui-là, sur l'écran demandé ; sinon Fire Department 3 s'il est là
        ISharedPreferences prefs = Prefs();
        string? switchDir = prefs.GetString(PrefSwitchDir, null);
        int screen = prefs.GetInt(PrefSwitchScreen, 0);
        prefs.Edit()!.Remove(PrefSwitchDir)!.Remove(PrefSwitchScreen)!.Commit();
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
        View view = (View)_game.Services.GetService(typeof(View))!;
        // écran de chargement : l'image dessinée en plein chargement est affichée tout de suite
        if (view is MonoGameAndroidGameView gameView)
            _game.AfterPresent = gameView.SwapBuffers;
        SetContentView(view);
        HideSystemBars();
        _game.Run();
    }

    /// <summary>
    /// Le joueur passe à l'autre jeu : l'application se relance sur ses données (une seconde partie MonoGame dans le même
    /// processus n'est pas fiable, comme sur PC).
    /// </summary>
    private void SwitchGame()
    {
        if (_game?.SwitchTo is not { } sw)
            return;
        Prefs().Edit()!.PutString(PrefSwitchDir, sw.DataDir)!.PutInt(PrefSwitchScreen, sw.Screen)!.Commit();
        RunOnUiThread(() =>
        {
            Intent? launch = PackageManager!.GetLaunchIntentForPackage(PackageName!);
            if (launch?.Component == null)
                return;
            StartActivity(Intent.MakeRestartActivityTask(launch.Component));
            Java.Lang.Runtime.GetRuntime()!.Exit(0);
        });
    }

    /// <summary>
    /// Bouton « retour » d'Android arrivé jusqu'à l'activité (la vue du jeu le prend d'habitude) : donné au jeu (comme
    /// Échap : la pause en partie, le menu précédent ailleurs), au lieu de fermer l'activité.
    /// </summary>
#pragma warning disable CS0672, CA1422
    public override void OnBackPressed()
    {
        if (_game != null)
            _game.SystemBackPressed();
        else
            base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422

    /// <summary>
    /// « Quitter » : l'application se ferme pour de bon (Exit de MonoGame la met seulement en arrière-plan) : retirée de
    /// la liste des applications récentes, puis le processus se termine (plus rien en mémoire).
    /// </summary>
    private void QuitApp()
    {
        RunOnUiThread(() =>
        {
            FinishAndRemoveTask();
            Java.Lang.Runtime.GetRuntime()!.Exit(0);
        });
    }

    /// <summary>Barres d'état et de navigation cachées (un glissement depuis le bord les montre un instant).</summary>
    private void HideSystemBars()
    {
        if (Window == null)
            return;
        Window.SetDecorFitsSystemWindows(false);
        if (Window.InsetsController is { } c)
        {
            c.Hide(WindowInsets.Type.SystemBars());
            c.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
    }

    /// <summary>Une question à deux réponses.</summary>
    private void Ask(string text, string yes, Action onYes, string no, Action onNo)
    {
        new AlertDialog.Builder(this)
            .SetTitle("Open Fire Department")!
            .SetMessage(text)!
            .SetCancelable(false)!
            .SetPositiveButton(yes, (_, _) => onYes())!
            .SetNegativeButton(no, (_, _) => onNo())!
            .Show();
    }

    // ------------------------------------------------------------------ fichiers de l'APK

    private long Installed() => PackageManager!.GetPackageInfo(PackageName!, 0)!.LastUpdateTime;

    /// <summary>
    /// Fichiers fournis avec OpenFD (languages/*.ini, Assets/…) : copiés depuis l'APK dans les fichiers de l'application,
    /// à chaque nouvelle installation ou mise à jour de l'APK.
    /// </summary>
    private void CopyAssets()
    {
        string dest = AppDirs.Base;
        string stamp = Path.Combine(dest, ".version");
        string version = Installed().ToString();
        if (File.Exists(stamp) && File.ReadAllText(stamp) == version)
            return;
        foreach (string top in new[] { "languages", "Assets" })
            CopyAssetDir(top, Path.Combine(dest, top));
        Directory.CreateDirectory(dest);
        File.WriteAllText(stamp, version);
    }

    private void CopyAssetDir(string assetPath, string destDir)
    {
        string[] children = Assets!.List(assetPath) ?? Array.Empty<string>();
        if (children.Length == 0)
        {
            // un fichier ; « .openfd » à la fin : ajouté au rangement (OpenFD.Android.csproj : fichiers .class), retiré ici
            Directory.CreateDirectory(Path.GetDirectoryName(destDir)!);
            using Stream src = Assets.Open(assetPath);
            string target = destDir.EndsWith(".openfd", StringComparison.Ordinal) ? destDir[..^".openfd".Length] : destDir;
            using FileStream dst = File.Create(target);
            src.CopyTo(dst);
            return;
        }
        Directory.CreateDirectory(destDir);
        foreach (string c in children)
            CopyAssetDir(assetPath + "/" + c, Path.Combine(destDir, c));
    }
}
