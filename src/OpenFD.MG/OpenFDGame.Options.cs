using System.Text.Json;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

using OpenFD.Formats;
using OpenFD.Game;

using SN = System.Numerics;

namespace OpenFD.MG;

// menu principal (lancer une mission, charger une sauvegarde, options, quitter) et écran des options
public sealed partial class OpenFDGame
{
    /// <summary>Numéro de la livraison (openfdN) : mention du menu principal et titre de l'éditeur.</summary>
    internal const string BuildNumber = "433";

    private Settings _settings = new();
    private int _screen;          // 0 menu principal, 1 choix de la mission, 2 options, 3 pause, 4 sauvegardes, 9 choix du jeu
    private int _mainIndex, _optIndex;
    /// <summary>Onglet des options : 0 sons, 1 graphiques, 2 jeu.</summary>
    private int _optTab;
    private int _optScroll;              // options : première ligne affichée (la liste défile si elle ne tient pas)
    private bool _optScrollDrag;         // curseur de la barre de défilement tiré à la souris
    private float _optScrollGrab;
    /// <summary>Anticrénelage en service (0 : sans ; FD3_SANS_MSAA, carte qui le refuse).</summary>
    private readonly int _msaaStart;
    /// <summary>Anticrénelage enregistré au démarrage du jeu (Settings.Antialiasing) : un autre choix attend le prochain lancement.</summary>
    private readonly int _aaAtStart;
    private static readonly int[] AaValues = [0, 2, 4, 8];
    private static readonly string[] TexQ = ["high", "med", "low"];
    // « xmas » : les unités de la mission, en tenue de Noël (XmasLook)
    private static readonly string[] Nats = ["", "us", "fr", "gb", "gr", "ua", "lp", XmasLook.Nationality];
    private static readonly string[] NatKeys = ["MissionNat", "USA", "France", "England", "Germany", "Ukraine", "SpecialUnit", "Christmas"];
    private static readonly Dictionary<string, string> LangNames = new(StringComparer.OrdinalIgnoreCase)
    { ["FRA"] = "Français", ["ENG"] = "English", ["GER"] = "Deutsch", ["ITA"] = "Italiano", ["SPA"] = "Español", ["UKR"] = "Ukrainska", ["RUS"] = "Russkiy" };

    /// <summary>
    /// Police du jeu : Data\Localize\Lang_XXX\Data\Fonte\font18.fnt pour la langue choisie s'il y en a une, sinon
    /// Data\Fonte\font18.fnt ; la police du projet ne sert plus qu'aux caractères absents (flèches…).
    /// </summary>
    private void UseGameFont(string? lang)
    {
        string? Find(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals("font18.fnt", StringComparison.OrdinalIgnoreCase)) : null;
        string? path = null;
        if (!string.IsNullOrEmpty(lang))
        {
            string root = CasePath.Combine(_files.DataDir, "Localize");
            string? ld = Directory.Exists(root) ? Directory.EnumerateDirectories(root).FirstOrDefault(d => Path.GetFileName(d).Equals("Lang_" + lang, StringComparison.OrdinalIgnoreCase)) : null;
            if (ld != null)
                path = Find(CasePath.Combine(ld, "Data", "Fonte")) ?? Find(CasePath.Combine(ld, "data", "fonte"));
        }
        path ??= Find(CasePath.Combine(_files.DataDir, "Fonte"));
        Font? f = path != null ? Font.LoadFnt(GraphicsDevice, path) : null;
        if (f == null)
        {
            if (_font != null)
                return;   // police de la langue introuvable : on garde l'actuelle
            throw new FileNotFoundException("Police du jeu introuvable : Data\\Fonte\\font18.fnt");
        }
        _font?.Texture?.Dispose();
        _font = f;
        _ui.Font = f;
    }
    private string? _fontLang = "?";

    // ---- résolution de l'écran ----
    private string? _appliedRes;
    private List<string> Resolutions()
    {
        List<string> l = [""];
        try
        {
            l.AddRange(GraphicsAdapter.DefaultAdapter.SupportedDisplayModes.Where(m => m.Width >= 800 && m.Height >= 600)
                .Select(m => (m.Width, m.Height)).Distinct().OrderBy(m => m.Width).ThenBy(m => m.Height).Select(m => $"{m.Width}x{m.Height}"));
        }
        catch { }
        foreach (string r in new[] { "1280x720", "1600x900", "1920x1080" })
            if (!l.Contains(r))
                l.Add(r);
        if (!l.Contains(_settings.Resolution))
            l.Add(_settings.Resolution);
        return l;
    }

    /// <summary>Argument « -windowed » : toujours en fenêtre, quel que soit le réglage enregistré (qui n'est pas modifié).</summary>
    public bool ForceWindowed { get; set; }

    // plein écran voulu maintenant : le réglage, sauf « -windowed »
    private bool FullscreenNow => _settings.Fullscreen && !ForceWindowed;

    // le joueur bascule lui-même (Alt + Entrée, options) : « -windowed » ne compte plus
    private void ToggleFullscreen()
    {
        bool want = !FullscreenNow;
        ForceWindowed = false;
        _settings.Fullscreen = want;
    }

    private void ApplyResolution()
    {
        if (CapturePath != null || AppPlatform.Mobile)
            return;   // Android, iOS : toujours l'écran entier
        string key = _settings.Resolution + (FullscreenNow ? "F" : "W");
        if (_appliedRes == key)
            return;
        bool first = _appliedRes == null;
        _appliedRes = key;
        string[] parts = _settings.Resolution.Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
        {
            _gdm.PreferredBackBufferWidth = w;
            _gdm.PreferredBackBufferHeight = h;
        }
        else if (!first || FullscreenNow)
        {
            DisplayMode mode = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
            if (FullscreenNow)
            {
                _gdm.PreferredBackBufferWidth = mode.Width;
                _gdm.PreferredBackBufferHeight = mode.Height;
            }
            else
            {
                _gdm.PreferredBackBufferWidth = (int)Math.Min(1400 * _dpiScale, mode.Width * 0.92f);
                _gdm.PreferredBackBufferHeight = (int)Math.Min(860 * _dpiScale, mode.Height * 0.88f);
            }
        }
        else if (!FullscreenNow && !_gdm.IsFullScreen)
            return;   // au démarrage, sans réglage : la fenêtre par défaut
        _gdm.IsFullScreen = FullscreenNow;
        _gdm.ApplyChanges();
    }

    /// <summary>Alt + Entrée, partout (menus, partie, vidéos) : bascule plein écran / fenêtre.</summary>
    private void AltEnter()
    {
        if (!IsActive)
            return;
        KeyboardState k = Keyboard.GetState();
        bool alt = k.IsKeyDown(Keys.LeftAlt) || k.IsKeyDown(Keys.RightAlt);
        bool down = alt && k.IsKeyDown(Keys.Enter);
        if (down && !_altEnterDown)
        {
            ToggleFullscreen();
            ApplyResolution();
            _settings.Save();
        }
        _altEnterDown = down;
        if (down)
            _kPrev = k;   // l'Entrée ne valide pas en plus le menu
    }

    private void ApplySettings()
    {
        ApplyResolution();
        TouchScreen.MouseFromTouch(!TouchWanted);
        if (_fontLang != _settings.Language)
        {
            _fontLang = _settings.Language;
            UseGameFont(_settings.Language);
        }
        _files.TextureQuality = _settings.Textures;
        _shadowsOn = _settings.Shadows;
        _reflections = _settings.Reflections && Environment.GetEnvironmentVariable("FD3_SANS_REFLETS") == null;   // essai : comparer sans reflets
        if (Localization.Forced != _settings.Language)
        {
            Localization.Forced = _settings.Language;
            _loc = null;
            _missions.Clear();
            _allMissions.Clear();
            _iniTexts.Clear();
        }
        UnitManager.Nationality = _settings.Nationality;
        _audio?.Db.ApplyLanguage(_files.DataDir, string.IsNullOrEmpty(_settings.Language) ? null : _settings.Language);
        // l'ancienne valeur par défaut (150 %) délavait l'image : 100 % donne les mêmes couleurs que le jeu d'origine
        if (!_settings.BrightnessNeutral)
        {
            if (_settings.Brightness == 150)
                _settings.Brightness = 100;
            _settings.BrightnessNeutral = true;
            _settings.Save();
        }
        _bright = Math.Clamp(_settings.Brightness, 40, 200) / 100f;
        ApplyGameplay(_settings.Gameplay ?? new GameplaySettings());
        ApplyVolumes();
    }

    /// <summary>Volumes des options, ou zéro partout quand le son est coupé (touche S).</summary>
    private void ApplyVolumes()
    {
        if (_audio != null)
        {
            _audio.Master = 0.8f * Math.Clamp(_settings.Volume, 0, 100) / 100f;
            _audio.VoiceVolume = Math.Clamp(_settings.VolumeVoice, 0, 100) / 100f;
            _audio.EffectsVolume = Math.Clamp(_settings.VolumeEffects, 0, 100) / 100f;
            _audio.MusicVolume = Math.Clamp(_settings.VolumeMusic, 0, 100) / 100f;
        }
        if (_music != null)
            _music.Volume = _muted ? 0 : Math.Clamp(_settings.Volume, 0, 100) / 100f * Math.Clamp(_settings.VolumeMusic, 0, 100) / 100f;
        // son coupé (touche S) : tous les sons de MonoGame (effets, voix, musique, vidéos) à zéro
        try { Microsoft.Xna.Framework.Audio.SoundEffect.MasterVolume = _muted ? 0f : 1f; } catch (Exception) { }
        // vidéos en cours (fond du menu pendant les options, intro, briefing, cinématique) : le volume général tout de suite
        if (_intro != null)
            _intro.Volume = VideoVolume;
        if (_menuVideo != null)
            _menuVideo.Volume = VideoVolume * 0.6f;
        if (_briefing != null)
            _briefing.Volume = VideoVolume;
        if (_missionVideo != null)
            _missionVideo.Volume = VideoVolume;
    }

    /// <summary>Son coupé par la touche S (et remis en la pressant de nouveau) ; pas enregistré dans les options.</summary>
    private bool _muted;

    private void ToggleMute()
    {
        _muted = !_muted;
        ApplyVolumes();
        Log(_muted ? "Son coupé (S pour le remettre)" : "Son remis");
    }

    /// <summary>Réglages de jeu (Gameplay) : ceux du joueur, ou ceux du serveur pendant une partie en réseau.</summary>
    private const float OldArrowShift = 1.6f;

    /// <summary>Réglages « Gameplay » du fichier d'options (créés s'il n'y en a pas).</summary>
    private GameplaySettings Gp => _settings.Gameplay ??= new GameplaySettings();

    /// <summary>
    /// Une case de l'onglet Gameplay changée : gardée dans le fichier, et appliquée tout de suite, sauf pendant une partie
    /// revue, en réseau ou rechargée avec ses propres réglages (les règles de la partie y restent celles de son départ :
    /// sinon les joueurs ne joueraient plus la même partie) ; elle vaut alors pour la prochaine.
    /// </summary>
    private void GameplayChanged()
    {
        if (_replay == null && !_netGame && !_replayGameplay)
            ApplyGameplay(Gp);
        _settings.Save();
    }

    /// <summary>Réglages de jeu en place (JSON), tels que la dernière ApplyGameplay les a reçus : écrits dans les sauvegardes et les replays.</summary>
    private string _activeGameplay = "";

    private void ApplyGameplay(GameplaySettings gp)
    {
        UnitManager.HeatFactor = gp.HeatFactor;
        UnitManager.SmokeFactor = gp.SmokeFactor;
        UnitManager.AmbulanceHeal = gp.AmbulanceHeal;
        UnitManager.ReviveStamina = Math.Clamp(gp.ReviveStamina, 0.05f, 1f);
        UnitManager.VehicleFireFactor = gp.VehicleFireFactor;
        UnitManager.AutoAttackRange = Math.Clamp(gp.AutoAttackRange, 1f, 10f);
        UnitManager.AttackBackOff = Math.Clamp(gp.AttackBackOff, 0.1f, 1f);
        UnitManager.StaminaLoss = Math.Clamp(gp.StaminaLoss, 0f, 5f);
        ExplosionSystem.ObjectiveTimeFactor = Math.Clamp(gp.ObjectiveTimeFactor, 0.1f, 20f);
        UnitManager.CarrySpeed = Math.Clamp(gp.CarrySpeed, 0.2f, 1f);
        UnitManager.OnlyOneOnLadder = gp.OnlyOneOnLadder;
        OpenFD.Fire.FireWorld.SpreadRadiusFactor = Math.Clamp(gp.FireSpreadRadiusFactor, 0.1f, 5f);
        UnitManager.ReanimateFirefighter = gp.ReanimateFirefighter;
        UnitManager.EnableDeath = gp.EnableDeath;
        UnitManager.EnableHoses = gp.EnableHoses || HosesTest;   // (essai : FD3_TUYAUX)
        UnitManager.HoseMaxLength = Math.Clamp(gp.HoseMaxLength, 500f, 200000f);
        UnitManager.SupplyHoseMaxLength = Math.Clamp(gp.SupplyHoseMaxLength, 300f, 200000f);
        UnitManager.DeathTime = Math.Clamp(gp.DeathTime, 5f, 7200f);
        UnitManager.ConsciousTime = Math.Clamp(gp.ConsciousTime, 5f, 7200f);
        UnitManager.DeathFireFactor = Math.Clamp(gp.DeathFireFactor, 1f, 100f);
        UnitManager.DeathFireRange = Math.Clamp(gp.DeathFireRange, 0f, 5000f);
        // ancienne valeur par défaut (1,6, trop lente) : remplacée par la nouvelle, trois fois plus rapide
        if (MathF.Abs(gp.ArrowShiftSpeed - OldArrowShift) < 0.001f)
            gp.ArrowShiftSpeed = new GameplaySettings().ArrowShiftSpeed;
        _arrowShift = Math.Clamp(gp.ArrowShiftSpeed, 1f, 15f);
        _flameFps = Math.Clamp(gp.FlameSpeed, 0.5f, 60f);
        _flameFpsVar = Math.Clamp(gp.FlameSpeedVariation, 0f, 60f);
        _activeGameplay = JsonSerializer.Serialize(gp);
    }

    // ---- textes des menus : ceux du jeu (Data\Localize\Lang_XXX\Interface_XXX.loc), sinon le texte français donné ----
    private readonly HashSet<string> _missingTexts = [];
    /// <summary>Textes où languages\&lt;langue&gt;.ini passe avant le jeu (« Credits » : « Générique original », le
    /// générique du jeu d'origine, pas celui d'OpenFD).</summary>
    private static readonly HashSet<string> OwnTextFirst = new(StringComparer.OrdinalIgnoreCase) { "Credits" };
    private string L(string key, string fallback)
    {
        _loc ??= Localization.Load(_files.DataDir);
        if (OwnTextFirst.Contains(key.TrimStart('&')))
        {
            string first = string.IsNullOrEmpty(_settings.Language) ? _loc.Language : _settings.Language;
            if (IniTexts(first).TryGetValue(key.TrimStart('&'), out string? mine))
                return mine;
        }
        string t = _loc.Get(key);
        if (string.IsNullOrWhiteSpace(t) || t.Equals(key.TrimStart('&'), StringComparison.Ordinal))
        {
            // absent des fichiers du jeu (ou égal à sa clé : « &Credits » = « Credits » en anglais) : le texte de
            // languages\<langue>.ini, sous le nom de la clé sans « & » (« Credits = Générique ») ou sous le texte
            // français prévu (« Retour = Back »), sinon le texte prévu
            string lang = string.IsNullOrEmpty(_settings.Language) ? _loc.Language : _settings.Language;
            string name = key.TrimStart('&');
            if (IniTexts(lang).TryGetValue(name, out string? own) || IniTexts(lang).TryGetValue(fallback, out own))
                return own;
            if (IniTexts(DefaultLanguage).TryGetValue(name, out own) || IniTexts(DefaultLanguage).TryGetValue(fallback, out own))
                return own;
            if (_missingTexts.Add(fallback))
                Console.WriteLine($"Texte sans traduction du jeu : « {fallback} »");
            return fallback;
        }
        return Nice(t);
    }
    // « CAMPAGNE » → « Campagne » (le jeu écrit ses boutons en capitales)
    private static string Nice(string t)
    {
        t = t.Trim().Trim('*').Trim().TrimEnd(':').Trim();
        if (t.Length > 1 && t.Any(char.IsLetter) && t.Where(char.IsLetter).All(char.IsUpper))
            t = t.ToLower();
        return t.Length > 0 ? char.ToUpper(t[0]) + t[1..] : t;
    }
    // textes sans équivalent dans les fichiers du jeu : dossier « languages » du projet, un fichier INI par langue
    // (FRA.ini, ENG.ini…) ; valeur vide ou absente : celle de la langue par défaut (FRA.ini), sinon le texte ci-dessous
    private static readonly Dictionary<string, string> OwnTexts = new()
    {
        ["InvertX"] = "Rotation : inverser l'axe horizontal",
        ["InvertY"] = "Rotation : inverser l'axe vertical",
        ["EdgeScroll"] = "Déplacer la caméra par la souris aux limites de l'écran",
        ["Brightness"] = "Luminosité",
        ["HudScale"] = "Taille du HUD",
        ["Resolution"] = "Résolution de l'écran",
        ["Fullscreen"] = "Plein écran",
        ["Windowed"] = "Fenêtre",
        ["Textures"] = "Qualité des textures",
        ["Shadows"] = "Ombres",
        ["Language"] = "Langue",
        ["Antialiasing"] = "Anticrénelage",
        ["RestartNote"] = "Relancez le jeu pour appliquer les changements",
        ["TabSound"] = "Sons",
        ["TabGraphics"] = "Graphiques",
        ["TabGame"] = "Jeu",
        ["TabGameplay"] = "Gameplay",
        ["GpEnableDeath"] = "Activer la mort",
        ["GpOnlyOneOnLadder"] = "Seulement une unité simultanément sur les échelles",
        ["GpReanimateFirefighter"] = "Autoriser la réanimation des pompiers",
        ["GpEnableHoses"] = "Activer la gestion des tuyaux",
        ["CameraFollow"] = "Suivi caméra",
        ["Preview"] = "Caméra aperçu (touche P)",
        ["ShowMinimap"] = "Voir la mini-map (touche M)",
        ["RenderScale"] = "Résolution de rendu",
        ["ShowBattery"] = "Afficher la batterie",
        ["FireParticles"] = "Feu en particules",
        ["TreeWind"] = "Arbres dans la brise",
        ["Nationality"] = "Nationalité des unités",
        ["TabControls"] = "Commandes",
        ["TouchScreenOpt"] = "Utiliser l'écran tactile",
        ["GamepadOpt"] = "Utiliser la manette",
        ["ShowOrders"] = "Afficher les ordres en cours",
        ["Yes"] = "Oui",
        ["No"] = "Non",
        ["High"] = "Haute",
        ["Medium"] = "Moyenne",
        ["Low"] = "Basse",
        ["Auto"] = "Automatique (langue installée)",
        ["MissionNat"] = "Celle de la mission",
        ["USA"] = "États-Unis",
        ["France"] = "France",
        ["England"] = "Angleterre",
        ["Germany"] = "Allemagne",
        ["Ukraine"] = "Ukraine",
        ["SpecialUnit"] = "Special Unit",   // l'équipe pour rire cachée dans le jeu (« lp ») : même nom dans toutes les langues
        ["Christmas"] = "Noël",
        ["NoSave"] = "Aucune sauvegarde",
        ["HelpLoad"] = "Haut / Bas · Entrée : charger · Suppr : effacer · Échap : retour",
        ["HelpMain"] = "Haut / Bas · Entrée · Échap",
        ["HelpPause"] = "Haut / Bas · Entrée · Échap / Espace : reprendre",
        ["HelpOptions"] = "Tab : onglet · Haut / Bas · < > · Échap : retour",
        ["HelpEnd"] = "Entrée : rejouer · Échap : menu des missions",
        ["OtherMissions"] = "Autres missions",
        ["Credits"] = "Générique",
        ["DiffEasy"] = "Facile",
        ["DiffNormal"] = "Normal",
        ["DiffHard"] = "Difficile",
        ["Difficulty"] = "Difficulté : {0}",
        ["HelpMissions"] = "Haut / Bas ou souris : mission · < > : difficulté · Entrée ou clic : jouer · Échap : retour",
        ["OptionsNote"] = "Textures, langue des textes et nationalité : à la prochaine mission chargée.",
    };
    public const string DefaultLanguage = "FRA";
    private readonly Dictionary<string, Dictionary<string, string>> _iniTexts = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, string> IniTexts(string lang)
    {
        if (_iniTexts.TryGetValue(lang, out Dictionary<string, string>? d))
            return d;
        d = new(StringComparer.OrdinalIgnoreCase);
        string dir = Path.Combine(AppDirs.Base, "languages");
        string? file = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.ini", CasePath.NoCase).FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(lang, StringComparison.OrdinalIgnoreCase)) : null;
        bool editor = false;   // section [EDITOR] : textes de l'éditeur de missions, pas ceux du jeu
        if (file != null)
            foreach (string raw in File.ReadAllLines(file, System.Text.Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.StartsWith('['))
                    editor = line.Equals("[EDITOR]", StringComparison.OrdinalIgnoreCase);
                if (editor || line.Length == 0 || line.StartsWith(';') || line.StartsWith('['))
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string v = line[(eq + 1)..].Trim().Trim('"');
                if (v.Length > 0)
                    d[line[..eq].Trim()] = v;
            }
        return _iniTexts[lang] = d;
    }

    private string O(string k)
    {
        _loc ??= Localization.Load(_files.DataDir);
        string lang = string.IsNullOrEmpty(_settings.Language) ? _loc.Language : _settings.Language;
        if (IniTexts(lang).TryGetValue(k, out string? v))
            return v;
        if (IniTexts(DefaultLanguage).TryGetValue(k, out v))
            return v;
        return OwnTexts.TryGetValue(k, out v) ? v : k;
    }

    private int _optionsFrom;     // écran où revenir en quittant les options (0 menu principal, 3 pause)
    private bool _inGame;         // menu ouvert par-dessus une partie en cours (pause)
    private int _pauseIndex;
    private bool _savedNote;   // « Sauver » vient d'être choisi dans la pause

    /// <summary>Pause en cours de partie (Échap ou Espace) : menu de pause par-dessus le jeu figé.</summary>
    private void OpenPause()
    {
        if (_session == null)
        {
            OpenMenu();
            return;
        }
        _menu = true;
        _inGame = true;
        _screen = 3;
        _pauseIndex = 0;
        _savedNote = false;
        _audio?.PauseAll(true);
    }

    // ---- confirmation de « Recommencer », « Abandonner » et « Quitter le jeu » dans la pause, et de « Quitter » sur
    // l'écran principal : le bouton choisi (gauche / droite : flèches, croix ou stick gauche de la manette) se valide avec
    // Entrée ou A ; un clic sur Oui ou Non ; Non aussi par Échap, clic droit, deux doigts, B, retour d'Android ----
    private (string ask, Action act)? _pauseAsk;

    /// <summary>Question Oui / Non (pause, Quitter, effacement) : le bouton « Non » est choisi (sinon « Oui »).</summary>
    private bool _askNo;

    /// <summary>
    /// Réponse à une question Oui / Non : 1 oui, 0 non, -1 pas encore. Gauche / droite (flèches, croix ou stick gauche de
    /// la manette, Tab) choisissent le bouton, la souris qui passe dessus aussi ; Entrée (A) valide le bouton choisi.
    /// </summary>
    private int AskAnswer(KeyboardState k, MouseState m, (float x, float y, float w, float h) yes, (float x, float y, float w, float h) no)
    {
        (float mx, float my) = Fb(m.X, m.Y);
        bool click = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        if (Pressed(k, Keys.Left) || Pressed(k, Keys.Up))
            _askNo = false;
        if (Pressed(k, Keys.Right) || Pressed(k, Keys.Down))
            _askNo = true;
        if (Pressed(k, Keys.Tab))
            _askNo = !_askNo;
        if (m.X != _mPrev.X || m.Y != _mPrev.Y || click)
        {
            if (Inside(yes, mx, my))
                _askNo = false;
            else if (Inside(no, mx, my))
                _askNo = true;
        }
        if (click && Inside(yes, mx, my))
            return 1;
        if (click && Inside(no, mx, my))
            return 0;
        if (Pressed(k, Keys.Enter))
            return _askNo ? 0 : 1;
        if (MenuBack(k, m))
            return 0;
        return -1;
    }

    /// <summary>Boutons Oui et Non d'une question : le bouton choisi est plus clair et encadré.</summary>
    private void DrawAskButtons((float x, float y, float w, float h) yes, string yesLabel, (float x, float y, float w, float h) no, string noLabel)
    {
        float lh = _ui.LineHeight;
        SN.Vector4 txt = new(0.93f, 0.92f, 0.9f, 1);
        (float mx, float my) = Fb(PointerState().X, PointerState().Y);
        foreach (((float x, float y, float w, float h) b, string label, SN.Vector4 col, bool isNo) in new[] {
            (yes, yesLabel, new SN.Vector4(0.75f, 0.2f, 0.12f, 0.95f), false), (no, noLabel, new SN.Vector4(0.25f, 0.25f, 0.28f, 0.95f), true) })
        {
            bool chosen = isNo == _askNo;
            bool lit = chosen || (!_padActive && Inside(b, mx, my));   // à la manette : seulement le bouton choisi
            _ui.Rect(b.x, b.y, b.w, b.h, lit ? col * new SN.Vector4(1.3f, 1.3f, 1.3f, 1) : col);
            if (chosen)
                _ui.Frame(b.x, b.y, b.w, b.h, new SN.Vector4(1f, 0.92f, 0.75f, 1), MathF.Max(1, 2 * _scale));
            _ui.Text(b.x + (b.w - _ui.Measure(label)) / 2, b.y + (b.h - lh) / 2, label, txt);
        }
    }

    private void PauseAskInput(KeyboardState k, MouseState m)
    {
        if (_pauseAsk is not { } pa)
            return;
        (_, _, _, _, (float x, float y, float w, float h) yes, (float x, float y, float w, float h) no) = PauseAskLayout();
        int answer = AskAnswer(k, m, yes, no);
        if (answer < 0)
            return;
        _pauseAsk = null;
        if (answer == 1)
            pa.act();
    }

    private (float x, float y, float w, float h, (float x, float y, float w, float h) yes, (float x, float y, float w, float h) no) PauseAskLayout()
    {
        float lh = _ui.LineHeight;
        string ask = _pauseAsk?.ask ?? "";
        float w = MathF.Min(_fbW * 0.9f, MathF.Max(460 * _scale, MathF.Max(_ui.Measure(ask), _ui.Measure(Hud("AskKeys"))) + 60 * _scale)), h = lh * 5f + 30 * _scale;
        float x = (_fbW - w) / 2, y = (_fbH - h) / 2;
        float bw = MathF.Max(MathF.Max(_ui.Measure(Hud("AskYes")), _ui.Measure(Hud("AskNo"))) + 40 * _scale, 120 * _scale), bh = lh * 1.7f;
        float by = y + h - bh - 14 * _scale, gap = 24 * _scale;
        return (x, y, w, h, ((_fbW - gap) / 2 - bw, by, bw, bh), ((_fbW + gap) / 2, by, bw, bh));
    }

    private void DrawPauseAsk()
    {
        if (_pauseAsk is not { } pa)
            return;
        (float x, float y, float w, float h, (float x, float y, float w, float h) yes, (float x, float y, float w, float h) no) = PauseAskLayout();
        float lh = _ui.LineHeight;
        SN.Vector4 accent = new(1f, 0.48f, 0.18f, 1), txt = new(0.93f, 0.92f, 0.9f, 1), muted = new(0.6f, 0.6f, 0.6f, 1);
        _ui.Rect(0, 0, _fbW, _fbH, new SN.Vector4(0, 0, 0, 0.55f));
        _ui.Rect(x, y, w, h, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.97f));
        _ui.Frame(x, y, w, h, accent, MathF.Max(1, 2 * _scale));
        string keys = Hud("AskKeys");
        float ty = y + 14 * _scale;
        _ui.Text((_fbW - _ui.Measure(pa.ask)) / 2, ty, pa.ask, accent);
        _ui.Text((_fbW - _ui.Measure(keys)) / 2, ty + lh * 1.5f, keys, muted);
        DrawAskButtons(yes, Hud("AskYes"), no, Hud("AskNo"));
    }

    /// <summary>« Quitter » (écran principal, Échap) ou « Quitter le jeu » (pause) : demande d'abord confirmation.</summary>
    private void AskQuit() => _pauseAsk = (Hud(_screen == 3 && _session != null ? "AskQuitInGame" : "AskQuit"), QuitGame);

    private void ClosePause()
    {
        _pauseAsk = null;
        _menu = false;
        _inGame = false;
        _paused = false;
        _settings.Save();
        _audio?.PauseAll(false);
    }

    private void ScreenInput(KeyboardState k, MouseState m)
    {
        // aucune question ouverte : la prochaine s'ouvrira sur « Oui » (Entrée y répond oui, comme avant)
        if (_pauseAsk == null && _deleteAsk < 0)
            _askNo = false;
        if (_screen == 1)
        {
            CampaignInput(k, m);
            return;
        }
        if (_screen == 5)
        {
            MenuInput(k, m);
            return;
        }
        if (_screen == 9)
        {
            GameChoiceInput(k, m);
            return;
        }
        if (_screen == 6)
        {
            NetHomeInput(k, m);
            return;
        }
        if (_screen == 7)
        {
            NetHostInput(k, m);
            return;
        }
        if (_screen == 8)
        {
            NetClientInput(k, m);
            return;
        }
        if (_screen == 4)
        {
            LoadScreenInput(k, m);
            return;
        }
        if (_screen == 10)
        {
            KeysScreenInput(k, m);
            return;
        }
        // pause : « Recommencer », « Abandonner » ou « Quitter le jeu » attend sa confirmation ; écran principal : « Quitter »
        if ((_screen == 3 || _screen == 0) && _pauseAsk != null)
        {
            PauseAskInput(k, m);
            return;
        }
        List<Row> rows = Rows();
        ref int idx = ref (_screen == 0 ? ref _mainIndex : ref _screen == 3 ? ref _pauseIndex : ref _optIndex);
        // clic droit : pas sur l'écran principal (il quitterait le jeu) ni dans la pause ou ses options ; deux doigts : pas
        // sur l'écran principal
        if (MenuBack(k, m, _screen != 0 && _screen != 3 && _optionsFrom != 3, _screen != 0) || (_screen == 3 && Pressed(k, Keys.Space)))
        {
            if (_screen == 0)
                AskQuit();
            else if (_screen == 3)
                ClosePause();
            else
            {
                _screen = _optionsFrom;
                _settings.Save();
            }
            return;
        }
        (float mx, float my) = Fb(m.X, m.Y);
        bool click = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        if (_screen == 2)
        {
            // onglets : Tab (Maj + Tab : en arrière), Page préc. / suiv., ou un clic sur l'onglet
            int tab = _optTab;
            bool shift = k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift);
            if (Pressed(k, Keys.Tab))
                tab += shift ? -1 : 1;
            if (Pressed(k, Keys.PageDown))
                tab++;
            if (Pressed(k, Keys.PageUp))
                tab--;
            if (click && OptionTabAt(mx, my) is int t)
                tab = t;
            tab = (tab % OptionTabCount + OptionTabCount) % OptionTabCount;
            if (tab != _optTab)
            {
                _optTab = tab;
                _optIndex = 0;
                _optScroll = 0;
                return;
            }
        }
        bool keyMove = Pressed(k, Keys.Down) || Pressed(k, Keys.Up);
        if (Pressed(k, Keys.Down))
            idx = Math.Min(rows.Count - 1, idx + 1);
        if (Pressed(k, Keys.Up))
            idx = Math.Max(0, idx - 1);
        int dir = Pressed(k, Keys.Right) ? 1 : Pressed(k, Keys.Left) ? -1 : 0;
        bool go = Pressed(k, Keys.Enter);
        (float lx, float ly, float lw, float lh) = ScreenLayout(LayoutRows(rows.Count));
        // options trop nombreuses pour l'écran : la liste défile (molette, barre à droite ; au clavier, la ligne choisie
        // reste visible)
        (int first, int vis) = VisibleRows(rows.Count);
        if (_screen == 2 && rows.Count > vis)
        {
            if (keyMove)
            {
                if (idx < _optScroll)
                    _optScroll = idx;
                else if (idx >= _optScroll + vis)
                    _optScroll = idx - vis + 1;
            }
            int wheel = m.ScrollWheelValue - _mPrev.ScrollWheelValue;
            if (wheel != 0 && mx >= lx - 12 * _scale && mx <= lx + lw + 40 * _scale && my >= ly && my <= ly + vis * lh)
                _optScroll -= Math.Sign(wheel);
            (float tx, float ty, float tw, float th) = OptionsTrack(lx, ly, lw, lh, vis);
            (float bx, float by, float bw, float bh) = OptionsThumb(lx, ly, lw, lh, vis, rows.Count);
            if (click && mx >= bx && mx <= bx + bw && my >= by && my <= by + bh)
            {
                _optScrollDrag = true;
                _optScrollGrab = my - by;
                click = false;
            }
            else if (click && mx >= tx && mx <= tx + tw && my >= ty && my <= ty + th)
            {
                _optScroll += my < by ? -vis : vis;
                click = false;
            }
            if (_optScrollDrag && m.LeftButton == ButtonState.Pressed)
            {
                float kk = (my - _optScrollGrab - ty) / MathF.Max(1, th - bh);
                _optScroll = (int)MathF.Round(Math.Clamp(kk, 0, 1) * (rows.Count - vis));
            }
            _optScroll = Math.Clamp(_optScroll, 0, rows.Count - vis);
            first = _optScroll;
        }
        if (m.LeftButton == ButtonState.Released)
            _optScrollDrag = false;
        for (int i = first; i < first + vis; i++)
        {
            float y = ly + (i - first) * lh;
            if (mx < lx || mx > lx + lw || my < y || my > y + lh)
                continue;
            if (m.X != _mPrev.X || m.Y != _mPrev.Y || click)
                idx = i;
            if (click)
            {
                go = true;
                // option à valeur : clic sur la moitié gauche de la ligne, la valeur descend ; sur la moitié droite, elle monte
                dir = rows[i].Value == null ? 1 : mx < lx + lw / 2 ? -1 : 1;
            }
        }
        if (rows.Count == 0)
            return;
        Row row = rows[Math.Clamp(idx, 0, rows.Count - 1)];
        if (row.Enabled && (go || dir != 0))
            row.Act(dir == 0 ? 1 : dir);
    }

    private sealed record Row(string Label, string? Value, bool Enabled, Action<int> Act);

    private List<Row> Rows() => _screen switch { 0 => MainRows(), 3 => PauseRows(), _ => OptionRows() };

    private List<Row> MainRows() =>
    [
        new(L("&Campaign", "Campagne"), null, true, _ => OpenGameFor(1)),
        new(O("OtherMissions"), null, true, _ => OpenGameFor(5)),
        new(L("&Multiplayer", "Multijoueur"), null, true, _ => OpenMultiplayer()),
        new(L("&LoadSavedGame", "Charger une sauvegarde"), null, true, _ => OpenLoadScreen(0)),
        new(Hud("ReplayMenu"), null, true, _ => OpenReplayScreen()),
        new(L("&Options", "Options"), null, true, _ =>
        {
            _optionsFrom = 0;
            _screen = 2;
            _optIndex = 0;
        }),
        new(L("&Credits", "Générique"), null, VideoPath("credits.bik") != null, _ => StartCredits()),
        new(L("&Exit", "Quitter"), null, true, _ => AskQuit()),
    ];

    private List<Row> PauseRows()
    {
        if (_netGame)
            return NetPauseRows();
        List<Row> rows = SoloPauseRows();
        // mission lancée par l'éditeur (-test=) : pas d'« Abandonner la mission »
        if (TestMission != null)
            rows.RemoveAll(r => r.Label == L("&AbortMission", "Abandonner la mission"));
        return rows;
    }

    private List<Row> SoloPauseRows() =>
    [
        new(L("&ResumeGame", "Reprendre"), null, true, _ => ClosePause()),
        new(_savedNote ? L("&Save", "Sauver") + " - OK" : L("&Save", "Sauver"), null, !_ended && _replay == null, _ => { _savedNote = SaveGame() != null; }),
        new(L("&Load", "Charger"), null, true, _ => OpenLoadScreen(3)),
        new(L("&Options", "Options"), null, true, _ =>
        {
            _optionsFrom = 3;
            _screen = 2;
            _optIndex = 0;
        }),
        new(L("&RestartMission", "Recommencer la mission"), null, true, _ => _pauseAsk = (Hud("AskRestartMission"), () =>
        {
            _inGame = false;
            _audio?.PauseAll(false);
            StartBriefing(_mission, _difficulty, BriefingOf(_mission));   // le briefing repasse, puis la mission recommence
        })),
        new(L("&AbortMission", "Abandonner la mission"), null, true, _ => _pauseAsk = (Hud("AskAbortMission"), () =>
        {
            _inGame = false;
            _audio?.PauseAll(false);
            OpenMenu();
        })),
        new(L("&ExitGame", "Quitter le jeu"), null, true, _ => AskQuit()),
    ];

    // partie en réseau : ni chargement ni recommencer ; « Abandonner » quitte la partie (le serveur ramène tout le monde au salon)
    private List<Row> NetPauseRows() =>
    [
        new(L("&ResumeGame", "Reprendre"), null, true, _ => ClosePause()),
        new(_savedNote ? L("&Save", "Sauver") + " - OK" : L("&Save", "Sauver"), null, !_ended && _replay == null, _ => { _savedNote = SaveGame() != null; }),
        new(L("&Options", "Options"), null, true, _ =>
        {
            _optionsFrom = 3;
            _screen = 2;
            _optIndex = 0;
        }),
        new(L("&AbortMission", "Abandonner la mission"), null, true, _ => _pauseAsk = (Hud("AskAbortMission"), LeaveNetGame)),
        new(L("&ExitGame", "Quitter le jeu"), null, true, _ => _pauseAsk = (Hud("AskQuitInGame"), () =>
        {
            LeaveNetwork();
            QuitGame();
        })),
    ];

    private const int OptionTabCount = 5;

    /// <summary>Ordres en cours affichés en haut à droite : le réglage, sinon oui (non en mode tactile).</summary>
    private bool ShowOrdersNow => _settings.ShowOrders ?? !TouchWanted;


    /// <summary>Noms des onglets des options, dans l'ordre de _optTab.</summary>
    private string[] OptionTabNames() => [O("TabSound"), O("TabGraphics"), O("TabGame"), O("TabGameplay"), O("TabControls")];

    /// <summary>
    /// Lignes pour placer la liste : les options gardent la place de leur onglet le plus long (titre et onglets ne bougent
    /// pas d'un onglet à l'autre).
    /// </summary>
    private int LayoutRows(int n) => _screen == 2 ? Enumerable.Range(0, OptionTabCount).Max(t => OptionRows(t).Count) : n;

    private List<Row> OptionRows() => OptionRows(_optTab);

    private List<Row> OptionRows(int tab)
    {
        List<string> langs = ["", .. Localization.Available(_files.DataDir)];
        string LangName(string c) => c == "" ? O("Auto") : LangNames.TryGetValue(c, out string? n) ? $"{n} ({c})" : c;
        T Cycle<T>(T[] arr, T cur, int d)
        {
            int i = Array.IndexOf(arr, cur);
            if (i < 0)
                i = 0;
            return arr[((i + d) % arr.Length + arr.Length) % arr.Length];
        }
        void Changed()
        {
            ApplySettings();
            _settings.Save();
        }
        string YN(bool b) => b ? O("Yes") : O("No");
        string[] texNames = [O("High"), O("Medium"), O("Low")];
        string AaName(int n) => n <= 0 ? O("No") : $"{n}×";
        Row back = new(L("&Back", "Retour"), null, true, _ =>
        {
            _screen = _optionsFrom;
            _settings.Save();
        });
        List<Row> rows = tab switch
        {
            0 =>
            [
                new(L("&VolumeMaster", "Volume général"), $"{_settings.Volume} %", true, d =>
                {
                    _settings.Volume = Math.Clamp(_settings.Volume + 10 * d, 0, 100);
                    Changed();
                    _audio?.Play("VOCAL_SELECTION1");
                }),
                new(L("&VolumeInterface", "Volume interface et voix"), $"{_settings.VolumeVoice} %", true, d =>
                {
                    _settings.VolumeVoice = Math.Clamp(_settings.VolumeVoice + 10 * d, 0, 100);
                    Changed();
                    _audio?.Play("VOCAL_SELECTION1");
                }),
                new(L("&VolumeEffects", "Volume des effets"), $"{_settings.VolumeEffects} %", true, d =>
                {
                    _settings.VolumeEffects = Math.Clamp(_settings.VolumeEffects + 10 * d, 0, 100);
                    Changed();
                    _audio?.PlayAny(new[] { "EXPLOSION_GAS_TANK_01_01", "SC_USE_GENERIC" });
                }),
                new(L("&VolumeAmbiance", "Volume d'ambiance"), $"{_settings.VolumeMusic} %", true, d =>
                {
                    _settings.VolumeMusic = Math.Clamp(_settings.VolumeMusic + 10 * d, 0, 100);
                    Changed();
                }),
            ],
            1 =>
            [
                // Android : toujours l'écran entier (plein écran grisé) ; la résolution est celle de la scène 3D, agrandie
                // à l'écran (OpenFDGame.SceneScale.cs)
                AppPlatform.Mobile
                    ? new Row(O("Resolution"), MobileResolutionName(), true, d =>
                    {
                        List<int> rs = MobileResolutions();
                        int cur = Math.Max(0, rs.IndexOf(_settings.MobileResolution >= _fbH ? 0 : _settings.MobileResolution));
                        _settings.MobileResolution = rs[((cur + d) % rs.Count + rs.Count) % rs.Count];
                        Changed();
                    })
                    : new Row(O("Resolution"), _settings.Resolution == "" ? O("Auto").Split('(')[0].Trim() : _settings.Resolution.Replace("x", " × "), true, d =>
                    {
                        List<string> rs = Resolutions();
                        _settings.Resolution = rs[((rs.IndexOf(_settings.Resolution) + d) % rs.Count + rs.Count) % rs.Count];
                        Changed();
                    }),
                new(O("Fullscreen"), YN(FullscreenNow || AppPlatform.Mobile), !AppPlatform.Mobile, _ =>
                {
                    ToggleFullscreen();
                    Changed();
                }),
                new(O("Brightness"), $"{_settings.Brightness} %", true, d =>
                {
                    _settings.Brightness = Math.Clamp(_settings.Brightness + 10 * d, 40, 200);
                    Changed();
                }),
                // taille du HUD (mini-carte, barre des unités, objectifs, informations, icônes) et des menus
                new(O("HudScale"), $"{Math.Clamp(_settings.HudScale, 10, 200)} %", true, d =>
                {
                    _settings.HudScale = Math.Clamp(Math.Clamp(_settings.HudScale, 10, 200) + 10 * d, 10, 200);
                    Changed();
                    RefreshScale();
                }),
                new(O("Textures"), texNames[Math.Max(0, Array.IndexOf(TexQ, _settings.Textures))], true, d =>
                {
                    _settings.Textures = Cycle(TexQ, _settings.Textures, d);
                    Changed();
                }),
                new(O("Shadows"), YN(_settings.Shadows), true, _ =>
                {
                    _settings.Shadows = !_settings.Shadows;
                    Changed();
                }),
                new(O("FireParticles"), YN(_settings.FireParticles), true, _ =>
                {
                    _settings.FireParticles = !_settings.FireParticles;
                    ClearFireParticles();
                    Changed();
                }),
                new(O("TreeWind"), YN(_settings.TreeWind), true, _ =>
                {
                    _settings.TreeWind = !_settings.TreeWind;
                    Changed();
                }),
                // au prochain lancement du jeu (RestartNote)
                new(O("Antialiasing"), AaName(_settings.Antialiasing), true, d =>
                {
                    _settings.Antialiasing = Cycle(AaValues, _settings.Antialiasing, d);
                    _settings.Save();
                }),
            ],
            // réglages de la rubrique « Gameplay » du fichier d'options (les autres restent dans le fichier seulement)
            3 =>
            [
                new(O("GpEnableDeath"), YN(Gp.EnableDeath), true, _ =>
                {
                    Gp.EnableDeath = !Gp.EnableDeath;
                    GameplayChanged();
                }),
                new(O("GpOnlyOneOnLadder"), YN(Gp.OnlyOneOnLadder), true, _ =>
                {
                    Gp.OnlyOneOnLadder = !Gp.OnlyOneOnLadder;
                    GameplayChanged();
                }),
                new(O("GpReanimateFirefighter"), YN(Gp.ReanimateFirefighter), true, _ =>
                {
                    Gp.ReanimateFirefighter = !Gp.ReanimateFirefighter;
                    GameplayChanged();
                }),
                new(O("GpEnableHoses"), YN(Gp.EnableHoses), true, _ =>
                {
                    Gp.EnableHoses = !Gp.EnableHoses;
                    GameplayChanged();
                }),
                // affichage seulement (pas une règle du jeu) : gardé dans les réglages du joueur
                new(O("ShowOrders"), YN(ShowOrdersNow), true, _ =>
                {
                    _settings.ShowOrders = !ShowOrdersNow;
                    _settings.Save();
                }),
            ],
            // « Commandes » : écran tactile (grisé, à « Non », s'il n'y en a pas), manette, rotation de la caméra, bords de l'écran
            4 =>
            [
                // Android : toujours le tactile (grisé, à « Oui »)
                new(O("TouchScreenOpt"), YN(TouchWanted), TouchAvailable && !AppPlatform.Mobile, _ =>
                {
                    _settings.TouchScreen = !_settings.TouchScreen;
                    Changed();
                }),
                new(O("GamepadOpt"), YN(_settings.Gamepad), true, _ =>
                {
                    _settings.Gamepad = !_settings.Gamepad;
                    Changed();
                }),
                // souris et clavier
                new(O("InvertX"), YN(_settings.InvertX), true, _ =>
                {
                    _settings.InvertX = !_settings.InvertX;
                    Changed();
                }),
                new(O("InvertY"), YN(_settings.InvertY), true, _ =>
                {
                    _settings.InvertY = !_settings.InvertY;
                    Changed();
                }),
                new(O("EdgeScroll"), YN(_settings.EdgeScroll), true, _ =>
                {
                    _settings.EdgeScroll = !_settings.EdgeScroll;
                    Changed();
                }),
                // clavier, souris, manette : la touche de chaque commande (OpenFDGame.KeysScreen.cs)
                new(O("KeysButton"), null, true, _ => OpenKeysScreen()),
            ],
            _ =>
            [
                new(O("Preview"), YN(_settings.Preview), true, _ =>
                {
                    _settings.Preview = !_settings.Preview;
                    Changed();
                }),
                // mini-carte montrée au début des missions ; en pleine partie (options de la pause) : tout de suite
                new(O("ShowMinimap"), YN(_settings.ShowMinimap), true, _ =>
                {
                    _settings.ShowMinimap = !_settings.ShowMinimap;
                    _miniHidden = !_settings.ShowMinimap;
                    Changed();
                }),
                // scène 3D calculée plus petite, puis agrandie à l'écran (OpenFDGame.SceneScale.cs)
                new(O("RenderScale"), $"{Math.Clamp(_settings.RenderScale, 25, 100)} %", true, d =>
                {
                    _settings.RenderScale = Math.Clamp(Math.Clamp(_settings.RenderScale, 25, 100) + 5 * d, 25, 100);
                    Changed();
                }),
                // charge de la batterie, en haut à droite pendant la partie (Battery.cs)
                new(O("ShowBattery"), YN(_settings.ShowBattery), true, _ =>
                {
                    _settings.ShowBattery = !_settings.ShowBattery;
                    Changed();
                }),
                new(O("Language"), LangName(_settings.Language), true, d =>
                {
                    _settings.Language = Cycle([.. langs], _settings.Language, d);
                    Changed();
                }),
                new(O("Nationality"), O(NatKeys[Math.Max(0, Array.IndexOf(Nats, _settings.Nationality))]), true, d =>
                {
                    _settings.Nationality = Cycle(Nats, _settings.Nationality, d);
                    Changed();
                }),
            ],
        };
        rows.Add(back);
        return rows;
    }

    private (float x, float y, float w, float lh) ScreenLayout(int n)
    {
        // boutons étroits (menu principal, pause) ; les options gardent la place pour le réglage et sa valeur
        // (la largeur suit la taille du HUD, sans dépasser l'écran)
        float lh = _ui.LineHeight * (_screen == 2 ? 2.35f : 1.7f) + 8 * _scale, w = _screen == 2 ? MathF.Min(_fbW * 0.92f, 560 * _scale) : MathF.Min(_fbW * 0.9f, 480 * _scale);
        if (_screen == 2)
        {
            // options : titre près du haut, liste juste dessous, aide en bas ; tout tient dans l'écran (1080p compris) —
            // les lignes se resserrent si besoin (deux lignes de texte au moins par réglage)
            // lignes qui ne tiennent pas : la liste défile (VisibleRows)
            int shown = OptionsShown(n);
            lh = MathF.Max(_ui.LineHeight * 2.05f, MathF.Min(lh, OptionsAvail / Math.Max(1, shown)));
            float total = TitleBlock + TitleGap + TabsBlock + shown * lh + OptionsHelpBlock;
            float top = MathF.Max(OptionsTop, (_fbH - total) / 2);
            return ((_fbW - w) / 2, top + TitleBlock + TitleGap + TabsBlock, w, lh);
        }
        // menu principal, pause : les lignes se resserrent et la liste remonte si elle ne tient pas (grande taille du HUD)
        float room = _fbH - 20 * _scale - _ui.LineHeight * 2.5f;
        if (n * lh > room)
            lh = MathF.Max(_ui.LineHeight * 1.25f, room / Math.Max(1, n));
        float y0 = MathF.Max(_fbH * 0.3f, (_fbH - n * lh) / 2);
        y0 = MathF.Max(10 * _scale, MathF.Min(y0, _fbH - n * lh - _ui.LineHeight * 2.5f));
        return ((_fbW - w) / 2, y0, w, lh);
    }

    /// <summary>Options : hauteur libre pour la liste, entre les onglets et l'aide.</summary>
    private float OptionsAvail => _fbH - OptionsTop - TitleBlock - TitleGap - TabsBlock - OptionsHelpBlock - OptionsTop;

    /// <summary>Options : nombre de lignes affichées pour n lignes (celles qui tiennent à l'écran).</summary>
    private int OptionsShown(int n) => Math.Max(1, Math.Min(n, (int)MathF.Floor(OptionsAvail / (_ui.LineHeight * 2.05f))));

    /// <summary>Lignes affichées : la première et leur nombre (options : celles qui tiennent, à partir de _optScroll).</summary>
    private (int first, int count) VisibleRows(int total)
    {
        if (_screen != 2)
            return (0, total);
        int vis = Math.Min(total, OptionsShown(LayoutRows(total)));
        _optScroll = Math.Clamp(_optScroll, 0, Math.Max(0, total - vis));
        return (_optScroll, vis);
    }

    /// <summary>Barre de défilement des options : à droite de la liste.</summary>
    private (float x, float y, float w, float h) OptionsTrack(float lx, float ly, float lw, float lh, int vis) =>
        (lx + lw + 18 * _scale, ly, 12 * _scale, vis * lh - 4 * _scale);

    private (float x, float y, float w, float h) OptionsThumb(float lx, float ly, float lw, float lh, int vis, int total)
    {
        (float tx, float ty, float tw, float th) = OptionsTrack(lx, ly, lw, lh, vis);
        float h = MathF.Max(24 * _scale, th * vis / Math.Max(1, total));
        float y = ty + (th - h) * _optScroll / Math.Max(1, total - vis);
        return (tx, y, tw, h);
    }

    // écran des options : marge du haut, hauteur du bandeau du titre, écart titre-liste, aide sous la liste
    private float OptionsTop => 10 * _scale;
    private float TitleBlock => _font.LineHeight * _scale * 2f + 16 * _scale;
    private float TitleGap => 14 * _scale;
    private float OptionsHelpBlock => 16 * _scale + _ui.LineHeight * 4.2f;
    /// <summary>Barre des onglets des options (Sons, Graphiques, Jeu), entre le titre et la liste.</summary>
    private float TabsBlock => _ui.LineHeight * 1.7f + 14 * _scale;

    /// <summary>Case de l'onglet i, au-dessus de la liste placée en (lx, ly) de largeur lw.</summary>
    private (float x, float y, float w, float h) OptionTabRect(int i, float lx, float ly, float lw)
    {
        // onglets aussi larges que la liste, ou plus si leurs noms ne tiennent pas (grande taille du HUD) : centrés sur elle
        float s = _scale, w = MathF.Max((lw + 24 * s) / OptionTabCount, OptionTabNames().Max(t => _ui.Measure(t)) + 20 * s);
        float x0 = lx + lw / 2 - w * OptionTabCount / 2;
        return (x0 + i * w + 2 * s, ly - TabsBlock, w - 4 * s, TabsBlock - 10 * s);
    }

    /// <summary>Onglet des options sous la souris ; null : aucun.</summary>
    private int? OptionTabAt(float mx, float my)
    {
        (float lx, float ly, float lw, _) = ScreenLayout(LayoutRows(0));
        for (int i = 0; i < OptionTabCount; i++)
        {
            (float x, float y, float w, float h) = OptionTabRect(i, lx, ly, lw);
            if (mx >= x && mx <= x + w && my >= y && my <= y + h)
                return i;
        }
        return null;
    }

    private void RenderScreen()
    {
        if (_screen == 1)
        {
            RenderCampaign();
            return;
        }
        if (_screen == 5)
        {
            RenderMenu();
            return;
        }
        if (_screen == 9)
        {
            RenderGameChoice();
            return;
        }
        if (_screen == 6)
        {
            RenderNetHome();
            return;
        }
        if (_screen == 7)
        {
            RenderNetHost();
            return;
        }
        if (_screen == 8)
        {
            RenderNetClient();
            return;
        }
        if (_screen == 4)
        {
            RenderLoadScreen();
            return;
        }
        if (_screen == 10)
        {
            RenderKeysScreen();
            return;
        }
        GraphicsDevice gd = GraphicsDevice;
        List<Row> rows = Rows();
        int idx = _screen == 0 ? _mainIndex : _screen == 3 ? _pauseIndex : _optIndex;
        if (!_inGame)
            gd.Clear(new Color(0.05f, 0.05f, 0.06f));
        _ui.Begin();
        if (_inGame)
            _ui.Rect(0, 0, _fbW, _fbH, new SN.Vector4(0, 0, 0, 0.22f));   // la partie figée reste visible derrière
        else
            DrawMenuBack();
        (float lx, float ly, float lw, float lh) = ScreenLayout(LayoutRows(rows.Count));
        SN.Vector4 accent = new(1f, 0.48f, 0.18f, 1);
        SN.Vector4 txt = new(0.93f, 0.92f, 0.9f, 1);
        SN.Vector4 muted = new(0.5f, 0.5f, 0.5f, 1);
        string title = _screen == 0 ? "Open Fire Department" : _screen == 3 ? L("&GameInPause", "Jeu en pause") : L("&Options", "Options");
        float ts = _scale * 2f;
        if (_screen == 0 && OpenFdLogo() is { } logo)
        {
            // logo d'Open Fire Department, en haut et centré, au-dessus des boutons
            float top = 24 * _scale, room = ly - 8 * _scale - 24 * _scale - top;
            float h = MathF.Min(room, _fbH * 0.24f);
            float w = h * logo.Width / logo.Height;
            if (w > _fbW * 0.7f)
            {
                w = _fbW * 0.7f;
                h = w * logo.Height / logo.Width;
            }
            if (h > 24 * _scale)
                _ui.Image(logo, (_fbW - w) / 2, top + (room - h) / 2, w, h, new SN.Vector4(1, 1, 1, 1));
        }
        if (_screen != 0)   // le titre du jeu est déjà sur l'image de fond
        {
            float tyTop = _screen == 2 ? ly - TabsBlock - TitleGap - TitleBlock : ly - lh * 2.4f;   // options : au-dessus des onglets
            _ui.Rect(0, tyTop, _fbW, _font.LineHeight * ts + 16 * _scale, new SN.Vector4(0, 0, 0, 0.55f));
            _ui.Text((_fbW - _font.Measure(title) * ts) / 2, tyTop + 8 * _scale, title, accent, ts);
        }
        if (_screen == 2)
        {
            // onglets : celui ouvert en orange, collé à la liste
            string[] tabs = OptionTabNames();
            (float mx, float my) = Fb(_mPrev.X, _mPrev.Y);
            for (int i = 0; i < tabs.Length; i++)
            {
                (float x, float y, float w, float h) = OptionTabRect(i, lx, ly, lw);
                bool on = i == _optTab, hover = !on && mx >= x && mx <= x + w && my >= y && my <= y + h;
                _ui.Rect(x, y, w, h, on ? new SN.Vector4(0.85f, 0.35f, 0.1f, 0.9f) : hover ? new SN.Vector4(0.2f, 0.2f, 0.24f, 0.9f) : new SN.Vector4(0.07f, 0.07f, 0.09f, 0.78f));
                _ui.Text(x + (w - _ui.Measure(tabs[i])) / 2, y + (h - _ui.LineHeight) / 2, tabs[i], on ? new SN.Vector4(1, 1, 1, 1) : txt);
            }
        }
        (int first, int vis) = VisibleRows(rows.Count);
        _ui.Rect(lx - 12 * _scale, ly - 8 * _scale, lw + 24 * _scale, vis * lh + 16 * _scale, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.78f));
        // options qui ne tiennent pas : barre de défilement à droite de la liste
        if (vis < rows.Count)
        {
            (float tx, float ty, float tw, float th) = OptionsTrack(lx, ly, lw, lh, vis);
            (float bx, float by, float bw, float bh) = OptionsThumb(lx, ly, lw, lh, vis, rows.Count);
            _ui.Rect(tx, ty, tw, th, new SN.Vector4(0.12f, 0.12f, 0.15f, 0.95f));
            _ui.Rect(bx, by, bw, bh, _optScrollDrag ? new SN.Vector4(1f, 0.55f, 0.25f, 1) : new SN.Vector4(0.85f, 0.35f, 0.1f, 0.9f));
        }
        for (int i = first; i < first + vis; i++)
        {
            Row r = rows[i];
            float y = ly + (i - first) * lh, ty = y + (lh - _ui.LineHeight) / 2 - 2 * _scale;
            if (i == idx && r.Enabled)
                _ui.Rect(lx, y, lw, lh - 4 * _scale, new SN.Vector4(0.85f, 0.35f, 0.1f, 0.55f));
            if (r.Value == null)
                _ui.Text(lx + (lw - _ui.Measure(r.Label)) / 2, ty, r.Label, r.Enabled ? txt : muted);
            else
            {
                // réglage sur deux lignes (boutons étroits) : son nom, puis sa valeur
                float ty1 = y + (lh - 2 * _ui.LineHeight) / 2 - 2 * _scale;
                // réglage impossible à changer (pas d'écran tactile…) : en gris
                _ui.Text(lx + (lw - _ui.Measure(r.Label)) / 2, ty1, r.Label, r.Enabled ? txt : muted);
                string v = $"< {r.Value} >";
                _ui.Text(lx + (lw - _ui.Measure(v)) / 2, ty1 + _ui.LineHeight, v, r.Enabled ? new SN.Vector4(0.98f, 0.85f, 0.45f, 1) : muted);
            }
        }
        string help = _screen == 0 ? O("HelpMain") : _screen == 3 ? O("HelpPause") : O("HelpOptions");
        float hw = MathF.Max(lw + 24 * _scale, MathF.Max(_ui.Measure(help), _screen == 2 ? _ui.Measure(O("OptionsNote")) : 0) + 32 * _scale);
        bool restart = _screen == 2 && _settings.Antialiasing != _aaAtStart;
        if (restart)
            hw = MathF.Max(hw, _ui.Measure(O("RestartNote")) + 32 * _scale);
        _ui.Rect((_fbW - hw) / 2, ly + vis * lh + 16 * _scale, hw, _ui.LineHeight * (_screen == 2 ? (restart ? 4.2f : 3f) : 1.6f), new SN.Vector4(0, 0, 0, 0.7f));
        _ui.Text((_fbW - _ui.Measure(help)) / 2, ly + vis * lh + 24 * _scale, help, new SN.Vector4(0.65f, 0.65f, 0.65f, 1));
        if (_screen == 0)
        {
            // mention en bas à gauche du menu principal
            const string copyright = "(C) 2026 CoolBytes - FilRip. Build " + BuildNumber;
            float cx = 18 * _scale, cy = _fbH - _ui.LineHeight - 16 * _scale;
            // blanc, avec une ombre noire pour rester lisible sur la vidéo du menu
            _ui.TextItalic(cx + 2 * _scale, cy + 2 * _scale, copyright, new SN.Vector4(0, 0, 0, 1));
            _ui.TextItalic(cx, cy, copyright, new SN.Vector4(1, 1, 1, 1));
        }
        if (_screen == 2)
        {
            string note = O("OptionsNote");
            _ui.Text((_fbW - _ui.Measure(note)) / 2, ly + vis * lh + 24 * _scale + _ui.LineHeight * 1.5f, note, new SN.Vector4(0.62f, 0.62f, 0.62f, 1));
            // anticrénelage changé : il ne s'applique qu'au prochain lancement du jeu
            if (restart)
            {
                string again = O("RestartNote");
                _ui.Text((_fbW - _ui.Measure(again)) / 2, ly + vis * lh + 24 * _scale + _ui.LineHeight * 2.7f, again, new SN.Vector4(1f, 0.6f, 0.25f, 1));
            }
        }
        if (_screen == 3 || _screen == 0)
            DrawPauseAsk();
        _ui.End();
    }

    private Texture2D? _openFdLogo;
    private bool _openFdLogoTried;

    /// <summary>Logo d'Open Fire Department (Assets\OpenFD_LOGO.png) ; null s'il manque.</summary>
    private Texture2D? OpenFdLogo()
    {
        if (_openFdLogoTried)
            return _openFdLogo;
        _openFdLogoTried = true;
        try
        {
            string path = Path.Combine(AppDirs.Base, "Assets", "OpenFD_LOGO.png");
            if (File.Exists(path))
            {
                using FileStream fs = File.OpenRead(path);
                _openFdLogo = Texture2D.FromStream(GraphicsDevice, fs);
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Logo Open Fire Department : " + e.Message);
        }
        return _openFdLogo;
    }

    private void DrawMenuBack()
    {
        if (_menuVideo != null)
        {
            DrawVideoFit(_menuVideo, true, new SN.Vector4(0.9f, 0.9f, 0.9f, 1));
            return;
        }
        if (_menuBack == null)
            return;
        float s = MathF.Max((float)_fbW / _menuBack.Width, (float)_fbH / _menuBack.Height);
        _ui.Image(_menuBack, (_fbW - _menuBack.Width * s) / 2, (_fbH - _menuBack.Height * s) / 2, _menuBack.Width * s, _menuBack.Height * s, new SN.Vector4(0.92f, 0.92f, 0.92f, 1));
    }
}
