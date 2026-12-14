using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

using OpenFD.Fire;
using OpenFD.Formats;
using OpenFD.Game;

using SN = System.Numerics;

namespace OpenFD.MG;

/// <summary>
/// Le jeu (MonoGame) : chargement d'une mission, simulation, rendu 3D et carte, interface.
/// La logique (feu, fumée, unités, portes…) est celle des bibliothèques OpenFD.Fire / OpenFD.Game, inchangée.
/// </summary>
public sealed partial class OpenFDGame : Microsoft.Xna.Framework.Game
{
    private readonly GraphicsDeviceManager _gdm;
    private readonly GameFiles _files;
    private readonly SceneAssets _assets;
    private Audio? _audio;
    private MusicPlayer? _music;
    private string _mission, _difficulty;
    public bool TestAttack, NoRoofs, NoHelp;
    public string? TestDoors;   // essai : « porteA,porteB » : un pompier s'occupe de chaque porte à 3 s
    public string? CapturePath;
    public int CaptureAfter;
    public float StartSeconds;
    public bool StartMap;
    public string? CameraSpec;

    private Ui _ui = null!;
    private Font _font = null!;
    private BasicEffect _lit = null!, _plain = null!, _part = null!, _ghost = null!, _burnt = null!;
    private bool _ghostPass;
    private Vector3 _ghostShift;
    private static readonly DepthStencilState GhostDepth = new() { DepthBufferEnable = true, DepthBufferWriteEnable = false, DepthBufferFunction = CompareFunction.Greater };
    private DualTextureEffect _dual = null!;
    private AlphaTestEffect _alphaFx = null!;
    private SceneEffect _scene = null!;

    // monde
    private Session _session = null!;
    private readonly List<(MeshGpu mesh, bool roof, int layer)> _draw = [];   // layer : 0 décor, 1 objets, 2 arbres
    /// <summary>
    /// Arbres : un modèle par variante (écorce, feuillage), dessiné à chacune de ses places. Recopier chaque arbre dans les
    /// lots fixes faisait, sur Forest (2 000 arbres), près de 50 millions de sommets et des gigaoctets de mémoire. Les arbres
    /// hors de la vue (ou hors de la carte d'ombres) ne sont pas dessinés.
    /// </summary>
    private readonly List<(MeshGpu mesh, List<(Matrix world, BoundingSphere bounds)> at)> _treeDraw = [];
    private readonly Dictionary<string, Texture2D?> _texCache = new(StringComparer.OrdinalIgnoreCase);
    private SN.Vector3 _sceneMin, _sceneMax;
    private Texture2D? _gridTex;
    private float _gridW, _gridH;

    // vue
    private bool _map, _roofs = true, _objects = true, _smokeOn = true, _help = false;
    private SN.Vector3 _target;
    private float _yaw = -1.75f, _pitch = 0.75f, _dist = 9000f;
    private SN.Vector2 _mapCenter;
    private float _mapScale = 0.06f;
    private SN.Matrix4x4 _viewProj, _view, _proj;
    private SN.Vector3 _eye;
    private int _fbW, _fbH, _winW, _winH;
    private float _scale = 1;   // échelle de l'interface : celle de l'écran (100 % = 1) × la taille du HUD (options)
    private float _dpiScale = 1;   // échelle de l'écran seule (taille de la fenêtre)
    private float _bright = 1f;      // luminosité (1 = comme le jeu d'origine : mêmes calculs que ses shaders)

    // temps
    private float _speed = 1;
    private bool _paused = true;
    private double _owed;
    private float _flameFps = 5f, _flameFpsVar = 4f;   // vitesse des flammes (options : Gameplay.FlameSpeed)
    private float _visTime;   // temps des animations (flammes, fumée…) : avance seulement quand la partie tourne
    private bool _altEnterDown;
    private readonly List<(string text, bool error)> _log = [];   // journal de débogage (touche D) ; les erreurs s'affichent en rouge
    private int _frame;

    private readonly Dictionary<string, List<(MeshGpu mesh, SN.Matrix4x4 part)>> _unitModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Unit> _sel = [];
    private int _unitLogSeen;
    private int _scriptLogSeen;
    public const float ModelYaw = MathF.PI / 2;    // les véhicules regardent vers −Y (comme les personnages)
    public const float CharYaw = MathF.PI / 2;     // les personnages (squelette Biped) regardent vers −Y

    public OpenFDGame(GameFiles files, string mission, string difficulty)
    {
        _files = files;
        _edition = MakeEdition(files.DataDir);
        _assets = new SceneAssets(files);
        _mission = mission;
        _difficulty = difficulty;
        _gdm = new GraphicsDeviceManager(this)
        {
            GraphicsProfile = GraphicsProfile.HiDef,
            PreferMultiSampling = true,
            SynchronizeWithVerticalRetrace = true,
            PreferredBackBufferWidth = 1400,
            PreferredBackBufferHeight = 860,
            PreferredDepthStencilFormat = DepthFormat.Depth24,
        };
        // Android, iOS : tout l'écran, en paysage seulement (dans un sens ou dans l'autre) ; console : tout l'écran
        if (AppPlatform.Mobile)
        {
            _gdm.IsFullScreen = true;
            _gdm.SupportedOrientations = DisplayOrientation.LandscapeLeft | DisplayOrientation.LandscapeRight;
        }
        if (AppPlatform.Console)
            _gdm.IsFullScreen = true;
        // anticrénelage (option « Anticrénelage » : 0, 2, 4, 8 échantillons), fixé au démarrage du jeu ;
        // FD3_SANS_MSAA : sans (cartes ou pilotes qui le refusent : Program.cs relance alors le jeu ainsi)
        _aaAtStart = Settings.Load(files.DataDir).Antialiasing;
        _msaaStart = Environment.GetEnvironmentVariable("FD3_SANS_MSAA") != null ? 0 : _aaAtStart;
#if UWP
        _msaaStart = 0;   // UWP (DirectX) : la chaîne d'images de la fenêtre n'a pas d'anticrénelage
#endif
        _gdm.PreferMultiSampling = _msaaStart > 0;
        _gdm.PreparingDeviceSettings += (_, e) => e.GraphicsDeviceInformation.PresentationParameters.MultiSampleCount = _msaaStart;
        IsMouseVisible = true;
        IsFixedTimeStep = false;
        Window.AllowUserResizing = true;
        Window.Title = "Open Fire Department";
    }

    /// <summary>Le chargement du jeu a commencé (LoadContent) : surveillé au démarrage sous Android (écran noir).</summary>
    public bool ContentLoaded { get; private set; }

    protected override void Initialize()
    {
        if (AppPlatform.Mobile)
            CrashLog.Note("Démarrage : Initialize");
        base.Initialize();
        // fenêtre à la taille de l'écran : 1400 × 860 à 100 %, agrandie suivant l'échelle (200 % → 2800 × 1720), sans dépasser l'écran
        _dpiScale = Display.Scale(Window.Handle);
        _scale = _dpiScale * HudFactor;
        DisplayMode mode = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
        int w = (int)Math.Min(1400 * _dpiScale, mode.Width * 0.92f), h = (int)Math.Min(860 * _dpiScale, mode.Height * 0.88f);
        if (CapturePath != null)
        {
            w = 1400;
            h = 860;
        }
        // Android, iOS, console : l'écran entier, à sa taille (pas de fenêtre)
        if (!AppPlatform.Mobile && !AppPlatform.Console)
        {
            _gdm.PreferredBackBufferWidth = w;
            _gdm.PreferredBackBufferHeight = h;
            _gdm.ApplyChanges();
        }
        Window.ClientSizeChanged += (_, _) =>
        {
            Rectangle b = Window.ClientBounds;
            if (b.Width > 0 && b.Height > 0 && (b.Width != _gdm.PreferredBackBufferWidth || b.Height != _gdm.PreferredBackBufferHeight))
            {
                _gdm.PreferredBackBufferWidth = b.Width;
                _gdm.PreferredBackBufferHeight = b.Height;
                _gdm.ApplyChanges();
            }
        };
#if !ANDROID && !IOS
        Window.TextInput += (_, e) => OnChar(e.Character);   // (Android, iOS : pas de clavier ; le pseudo passe par AskText)
#endif
        // écran tactile : lu dans SDL (Touch.cs) ; en mode tactile, SDL ne change plus le doigt en souris
        TouchScreen.Start();
        TouchScreen.MouseFromTouch(!TouchWanted);
    }

    protected override void LoadContent()
    {
        ContentLoaded = true;
        if (AppPlatform.Mobile)
            CrashLog.Note("Démarrage : LoadContent");
        GraphicsDevice gd = GraphicsDevice;
        Tex.Init(gd);
        Ui.InitHard(gd);
        BindingIcons.Init(gd);   // icônes de l'écran « Redéfinir les touches »
        _ui = new Ui(gd) { Scale = _scale };
        UseGameFont(null);   // police du jeu (Data\Fonte\font18.fnt)
        _lit = new BasicEffect(gd) { TextureEnabled = true, LightingEnabled = true, FogEnabled = true };
        _burnt = new BasicEffect(gd) { LightingEnabled = false, VertexColorEnabled = false, DiffuseColor = new Vector3(0.045f, 0.04f, 0.035f) };   // carcasse calcinée
        _ghost = new BasicEffect(gd) { TextureEnabled = false, LightingEnabled = false, VertexColorEnabled = false, DiffuseColor = new Vector3(0.15f, 1f, 0.25f), Alpha = 0.75f };
        _plain = new BasicEffect(gd) { TextureEnabled = false, LightingEnabled = true, FogEnabled = true, DiffuseColor = new Vector3(0.55f, 0.55f, 0.58f) };
        foreach (BasicEffect e in new[] { _lit, _plain })
        {
            // éclairage du jeu d'origine : 0,62 + 0,55 × |n · soleil| (les deux faces), d'où deux lumières opposées
            Vector3 sun = Vector3.Normalize(new Vector3(-0.4f, -0.3f, 0.85f));   // remplacé par le soleil de la mission (LoadMission)
            e.AmbientLightColor = new Vector3(0.62f);
            e.DirectionalLight0.Enabled = true;
            e.DirectionalLight0.Direction = -sun;
            e.DirectionalLight0.DiffuseColor = new Vector3(0.55f);
            e.DirectionalLight0.SpecularColor = Vector3.Zero;
            e.DirectionalLight1.Enabled = true;
            e.DirectionalLight1.Direction = sun;
            e.DirectionalLight1.DiffuseColor = new Vector3(0.55f);
            e.DirectionalLight1.SpecularColor = Vector3.Zero;
            e.DirectionalLight2.Enabled = false;
            e.SpecularPower = 1;
        }
        _dual = new DualTextureEffect(gd) { FogEnabled = true };
        _alphaFx = new AlphaTestEffect(gd) { AlphaFunction = CompareFunction.Greater, ReferenceAlpha = 102, FogEnabled = true, DiffuseColor = new Vector3(0.95f) };
        _part = new BasicEffect(gd) { TextureEnabled = true, VertexColorEnabled = true, LightingEnabled = false, Texture = Tex.Soft };
        // effets de la scène : GLSL (OpenGL) ; version DirectX (UWP, Xbox) : Shaders\*.hlsl (GlslEffect)
        _scene = new SceneEffect(gd);
        _nmFx = new NormalMapEffect(gd);
        _refl = new ReflectionEffect(gd);
        _depth = new DepthEffect(gd);
        try
        {
            _audio = new Audio(SoundDb.Load(_files.DataDir));
        }
        catch (Exception e)
        {
            Console.WriteLine("Son : " + e.Message);
        }
        if (_audio?.Enabled == true)
            _music = new MusicPlayer(_files.DataDir);
        LoadCursors();
        _settings = Settings.Load(_files.DataDir);
        LoadBindings();   // touches redéfinies (OpenFDGame.Bindings.cs)
        ApplySettings();
        RefreshScale();   // taille du HUD des options
        // difficulté de la dernière mission jouée (options) : celle choisie d'office dans les menus
        if (CapturePath == null && Array.IndexOf(Diffs, _settings.LastDifficulty) >= 0)
            _difficulty = _settings.LastDifficulty;
        if (EditorMode)
        {
            _introDone = true;
            EditorStart();
            return;
        }

        if (StartMenu && StartScreen == 0 && TestMission == null && (CapturePath == null || Environment.GetEnvironmentVariable("FD3_INTRO") != null))
            StartIntro();
        else
            _introDone = true;
        if (StartMenu)
        {
            OpenMenu();
            if (StartScreen != 0)
                OpenScreenOfGame(StartScreen);   // relancé sur l'autre jeu : son écran « Campagne » ou « Autres missions »
            else if (int.TryParse(Environment.GetEnvironmentVariable("FD3_ECRAN"), out int e0))
            {
                _screen = e0;
                if (e0 == 6)
                    OpenMultiplayer();   // essais : la liste des serveurs est lue
                if (int.TryParse(Environment.GetEnvironmentVariable("FD3_ONGLET"), out int tab0))
                    _optTab = Math.Clamp(tab0, 0, OptionTabCount - 1);   // essais : onglet des options
            }
            if (TestMission != null)
                StartTestMission(TestMission);
        }
        else
            LoadMission(_mission, _difficulty);
        _map = StartMap;
        if (NoRoofs)
            _roofs = false;
        if (NoHelp)
            _help = false;
        if (StartSeconds > 0)
            Advance(StartSeconds);
        if (CameraSpec != null)
        {
            float[] c = CameraSpec.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            _target = new(c[0], c[1], c[2]);
            _yaw = c[3];
            _pitch = c[4];
            _dist = c[5];
        }
    }

    /// <summary>Essais (captures) du camion échelle et du bulldozer ; appelé à chaque image et à chaque pas de --avance.</summary>
    private void TestVehicleHooks()
    {
        // essai (captures) : FD3_ECHELLE=fenêtre,x,y → un camion échelle garé vers (x, y) la dresse devant la fenêtre, puis le
        // pompier à hache le plus proche y monte ; FD3_BULLDO=débris,x,y → un bulldozer vient de (x, y) les dégager
        if (!_menu && _session != null && !_testSpawned && _session.Time > 30)
        {
            _testSpawned = true;
            if (Environment.GetEnvironmentVariable("FD3_ECHELLE") is { Length: > 0 } ech && ech.Split(',') is { Length: >= 3 } ea
                && _session.Units.Openings.FirstOrDefault(o => o.Name.Equals(ea[0], StringComparison.OrdinalIgnoreCase)) is { } ew)
            {
                SN.Vector3 at = new SN.Vector3(float.Parse(ea[1]), float.Parse(ea[2]), 0);
                Unit? truck = _session.Units.Units.FirstOrDefault(u => u.IsAerial && !u.OnBoard) ?? _session.Units.SpawnScripted("Data/Design/Unit/Firevehicle/Veh_P_aerial_ua.class", "echelle", at);
                if (truck != null)
                    DoLadder(truck, ew);
                _testLadder = ew;
            }
            if (Environment.GetEnvironmentVariable("FD3_BATEAU") is { Length: > 0 } bat && bat.Split(',') is { Length: 4 } ba4
                && _session.Units.SpawnScripted("Data/Design/Unit/Firevehicle/Veh_P_fireboat.class", "bateau", new SN.Vector3(float.Parse(ba4[0]), float.Parse(ba4[1]), 0)) is { } boat)
                _session.Units.Drive(boat, new SN.Vector2(float.Parse(ba4[2]), float.Parse(ba4[3])));
            if (Environment.GetEnvironmentVariable("FD3_BULLDO") is { Length: > 0 } bul && bul.Split(',') is { Length: >= 3 } ba
                && _session.Units.Openings.FirstOrDefault(o => o.Name.Equals(ba[0], StringComparison.OrdinalIgnoreCase)) is { } bd)
            {
                SN.Vector3 at = new SN.Vector3(float.Parse(ba[1]), float.Parse(ba[2]), 0);
                Unit? dozer = _session.Units.Units.FirstOrDefault(u => u.CanDemolish && !u.OnBoard) ?? _session.Units.SpawnScripted("Data/Design/Unit/Firevehicle/Veh_P_bulldozer.class", "bulldo", at);
                if (dozer != null)
                    DoOpening(dozer, bd);
            }
        }
        // essai (captures) : FD3_ALLER=x,y → à 12 s, le premier pompier à pied y est envoyé ; FD3_ALLER=xd,yd,x,y : il est
        // d'abord posé en (xd, yd)
        if (!_menu && _session != null && !_testGo && _session.Time > 12 && Environment.GetEnvironmentVariable("FD3_ALLER") is { } go
            && _session.Units.Active.FirstOrDefault(u => !u.IsVehicle && !u.OnBoard) is { } walker)
        {
            _testGo = true;
            float[] g = go.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (g.Length >= 4)
            {
                _session.Units.Teleport(walker, _session.Units.Paths.Walkable(new SN.Vector2(g[0], g[1])));
                g = g[2..];
            }
            _session.Units.PlayerCommand = true;
            bool ok = _session.Units.Order(walker, new SN.Vector2(g[0], g[1]));
            _session.Units.PlayerCommand = false;
            Console.WriteLine($"essai aller : {walker.Name} {(ok ? "en route" : "refusé")} · {walker.Status}");
        }
        HoseTick();   // tuyaux (option Gameplay.EnableHoses)
        // essai (captures) : FD3_CAM=x,y → la caméra regarde ce point
        if (!_menu && _session != null && Environment.GetEnvironmentVariable("FD3_CAM") is { } cam && cam.Split(',') is { Length: 2 } cxy)
        {
            SN.Vector2 c = new SN.Vector2(float.Parse(cxy[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(cxy[1], System.Globalization.CultureInfo.InvariantCulture));
            _target = new SN.Vector3(c, _session.Units.GroundZ(c));
        }
        // essai (captures) : FD3_APPEL=fonction,secondes → cette fonction du script est appelée à ce moment de la partie
        // (Forest, Stadium : « etat_2 », l'hélicoptère se pose)
        if (!_menu && _session != null && !_testCall && Environment.GetEnvironmentVariable("FD3_APPEL") is { } call && call.Split(',') is { Length: 2 } cp
            && _session.Time > float.Parse(cp[1], System.Globalization.CultureInfo.InvariantCulture))
        {
            _testCall = true;
            _session.Scripts?.TryRun(cp[0]);
            Console.WriteLine($"essai appel : {cp[0]} à {_session.Time:0.0} s");
        }
        // essai (captures) : FD3_DESINC=1 → à 45 s, le désincarcérateur est posé du côté de l'icône et découpe le portail
        if (!_menu && _session != null && !_testCut && _session.Time > 45 && Environment.GetEnvironmentVariable("FD3_DESINC") == "1"
            && _session.Units.Active.FirstOrDefault(u => u.CanExtricate) is { } cutter
            && _session.Units.Openings.FirstOrDefault(o => o.Extricate && o.ExtricateSide != null) is { } cg)
        {
            _testCut = true;
            SN.Vector2 c = new SN.Vector2(cg.Center.X, cg.Center.Y);
            _session.Units.Teleport(cutter, c + SN.Vector2.Normalize(cg.ExtricateSide!.Value - c) * 400);
            DoOpening(cutter, cg);
            Console.WriteLine($"essai désincarcération : {cutter.Status}");
        }
        // essai (captures) : FD3_CANADAIR=x,y → aide aérienne accordée à 31 s puis appelée sur (x, y) ; FD3_CANADAIR=vise → visée affichée
        if (!_menu && _session != null && !_testAir && _session.Time > 31 && Environment.GetEnvironmentVariable("FD3_CANADAIR") is { Length: > 0 } air)
        {
            _testAir = true;
            _session.Units.AddAirStationForTest();
            if (_session.Units.AirGrants == 0)
                _session.Units.GrantAirSupport();
            if (air == "vise")
                _airTargeting = true;
            else if (air.Split(',') is { Length: 2 } xy)
                DoAirStrike(new SN.Vector2(float.Parse(xy[0]), float.Parse(xy[1])));
        }
        if (_testLadder is { } tw && _session?.Units.LadderAt(tw) is { Ready: true } && _session.Units.Units.Where(u => u.CanLadder && u.CanBreak && !u.OnBoard && !u.IsVehicle)
                .OrderBy(u => SN.Vector3.Distance(u.Position, tw.Center)).FirstOrDefault() is { } climber)
        {
            _testLadder = null;
            if (Environment.GetEnvironmentVariable("FD3_ECHELLE")!.Split(',') is { Length: >= 5 } ep)
                _session.Units.Teleport(climber, new SN.Vector2(float.Parse(ep[3]), float.Parse(ep[4])));
            DoOpening(climber, tw);
        }
    }

    // essais automatiques (--avance, --envoyer, --portes)
    private void Advance(float seconds)
    {
        int n = (int)(seconds / Session.Dt);
        bool camTest = Environment.GetEnvironmentVariable("FD3_ESSAI_CAM") != null;
        for (int i = 0; i < n; i++)
        {
            _session.Step();
            TestVehicleHooks();
            if (camTest && i % 50 == 0 && _session.Scripts is { } sct)
                foreach (string k in new[] { "OnCameraMove", "OnCameraRotate", "OnCameraZoom" })
                    if (_session.MissionConfig.Get("INTERFACE_SCRIPT", k)?.Trim('"', ' ') is { Length: > 0 } fn)
                        sct.TryRun(fn);
            if (TestDoors != null && i == 30)
                foreach (string name in TestDoors.Split(','))
                    if (_session.Units.Openings.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } d)
                    {
                        Unit? u = _session.Units.Active.Where(u => !u.IsVehicle && u.Opening == null).OrderBy(u => d.Breakable && u.CanBreak ? 0 : 1).FirstOrDefault();
                        if (u != null)
                        {
                            _session.Units.WorkOnOpening(u, d);
                            _sel.Add(u);
                        }
                    }
            if (i == 40 && Environment.GetEnvironmentVariable("FD3_A_BORD") != null
                && _session.Units.Active.FirstOrDefault(u => u.IsVehicle && u.Seats > 0) is { } veh)
            {
                foreach (Unit man in _session.Units.Active.Where(u => !u.IsVehicle).Take(2))
                    _session.Units.BoardNow(man, veh);
                _sel.Clear();
                _sel.Add(veh);
            }
            if (i == 30 && Environment.GetEnvironmentVariable("FD3_BOUCHE") != null && _session.Units.Supplies.FirstOrDefault() is { } hyd
                && _session.Units.Active.FirstOrDefault(u => u.IsVehicle && u.Nozzle != null) is { } tk)
            {
                _session.Units.Teleport(tk, new SN.Vector2(hyd.Position.X - 900, hyd.Position.Y - 300));
                _target = new SN.Vector3(hyd.Position.X - 450, hyd.Position.Y - 150, 0);
                _dist = 2200;
                _pitch = 0.9f;
            }
            if (i == 400 && Environment.GetEnvironmentVariable("FD3_CASSER") is { } cas
                && _session.Units.Openings.FirstOrDefault(o => o.Name.Equals(cas, StringComparison.OrdinalIgnoreCase)) is { } ob
                && _session.Units.Active.Where(u => u.CanBreak).OrderBy(u => SN.Vector3.Distance(u.Position, ob.Position)).FirstOrDefault() is { } axeman)
            {
                _session.Units.Teleport(axeman, new SN.Vector2(5650, 4250));
                _session.Units.WorkOnOpening(axeman, ob);
                _sel.Clear();
                _sel.Add(axeman);
                Console.WriteLine($"essai hache : {axeman.Status}");
            }
            if (i > 400 && i % 20 == 0 && Environment.GetEnvironmentVariable("FD3_CASSER") != null)
                foreach (Unit u0 in _sel)
                    Console.WriteLine($"  {i / 10} s : {u0.Status} ({u0.Position.X:0},{u0.Position.Y:0},{u0.Position.Z:0})");
            if (TestAttack && i == 50)
                foreach (Unit u in _session.Units.Active.Where(u => u.Nozzle != null))
                {
                    HotPoint? f = _session.Fire.HotPoints.Where(h => h.IsBurning).OrderBy(h => SN.Vector3.Distance(h.Position, u.Position)).FirstOrDefault();
                    if (f != null)
                    {
                        _session.Units.Attack(u, f);
                        _sel.Add(u);
                    }
                }
        }
    }

    private MouseState _clickPrev;

    /// <summary>Chaque bouton de la souris enfoncé, partout (menus, briefing, partie) : le clic du jeu (UI_GAME_cLIC).</summary>
    private void ClickSound()
    {
        MouseState m = PointerState();
        bool inside = m.X >= 0 && m.Y >= 0 && m.X < Window.ClientBounds.Width && m.Y < Window.ClientBounds.Height;
        bool pressed = (m.LeftButton == ButtonState.Pressed && _clickPrev.LeftButton == ButtonState.Released)
            || (m.RightButton == ButtonState.Pressed && _clickPrev.RightButton == ButtonState.Released)
            || (m.MiddleButton == ButtonState.Pressed && _clickPrev.MiddleButton == ButtonState.Released);
        _clickPrev = m;
        if (!pressed || !inside || !IsActive || _audio == null)
            return;
        _audio.Play("UI_GAME_cLIC");
        _audio.ReleaseFinished();
    }

    /// <summary>Une image : entrées, simulation, sons (appelée par Update, OpenFDGame.Perf.cs).</summary>
    private void UpdateFrame(GameTime gameTime)
    {
        float dt = (float)Math.Min(0.1, gameTime.ElapsedGameTime.TotalSeconds);
        FitAndroidScreen();
        AltEnter();
        ClickSound();
        _fbW = GraphicsDevice.PresentationParameters.BackBufferWidth;
        _fbH = GraphicsDevice.PresentationParameters.BackBufferHeight;
        _winW = Math.Max(1, Window.ClientBounds.Width);
        _winH = Math.Max(1, Window.ClientBounds.Height);
        if (_frame % 15 == 0)
            RefreshScale();
        if (EditorMode)
        {
            EditorUpdate(dt);
            _frame++;
            base.Update(gameTime);
            return;
        }
        TouchFrame(dt);   // écran tactile : doigts posés, déplacés, levés (OpenFDGame.Touch.cs)
        PadFrame(dt);     // manette : boutons, sticks, et qui a la main (OpenFDGame.Gamepad.cs)
        NetUpdate();
        NetTestHooks();
        UpdateMusic();
        if (UpdateIntro(dt))
        {
            base.Update(gameTime);
            return;
        }
        if (UpdateBriefing(dt))
        {
            base.Update(gameTime);
            return;
        }
        if (_menu)
        {
            FpsAfterInput();   // vue FPS : la souris revient pour le menu
            MenuCursor();
            if (!_inGame && _screen != 3)
                UpdateMenuVideo(dt);
            else
                StopMenuVideo();
            if (IsActive)
            {
                KeyboardState mk = KeyState();
                MouseState mm = PointerState();
                ScreenInput(mk, mm);
                _kPrev = mk;
                _mPrev = mm;
            }
            // partie en réseau, client : la partie continue derrière son menu (seul le serveur met en pause)
            if (_menu && _inGame && _netGame && _net is { IsServer: false } && _session != null)
            {
                Simulate(dt);
                UpdateMission();
                UpdateCinema(dt);
            }
            base.Update(gameTime);
            return;
        }
        FpsTestHook();
        if (IsActive)
            HandleInput(dt);
        FpsAfterInput();
        if (_session != null)
        {
            _session.Units.PlayerCommand = false;   // les décisions de l'IA qui suivent restent muettes
            _session.Units.PlayerOrder = false;
        }
        if (_menu)
        {
            base.Update(gameTime);
            return;
        }
        if (!_paused)
            _visTime += dt;
        Simulate(dt);
        CameraCallbacks(dt);
        UpdateMission();
        UpdateCinema(dt);
        UpdateExplosions(dt);
        UpdateRoofs(dt);
        UpdateSound(dt);
        if (_frame % 3 == 0 && IsActive)
            UpdateCursor();
        base.Update(gameTime);
    }

    /// <summary>Le dessin d'une image (appelé par Draw, OpenFDGame.Perf.cs).</summary>
    private void DrawFrame(GameTime gameTime)
    {
        _fbW = GraphicsDevice.PresentationParameters.BackBufferWidth;
        _fbH = GraphicsDevice.PresentationParameters.BackBufferHeight;
        if (_fbW == 0 || _fbH == 0)
            return;
        float time = _visTime;   // s'arrête en pause : flammes, fumée et eau figées
        _nightFrameDt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        if (EditorMode)
        {
            EditorDraw(time);
            base.Draw(gameTime);
            if (CapturePath != null && _frame >= CaptureAfter)
            {
                Capture(CapturePath);
                EndProgram();
            }
            return;
        }
        if (_intro != null || _splash != null)
        {
            DrawIntro();
            base.Draw(gameTime);
            if (CapturePath != null && Environment.GetEnvironmentVariable("FD3_INTRO") != null && ++_frame >= CaptureAfter)
            {
                Capture(CapturePath);
                EndProgram();
            }
            return;
        }
        // essai : FD3_TEST_CHARGEMENT=mission,progression → l'écran de chargement de cette mission
        if (Environment.GetEnvironmentVariable("FD3_TEST_CHARGEMENT") is { } tc && tc.Split(',') is { Length: 2 } tcp)
        {
            _mission = tcp[0];
            _loadProgress = float.Parse(tcp[1], System.Globalization.CultureInfo.InvariantCulture);
            DrawLoading();
            base.Draw(gameTime);
            if (CapturePath != null && ++_frame >= CaptureAfter)
            {
                Capture(CapturePath);
                EndProgram();
            }
            return;
        }
        if (_briefing != null || _briefWaiting)
        {
            DrawBriefing();
            base.Draw(gameTime);
            if (CapturePath != null && ++_frame >= CaptureAfter)
            {
                Capture(CapturePath);
                EndProgram();
            }
            return;
        }
        if (_menu && _inGame && _session != null)
        {
            // pause : la partie figée derrière le menu
            if (_map)
                RenderMap();
            else
            {
                RenderPreview(time);
                RenderScene(time);   // ombres, puis la scène 3D (à la résolution de rendu : OpenFDGame.SceneScale.cs)
            }
            RenderHud();
            RenderScreen();
        }
        else if (_menu)
            RenderScreen();
        else
        {
            if (_map)
                RenderMap();
            else
            {
                RenderPreview(time);
                RenderScene(time);   // ombres, puis la scène 3D (à la résolution de rendu : OpenFDGame.SceneScale.cs)
            }
            RenderHud();
        }
        base.Draw(gameTime);
        if (_frame == 4 && !_menu && Environment.GetEnvironmentVariable("FD3_ECRAN") is { } ec && int.TryParse(ec, out int ecn) && ecn >= 2)
        {
            OpenPause();
            if (ecn == 2)
            {
                _optionsFrom = 3;
                _screen = 2;
                // essai : FD3_ONGLET=n → cet onglet des options
                if (int.TryParse(Environment.GetEnvironmentVariable("FD3_ONGLET"), out int onglet))
                    _optTab = Math.Clamp(onglet, 0, OptionTabCount - 1);
            }
            if (ecn == 4)
            {
                OpenLoadScreen(3);
                // essai : FD3_EFFACER → la confirmation d'effacement de la première sauvegarde est ouverte
                if (Environment.GetEnvironmentVariable("FD3_EFFACER") != null && ScreenList().Count > 0)
                    _deleteAsk = 0;
            }
        }
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_SAUVE_TEST") != null && _session != null)
            SaveSelfTest();
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_VOIR_FEU") is { } voirFeu && _session != null)
            FireViewTest(voirFeu);
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_REPLAY_TEST") != null && _session != null)
            ReplaySelfTest();
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_REPLAY_FICHIER") is { } replayFile && _session != null)
            ReplayFileTest(replayFile);
        // essai : FD3_MENU_ECRAN=6 (multijoueur) ou 7 (serveur créé) (avec --menu)
        if (_frame == 4 && _menu && Environment.GetEnvironmentVariable("FD3_MENU_ECRAN") is { } me && int.TryParse(me, out int men))
        {
            OpenMultiplayer();
            if (men == 7)
                HostServer();
        }
        // essai : FD3_CAMPAGNE=n → écran « Campagne » à la page n (avec --menu)
        if (_frame == 4 && _menu && Environment.GetEnvironmentVariable("FD3_CAMPAGNE") is { } cp && int.TryParse(cp, out int cpn))
        {
            OpenCampaign();
            _campaignIndex = Math.Clamp(cpn, 0, Math.Max(0, _campaign.Count - 1));
        }
        // essai : FD3_BRIEFING_T=s → briefing de cette page, avancé de s secondes
        if (_frame == 4 && _menu && _screen == 1 && Environment.GetEnvironmentVariable("FD3_BRIEFING_T") is { } bt && float.TryParse(bt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float bts))
        {
            CampaignPage pg = _campaign[_campaignIndex];
            StartBriefing(pg.Dir, "EASY", pg.Briefing);
            for (int i = 0; i < (int)(bts * 10) && _briefing != null; i++)
                UpdateBriefing(0.1f);
            _briefFrozen = true;
        }
        // essai : FD3_PORTER=phase,secondes → un pompier va chercher le civil inconscient le plus proche ; la partie avance
        // jusqu'à la phase voulue (Lifting, Walking, Dropping) plus quelques secondes, la caméra regarde le porteur
        // essai : FD3_VEHICULES=0.3,0 → vie (part du maximum) des premiers véhicules arrivés ; la caméra regarde le premier
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_VEHICULES") is { } vies && _session != null)
        {
            SkipCinematic();
            for (int i = 0; i < 600 && !_session.Units.Active.Any(u => u.IsVehicle && !u.Moving); i++)
                _session.Step();
            List<Unit> vs = _session.Units.Active.Where(u => u.IsVehicle).ToList();
            string[] fr = vies.Split(',');
            for (int i = 0; i < Math.Min(vs.Count, fr.Length); i++)
            {
                float f = float.Parse(fr[i], System.Globalization.CultureInfo.InvariantCulture);
                if (f <= 0)
                    _session.Units.Damage(vs[i], vs[i].Life + 1);
                else
                    vs[i].Life = vs[i].LifeMax * f;
            }
            for (int i = 0; i < vs.Count; i++)
                Console.WriteLine($"véhicule {vs[i].Name} ({vs[i].Position.X:0},{vs[i].Position.Y:0}) vie {vs[i].Life:0}/{vs[i].LifeMax:0}");
            SnapshotPoses();
        }
        // essai : FD3_VOITURE=secondes → une unité à pied prend la voiture civile la plus proche et la conduit quelques mètres
        // devant elle pendant ce temps ; la caméra regarde la voiture
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_VOITURE") is { } vsec && _session != null)
        {
            // (la cinématique du début peut ne commencer qu'après quelques secondes : on la passe dès qu'elle commence)
            for (int i = 0; i < 300; i++)
            {
                _session.Step();
                SkipCinematic();
            }
            UnitManager um = _session.Units;
            for (int i = 0; i < 1200 && !um.Active.Any(u => !u.IsVehicle && !u.Moving); i++)
                _session.Step();
            Unit? man = um.Active.FirstOrDefault(u => !u.IsVehicle);
            ExplosiveItem? car = man == null ? null : _session.Explosions.Items.Where(it => um.IsDrivableCar(it.Id)).OrderBy(it => SN.Vector3.Distance(it.Position, man.Position)).FirstOrDefault();
            if (man != null && car != null && um.TakeCivilianCar(man, car.Id))
            {
                for (int i = 0; i < 1200 && !man.OnBoard; i++)
                    _session.Step();
                if (um.ById(car.Id) is { } cu)
                {
                    SN.Vector2 fwd = new SN.Vector2(MathF.Cos(cu.Heading), MathF.Sin(cu.Heading));
                    um.Drive(cu, um.Paths.Walkable(new SN.Vector2(cu.Position.X, cu.Position.Y) + fwd * 1200));
                    for (int i = 0; i < (int)(float.Parse(vsec, System.Globalization.CultureInfo.InvariantCulture) / Session.Dt); i++)
                        _session.Step();
                    SnapshotPoses();
                    _sel.Clear();
                    _sel.Add(cu);
                    _target = cu.Position + new SN.Vector3(0, 0, 100);
                    _dist = 1100;
                    _pitch = 0.6f;
                    _paused = true;
                    Console.WriteLine($"voiture : {cu.Name} {cu.Status}, à bord {cu.Passengers.Count}");
                }
            }
        }
        // essai : FD3_MORT=1 → mort activée ; trois civils côte à côte : conscient (barre à 60 %), inconscient (barre à 40 %),
        // mort depuis 12 s (silhouette au sol) ; la caméra les regarde
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_MORT") != null && _session != null)
        {
            for (int i = 0; i < 300; i++)
            {
                _session.Step();
                SkipCinematic();
            }
            UnitManager um = _session.Units;
            UnitManager.EnableDeath = true;
            List<Civilian> cs = um.Civilians.Where(c => !c.Hidden && !c.ScriptWalk && (c.State == CivilianState.Conscious || c.State == CivilianState.Unconscious)).Take(3).ToList();
            if (cs.Count == 3)
            {
                SN.Vector3 o = cs[0].Position;
                cs[0].State = CivilianState.Conscious;
                cs[0].ConsciousLife = 0.6f;
                cs[1].State = CivilianState.Unconscious;
                // deux places libres à côté de lui (même hauteur de sol)
                List<SN.Vector3> spots = [];
                for (int k = 0; k < 16 && spots.Count < 2; k++)
                {
                    float ang = k * MathF.PI / 8;
                    SN.Vector2 q = new SN.Vector2(o.X + 170 * MathF.Cos(ang), o.Y + 170 * MathF.Sin(ang));
                    float z = um.GroundZ(q);
                    if (MathF.Abs(z - o.Z) < 20 && spots.All(sp => SN.Vector2.Distance(new SN.Vector2(sp.X, sp.Y), q) > 150))
                        spots.Add(new SN.Vector3(q, z));
                }
                while (spots.Count < 2)
                    spots.Add(o);
                cs[1].Position = spots[0];
                cs[1].UnconsciousLife = 0.4f;
                cs[2].State = CivilianState.Unconscious;
                cs[2].Position = spots[1];
                cs[2].UnconsciousLife = 0.0001f;
                for (int i = 0; i < (int)(12 / Session.Dt); i++)
                {
                    cs[0].ConsciousLife = 0.6f;
                    cs[1].UnconsciousLife = 0.4f;
                    _session.Step();
                }
                SnapshotPoses();
                _target = (o + spots[0] + spots[1]) / 3 + new SN.Vector3(0, 0, 60);
                _dist = 600;
                _pitch = 0.9f;
                _paused = Environment.GetEnvironmentVariable("FD3_MORT") != "anim";
                Console.WriteLine($"mort : {cs[0].Name} {cs[0].State}, {cs[1].Name} {cs[1].State}, {cs[2].Name} {cs[2].State} (mort à {cs[2].DiedAt:0.0} s, maintenant {_session.Time:0.0} s)");
            }
        }
        // essai : FD3_LANCE=1 → un pompier arrose le feu le plus proche ; la caméra le regarde de près
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_LANCE") != null && _session != null)
        {
            SkipCinematic();
            UnitManager um = _session.Units;
            for (int i = 0; i < 600 && !um.Active.Any(u => !u.IsVehicle && u.Nozzle != null && !u.Moving); i++)
                _session.Step();
            Unit? man = um.Active.FirstOrDefault(u => !u.IsVehicle && u.Nozzle != null);
            HotPoint? fire = man == null ? null : _session.Fire.HotPoints.Where(h => h.IsBurning && MathF.Abs(h.Position.Z - man.Position.Z) < 200).OrderBy(h => SN.Vector3.Distance(h.Position, man.Position)).FirstOrDefault();
            if (man != null && fire != null)
            {
                um.Attack(man, fire);
                for (int i = 0; i < 1200 && !(man.Target != null && !man.Moving); i++)
                    _session.Step();
                for (int i = 0; i < 20; i++)
                    _session.Step();
                SnapshotPoses();
                _target = man.Position + new SN.Vector3(0, 0, 100);
                _dist = 450;
                _pitch = 0.45f;
                _paused = true;
                Console.WriteLine($"lance : {man.Status}");
            }
        }
        // essai : FD3_GRAPPIN=phase,secondes → le scout passe le premier mur au grappin ; la caméra le regarde
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_GRAPPIN") is { } grap && _session != null && _session.Units.Grapples.Count > 0)
        {
            string[] pr = grap.Split(',');
            ClimbPhase want = Enum.Parse<ClimbPhase>(pr[0]);
            float extra = pr.Length > 1 ? float.Parse(pr[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            UnitManager um = _session.Units;
            SkipCinematic();
            for (int i = 0; i < 600 && !um.Active.Any(u => u.CanGrapple && !u.Moving); i++)
                _session.Step();
            Unit? sc = um.Active.FirstOrDefault(u => u.CanGrapple);
            GrapplePoint gp = um.Grapples[0];
            if (sc != null)
            {
                sc.Position = new SN.Vector3(gp.SideA, 0);
                um.GrappleOver(sc, gp);
                for (int i = 0; i < 600 && sc.Climb != want; i++)
                    _session.Step();
                for (int i = 0; i < (int)(extra / Session.Dt); i++)
                    _session.Step();
                SnapshotPoses();
                _target = sc.Position;
                _dist = 1100;
                _pitch = 0.5f;
                _yaw = MathF.Atan2(gp.Axis.Y, gp.Axis.X);
                _paused = true;
                Console.WriteLine($"grappin : {sc.Status} {sc.Climb} {sc.Position}");
            }
        }
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_PORTER") is { } porter && _session != null)
        {
            string[] pr = porter.Split(',');
            CarryPhase want = Enum.Parse<CarryPhase>(pr[0]);
            float extra = pr.Length > 1 ? float.Parse(pr[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            UnitManager um = _session.Units;
            SkipCinematic();
            for (int i = 0; i < 600 && !um.Active.Any(u => !u.IsVehicle && !u.CanHeal && !u.Moving); i++)
                _session.Step();   // équipes arrivées
            Unit? man = um.Active.FirstOrDefault(u => !u.IsVehicle && !u.CanHeal);
            Civilian? civ = man == null ? null : um.Civilians.Where(c => c.State == CivilianState.Unconscious && !c.Hidden && um.CanReach(new(man.Position.X, man.Position.Y), new(c.Position.X, c.Position.Y)))
                .OrderBy(c => SN.Vector3.Distance(c.Position, man.Position)).FirstOrDefault();
            if (man != null && civ != null)
            {
                SkipCinematic();
                um.FetchCivilian(man, civ);
                for (int i = 0; i < 3000 && man.Carry != want; i++)
                    _session.Step();
                for (int i = 0; i < (int)(extra / Session.Dt); i++)
                    _session.Step();
                SnapshotPoses();
                _target = new SN.Vector3(man.Position.X, man.Position.Y, man.Position.Z);
                _dist = 900;
                _paused = true;
                _roofCheck = 0;
                UpdateRoofs(0.3f);
                Console.WriteLine($"porteur : {man.Status} · {man.Carry} · civil {civ.State} · z {man.Position.Z:0}");
                foreach (Building b in _buildings.Where(b => Inside(new(man.Position.X, man.Position.Y), b.Min, b.Max, 0)))
                    Console.WriteLine($"  sous : {string.Join(",", b.Nodes.Take(5))} ({b.Nodes.Count}) z min {b.MinZ:0} ouvert {b.Open}");
            }
        }
        if (_frame == 4 && Environment.GetEnvironmentVariable("FD3_ACCES") != null && _session != null)
        {
            foreach (Opening d in _session.Units.Openings.Where(o => !o.IsWindow))
                _session.Units.SetOpeningState(d, OpeningState.Open);
            Unit? man = _session.Units.Active.FirstOrDefault(u => !u.IsVehicle);
            if (man != null)
                foreach (Civilian c in _session.Units.Civilians.Where(c => !c.Hidden))
                    Console.WriteLine($"accès {c.Name} ({c.Position.X:0},{c.Position.Y:0}) : {_session.Units.CanReach(new(man.Position.X, man.Position.Y), new(c.Position.X, c.Position.Y))}");
            if (Environment.GetEnvironmentVariable("FD3_ACCES") is { Length: > 2 } zone)
            {
                int[] z = zone.Split(',').Select(int.Parse).ToArray();
                Console.WriteLine(_session.Units.AsciiMap(z[0], z[1], z[2], z[3]));
            }
        }
        // essai (captures) : FD3_RENFORT=équipe → ce renfort est choisi dès qu'il est accordé
        if (!_menu && _session != null && _session.Units.GrantsAvailable > 0 && Environment.GetEnvironmentVariable("FD3_RENFORT") is { Length: > 0 } rf)
            DoChooseReinforcement(rf);
        TestVehicleHooks();
        // essai (captures) : FD3_CHOISIR → toutes les unités sur le terrain sont choisies
        if (!_menu && _session != null && _sel.Count == 0 && Environment.GetEnvironmentVariable("FD3_CHOISIR") != null)
            foreach (Unit u0 in _session.Units.Active.Where(u => !u.OnBoard))
                _sel.Add(u0);
        // essai : FD3_CLIC=x,y → tous les pompiers choisis, clic droit à ce point de l'écran
        if (_frame == 4 && !_menu && _session != null && Environment.GetEnvironmentVariable("FD3_CLIC") is { } clic)
        {
            double[] xy = clic.Split(',').Select(double.Parse).ToArray();
            _sel.Clear();
            foreach (Unit u0 in _session.Units.Active.Where(u => !u.IsVehicle))
                _sel.Add(u0);
            SN.Vector2? gp = Ground(xy[0], xy[1]);
            Console.WriteLine($"clic d'essai : sol visé {gp}, {_sel.Count} pompier(s)");
            Command(xy[0], xy[1]);
            foreach (Unit u in _sel)
                Console.WriteLine($"  {u.Name} : {u.Status} chemin {u.Path.Count}");
        }
        if (CapturePath != null && ++_frame >= CaptureAfter)
        {
            Capture(CapturePath);
            EndProgram();
        }
        else
            _frame++;
    }

    protected override void UnloadContent()
    {
        _audio?.Dispose();
        base.UnloadContent();
    }

    // ------------------------------------------------------------------ chargement
    private Texture2D? TexOf(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        // tenue de Noël : la texture d'un pompier est transformée au chargement (gardée à part dans le cache)
        bool xmas = XmasLook.Applies(name) && string.Equals(UnitManager.Nationality, XmasLook.Nationality, StringComparison.OrdinalIgnoreCase);
        string key = xmas ? "noel:" + name : name;
        if (_texCache.TryGetValue(key, out Texture2D? t))
            return t;
        byte[]? b = _assets.Texture(_mission, name);
        try
        {
            if (xmas && b != null && Tex.DecodeDdsRgba(b) is { } img)
            {
                XmasLook.Apply(img.w, img.h, img.rgba);
                t = Tex.FromRgba(GraphicsDevice, img.w, img.h, img.rgba);
            }
            else
                t = b != null ? Tex.Dds(GraphicsDevice, b) : null;
        }
        catch (Exception e)
        {
            Console.WriteLine($"{name} : {e.Message}");
            t = null;
        }
        return _texCache[key] = t;
    }

    // ---- reflets (vitres, carrosseries) : image ou décor en 6 faces attachés à la texture de couleur ----
    private ReflectionEffect _refl = null!;
    private bool _reflections = true;
    private const float ReflStrength = 1f;
    // le reflet redessine la même surface avec un autre shader : la profondeur calculée diffère d'un rien, et sans ce léger
    // décalage vers la caméra des lignes de pixels perdent leur reflet
    private static readonly RasterizerState[] ReflRaster = new[] { CullMode.None, CullMode.CullClockwiseFace, CullMode.CullCounterClockwiseFace }
        .Select(c => new RasterizerState { CullMode = c, DepthBias = -1e-6f, SlopeScaleDepthBias = -1f }).ToArray();
    private readonly Dictionary<Texture2D, (Texture2D? env, TextureCube? cube)> _texRefl = [];
    /// <summary>Carte de normales d'une texture de couleur : le fichier « &lt;nom&gt;_normal » (NormalMapEffect).</summary>
    private readonly Dictionary<Texture2D, Texture2D> _texNormal = [];
    private NormalMapEffect _nmFx = null!;

    /// <summary>Note la carte de normales de cette texture (« &lt;nom&gt;_normal »), si elle existe.</summary>
    private void FindNormalMap(string? name, Texture2D? tex)
    {
        if (tex == null || string.IsNullOrEmpty(name) || _texNormal.ContainsKey(tex) || name.EndsWith("_normal", StringComparison.OrdinalIgnoreCase))
            return;
        string nm = Path.GetFileNameWithoutExtension(name.Replace('\\', '/')) + "_normal";
        if (_assets.ResolveTex(_mission, nm) != null && TexOf(nm) is { } n)
            _texNormal[tex] = n;
    }
    private readonly Dictionary<string, TextureCube?> _cubeCache = new(StringComparer.OrdinalIgnoreCase);

    private TextureCube? CubeOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        if (_cubeCache.TryGetValue(path, out TextureCube? c))
            return c;
        c = null;
        try
        {
            byte[]? b = _files.TryRead(path);
            if (b != null)
                c = Tex.DdsCube(GraphicsDevice, b);
        }
        catch (Exception e) { Console.WriteLine($"{path} : {e.Message}"); }
        return _cubeCache[path] = c;
    }

    /// <summary>Texture de couleur d'un groupe ; son reflet éventuel est noté pour le dessin.</summary>
    private Texture2D? GroupTex(SceneAssets.Group gr)
    {
        Texture2D? tex = TexOf(gr.Diffuse);
        FindNormalMap(gr.Diffuse, tex);
        if (tex == null || (gr.Env == null && gr.Cube == null) || _texRefl.ContainsKey(tex))
            return tex;
        TextureCube? cube = CubeOf(gr.Cube);
        Texture2D? env = cube == null ? TexOf(gr.Env) : null;
        if (cube != null || env != null)
            _texRefl[tex] = (env, cube);
        return tex;
    }

    private TextureCube? SceneCube(Texture2D? tex)
    {
        if (!_reflections || tex == null || !_texRefl.TryGetValue(tex, out (Texture2D? env, TextureCube? cube) r))
            return null;
        return r.cube;
    }

    /// <summary>Maillage à deux textures : couleur (uv0) et éclairage précalculé <paramref name="lm"/> (uv1), sauf les groupes transparents.</summary>
    private MeshGpu UploadDual(SceneAssets.MeshAsset a, Texture2D lm)
    {
        Mesh m = a.Mesh;
        float[] uv1 = a.Uv1!;
        VertexDual[] v = new VertexDual[m.VertexCount];
        for (int i = 0; i < m.VertexCount; i++)
        {
            v[i].Position = new Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]);
            v[i].Normal = new Vector3(m.Normals[3 * i], m.Normals[3 * i + 1], m.Normals[3 * i + 2]);
            v[i].Uv0 = new Vector2(a.Uv0[2 * i], a.Uv0[2 * i + 1]);
            v[i].Uv1 = new Vector2(uv1[2 * i], uv1[2 * i + 1]);
        }
        MeshGpu g = MeshGpu.CreateDual(GraphicsDevice, v, m.Indices.Select(x => (int)x).ToArray());
        foreach (SceneAssets.Group gr in a.Groups)
            if (!gr.Alpha)
                g.Groups.Add((gr.Start, gr.Count, GroupTex(gr), lm, false));
        return g;
    }

    private MeshGpu Upload(SceneAssets.MeshAsset a, bool dynamic = false)
    {
        MeshGpu g = MeshGpu.Create(GraphicsDevice, a.Mesh.Positions, a.Mesh.Normals, a.Uv0, a.Mesh.Indices, dynamic);
        foreach (SceneAssets.Group gr in a.Groups)
            g.Groups.Add((gr.Start, gr.Count, GroupTex(gr), null, gr.Alpha));
        return g;
    }

    // ---- regroupement des maillages fixes : sommets déjà placés dans le monde, un lot par texture ----
    private sealed class LitBatch
    {
        public readonly List<VertexPositionNormalTexture> V = [];
        public readonly List<int> I = [];
    }
    private sealed class DualBatch
    {
        public readonly List<VertexDual> V = [];
        public readonly List<int> I = [];
    }
    private readonly Dictionary<(Texture2D? tex, bool alpha, bool roof, int layer), LitBatch> _litBatches = [];
    private readonly Dictionary<(Texture2D? tex, Texture2D lm, bool alpha, bool roof), DualBatch> _dualBatches = [];

    /// <summary>Hauteur de coupe des toits : au-dessus du sol (grille), à hauteur d'un étage.</summary>
    public const float RoofCut = 330f;

    // sol le plus haut autour du point (les cases de mur ont une hauteur 0 dans la grille, même dans un bâtiment
    // dont le plancher est surélevé, comme la banque de London à 4 m)
    private float GroundAt(float x, float y)
    {
        if (_session?.Grid is not { } g)
            return 0;
        (int cx, int cy) = g.CellOf(new SN.Vector3(x, y, 0));
        float best = float.MinValue;
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
                if (g.Inside(cx + dx, cy + dy) && g.ZoneA[g.Index(cx + dx, cy + dy)] != 0)
                    best = MathF.Max(best, _session.Units.GroundZ(new((cx + dx + 0.5f) * Grid.CellSize, (cy + dy + 0.5f) * Grid.CellSize)));
        return best == float.MinValue ? _session.Units.GroundZ(new(x, y)) : best;
    }

    private struct CutV
    {
        public SN.Vector3 P, N;
        public SN.Vector2 T0, TD, TL;
    }
    private static CutV Lerp(CutV a, CutV b, float t) => new()
    {
        P = SN.Vector3.Lerp(a.P, b.P, t),
        N = SN.Vector3.Lerp(a.N, b.N, t),
        T0 = SN.Vector2.Lerp(a.T0, b.T0, t),
        TD = SN.Vector2.Lerp(a.TD, b.TD, t),
        TL = SN.Vector2.Lerp(a.TL, b.TL, t),
    };

    // découpe d'un polygone par le plan z = cut : partie basse (below = true) ou haute
    private static List<CutV> Clip(List<CutV> poly, float cut, bool below)
    {
        List<CutV> res = [];
        for (int i = 0; i < poly.Count; i++)
        {
            CutV a = poly[i];
            CutV b = poly[(i + 1) % poly.Count];
            bool ina = below ? a.P.Z <= cut : a.P.Z >= cut, inb = below ? b.P.Z <= cut : b.P.Z >= cut;
            if (ina)
                res.Add(a);
            if (ina != inb)
                res.Add(Lerp(a, b, (cut - a.P.Z) / (b.P.Z - a.P.Z)));
        }
        return res;
    }

    // ---- décor dessiné avec l'effet « sol / bâtiment » (SceneEffect) ----
    private sealed class SceneBatch
    {
        public readonly List<VertexScene> V = [];
        public readonly List<int> I = [];
    }
    private readonly Dictionary<(Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld), SceneBatch> _sceneBatches = [];
    private readonly List<(VertexBuffer vb, IndexBuffer ib, int count, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld)> _sceneDraw = [];

    /// <summary>
    /// Jeux d'uv : couleur = premier, éclairage précalculé = dernier (vérifié à l'image), saleté = celui du milieu.
    /// (Les shaders du jeu nomment ces flux autrement : le moteur d'origine les range dans un autre ordre.)
    /// </summary>
    private static (float[] diff, float[] dirt, float[] light) UvSets(Mesh m, int mode)
    {
        List<int> present = Enumerable.Range(0, 8).Where(i => m.Uv[i] != null).ToList();
        if (present.Count == 0)
        {
            float[] z = new float[2 * m.VertexCount];
            return (z, z, z);
        }
        float[] Slot(int k) => m.Uv[present[Math.Min(k, present.Count - 1)]]!;
        return (Slot(0), Slot(1), Slot(present.Count - 1));
    }

    private static int ShaderMode(Mesh m) =>
        m.Shader.Contains("Ground", StringComparison.OrdinalIgnoreCase) ? SceneEffect.ModeGround
        : m.Shader.Contains("Building", StringComparison.OrdinalIgnoreCase) ? SceneEffect.ModeBuilding : SceneEffect.ModePlain;

    /// <summary>
    /// Décor : sol, bâtiments, pièces. Les bâtiments sont coupés à un étage au-dessus du sol (murs, plafonds et toits
    /// sont mêlés dans les mêmes maillages : London, plafond de la banque dans « Bank_fasad ») ; le bas reste visible,
    /// le haut (plafonds, étages, toit) disparaît avec la touche T, ce qui laisse voir les pièces.
    /// <paramref name="noCut"/> : sol (jamais coupé).
    /// </summary>
    private bool _dropRoof;
    private static (float min, float max) ZRange(SceneAssets.MeshAsset a, SN.Matrix4x4 world)
    {
        float zmin = float.MaxValue, zmax = float.MinValue;
        for (int i = 0; i < a.Mesh.VertexCount; i++)
        {
            float z = SN.Vector3.Transform(new SN.Vector3(a.Mesh.Positions[3 * i], a.Mesh.Positions[3 * i + 1], a.Mesh.Positions[3 * i + 2]), world).Z;
            zmin = MathF.Min(zmin, z);
            zmax = MathF.Max(zmax, z);
        }
        return (zmin, zmax);
    }   // partie haute jetée (sol d'un niveau souterrain : le dessus des parois)

    // lowCut : sous la coupure, ce qui dépasse lowCut est la tranche de surface du bâtiment (RoofShown(-(bâtiment + 2)))
    private void AddRoofCut(SceneAssets.MeshAsset a, SN.Matrix4x4 world, float? fixedCut = null, bool noCut = false, bool allRoof = false, float? lowCut = null)
    {
        Mesh m = a.Mesh;
        int mode = ShaderMode(m);
        Texture2D? lm = a.Uv1 != null ? TexOf(a.Lightmap) : null;
        (float[]? uvD, float[]? uvDirt, float[]? uvL) = UvSets(m, mode);
        CutV V(int v) => new()
        {
            P = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * v], m.Positions[3 * v + 1], m.Positions[3 * v + 2]), world),
            N = SN.Vector3.TransformNormal(new SN.Vector3(m.Normals[3 * v], m.Normals[3 * v + 1], m.Normals[3 * v + 2]), world),
            T0 = new(uvD[2 * v], uvD[2 * v + 1]),
            TD = new(uvDirt[2 * v], uvDirt[2 * v + 1]),
            TL = new(uvL[2 * v], uvL[2 * v + 1]),
        };
        foreach (SceneAssets.Group gr in a.Groups)
        {
            Texture2D? tex = GroupTex(gr);
            Texture2D? dirt = mode != SceneEffect.ModePlain ? TexOf(gr.Dirt) : null;
            for (int k = gr.Start; k + 2 < gr.Start + gr.Count && k + 2 < m.Indices.Length; k += 3)
            {
                List<CutV> tri = [V((int)m.Indices[k]), V((int)m.Indices[k + 1]), V((int)m.Indices[k + 2])];
                if (noCut)
                {
                    EmitTri(tri[0], tri[1], tri[2], tex, dirt, lm, gr.Alpha, false, mode, false);
                    continue;
                }
                if (allRoof)
                {
                    EmitTri(tri[0], tri[1], tri[2], tex, dirt, lm, gr.Alpha, true, mode, true);
                    continue;
                }
                SN.Vector3 c = (tri[0].P + tri[1].P + tri[2].P) / 3;
                // plafonds (faces horizontales tournées vers le bas) : toujours avec le toit
                SN.Vector3 nz = SN.Vector3.Normalize(tri[0].N + tri[1].N + tri[2].N + new SN.Vector3(0, 0, 1e-6f));
                if (nz.Z < -0.7f)
                {
                    if (!_dropRoof)
                        EmitTri(tri[0], tri[1], tri[2], tex, dirt, lm, gr.Alpha, true, mode, true);
                    continue;
                }
                float cut = fixedCut ?? MathF.Max(0, GroundAt(c.X, c.Y)) + RoofCut;
                foreach (bool below in new[] { true, false })
                {
                    List<CutV> poly = Clip(tri, cut, below);
                    if (!below && _dropRoof)
                        continue;
                    if (below && lowCut is float low && low < cut && _curBuilding >= 0 && poly.Count >= 3)
                    {
                        EmitBand(poly, low, tex, dirt, lm, gr.Alpha, mode);
                        continue;
                    }
                    for (int i = 1; i + 1 < poly.Count; i++)
                        EmitTri(poly[0], poly[i], poly[i + 1], tex, dirt, lm, gr.Alpha, !below, mode, true);
                }
            }
        }
    }

    /// <summary>Partie sous la coupure : sous <paramref name="low"/> fixe, au-dessus la tranche de surface (toit à part).</summary>
    private void EmitBand(List<CutV> poly, float low, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, int mode)
    {
        int building = _curBuilding;
        foreach (bool under in new[] { true, false })
        {
            List<CutV> part = [];
            for (int i = 1; i + 1 < poly.Count; i++)
            {
                List<CutV> piece = Clip([poly[0], poly[i], poly[i + 1]], low, under);
                for (int j = 1; j + 1 < piece.Count; j++)
                {
                    part.Add(piece[0]);
                    part.Add(piece[j]);
                    part.Add(piece[j + 1]);
                }
            }
            _curBuilding = under ? building : -(building + 2);
            for (int k = 0; k + 2 < part.Count; k += 3)
                EmitTri(part[k], part[k + 1], part[k + 2], tex, dirt, lm, alpha, !under, mode, true);
        }
        _curBuilding = building;
    }

    // caster : projette une ombre (bâtiments, pièces ; pas le sol)
    private void EmitTri(CutV a, CutV b, CutV c, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster)
    {
        int building = _curBuilding;
        // au-dessus de la hauteur d'étage, sous l'emprise d'un toit nommé : part aussi avec ce toit
        if (roof)
        {
            SN.Vector3 mid = (a.P + b.P + c.P) / 3;
            building = RoofLink(building, CoverAt(mid.X, mid.Y));
            // nuit : le dessus d'un bâtiment marque le dedans (lampes du plafond)
            if (_night && _curBuilding >= 0)
                NightMarkIndoor(a.P, b.P, c.P);
        }
        (Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int _curBuilding) key = (tex, dirt, lm, alpha, roof, mode, caster, building);
        if (!_sceneBatches.TryGetValue(key, out SceneBatch? bt))
            _sceneBatches[key] = bt = new SceneBatch();
        foreach (CutV v in new[] { a, b, c })
        {
            bt.I.Add(bt.V.Count);
            bt.V.Add(new VertexScene { Position = v.P.X(), Uv0 = v.T0.X(), UvDirt = v.TD.X(), UvLight = v.TL.X(), Normal = (v.N.LengthSquared() > 1e-12f ? SN.Vector3.Normalize(v.N) : SN.Vector3.UnitZ).X() });
        }
    }

    /// <summary>Objets posés cachés par le script et qui sont des toits (numéro → nom de l'objet posé).</summary>
    private readonly Dictionary<uint, string> _scriptRoofs = [];

    /// <summary>L'objet posé est-il un toit suspendu (une de ses pièces au moins) ?</summary>
    private bool IsOverhead(string mission, SceneAssets.Placed p)
    {
        try
        {
            return _assets.ModelParts(p.Model).Any(part => OverheadBox(_assets.LoadMesh(mission, part.Mesh, "gfx"), part.World * p.World) != null);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Objet posé tout entier au-dessus de la hauteur d'étage, sous l'emprise d'un toit nommé.</summary>
    private bool OnNamedRoof(SceneAssets.MeshAsset a, SN.Matrix4x4 w)
    {
        if (_coverOf.Length == 0 || a.Mesh.VertexCount == 0)
            return false;
        (float zmin, _) = ZRange(a, w);
        SN.Vector3 c = w.Translation;
        return CoverAt(c.X, c.Y) >= 0 && zmin >= MathF.Max(0, GroundAt(c.X, c.Y)) + RoofCut;
    }

    private void AddStatic(SceneAssets.MeshAsset a, SN.Matrix4x4 world, bool roof, int layer, string? lightmap = null)
    {
        if (layer == 0)
        {
            AddRoofCut(a, world, noCut: !roof);
            return;
        }
        Mesh m = a.Mesh;
        Texture2D? lm = a.Uv1 != null && layer != 2 ? TexOf(lightmap ?? a.Lightmap) : null;
        int[] map = new int[m.VertexCount];
        foreach (SceneAssets.Group gr in a.Groups)
        {
            Texture2D? tex = GroupTex(gr);
            Array.Fill(map, -1);
            if (lm != null)
            {
                (Texture2D? tex, Texture2D lm, bool Alpha, bool roof) key = (tex, lm, gr.Alpha, roof);
                if (!_dualBatches.TryGetValue(key, out DualBatch? b))
                    _dualBatches[key] = b = new DualBatch();
                for (int k = gr.Start; k < gr.Start + gr.Count && k < m.Indices.Length; k++)
                {
                    int v = (int)m.Indices[k];
                    if (map[v] < 0)
                    {
                        map[v] = b.V.Count;
                        SN.Vector3 p = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * v], m.Positions[3 * v + 1], m.Positions[3 * v + 2]), world);
                        SN.Vector3 nd = SN.Vector3.TransformNormal(new SN.Vector3(m.Normals[3 * v], m.Normals[3 * v + 1], m.Normals[3 * v + 2]), world);
                        nd = nd.LengthSquared() > 1e-12f ? SN.Vector3.Normalize(nd) : SN.Vector3.UnitZ;
                        b.V.Add(new VertexDual { Position = p.X(), Uv0 = new Vector2(a.Uv0[2 * v], a.Uv0[2 * v + 1]), Uv1 = new Vector2(a.Uv1![2 * v], a.Uv1[2 * v + 1]), Normal = nd.X() });
                    }
                    b.I.Add(map[v]);
                }
            }
            else
            {
                (Texture2D? tex, bool Alpha, bool roof, int layer) key = (tex, gr.Alpha, roof, layer);
                if (!_litBatches.TryGetValue(key, out LitBatch? b))
                    _litBatches[key] = b = new LitBatch();
                for (int k = gr.Start; k < gr.Start + gr.Count && k < m.Indices.Length; k++)
                {
                    int v = (int)m.Indices[k];
                    if (map[v] < 0)
                    {
                        map[v] = b.V.Count;
                        SN.Vector3 p = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * v], m.Positions[3 * v + 1], m.Positions[3 * v + 2]), world);
                        SN.Vector3 n = SN.Vector3.TransformNormal(new SN.Vector3(m.Normals[3 * v], m.Normals[3 * v + 1], m.Normals[3 * v + 2]), world);
                        if (n.LengthSquared() > 1e-12f)
                            n = SN.Vector3.Normalize(n);
                        b.V.Add(new VertexPositionNormalTexture(p.X(), n.X(), new Vector2(a.Uv0[2 * v], a.Uv0[2 * v + 1])));
                    }
                    b.I.Add(map[v]);
                }
            }
        }
    }

    private void FlushStatic()
    {
        foreach (((Texture2D? tex, Texture2D lm, bool alpha, bool roof) k, DualBatch? b) in _dualBatches)
        {
            if (b.I.Count == 0)
                continue;
            MeshGpu g = MeshGpu.CreateDual(GraphicsDevice, b.V.ToArray(), b.I.ToArray());
            g.Groups.Add((0, b.I.Count, k.tex, k.lm, k.alpha));
            _draw.Add((g, k.roof, 0));
        }
        foreach (((Texture2D? tex, bool alpha, bool roof, int layer) k, LitBatch? b) in _litBatches)
        {
            if (b.I.Count == 0)
                continue;
            MeshGpu g = MeshGpu.CreateLit(GraphicsDevice, b.V.ToArray(), b.I.ToArray());
            g.Groups.Add((0, b.I.Count, k.tex, null, k.alpha));
            _draw.Add((g, k.roof, k.layer));
        }
        _dualBatches.Clear();
        _litBatches.Clear();
        foreach (((Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld) k, SceneBatch? b) in _sceneBatches)
        {
            if (b.I.Count == 0)
                continue;
            VertexBuffer vb = new VertexBuffer(GraphicsDevice, VertexScene.Decl, b.V.Count, BufferUsage.WriteOnly);
            vb.SetData(b.V.ToArray());
            IndexBuffer ib = new IndexBuffer(GraphicsDevice, IndexElementSize.ThirtyTwoBits, b.I.Count, BufferUsage.WriteOnly);
            ib.SetData(b.I.ToArray());
            _sceneDraw.Add((vb, ib, b.I.Count, k.tex, k.dirt, k.lm, k.alpha, k.roof, k.mode, k.caster, k.bld));
        }
        _sceneBatches.Clear();
    }

    /// <summary>Objets du décor d'un groupe du niveau, sous-groupes compris.</summary>
    private List<uint> GroupPlaceables(LevelObject group)
    {
        Dictionary<uint, LevelObject> byId = _session.Level.Objects.GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First());
        List<uint> found = [];
        HashSet<uint> seen = [group.Id];
        Stack<LevelObject> todo = new Stack<LevelObject>();
        todo.Push(group);
        while (todo.Count > 0)
            foreach (uint m in todo.Pop().Members)
            {
                if (!seen.Add(m) || !byId.TryGetValue(m, out LevelObject? mo))
                    continue;
                if (mo.Kind == EntityKind.Group)
                    todo.Push(mo);
                else if (mo.Kind == EntityKind.Placeable)
                    found.Add(m);
            }
        return found;
    }

    private void LoadMission(string mission, string difficulty)
    {
        StopMenuVideo();
        ReplayStop();   // une partie revue s'arrête (StartReplay la remet après le chargement)
        ClearFireParticles();
        _fps = null;   // vue FPS : finie avec la partie
        _fpsDrivenBody = null;
        _miniHidden = !_settings.ShowMinimap;   // option « Voir la mini-carte » (touche M en jeu)
        IsMouseVisible = true;
        _mission = mission;
        _difficulty = difficulty;
        if (CapturePath == null && !EditorMode && (!mission.Equals(_settings.LastMission, StringComparison.OrdinalIgnoreCase) || difficulty != _settings.LastDifficulty))
        {
            _settings.LastMission = mission;   // la campagne s'ouvrira sur cette mission au prochain lancement
            _settings.LastDifficulty = difficulty;   // avec cette difficulté
            _settings.Save();
        }
        Status($"Chargement de {mission}...", 0);
        foreach ((MeshGpu mesh, bool roof, int layer) d in _draw)
            d.mesh.Dispose();
        foreach ((MeshGpu mesh, List<(Matrix world, BoundingSphere bounds)> at) tr in _treeDraw)
            tr.mesh.Dispose();
        _treeDraw.Clear();
        _treeVariants.Clear();
        foreach ((VertexBuffer vb, IndexBuffer ib, int count, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld) d in _sceneDraw)
        {
            d.vb.Dispose();
            d.ib.Dispose();
        }
        _sceneDraw.Clear();
        ClearWater();
        foreach (Texture2D? t in _texCache.Values)
            t?.Dispose();
        foreach (List<(MeshGpu mesh, SN.Matrix4x4 part)> l in _unitModels.Values)
            foreach ((MeshGpu? m, _) in l)
                m.Dispose();
        foreach (List<(MeshGpu mesh, SN.Matrix4x4 part)> l in _wreckModels.Values)
            foreach ((MeshGpu? m, _) in l)
                m.Dispose();
        foreach (MeshGpu? m in _partMeshes.Values)
            m?.Dispose();
        foreach (CharAnim c in _chars.Values)
            foreach ((MeshGpu mesh, float[] pos, float[] nrm) s in c.Skinned.Values)
                s.mesh.Dispose();
        _draw.Clear();
        _fireRoom.Clear();
        _texCache.Clear();
        // textures prises dans _texCache et gardées à part : détruites ci-dessus, elles se rechargent à la mission suivante
        _electricTex = null;
        _electricTried = false;
        _texRefl.Clear();
        _texNormal.Clear();
        foreach (TextureCube? c in _cubeCache.Values)
            c?.Dispose();
        _cubeCache.Clear();
        _log.Clear();
        _unitModels.Clear();
        _wreckModels.Clear();
        ClearBeacons();
        _sel.Clear();
        _unitLogSeen = 0;
        _scriptLogSeen = 0;
        _chars.Clear();
        _rigs.Clear();
        _partMeshes.Clear();
        _lastAnimTime = -1;
        _prevPose.Clear();
        _shownHeading.Clear();
        _audio?.StopAll();
        UnitManager.Nationality = _loadNat ?? _settings.Nationality;
        _gameNationality = UnitManager.Nationality;
        _journal = [];
        _session = new Session(_files, mission, difficulty, !EditorMode);   // éditeur : sans les scripts
        LoadSun();
        // manche à air (touche V) : cachée au départ quand le vent ne compte pas dans la mission
        _windSockHidden = !WindMatters(mission);
        // les missions commencent tout de suite (cinématique d'introduction des scripts) ; sans script : en pause
        _paused = false;
        _speed = 1;
        _owed = 0;
        _cineOn = false;
        _cineMoving = false;
        _cineBars = 0;
        _subtitle = null;
        StopMissionVideo();
        _messages.Clear();
        _showMessageHistory = false;
        _ended = false;
        _endSoundPlayed = false;
        _menu = false;

        // décor (éclairage précalculé du jeu quand il existe)
        // plafond d'un niveau souterrain (Eurotunnel : « GROUND_ROOF », une dalle au-dessus de toute la carte) : vu de dessus,
        // le jeu d'origine ne le montre pas (face arrière) ; on ne le dessine pas
        List<SceneAssets.Node> scenery = _assets.Scenery(mission).Where(n => !System.Text.RegularExpressions.Regex.IsMatch(n.Mesh, @"^GROUND_?ROOF", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        FindBuildings(mission, scenery);
        FindRoofCovers(mission, scenery);
        FindRooms();
        LoadLids(mission);
        BuildSurface(mission, scenery);
        int k = 0;
        foreach (SceneAssets.Node n in scenery)
        {
            if (++k % 16 == 0)
                Status($"Chargement du décor... {k} / {scenery.Count}", 0.05f + 0.45f * k / Math.Max(1, scenery.Count));
            // bâtiments (tout sauf le sol) : coupés à hauteur d'étage, le haut disparaît avec T (voir AddRoofCut)
            bool ground = System.Text.RegularExpressions.Regex.IsMatch(n.Mesh, @"^(FGD_|GROUND|Tile_ground)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            _curBuilding = _nodeBuilding.TryGetValue(n.Mesh, out int bi) ? bi : -1;
            try
            {
                SceneAssets.MeshAsset asset = _assets.LoadMesh(mission, n.Mesh, null);
                // eau (rivière, mer : shader « FD2Water ») : dessinée à part, texture qui défile (OpenFDGame.Water.cs)
                if (asset.Mesh.Shader.Contains("Water", StringComparison.OrdinalIgnoreCase))
                {
                    AddWater(asset, n.World);
                    continue;
                }
                if (!ground && NamedRoof(n.Mesh) != null && _curBuilding >= 0)
                {
                    // toit nommé (« M_Parn_12_ROOF » de Maidan : la place au-dessus d'une salle souterraine ; « CompClub_ROOF »…) :
                    // tout entier un toit, que le script retire (LEV_RoofVisibility) ou qui part quand un pompier passe dessous ;
                    // de même une pièce de ce toit (« M_Parn_01_R_Kupol », la coupole au-dessus de la salle ronde)
                    AddRoofCut(asset, n.World, allRoof: true);
                }
                else if (n.Mesh.Contains("_ROOM", StringComparison.OrdinalIgnoreCase))
                {
                    // pièce (sol, cloisons, plafond) : coupée aux 4/5 de sa hauteur, ses cloisons restent visibles sans toit
                    float zmin = float.MaxValue, zmax = float.MinValue;
                    for (int i = 0; i < asset.Mesh.VertexCount; i++)
                    {
                        float z = SN.Vector3.Transform(new SN.Vector3(asset.Mesh.Positions[3 * i], asset.Mesh.Positions[3 * i + 1], asset.Mesh.Positions[3 * i + 2]), n.World).Z;
                        zmin = MathF.Min(zmin, z);
                        zmax = MathF.Max(zmax, z);
                    }
                    AddRoofCut(asset, n.World, zmin + 0.8f * MathF.Max(100, zmax - zmin));
                }
                else if (ground && !n.Mesh.StartsWith("FGD_", StringComparison.OrdinalIgnoreCase) && !n.Mesh.StartsWith("Tile_", StringComparison.OrdinalIgnoreCase)
                         && ZRange(asset, n.World) is (float min, float max) zr && zr.max - zr.min > 300)
                {
                    // « GROUND » d'un niveau souterrain (Eurotunnel) : sol et parois du tunnel, avec la roche par-dessus ;
                    // vu de dessus, le jeu ne montre pas cette roche : on coupe à 3 m et on jette le haut
                    _dropRoof = true;
                    try { AddRoofCut(asset, n.World, zr.min + 0.75f * (zr.max - zr.min)); } finally { _dropRoof = false; }
                }
                else if (!ground && _curBuilding >= 0 && _buildings[_curBuilding].Underground && ZRange(asset, n.World) is (float lo, float hi) && lo >= -20)
                {
                    // surface au-dessus d'une salle souterraine (place de la statue de Maidan au-dessus de « Room6 ») : coupée
                    // comme d'habitude, et ce qui dépasse du sol sous la coupure part quand un pompier est dans la salle
                    AddRoofCut(asset, n.World, lowCut: 20);
                }
                else
                    AddStatic(asset, n.World, !ground, 0);
            }
            catch (Exception e) { Console.WriteLine($"{n.Mesh} : {e.Message}"); }
        }
        _curBuilding = -1;
        // mission sans décor (créée par l'éditeur) : le sol est tiré de la grille (l'éditeur le dessine lui-même, il change)
        _noScenery = scenery.Count == 0;
        if (_noScenery && _session.Grid is { } tg && !EditorMode)
            AddStatic(TerrainAsset(tg), SN.Matrix4x4.Identity, false, 1);
        if (EditorMode)
        {
            // éditeur de missions : les objets posés sont dessinés un par un (on peut les choisir, les déplacer)
            EditorLoadObjects();
            Status("Envoi à la carte graphique...", 0.97f);
            FlushStatic();
            FinishLoad(mission);
            return;
        }
        // objets posés (sans les portes et fenêtres, dessinées à part suivant leur état)
        HashSet<string> openingNames = _session.Units.Openings.Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        openingNames.UnionWith(_session.Units.HiddenOpenings);   // cachées pour tout le jeu : pas dessinées non plus
        // objets explosifs (voitures…) : dessinés à part, selon leur état (intact, abîmé, épave)
        HashSet<string> explosiveNames = ExplosiveNames();
        List<SceneAssets.Placed> allPlaced = _assets.Placeables(_session.Level).Where(p => !p.Civilian && !openingNames.Contains(p.Name)).Select(p => p with { World = Lift(p.World) }).ToList();
        LoadExplosives(allPlaced.Where(p => explosiveNames.Contains(p.Name)));
        LoadPlacedLids(mission, allPlaced);
        // repères d'objectif (drapeaux « rally_symbol ») : cachés jusqu'à ce que le script les montre (ENT_SetVisibility)
        _scriptShown.Clear();
        Dictionary<string, LevelObject> byName = _session.Level.Objects.GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (SceneAssets.Placed p in allPlaced.Where(p => p.Model.Contains("rally_symbol", StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith("rally_symbol", StringComparison.OrdinalIgnoreCase)))
            if (byName.TryGetValue(p.Name, out LevelObject? lo))
                _scriptShown.Add((lo.Id, p.Model, p.World));
        // objets que le script déplace (ENT_SetPosition(numéro, …) : le train de l'Eurotunnel) ou cache / montre
        // (ENT_SetVisibility(numéro, …) : la porte fixe du hangar de Mriya, remplacée par la porte animée) : dessinés à part,
        // à leur place du moment et seulement s'ils sont visibles
        _scriptMoved.Clear();
        _slideFlat.Clear();
        _scriptRoofs.Clear();
        _glide.Clear();
        string scriptDir = CasePath.Combine(_files.DataDir, "Script", "Mission", mission);
        if (Directory.Exists(scriptDir))
        {
            HashSet<uint> movedIds = [], hiddenIds = [];
            List<string> texts = Directory.EnumerateFiles(scriptDir, "*.scp", CasePath.NoCase).Select(f => File.ReadAllText(f, System.Text.Encoding.Latin1)).ToList();
            // l'objet est souvent désigné par son nom (ENT_FindByName("port_Train")), directement ou par une variable
            // (SCR_SetVarS32("ID_Train", ENT_FindByName("port_Train")), puis ENT_SetPosition(SCR_GetVarS32("ID_Train"), …) :
            // le train de Port, la manche à air de Forest)
            Dictionary<string, string> varNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (string t in texts)
                foreach (System.Text.RegularExpressions.Match vm in System.Text.RegularExpressions.Regex.Matches(t, @"SCR_SetVarS32\s*\(\s*""([^""]+)""\s*,\s*ENT_FindByName\s*\(\s*""([^""]+)""\s*\)\s*\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    varNames[vm.Groups[1].Value] = vm.Groups[2].Value;
            foreach (string t in texts)
                foreach (System.Text.RegularExpressions.Match mm in System.Text.RegularExpressions.Regex.Matches(t, @"ENT_Set(Position|Visibility|Orientation)\s*\(\s*(?:(\d+)|ENT_FindByName\s*\(\s*""([^""]+)""\s*\)|SCR_GetVarS32\s*\(\s*""([^""]+)""\s*\))", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    HashSet<uint> into = mm.Groups[1].Value.Equals("Visibility", StringComparison.OrdinalIgnoreCase) ? hiddenIds : movedIds;
                    string? name = mm.Groups[3].Success ? mm.Groups[3].Value : mm.Groups[4].Success && varNames.TryGetValue(mm.Groups[4].Value, out string? vn) ? vn : null;
                    if (mm.Groups[2].Success)
                        into.Add(uint.Parse(mm.Groups[2].Value));
                    else if (name != null && byName.TryGetValue(name, out LevelObject? no) && no.Kind == EntityKind.Placeable)
                        into.Add(no.Id);
                    else if (name != null && byName.TryGetValue(name, out LevelObject? ng) && ng.Kind == EntityKind.Group && into == hiddenIds)
                        foreach (uint m in GroupPlaceables(ng))
                            into.Add(m);   // groupe du niveau que le script montre ou cache (Street : « CCTrash », les débris du tramway)
                }
            // objet déplacé ou tourné sous un nom assemblé par morceaux (Factory : ENT_SetPosition(SCR_GetVarS32("Grid_" + NumGrid + "_" + NumPiece), …), les
            // battants des grilles automatiques qui glissent sur le côté) : chaque morceau de texte doit s'y retrouver, dans
            // l'ordre, les variables remplacées par n'importe quoi (« Grid_1_1 » … « Grid_4_2 »)
            foreach (string t in texts)
                foreach (System.Text.RegularExpressions.Match cm in System.Text.RegularExpressions.Regex.Matches(t, @"ENT_Set(Position|Orientation)\s*\(\s*(?:SCR_GetVarS32|ENT_FindByName)\s*\(\s*((?:""[^""]*""|\w+)(?:\s*\+\s*(?:""[^""]*""|\w+))+)\s*\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    string[] parts = System.Text.RegularExpressions.Regex.Split(cm.Groups[2].Value, @"\s*\+\s*");
                    if (!parts.Any(x => x.StartsWith('"') && x.Length > 3))
                        continue;   // il faut au moins un vrai morceau de nom
                    string rx = "^" + string.Concat(parts.Select(x => x.StartsWith('"') ? System.Text.RegularExpressions.Regex.Escape(x.Trim('"')) : ".+")) + "$";
                    foreach (LevelObject no in _session.Level.Objects.Where(o => o.Kind == EntityKind.Placeable && System.Text.RegularExpressions.Regex.IsMatch(o.Name, rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    {
                        movedIds.Add(no.Id);
                        _slideFlat.Add(no.Id);
                    }
                }
            // objets que le script cache et montre : cachés au départ si le niveau le dit (Mriya : le camion de la
            // cinématique 3, la porte animée du hangar), tant que le script n'a rien dit d'autre
            // (retenus aussi à part : l'hôte du script peut ne pas encore exister ici ; Eurotunnel : le repère de hache
            // axe_symbol6, que le script ne montre qu'à l'objectif 7)
            _scriptHiddenAtStart.Clear();
            foreach (LevelObject lo0 in _session.Level.Objects.Where(o => hiddenIds.Contains(o.Id) && o.Kind == EntityKind.Placeable && !o.StartVisible))
            {
                _scriptHiddenAtStart.Add(lo0.Id);
                Host?.Visibility.TryAdd(lo0.Id, false);
            }
            foreach (SceneAssets.Placed p in allPlaced)
            {
                // (véhicules explosifs : dessinés par RenderExplosives, qui suit aussi le script — sinon en double)
                if (explosiveNames.Contains(p.Name) || !byName.TryGetValue(p.Name, out LevelObject? lo) || _scriptShown.Any(x => x.id == lo.Id) || !(movedIds.Contains(lo.Id) || hiddenIds.Contains(lo.Id)))
                    continue;
                // toit posé (« angar_roof » de Mriya) que le script cache : il reste un toit (il part aussi quand un pompier
                // passe dessous), et le script peut en plus le faire partir (voir UpdateRoofs)
                if (!movedIds.Contains(lo.Id) && IsOverhead(mission, p))
                {
                    _scriptRoofs[lo.Id] = p.Name;
                    continue;
                }
                _scriptMoved.Add((lo.Id, p.Model, p.World, lo.Position, lo.Rotation.Z));
            }
            if (_scriptMoved.Count > 0)
                Console.WriteLine($"Objets suivis par le script : {_scriptMoved.Count} ({string.Join(", ", _scriptMoved.Select(x => _session.Level.Objects.First(o => o.Id == x.id).Name).Take(12))})");
        }
        // gravats à dégager : leur morceau cassé (« …_break ») n'apparaît qu'une fois l'obstacle dégagé ; le repère de hache
        // disparaît alors
        _axeMarks.Clear();
        _brokenParts.Clear();
        List<Opening> obstacles = _session.Units.Openings.Where(o => o.IsObstacle).ToList();
        foreach (SceneAssets.Placed p in allPlaced)
        {
            if (!byName.TryGetValue(p.Name, out LevelObject? lo))
                continue;
            Opening? near = obstacles.Where(o => SN.Vector3.Distance(o.Position, lo.Position) < 500).OrderBy(o => SN.Vector3.Distance(o.Position, lo.Position)).FirstOrDefault();
            if (near == null)
                continue;
            if (lo.ClassPath.EndsWith("axe_symbol", StringComparison.OrdinalIgnoreCase))
            {
                _axeMarks.Add((lo.Id, p.Model, p.World, near));
                // repère caché dans la carte (Eurotunnel : axe_symbol6, montré par le script plus tard)
                if (!lo.StartVisible)
                    _scriptHiddenAtStart.Add(lo.Id);
            }
            else if (p.Name.Contains("_break", StringComparison.OrdinalIgnoreCase) || p.Model.Contains("break", StringComparison.OrdinalIgnoreCase))
                _brokenParts.Add((lo.Id, p.Model, p.World, near));
        }
        // repères animés : rouages d'un mécanisme (interrupteur), croix rouge d'un poste de soins… qui tournent sur eux-mêmes,
        // flèches qui avancent et reculent
        _animMarks.Clear();
        foreach (SceneAssets.Placed p in allPlaced)
            if (byName.TryGetValue(p.Name, out LevelObject? lo) && System.Text.RegularExpressions.Regex.IsMatch(lo.ClassPath, @"(mechanism|mechanism_symbol_blue|elec|elec_symbol_off|repair|buldo|arrow|koshka|saw|cross)_symbol$|mechanism_symbol_blue$|elec_symbol_off$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                _animMarks.Add((lo.Id, p.Model, p.World, System.Text.RegularExpressions.Regex.IsMatch(lo.ClassPath, @"(arrow|koshka)_symbol$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)));
        // rouages d'un objet utilisable (armoire électrique, vanne…) : affichés seulement quand il est utilisable, sauf si le
        // script les montre ou les cache lui-même (Paris : mechanism_symbol24, visible dans la carte, sur l'armoire que le
        // script rend utilisable plus tard)
        _mechanismMarks.Clear();
        foreach ((uint id, _, SN.Matrix4x4 world, bool arrow) in _animMarks)
        {
            if (arrow || !byName.Values.Any(o => o.Id == id && o.ClassPath.EndsWith("mechanism_symbol", StringComparison.OrdinalIgnoreCase)))
                continue;
            SN.Vector2 at = new SN.Vector2(world.Translation.X, world.Translation.Y);
            UsableObject? near = _session.Units.Usables.Where(u => SN.Vector2.Distance(new SN.Vector2(u.Position.X, u.Position.Y), at) < 300)
                .OrderBy(u => SN.Vector2.Distance(new SN.Vector2(u.Position.X, u.Position.Y), at)).FirstOrDefault();
            if (near != null)
                _mechanismMarks[id] = near;
        }
        // repère qui tourne sur lui-même et que le script montre ou cache (l'icône de réparation de l'épave de Forest…) :
        // dessiné une seule fois, par les repères animés, qui suivent aussi le script ; pas en plus comme objet fixe
        int twice = _scriptMoved.RemoveAll(x => _animMarks.Any(a => a.id == x.id));
        // repère de hache d'un obstacle : dessiné par RenderOpenings (qui suit aussi le script), pas en plus ici
        _scriptMoved.RemoveAll(x => _axeMarks.Any(a => a.id == x.id));
        if (twice > 0)
            Console.WriteLine($"Repères animés que le script montre ou cache : {twice} (dessinés une seule fois, en tournant)");
        HashSet<string> shownNames = _scriptShown.Select(x => byName.Values.First(o => o.Id == x.id).Name)
            .Concat(_animMarks.Select(x => byName.Values.First(o => o.Id == x.id).Name))
            .Concat(_axeMarks.Concat(_brokenParts).Select(x => byName.Values.First(o => o.Id == x.id).Name))
            .Concat(_scriptMoved.Select(x => byName.Values.First(o => o.Id == x.id).Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // icônes vertes des escaliers (« stair_symbol », Stairs_cliking) cachées dans la carte : elles suivent l'escalier
        // qu'elles marquent (le bout le plus proche, à moins de 1 m), visibles quand il l'est (Eurotunnel : stair_symbol106,
        // montrée avec teleport_stair105 quand le ventilateur est cassé ; stair_symbol7, sur teleport_stair6 qui reste caché)
        _stairMarks.Clear();
        foreach (SceneAssets.Placed p in allPlaced)
        {
            if (!byName.TryGetValue(p.Name, out LevelObject? lo) || lo.StartVisible || !lo.ClassPath.EndsWith("stair_symbol", StringComparison.OrdinalIgnoreCase))
                continue;
            SN.Vector2 at = new SN.Vector2(lo.Position.X, lo.Position.Y);
            Teleport? t = _session.Units.Teleports.Where(t => SN.Vector2.Distance(t.EndA, at) < 100 || SN.Vector2.Distance(t.EndB, at) < 100)
                .OrderBy(t => MathF.Min(SN.Vector2.Distance(t.EndA, at), SN.Vector2.Distance(t.EndB, at))).FirstOrDefault();
            if (t != null)
                _stairMarks.Add((lo.Id, p.Model, p.World, t));
        }
        HashSet<string> hiddenStairs = _stairMarks.Select(m => byName.Values.First(o => o.Id == m.id).Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<IGrouping<string, SceneAssets.Placed>> placed = allPlaced.Where(p => !explosiveNames.Contains(p.Name) && !shownNames.Contains(p.Name) && !hiddenStairs.Contains(p.Name)).GroupBy(p => p.Model, StringComparer.OrdinalIgnoreCase).ToList();
        k = 0;
        foreach (IGrouping<string, SceneAssets.Placed> grp in placed)
        {
            if (++k % 20 == 0)
                Status($"Chargement des objets... {k} / {placed.Count}", 0.5f + 0.4f * k / Math.Max(1, placed.Count));
            try
            {
                foreach (SceneAssets.Node part in _assets.ModelParts(grp.Key))
                {
                    SceneAssets.MeshAsset a = _assets.LoadMesh(mission, part.Mesh, "gfx");
                    foreach (SceneAssets.Placed p in grp)
                    {
                        SN.Matrix4x4 w = part.World * p.World;
                        if (_night)
                            NightCollectLamp(p.Name, a, w);   // nuit : forme des lampes (où est leur tête)
                        // objet suspendu (verrière, auvent, passerelle…) : un toit à lui seul, qui part quand un pompier est dessous
                        if (OverheadBox(a, w) is { } ob)
                        {
                            _curBuilding = _buildings.Count;
                            Building b = new Building { Min = ob.min, Max = ob.max, MinZ = ob.zmin };
                            b.Nodes.Add(p.Name);
                            _buildings.Add(b);
                            AddRoofCut(a, w, allRoof: true);
                            _curBuilding = -1;
                        }
                        else if (OnNamedRoof(a, w))
                        {
                            // posé sur un toit nommé, au-dessus de la hauteur d'étage : part avec ce toit
                            _curBuilding = -1;
                            AddRoofCut(a, w, allRoof: true);
                        }
                        else if (byName.TryGetValue(p.Name, out LevelObject? sym) && sym.ClassPath.EndsWith("_symbol", StringComparison.OrdinalIgnoreCase))
                            AddStatic(a, w, false, 2);   // repère d'action : dessiné comme de jour, même la nuit
                        else
                            AddStatic(a, w, false, 1, byName.TryGetValue(p.Name, out LevelObject? po) ? ObjectLightmap(mission, part.Mesh, po.Id) : null);
                    }
                }
            }
            catch (Exception e) { Console.WriteLine($"{grp.Key} : {e.Message}"); }
        }
        // modèles des objets explosifs (Mriya : le parking) : préparés ici plutôt qu'à la première image de la partie
        PreloadExplosives(0.90f, 0.92f);
        Status("Croissance des arbres...", 0.92f);
        LoadTrees();
        Status("Envoi à la carte graphique...", 0.97f);
        FlushStatic();
        FinishLoad(mission);
    }

    /// <summary>
    /// Éclairage précalculé propre à un objet posé : « FLM_Subway_military_bonbonne_e1_5005397 » (mission, pièce du modèle,
    /// numéro de l'objet dans le niveau) ; les citernes de Subway en sortent vertes, comme la lumière autour. Null s'il n'y
    /// en a pas : l'objet reste éclairé comme avant.
    /// </summary>
    private string? ObjectLightmap(string mission, string mesh, uint id)
    {
        string part = mesh.Contains('\\') ? mesh[(mesh.LastIndexOf('\\') + 1)..] : mesh;
        foreach (string prefix in _assets.SceneNames(mission))
        {
            string lm = $"FLM_{prefix}_{part}_{id}";
            if (_assets.MayHaveLightmap(mission, lm) && _assets.HasTexture(mission, lm))
                return lm;
        }
        return null;
    }

    /// <summary>Fin du chargement : cadrage de la caméra, carte vue de dessus, mini-carte.</summary>
    private void FinishLoad(string mission)
    {
        // cadrage
        _sceneMin = new SN.Vector3(float.MaxValue);
        _sceneMax = new SN.Vector3(float.MinValue);
        foreach (HotPoint h in _session.Fire.HotPoints)
        {
            _sceneMin = SN.Vector3.Min(_sceneMin, h.Position);
            _sceneMax = SN.Vector3.Max(_sceneMax, h.Position);
        }
        if (_session.Grid is { } grid)
        {
            _sceneMin = new(0, 0, 0);
            _sceneMax = new(grid.Width * Grid.CellSize, grid.Height * Grid.CellSize, 0);
        }
        _target = (_sceneMin + _sceneMax) / 2;
        _target.Z = 0;
        _dist = MathF.Max(_sceneMax.X - _sceneMin.X, _sceneMax.Y - _sceneMin.Y) * 0.75f;
        _mapCenter = new(_target.X, _target.Y);
        _mapScale = 0;
        // caméra de départ prévue par la carte : repère de la classe « cam_startpos » (Mriya : cam_startpos1 ; Factory :
        // cam_startpos, l'autre, cam_renfort, sert à la cinématique ; London : cat1_cam_0) ; sinon toute la carte
        LevelObject? start = _session.Level.Objects.Where(o => o.Kind == EntityKind.Waypoint && o.ClassName.Equals("cam_startpos", StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => o.Name.Equals("cam_startpos", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
        if (start != null)
            ApplyPose(WaypointPose(start));
        BuildGridTexture();
        LoadMinimap();
        Window.Title = $"Open Fire Department - {mission} ({DiffName})";
    }

    private string DiffName => (_difficulty switch { "EASY" => O("DiffEasy"), "HARD" => O("DiffHard"), _ => O("DiffNormal") }).ToLowerInvariant();   // dans la langue choisie

    // arbres EZ-Tree : quelques variantes par espèce, mises à l'échelle de la hauteur prévue par la carte
    // variantes d'arbres déjà faites (clé : forme # graine) : leurs deux modèles dans _treeDraw (écorce, feuillage),
    // leur hauteur et le bas de leur tronc
    private readonly Dictionary<string, (int bark, int leaves, float h, float y0)> _treeVariants = [];

    private static string TreePreset(string m) => System.Text.RegularExpressions.Regex.IsMatch(m, "conif|pin", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "pine_medium"
        : m.Contains("pleur", StringComparison.OrdinalIgnoreCase) ? "aspen_medium"
        : System.Text.RegularExpressions.Regex.IsMatch(m, "feuillu0[24]", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "oak_medium" : "ash_medium";

    /// <summary>Variante d'arbre (faite avec EZ-Tree la première fois) pour ce modèle SpeedTree et cette graine.</summary>
    private (int bark, int leaves, float h, float y0) TreeVariant(string model, int seed)
    {
        string key = TreePreset(model) + "#" + (seed % 3);
        if (_treeVariants.TryGetValue(key, out (int bark, int leaves, float h, float y0) v))
            return v;
        string dir = Path.Combine(AppDirs.Base, "Assets", "trees");
        EzTree.TreeGenerator.Options o = OpenFD.EzTree.TreeGenerator.Options.FromJson(File.ReadAllText(Path.Combine(dir, TreePreset(model) + ".json")));
        o.Seed = 1000 + seed % 3;
        EzTree.TreeGenerator tr = new OpenFD.EzTree.TreeGenerator(o);
        tr.Generate();
        float ymin = float.MaxValue, ymax = float.MinValue;
        for (int i = 1; i < tr.BranchPos.Count; i += 3)
        {
            ymin = MathF.Min(ymin, tr.BranchPos[i]);
            ymax = MathF.Max(ymax, tr.BranchPos[i]);
        }
        for (int i = 1; i < tr.LeafPos.Count; i += 3)
        {
            ymin = MathF.Min(ymin, tr.LeafPos[i]);
            ymax = MathF.Max(ymax, tr.LeafPos[i]);
        }
        float[] barkUv = tr.BranchUv.Select((x, i) => i % 2 == 0 ? x * o.BarkScale.X : x * o.BarkScale.Y).ToArray();
        SceneAssets.MeshAsset Asset(List<float> pos, List<float> nrm, float[] uv, List<uint> idx, string texKey, bool alpha) => new()
        {
            Mesh = new Mesh { Positions = pos.ToArray(), Normals = nrm.ToArray(), Indices = idx.ToArray(), VertexCount = pos.Count / 3 },
            Groups = [new SceneAssets.Group(0, idx.Count, "", texKey, alpha)],
            Uv0 = uv,
            Uv1 = null,
        };
        SceneAssets.MeshAsset bark = Asset(tr.BranchPos, tr.BranchNrm, barkUv, tr.BranchIdx, "ez:bark_" + o.BarkType, false);
        SceneAssets.MeshAsset leaves = Asset(tr.LeafPos, tr.LeafNrm, tr.LeafUv.ToArray(), tr.LeafIdx, "ez:leaves_" + o.LeafType, true);
        TreeTex("bark_" + o.BarkType);
        TreeTex("leaves_" + o.LeafType);
        _treeDraw.Add((Upload(bark), []));
        _treeDraw.Add((Upload(leaves), []));
        return _treeVariants[key] = (_treeDraw.Count - 2, _treeDraw.Count - 1, ymax - ymin, ymin);
    }

    /// <summary>Matrice d'un arbre : EZ-Tree pousse vers +Y (le jeu a Z vers le haut), mis à la hauteur de sa classe.</summary>
    private static SN.Matrix4x4 TreeWorld((int bark, int leaves, float h, float y0) v, float height, SN.Matrix4x4 place) =>
        SN.Matrix4x4.CreateTranslation(0, -v.y0, 0) * SN.Matrix4x4.CreateScale(height / v.h) * SN.Matrix4x4.CreateRotationX(MathF.PI / 2) * place;

    private void LoadTrees()
    {
        foreach (SceneAssets.TreeInfo t in _assets.Trees(_session.Level))
        {
            (int bark, int leaves, float h, float y0) v = TreeVariant(t.Model, t.Seed);
            SN.Matrix4x4 w = TreeWorld(v, t.Height, Lift(t.World));
            // sphère autour de l'arbre (du pied à la cime, et la largeur du houppier) : pour ne pas dessiner ceux hors de la vue
            SN.Vector3 foot = SN.Vector3.Transform(SN.Vector3.Zero, Lift(t.World));
            BoundingSphere bounds = new BoundingSphere(new Vector3(foot.X, foot.Y, foot.Z + t.Height / 2), t.Height * 0.75f);
            _treeDraw[v.bark].at.Add((w.X(), bounds));
            _treeDraw[v.leaves].at.Add((w.X(), bounds));
        }
    }

    private void TreeTex(string name)
    {
        if (_texCache.ContainsKey("ez:" + name))
            return;
        string p = Path.Combine(AppDirs.Base, "Assets", "trees", name + ".tga");
        _texCache["ez:" + name] = File.Exists(p) && Tex.DecodeTga(File.ReadAllBytes(p)) is { } img ? Tex.FromRgba(GraphicsDevice, img.w, img.h, img.rgba) : null;
    }

    private void BuildGridTexture()
    {
        _gridTex?.Dispose();
        _gridTex = null;
        Grid? g = _session.Grid;
        if (g == null)
            return;
        float gmin = g.GroundHeight.DefaultIfEmpty(0).Min(), gmax = g.GroundHeight.DefaultIfEmpty(1).Max();
        Color[] px = new Color[g.Width * g.Height];
        for (int cy = 0; cy < g.Height; cy++)
            for (int cx = 0; cx < g.Width; cx++)
            {
                int i = g.Index(cx, cy), o = (g.Height - 1 - cy) * g.Width + cx;   // nord en haut
                bool wall = i < g.ZoneA.Length && g.ZoneA[i] == 0;
                if (!wall && _session.Units.IsBlocked(i))
                {
                    px[o] = new Color(70, 52, 40);
                    continue;
                }   // objets qui bloquent le passage
                float h = i < g.GroundHeight.Length && gmax > gmin ? (g.GroundHeight[i] - gmin) / (gmax - gmin) : 0;
                byte v = (byte)(22 + h * 30);
                px[o] = wall ? new Color(74, 74, 85) : new Color(v, v, (byte)(v + 3));
            }
        _gridTex = Tex.FromColors(GraphicsDevice, g.Width, g.Height, px, false);
        _gridW = g.Width * Grid.CellSize;
        _gridH = g.Height * Grid.CellSize;
    }

    // ------------------------------------------------------------------ simulation
    private void Simulate(float dt)
    {
        if (_netGame && _net != null)
        {
            SimulateNet(dt);
            return;
        }
        if (_paused)
        {
            _owed = 0;
            return;
        }
        _owed += dt * _speed / Session.Dt;
        int n = (int)Math.Min(_owed, 400);
        _owed -= n;
        int before = _session.Fire.ExtinguishLog.Count;
        for (int i = 0; i < n; i++)
        {
            if (!ReplayBeforeStep())
                break;   // replay fini
            if (i == n - 1)
                SnapshotPoses();
            _session.Step();
        }
        foreach (string l in _session.Fire.ExtinguishLog.Skip(before))
            Log("Éteint : " + l.Trim());
        PullLogs();
    }

    /// <summary>Recopie dans le journal de débogage (touche D) les nouvelles lignes des unités et les erreurs de script.</summary>
    private void PullLogs()
    {
        List<string> ul = _session!.Units.Log;
        for (; _unitLogSeen < ul.Count; _unitLogSeen++)
            Log(ul[_unitLogSeen].Trim());
        if (_session.Scripts is { } sc)
            for (; _scriptLogSeen < sc.Log.Count; _scriptLogSeen++)
            {
                Log("Script : " + sc.Log[_scriptLogSeen].Trim(), true);
                Console.WriteLine("Erreur de script : " + sc.Log[_scriptLogSeen]);
            }
    }

    private void Log(string s, bool error = false)
    {
        CrashLog.Note((error ? "! " : "") + s);   // aussi dans OpenFD.log
        _log.Add((s, error));
        if (_log.Count > 6)
            _log.RemoveAt(0);
    }

    // ------------------------------------------------------------------ soleil et ombres
    private SN.Vector3 _sunDir = SN.Vector3.Normalize(new SN.Vector3(0.4f, 0.3f, -0.85f));   // sens de la lumière (vers le sol)
    private float _shadowOpacity = 0.5f;
    private float _lmScale = 2f;    // multiplicateur de l'éclairage précalculé (2 le jour, 1,1 pour la nuit de Fireworks)
    private SN.Vector3 _tint = SN.Vector3.One;   // teinte d'ensemble : blanc le jour, plus sombre et bleutée la nuit
    private SN.Vector3 _sceneTint = SN.Vector3.One;   // teinte du décor (shader de la scène) : _tint, sauf si l'éclairage précalculé fait déjà la nuit
    private SN.Vector3 _sunColor = SN.Vector3.One;
    private bool _shadowPass, _shadowsOn = true;
    private RenderTarget2D? _shadowMap;
    /// <summary>
    /// Ombres des objets et des unités, à part de celles du décor (_shadowMap : bâtiments, sol, arbres) : le sol prend les
    /// deux ; les objets et les unités ne lisent que celle du décor (assombris dans l'ombre d'un bâtiment, pas dans la leur).
    /// </summary>
    private RenderTarget2D? _shadowMapObj;
    private bool _shadowObjReady;
    private Matrix _lightVp = Matrix.Identity;
    private DepthEffect _depth = null!;
    private const int ShadowSize = 2048;

    /// <summary>
    /// Soleil de la mission : objet lumière de la carte (classe base_sun, [LIGHT] LightType=SUN). Sa direction est
    /// l'axe Z de son orientation (London : vers le nord-ouest et vers le bas). [SHADOWS] Shadow_Opacity : force de l'ombre.
    /// </summary>
    private void LoadSun()
    {
        _lmScale = 2f;
        _sunColor = SN.Vector3.One;
        _shadowOpacity = 0.5f;
        _tint = SN.Vector3.One;
        _sunDir = SN.Vector3.Normalize(new SN.Vector3(0.4f, 0.3f, -0.85f));
        foreach (LevelObject o in _session.Level.Objects.Where(o => o.Kind == EntityKind.Light && o.HasTransform))
        {
            ClassFile? c = null;
            try { c = ClassFile.Load(_files, "Design\\" + o.ClassPath["design\\".Length..] + ".class"); } catch { }
            if (c?.Get("LIGHT", "LightType")?.Trim('"', ' ').Equals("SUN", StringComparison.OrdinalIgnoreCase) != true)
                continue;
            SN.Matrix4x4 m = o.Matrix;
            SN.Vector3 d = new SN.Vector3(m.M31, m.M32, m.M33);
            if (d.LengthSquared() < 1e-6f)
                continue;
            _sunDir = SN.Vector3.Normalize(d);
            if (_sunDir.Z > 0)
                _sunDir = -_sunDir;   // toujours vers le sol
            _shadowOpacity = Math.Clamp(c.GetFloat("SHADOWS", "Shadow_Opacity", 0.5f), 0, 1);
            if (!c.GetBool("SHADOWS", "Cast_shadows", true))
                _shadowOpacity = 0;
            ReadSunComponent(o);
            break;
        }
        // un peu plus marquée que la valeur du jeu (demande du joueur : 0,5 paraissait trop clair)
        _shadowOpacity = MathF.Min(0.85f, _shadowOpacity * 1.4f);
        // nuit : le soleil de la mission a un éclairage précalculé faible (Fireworks : 1,1 au lieu de 2). Le jeu d'origine garde
        // pourtant le facteur 2 dans ses shaders (ses textures d'éclairage sont déjà sombres) ; ici on assombrit tout un peu,
        // avec une pointe de bleu, en restant assez clair pour bien voir.
        // Autre forme de nuit (FD2, Subway) : un soleil dont la lumière diffuse est noire (il ne fait que l'ambiance).
        float sunMax = MathF.Max(_sunColor.X, MathF.Max(_sunColor.Y, _sunColor.Z));
        // nuit dans l'éclairage précalculé du sol (Subway, Fireworks, Factory…) : sa texture « FLM_<mission>_GROUND » est
        // sombre (moyenne sous 95 sur 255 ; le jour, London : 111, Street : 155). Le sol l'utilise alors (flaques des
        // lampadaires) ; le décor n'est pas teinté en plus (il serait deux fois trop sombre). Les unités et les véhicules
        // gardent leur teinte d'avant (de nuit seulement pour les deux cas ci-dessus).
        float ground = GroundLightLevel(_mission);
        bool bakedNight = ground >= 0 && ground < 95;
        bool night = _lmScale < 1.5f || sunMax < 0.1f;
        _tint = night ? new SN.Vector3(0.6f, 0.63f, 0.74f) : SN.Vector3.One;
        _sceneTint = bakedNight ? SN.Vector3.One : _tint;
        _assets.GroundLightmaps = bakedNight;
        _lmScale = 2f;
        DecideNight(night || bakedNight);
        Console.WriteLine($"Soleil : direction {_sunDir}, teinte {_tint}, ombres {_shadowOpacity:0.##}{(ground >= 0 ? $", éclairage du sol {ground:0}" : "")}{(bakedNight ? " (nuit précalculée)" : "")}");
        foreach (BasicEffect e in new[] { _lit, _plain })
        {
            e.DirectionalLight0.Direction = _sunDir.X();
            e.DirectionalLight1.Direction = -_sunDir.X();
        }
    }

    /// <summary>
    /// Luminosité moyenne (0 à 255) de l'éclairage précalculé du sol de la mission (« FLM_London_GROUND »,
    /// « FLM_level_institute_GROUND »), ou -1 s'il n'y en a pas.
    /// </summary>
    private float GroundLightLevel(string mission)
    {
        foreach (string name in new[] { $"FLM_{mission}_GROUND", $"FLM_level_{mission}_GROUND" })
        {
            byte[]? b = _assets.Texture(mission, name);
            if (b == null)
                continue;
            (int w, int h, Color[] px)? img = null;
            try { img = Tex.DecodeColors(b); } catch { }
            if (img is not { } im || im.px.Length == 0)
                continue;
            double sum = 0;
            for (int i = 0; i < im.px.Length; i++)
                sum += im.px[i].R + im.px[i].G + im.px[i].B;
            return (float)(sum / (3.0 * im.px.Length));
        }
        return -1;
    }

    /// <summary>
    /// Réglages propres à chaque soleil, enregistrés dans la carte (composant « FD2_LIGHT » de l'objet) :
    ///  • lumière en temps réel : ambiante, diffuse (BGRA), multiplicateur ;
    ///  • éclairage précalculé : ambiante, diffuse, multiplicateur (London 2, Fireworks 1,1 : c'est ce qui fait la nuit) ;
    ///  • ombres : projetées (0/1), opacité (London 0,5, Fireworks 0,28)…
    /// </summary>
    private void ReadSunComponent(LevelObject o)
    {
        _lmScale = 2f;
        _sunColor = SN.Vector3.One;
        byte[] tag = System.Text.Encoding.ASCII.GetBytes("FD2_LIGHT\0");
        foreach (Component comp in o.Components)
        {
            byte[] b = o.ComponentBytes(comp).ToArray();
            int at = b.AsSpan().IndexOf(tag);
            if (at < 0 || b.Length < at + tag.Length + 39)
                continue;
            int p = at + tag.Length;
            float F(int off) => BitConverter.ToSingle(b, p + off);
            _sunColor = new SN.Vector3(b[p + 6], b[p + 5], b[p + 4]) / 255f;
            float lm = F(30);
            if (lm > 0.2f && lm < 8)
                _lmScale = lm;
            if (b[p + 34] == 0)
                _shadowOpacity = 0;
            else
            {
                float op = F(35);
                if (op >= 0 && op <= 1)
                    _shadowOpacity = op;
            }
            return;
        }
    }

    // carte d'ombres : profondeur, vue du soleil, de ce qui n'a pas d'ombre précalculée (personnes, véhicules, objets, arbres)
    // et des bâtiments (l'éclairage précalculé du sol ne contient pas toujours leur ombre : banque de London)
    private void RenderShadowMap()
    {
        if (!_shadowsOn || _shadowOpacity <= 0)
            return;
        GraphicsDevice gd = GraphicsDevice;
        if (_shadowMap == null || _shadowMapObj == null)
        {
            try
            {
                _shadowMap ??= new RenderTarget2D(gd, ShadowSize, ShadowSize, false, SurfaceFormat.Single, DepthFormat.Depth24);
                _shadowMapObj ??= new RenderTarget2D(gd, ShadowSize, ShadowSize, false, SurfaceFormat.Single, DepthFormat.Depth24);
            }
            catch
            {
                _shadowsOn = false;
                return;
            }
        }
        _shadowObjReady = false;
        SN.Vector3 center = new SN.Vector3(_target.X, _target.Y, GroundAt(_target.X, _target.Y));
        float size = Math.Clamp(_dist * 2.2f, 3000, 40000);
        SN.Vector3 up = MathF.Abs(_sunDir.Z) > 0.99f ? SN.Vector3.UnitY : SN.Vector3.UnitZ;
        SN.Matrix4x4 view = SN.Matrix4x4.CreateLookAt(center - _sunDir * 30000, center, up);
        SN.Matrix4x4 proj = SN.Matrix4x4.CreateOrthographic(size, size, 1, 60000);
        _lightVp = (view * proj).X();
        gd.SetRenderTarget(_shadowMap);
        gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.White, 1, 0);
        gd.DepthStencilState = DepthStencilState.Default;
        gd.BlendState = BlendState.Opaque;
        gd.RasterizerState = RasterizerState.CullNone;
        gd.SamplerStates[0] = SamplerState.LinearWrap;
        _shadowPass = true;
        try
        {
            foreach ((VertexBuffer vb, IndexBuffer ib, int count, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld) d in _sceneDraw)
            {
                if (!d.caster || d.roof && !RoofShown(d.bld))
                    continue;
                _depth.Set(Matrix.Identity * _lightVp, d.alpha ? d.tex : null);
                gd.SetVertexBuffer(d.vb);
                gd.Indices = d.ib;
                foreach (EffectPass pass in _depth.Fx.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, d.count / 3);
                }
            }
            // arbres : leur ombre n'est pas dans l'éclairage précalculé du sol ; le jeu d'origine la calcule en temps réel
            if (_objects)
                DrawTrees(new BoundingFrustum(_lightVp));
            if (EditorMode)
            {
                // éditeur : une seule carte (les objets n'y lisent pas d'ombre)
                foreach ((MeshGpu? mesh, bool roof, int layer) in _draw)
                    if ((layer == 0 || _objects) && !(roof && !_roofs))
                        DrawMesh(mesh, Matrix.Identity);
                EditorShadows();
                return;
            }
            // objets du décor (voitures garées, tonneaux, lampadaires…) et unités : sur la seconde carte (voir _shadowMapObj)
            gd.SetRenderTarget(_shadowMapObj);
            gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.White, 1, 0);
            _shadowObjReady = true;
            foreach ((MeshGpu? mesh, bool roof, int layer) in _draw)
                if ((layer == 0 || _objects) && !(roof && !_roofs))
                    DrawMesh(mesh, Matrix.Identity);
            RenderExplosives();   // voitures garées, tonneaux… (objets qui peuvent exploser)
            RenderUnits();
            RenderDroppedNozzles();
        }
        finally
        {
            _shadowPass = false;
            gd.SetRenderTarget(null);
        }
    }

    // ------------------------------------------------------------------ rendu 3D
    private static readonly SN.Vector3 Sky = new(0f, 0f, 0f);   // hors de la carte : noir, comme dans le jeu

    private static readonly RasterizerState SceneCull = Environment.GetEnvironmentVariable("FD3_CULL") == "1" ? RasterizerState.CullCounterClockwise : RasterizerState.CullClockwise;

    private void Render3D(float time)
    {
        float brightSaved = _bright;
        PerfSecStart();
        RenderNightMap(_nightFrameDt);   // nuit : carte des lumières de cette image, avant la scène
        _bright *= 1 + 0.6f * _flash;   // éclair d'une explosion
        try { Render3DCore(time); } finally { _bright = brightSaved; }
    }

    private void Render3DCore(float time)
    {
        GraphicsDevice gd = GraphicsDevice;
        gd.Clear(new Color(Sky.X, Sky.Y, Sky.Z));
        gd.DepthStencilState = DepthStencilState.Default;
        gd.BlendState = BlendState.Opaque;
        gd.RasterizerState = RasterizerState.CullNone;
        gd.SamplerStates[0] = SamplerState.AnisotropicWrap;
        gd.SamplerStates[1] = SamplerState.AnisotropicWrap;
        gd.SamplerStates[2] = SamplerState.LinearWrap;
        gd.SamplerStates[3] = SamplerState.PointClamp;
        SN.Vector3 shake = ShakeOffset();
        if (_fps != null)
        {
            // vue FPS : caméra calculée par FpsCamera (dans la tête, ou en retrait pour un véhicule), recalculée ici
            // d'après la position dessinée de l'unité, après les pas de simulation de cette image
            FpsCamera(0);
            _eye = _fpsEye + shake;
            _view = SN.Matrix4x4.CreateLookAt(_eye, _fpsLook + shake, SN.Vector3.UnitZ);
            _proj = SN.Matrix4x4.CreatePerspectiveFieldOfView((FpsFirst ? FpsFov : 55f) * MathF.PI / 180, (float)_fbW / _fbH, 10f, 80000f);
            FpsTestMeasure();
        }
        else
        {
            _eye = _target + _dist * new SN.Vector3(MathF.Cos(_pitch) * MathF.Cos(_yaw), MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch));
            _eye += shake;
            _view = SN.Matrix4x4.CreateLookAt(_eye, _target + shake, SN.Vector3.UnitZ);
            _proj = SN.Matrix4x4.CreatePerspectiveFieldOfView(50f * MathF.PI / 180, (float)_fbW / _fbH, 20f, 80000f);
        }
        _viewProj = _view * _proj;
        Matrix view = _view.X();
        Matrix proj = _proj.X();
        foreach (IEffectMatrices e in new IEffectMatrices[] { _lit, _plain, _dual, _alphaFx, _part, _ghost, _burnt })
        {
            e.View = view;
            e.Projection = proj;
            e.World = Matrix.Identity;
        }
        // luminosité réglable (touches + et −) : multiplie l'éclairage du décor, des objets et des personnages
        foreach (BasicEffect e in new[] { _lit, _plain })
        {
            e.AmbientLightColor = (0.62f * _bright * _tint).X();
            e.DirectionalLight0.DiffuseColor = (0.55f * _bright * _tint * _sunColor).X();
            e.DirectionalLight1.DiffuseColor = (0.55f * _bright * _tint).X();
        }
        _dual.DiffuseColor = (_bright * _sceneTint).X();   // à deux textures : l'éclairage précalculé porte déjà la nuit
        _alphaFx.DiffuseColor = (0.95f * _bright * _tint).X();
        _nmFx.SetFrame(_viewProj.X(), _eye.X(), 30000, 90000, Sky.X(), (0.62f * _bright * _tint).X(), (0.55f * _bright * _tint * _sunColor).X(), (0.55f * _bright * _tint).X(), _sunDir.X());
        foreach (IEffectFog f in new IEffectFog[] { _lit, _plain, _dual, _alphaFx })
        {
            f.FogColor = Sky.X();
            f.FogStart = 30000;
            f.FogEnd = 90000;
        }

        // décor : effet « sol / bâtiment » d'après les shaders du jeu
        _scene.SetFrame((_viewProj).X(), _eye.X(), 30000, 90000, Sky.X(), _sceneTint.X());
        ApplyNight();
        _refl.SetFrame(_view.X(), _viewProj.X(), _eye.X());
        bool shadows = _shadowsOn && _shadowOpacity > 0 && _shadowMap != null;
        _scene.SetShadow(shadows ? _shadowMap : null, shadows && _shadowObjReady ? _shadowMapObj : null, _lightVp, _shadowOpacity, 0.0008f, _sunDir.X());
        // objets et unités : assombris dans l'ombre du décor (en jeu ; pas dans l'éditeur)
        _nmFx.SetShadow(shadows && _shadowObjReady ? _shadowMap : null, _lightVp, _shadowOpacity, 0.0008f);
        // cinématique : comme le moteur d'origine, les faces vues de dos ne sont pas dessinées ; une caméra placée
        // dans un bâtiment (London : plan sur les boutiques depuis le cinéma) voit ainsi au travers du mur
        gd.RasterizerState = _cineOn ? SceneCull : RasterizerState.CullNone;
        PerfSec(0);
        foreach ((VertexBuffer vb, IndexBuffer ib, int count, Texture2D? tex, Texture2D? dirt, Texture2D? lm, bool alpha, bool roof, int mode, bool caster, int bld) d in _sceneDraw)
        {
            if (d.roof && !RoofShown(d.bld))
                continue;
            _scene.Set(Matrix.Identity, d.tex, d.dirt, d.lm, d.mode, d.alpha, _bright, _lmScale, SceneCube(d.tex), _refl.Empty, d.tex != null ? _texNormal.GetValueOrDefault(d.tex) : null);
            gd.SetVertexBuffer(d.vb);
            gd.Indices = d.ib;
            foreach (EffectPass pass in _scene.Fx.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.SamplerStates[6] = gd.SamplerStates[0];   // carte de normales : répétée comme la couleur
                gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, d.count / 3);
            }
        }
        gd.RasterizerState = RasterizerState.CullNone;
        PerfSec(1);
        RenderWater(_viewProj.X());  // rivière, mer : texture qui défile (OpenFDGame.Water.cs)
        bool lids = true;
        EditorLids(ref lids);
        if (lids)
            RenderLids(_viewProj.X());   // couvercles noirs des pièces pas encore atteintes
        PerfSec(2);
        gd.SamplerStates[1] = SamplerState.AnisotropicWrap;
        gd.SamplerStates[2] = SamplerState.LinearWrap;
        foreach ((MeshGpu? mesh, bool roof, int layer) in _draw)
        {
            if (roof && !_roofs)
                continue;
            if (layer > 0 && !_objects)
                continue;
            _nightBright = layer == 2;
            DrawMesh(mesh, Matrix.Identity);
            _nightBright = false;
        }
        PerfSec(3);
        if (_objects)
            DrawTrees(new BoundingFrustum(_viewProj));
        PerfSec(4);
        if (EditorMode)
        {
            EditorRender3D(time);
            return;
        }
        RenderUnits();
        PerfSec(5);
        RenderDroppedNozzles();   // lance au bout d'un tuyau posé à terre (option des tuyaux)
        RenderOpenings();
        PerfSec(6);
        RenderExplosives();
        PerfSec(7);
        RenderGhosts();
        PerfSec(8);
        RenderBeacons();                       // gyrophares : lumière ajoutée, après tout ce qui est opaque
        PerfSec(9);
        RenderSelectionRings(_viewProj.X());   // après les unités et les véhicules : ce qui passe derrière eux est caché
        RenderHoses(_viewProj.X());            // tuyaux (option Gameplay.EnableHoses) : même raison
        RenderAirSupport(_viewProj.X());       // cible du bombardier d'eau, ombre de l'avion
        PerfSec(10);
        RenderParticles(time);
        PerfSec(12);
    }

    /// <summary>Arbres (_treeDraw) dont la sphère touche la vue : la caméra, ou la zone de la carte d'ombres.</summary>
    private void DrawTrees(BoundingFrustum view)
    {
        for (int m = 0; m < _treeDraw.Count; m++)
        {
            (MeshGpu mesh, List<(Matrix world, BoundingSphere bounds)> at) = _treeDraw[m];
            bool leaves = m % 2 == 1;   // par paires : écorce, puis feuillage (TreeVariant)
            foreach ((Matrix world, BoundingSphere bounds) in at)
                if (view.Intersects(bounds))
                    DrawMesh(mesh, _settings.TreeWind ? world * TreeSway(bounds, leaves) : world);
        }
    }

    // ---- arbres dans une petite brise ----

    /// <summary>Inclinaison moyenne et balancement (part de la hauteur dont la cime se déplace) : quelques centimètres.</summary>
    private const float TreeLean = 0.004f, TreeSwing = 0.007f, TreeSide = 0.0025f, TreeFlutter = 0.0018f;

    /// <summary>
    /// Balancement d'un arbre : il penche autour de son pied, d'autant plus qu'on monte (la cime bouge de quelques
    /// centimètres, le tronc presque pas). Chaque arbre a sa phase (sa position), les rafales passent lentement ; le
    /// feuillage frémit un peu en plus. Dans le sens du vent de la mission (manche à air), sinon une brise fixe. Même
    /// mouvement pour l'image et pour la carte d'ombres (les deux passent par DrawTrees).
    /// </summary>
    private Matrix TreeSway(BoundingSphere b, bool leaves)
    {
        float h = b.Radius / 0.75f;   // sphère de LoadTrees : centre à mi-hauteur, rayon 0,75 × hauteur
        Vector3 foot = new Vector3(b.Center.X, b.Center.Y, b.Center.Z - h / 2);
        bool wind = Host?.HasWind == true;
        SN.Vector3 d3 = wind ? _session.Fire.Settings.WindDirection : new SN.Vector3(0.71f, 0.71f, 0);
        SN.Vector2 dir = new SN.Vector2(d3.X, d3.Y);
        dir = dir.LengthSquared() > 1e-4f ? SN.Vector2.Normalize(dir) : new SN.Vector2(0.71f, 0.71f);
        SN.Vector2 side = new SN.Vector2(-dir.Y, dir.X);
        // vent fort de la mission (ENT_SetWindPower 2 ou 3) : un peu plus de mouvement, sans excès
        float power = wind ? Math.Clamp(0.8f + 0.25f * (_session.Fire.Settings.WindPower - 1f), 0.8f, 1.5f) : 1f;
        float phase = b.Center.X * 0.0013f + b.Center.Y * 0.0021f;
        float t = _visTime;
        float gust = 0.65f + 0.35f * MathF.Sin(t * 0.21f + phase * 0.5f);
        float along = (TreeLean + TreeSwing * MathF.Sin(t * 1.35f + phase)) * gust * power;
        float across = TreeSide * MathF.Sin(t * 0.93f + phase * 1.7f) * gust * power;
        if (leaves)
        {
            along += TreeFlutter * MathF.Sin(t * 4.7f + phase * 3.1f);
            across += TreeFlutter * MathF.Sin(t * 5.9f + phase * 2.3f);
        }
        SN.Vector2 k = dir * along + side * across;
        // cisaillement autour du pied : x += kx · (z - pied), y += ky · (z - pied)
        Matrix shear = Matrix.Identity;
        shear.M31 = k.X;
        shear.M32 = k.Y;
        return Matrix.CreateTranslation(-foot) * shear * Matrix.CreateTranslation(foot);
    }

    private void DrawMesh(MeshGpu mesh, Matrix world)
    {
        GraphicsDevice gd = GraphicsDevice;
        gd.SetVertexBuffer(mesh.Vb);
        gd.Indices = mesh.Ib;
        if (_shadowPass)
        {
            // carte d'ombres : seulement la profondeur vue du soleil (détourage pour les feuillages)
            foreach ((int start, int count, Texture2D? tex, _, bool alpha) in mesh.Groups)
            {
                _depth.Set(world * _lightVp, alpha ? tex : null);
                foreach (EffectPass pass in _depth.Fx.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start, count / 3);
                }
            }
            return;
        }
        if (_ghostPass)
        {
            // silhouette d'un pompier caché par un mur : vert uni, avancé vers la caméra pour ne pas se cacher lui-même
            _ghost.World = world * Matrix.CreateTranslation(_ghostShift);
            foreach ((int start, int count, _, _, _) in mesh.Groups)
                foreach (EffectPass pass in _ghost.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start, count / 3);
                }
            return;
        }
        foreach ((int start, int count, Texture2D? tex, Texture2D? lm, bool alpha) in mesh.Groups)
        {
            Effect fx;
            _nmFx.Bright = _nightBright;
            // repère d'action la nuit : couleurs du jour (l'éclairage de l'effet porte la nuit dans _tint)
            SN.Vector3 dayFix = _nightBright && _night ? new SN.Vector3(1 / _tint.X, 1 / _tint.Y, 1 / _tint.Z) : SN.Vector3.One;
            if (_night && mesh.Dual && lm != null && !_shadowPass)
            {
                // la nuit, l'éclairage précalculé (de jour) d'un objet n'a plus de sens : éclairé comme les autres objets
                _nmFx.Set(world, tex ?? Tex.White, null, alpha ? 0.4f : -1, true, (dayFix).X());
                fx = _nmFx.Fx;
            }
            else if (mesh.Dual && lm != null)
            {
                _dual.Texture = tex ?? Tex.White;
                _dual.Texture2 = lm;
                _dual.World = world;
                fx = _dual;
            }
            else if (mesh.Dual)
                continue;
            else if (alpha && tex != null)
            {
                // détouré (grillage, feuillage) : sans éclairage, comme AlphaTestEffect ; assombri dans l'ombre du décor
                _nmFx.Set(world, tex, null, 0.4f, false, (0.95f * _bright * (_nightBright ? SN.Vector3.One : _tint)).X());
                fx = _nmFx.Fx;
            }
            else
            {
                // objets, véhicules, personnages : éclairage du jeu, ombre du décor, carte de normales (« <texture>_normal »)
                Texture2D? nmap = tex != null ? _texNormal.GetValueOrDefault(tex) : null;
                _nmFx.Set(world, tex ?? Tex.White, nmap, -1, true, ((tex != null ? SN.Vector3.One : new SN.Vector3(0.55f, 0.55f, 0.58f)) * dayFix).X());
                fx = _nmFx.Fx;
            }
            // véhicule détruit : carcasse calcinée, presque noire (comme un objet entièrement consumé) ; effet sans éclairage,
            // la teinte sombre s'applique telle quelle
            if (_charred)
            {
                _burnt.TextureEnabled = tex != null;
                _burnt.Texture = tex;
                _burnt.World = world;
                fx = _burnt;
            }
            foreach (EffectPass pass in fx.CurrentTechnique.Passes)
            {
                pass.Apply();
                if (fx == _nmFx.Fx)
                {
                    gd.SamplerStates[1] = gd.SamplerStates[0];   // carte de normales : répétée comme la couleur
                    gd.SamplerStates[2] = SamplerState.PointClamp;   // carte d'ombres
                }
                gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start, count / 3);
            }
            if (!_charred)
                DrawReflection(world, start, count, tex);
        }
    }

    /// <summary>Reflet ajouté par-dessus le groupe qui vient d'être dessiné (même profondeur, couleurs additionnées).</summary>
    private void DrawReflection(Matrix world, int start, int count, Texture2D? tex)
    {
        if (!_reflections || tex == null || !_texRefl.TryGetValue(tex, out (Texture2D? env, TextureCube? cube) r))
            return;
        GraphicsDevice gd = GraphicsDevice;
        BlendState blend = gd.BlendState;
        DepthStencilState depth = gd.DepthStencilState;
        RasterizerState raster = gd.RasterizerState;
        gd.BlendState = BlendState.Additive;
        gd.DepthStencilState = DepthStencilState.DepthRead;
        gd.RasterizerState = ReflRaster[(int)raster.CullMode];   // même faces cachées que le dessin d'origine
        _refl.Set(world, tex, r.env, r.cube, ReflStrength);
        foreach (EffectPass pass in _refl.Fx.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.SamplerStates[1] = SamplerState.LinearClamp;
            gd.SamplerStates[2] = SamplerState.LinearClamp;
            gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, start, count / 3);
        }
        gd.BlendState = blend;
        gd.DepthStencilState = depth;
        gd.RasterizerState = raster;
        gd.SamplerStates[1] = SamplerState.AnisotropicWrap;
        gd.SamplerStates[2] = SamplerState.LinearWrap;
    }

    private bool _charred;   // DrawMesh : dessin d'une carcasse calcinée
    private bool _testCut, _testGo, _testCall;
    private bool _testSpawned, _testAir;      // essais FD3_ECHELLE, FD3_BULLDO : une seule fois
    private Opening? _testLadder;

    private List<(MeshGpu mesh, SN.Matrix4x4 part)> UnitModel(string model)
    {
        if (_unitModels.TryGetValue(model, out List<(MeshGpu mesh, SN.Matrix4x4 part)>? l))
            return l;
        l = [];
        List<string> names = [];
        try
        {
            Dictionary<string, (string parent, SN.Matrix4x4 m)>? nodes = null;
            try { nodes = _files.TryRead("Gfx\\" + model + ".sg") is { } sg ? Rooms.SceneNodes(sg) : null; } catch { nodes = null; }
            if (nodes == null)
                _assets.ReportMissing("modèle 3D", "Gfx\\" + model + ".sg");
            // les pièces de l'épave (sous le nœud « …_e2 ») ne sont dessinées qu'une fois le véhicule détruit (WreckModel)
            HashSet<string> wreck = _assets.WreckParts(model).Select(n => n.Mesh).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (SceneAssets.Node part in _assets.ModelParts(model).Where(n => !wreck.Contains(n.Mesh)))
            {
                l.Add((Upload(_assets.LoadMesh(_mission, part.Mesh, "gfx")), part.World));
                names.Add(JointName(part.Mesh, nodes).ToUpperInvariant());
            }
        }
        catch (Exception e) { Console.WriteLine($"{model} : {e.Message}"); }
        _unitModels[model] = l;
        _unitPartNames[model] = names;
        return l;
    }

    /// <summary>
    /// Épave d'un véhicule détruit : les pièces du modèle sous son nœud « …_e2 », avec leur texture d'épave
    /// (veh_p_fr_pumper_dead.tga…). Vide : pas d'épave dans le modèle (le véhicule intact est alors dessiné assombri).
    /// </summary>
    private List<(MeshGpu mesh, SN.Matrix4x4 part)> WreckModel(string model)
    {
        if (_wreckModels.TryGetValue(model, out List<(MeshGpu mesh, SN.Matrix4x4 part)>? l))
            return l;
        l = [];
        try
        {
            foreach (SceneAssets.Node part in _assets.WreckParts(model))
                l.Add((Upload(_assets.LoadMesh(_mission, part.Mesh, "gfx")), part.World));
        }
        catch (Exception e) { Console.WriteLine($"{model} (épave) : {e.Message}"); }
        return _wreckModels[model] = l;
    }

    private readonly Dictionary<string, List<(MeshGpu mesh, SN.Matrix4x4 part)>> _wreckModels = new(StringComparer.OrdinalIgnoreCase);

    // noms des pièces des modèles (en majuscules), dans l'ordre de UnitModel : échelle et tourelle, pelle du bulldozer
    private readonly Dictionary<string, List<string>> _unitPartNames = [];

    /// <summary>
    /// Nom qui décide du mouvement d'une pièce : celui de la tourelle ou de l'élément d'échelle qui la porte (la nacelle et
    /// son pompier, accrochés à LADDER3 ; le conducteur et les gyrophares de la tourelle, accrochés à ROTZ1), sinon le sien.
    /// </summary>
    private static string JointName(string mesh, Dictionary<string, (string parent, SN.Matrix4x4 m)>? nodes)
    {
        int cut = mesh.LastIndexOf('\\');
        string dir = mesh[..(cut + 1)];
        string node = mesh[(cut + 1)..];
        if (nodes == null)
            return mesh;
        for (int depth = 0; depth < 32 && nodes.TryGetValue(node, out (string parent, SN.Matrix4x4 m) n); depth++)
        {
            string up = node.ToUpperInvariant();
            if (up.EndsWith("LADDER1") || up.EndsWith("LADDER2") || up.EndsWith("LADDER3") || up.Contains("ROTZ"))
                return dir + node;
            if (string.IsNullOrEmpty(n.parent) || n.parent == node)
                break;
            node = n.parent;
        }
        return mesh;
    }

    /// <summary>
    /// Pièce mobile d'un véhicule, dans le repère du modèle : tourelle (ROTZ) et échelle (LADDER1 à 3, qui coulissent)
    /// du camion échelle ; bras et pelle du bulldozer, levés pendant un coup de pelle.
    /// </summary>
    private static SN.Matrix4x4 VehiclePartPose(Unit u, string name)
    {
        // camion d'attaque : son échelle suit la lance (WaterTower.cs), sauf quand elle est dressée devant une fenêtre
        if (u.IsWaterTower && !u.BoomStowed && u.Ladder is not { Placed: true } && (name.Contains("LADDER") || name.Contains("ROTZ") || name.Contains("CYNO")))
        {
            SN.Matrix4x4 bturn = SN.Matrix4x4.CreateTranslation(-u.LadderPivot) * SN.Matrix4x4.CreateRotationZ(u.BoomYaw) * SN.Matrix4x4.CreateTranslation(u.LadderPivot);
            if (!name.Contains("LADDER"))
                return bturn;
            float bslide = name.EndsWith("LADDER3") ? u.BoomExtend : name.EndsWith("LADDER2") ? u.BoomExtend / 2 : 0;
            return SN.Matrix4x4.CreateTranslation(0, -bslide, 0) * SN.Matrix4x4.CreateTranslation(-u.LadderHinge) * SN.Matrix4x4.CreateRotationX(-u.BoomPitch)
                * SN.Matrix4x4.CreateTranslation(u.LadderHinge) * bturn;
        }
        if (u.Ladder is { } l && (name.Contains("LADDER") || name.Contains("ROTZ") || name.Contains("CYNO")))
        {
            float raise = l.Raise * l.Raise * (3 - 2 * l.Raise);   // départ et arrivée en douceur
            SN.Matrix4x4 turn = SN.Matrix4x4.CreateTranslation(-u.LadderPivot) * SN.Matrix4x4.CreateRotationZ(l.Yaw * raise) * SN.Matrix4x4.CreateTranslation(u.LadderPivot);
            if (!name.Contains("LADDER"))
                return turn;
            float slide = name.EndsWith("LADDER3") ? l.Extend : name.EndsWith("LADDER2") ? l.Extend / 2 : 0;
            // l'échelle repliée pointe vers l'avant (−Y du modèle) ; elle se lève autour de sa charnière
            return SN.Matrix4x4.CreateTranslation(0, -slide, 0) * SN.Matrix4x4.CreateTranslation(-u.LadderHinge) * SN.Matrix4x4.CreateRotationX(-l.Pitch * raise)
                * SN.Matrix4x4.CreateTranslation(u.LadderHinge) * turn;
        }
        if (u.Shove > 0 && (name.Contains("PELTEUZE") || name.Contains("BILDO_BRA") || name.Contains("VERRIN")))
        {
            SN.Vector3 arm = new SN.Vector3(0, -33, 88);
            return SN.Matrix4x4.CreateTranslation(-arm) * SN.Matrix4x4.CreateRotationX(-0.45f * u.Shove) * SN.Matrix4x4.CreateTranslation(arm);
        }
        return SN.Matrix4x4.Identity;
    }

    // portes : fermées telles quelles, ouvertes pivotées d'un quart de tour, cassées retirées ; fenêtres cassées retirées
    private readonly List<(uint id, string model, SN.Matrix4x4 world, Opening obstacle)> _axeMarks = [], _brokenParts = [];
    /// <summary>Icônes d'escalier cachées dans la carte : dessinées quand leur escalier est visible.</summary>
    private readonly List<(uint id, string model, SN.Matrix4x4 world, Teleport stairs)> _stairMarks = [];
    /// <summary>Objets cachés au départ dans la carte et que le script montre ou cache : visibles seulement quand il les montre.</summary>
    private readonly HashSet<uint> _scriptHiddenAtStart = [];
    private readonly List<(uint id, string model, SN.Matrix4x4 world, bool arrow)> _animMarks = [];
    /// <summary>Rouages posés sur un objet utilisable : affichés quand il est utilisable (si le script ne décide pas).</summary>
    private readonly Dictionary<uint, UsableObject> _mechanismMarks = [];

    private void RenderOpenings()
    {
        bool Vis(uint id, bool def) => Host?.Visibility.TryGetValue(id, out bool v) == true ? v : def;
        _nightBright = true;   // repères d'action (hache, escalier, rouages, croix…) : comme de jour, même la nuit
        foreach ((uint id, string? model, SN.Matrix4x4 world, Opening? ob) in _axeMarks)
            if (ob.State != OpeningState.Broken && Vis(id, !_scriptHiddenAtStart.Contains(id)))
                foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(model))
                    DrawMesh(mesh, (part * world).X());
        foreach ((uint id, string? model, SN.Matrix4x4 world, Teleport stairs) in _stairMarks)
            if (stairs.Active && Vis(stairs.Id, !stairs.StartHidden))
                foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(model))
                    DrawMesh(mesh, (part * world).X());
        foreach ((uint id, string? model, SN.Matrix4x4 world, bool arrow) in _animMarks)
        {
            bool shown = !_mechanismMarks.TryGetValue(id, out UsableObject? mechanism) || mechanism.Enabled;
            if (!Vis(id, shown))
                continue;
            // rouages : un tour toutes les 3 s autour de leur axe ; flèche : va et vient d'environ 20 cm
            SN.Vector3 t = world.Translation;
            SN.Matrix4x4 w = world;
            w.Translation = SN.Vector3.Zero;
            // flèche du grappin (si_Koshka_sign_01) : va et vient de 55 unités vers l'arrière et le haut, en 1,2 s
            float bob = 0.5f - 0.5f * MathF.Cos(_visTime * MathF.Tau / 1.2f);
            SN.Matrix4x4 anim = arrow ? SN.Matrix4x4.CreateTranslation(0, -55 * bob, 55 * bob) * w * SN.Matrix4x4.CreateTranslation(t)
                : SN.Matrix4x4.CreateRotationZ(_visTime * 2.1f) * w * SN.Matrix4x4.CreateTranslation(t);
            foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(model))
                DrawMesh(mesh, (part * anim).X());
        }
        // postes de soins du niveau (ambulances factices) : la flèche verte au sol, sous la croix rouge
        foreach (HealPoint hp in _session.Units.HealPoints.Where(h => h.Model.Length > 0 && _session.Units.HealPointActive(h)))
            foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(hp.Model))
                DrawMesh(mesh, (part * hp.World).X());
        _nightBright = false;
        // enrouleurs de tuyau du niveau (faux véhicules qui ravitaillent : Eurotunnel)
        foreach (WaterReel wr in _session.Units.WaterReels.Where(r => r.Model.Length > 0 && _session.Units.WaterReelActive(r)))
            foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(wr.Model))
                DrawMesh(mesh, (part * wr.World).X());
        foreach ((uint id, string? model, SN.Matrix4x4 world, Opening? ob) in _brokenParts)
            if (Vis(id, ob.State == OpeningState.Broken))
                foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(model))
                    DrawMesh(mesh, (part * world).X());
        foreach (Opening o in _session.Units.Openings.Where(o => o.Extricate && o.Model != null && Vis(o.Id, true)))
            DrawExtricable(o);
        foreach (Opening o in _session.Units.Openings.Where(o => !o.Extricate && o.Model != null && o.State != OpeningState.Broken && Vis(o.Id, true) && !_session.Units.WaitsForScript(o) && (o.OpenAnim != null || o.CloseAnim != null)))
            DrawAnimatedOpening(o);
        foreach (Opening o in _session.Units.Openings.Where(o => !o.Extricate && o.Model != null && o.State != OpeningState.Broken && Vis(o.Id, true) && !_session.Units.WaitsForScript(o) && o.OpenAnim == null && o.CloseAnim == null))
            foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(o.Model!))
                DrawMesh(mesh, (part * (o.State == OpeningState.Open && !o.IsWindow ? SN.Matrix4x4.CreateRotationZ(-MathF.PI / 2) : SN.Matrix4x4.Identity) * o.World).X());
    }

    // portail à découper (Fireworks, f_gates_01) : intact, les pièces sous le nœud « _e1 » (le portail fermé d'un seul
    // tenant) ; découpé, les battants sous « _e2 » suivent l'animation du modèle (ils s'ouvrent puis tombent) et restent
    // couchés au sol à la fin
    private readonly Dictionary<string, CharacterRig?> _propRigs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, float> _fallStart = [];
    private void DrawExtricable(Opening o)
    {
        if (!_propRigs.TryGetValue(o.Model!, out CharacterRig? rig))
        {
            try { rig = CharacterRig.Build(_assets, _files, o.Model!); } catch { rig = null; }
            _propRigs[o.Model!] = rig;
        }
        bool broken = o.State == OpeningState.Broken;
        if (rig == null)
        {
            if (!broken)
                foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in UnitModel(o.Model!))
                    DrawMesh(mesh, (part * o.World).X());
            return;
        }
        AnimClip? clip = broken && o.FallAnim != null ? Clip(o.FallAnim) : null;
        float t = 0;
        if (broken && clip != null)
        {
            // départ de la chute à l'heure de l'affichage (fluide) ; partie rechargée bien après : déjà au sol
            if (!_fallStart.TryGetValue(o.Id, out float start))
                _fallStart[o.Id] = start = _visTime - MathF.Max(0, _session.Time - o.BrokenAt);
            t = Math.Clamp(_visTime - start, 0, clip.Duration);
        }
        SN.Matrix4x4[] world = rig.Pose(clip, t);
        string state = broken ? "_e2" : "_e1";
        foreach (CharacterRig.Part part in rig.Parts)
        {
            int root = part.Node;
            while (rig.Parent[root] >= 0)
                root = rig.Parent[root];
            if (!rig.Names[root].EndsWith(state, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!_partMeshes.TryGetValue(part.Mesh, out MeshGpu? mesh))
            {
                try { mesh = Upload(_assets.LoadMesh(_mission, part.Mesh, "gfx")); } catch { mesh = null; }
                _partMeshes[part.Mesh] = mesh;
            }
            if (mesh != null)
                DrawMesh(mesh, (world[part.Node] * o.World).X());
        }
    }

    // portail coulissant (Jail) : seuls les battants bougent, d'après l'animation d'ouverture ou de fermeture du jeu
    private readonly Dictionary<uint, (OpeningState state, float since)> _doorAnim = [];
    private void DrawAnimatedOpening(Opening o)
    {
        if (!_doorAnim.TryGetValue(o.Id, out (OpeningState state, float since) st) || st.state != o.State)
            _doorAnim[o.Id] = st = (o.State, st.state == default && !_doorAnim.ContainsKey(o.Id) ? -1000f : _visTime);
        // une seule des deux animations peut exister (MonteCristo) : l'autre se joue alors à l'envers (fin → début)
        string? want = o.State == OpeningState.Open ? o.OpenAnim : o.CloseAnim;
        bool reverse = want == null;
        AnimClip? clip = Clip(want ?? (o.State == OpeningState.Open ? o.CloseAnim : o.OpenAnim)!);
        float t = clip == null ? 0 : Math.Clamp(_visTime - st.since, 0, clip.Duration);
        if (clip != null && reverse)
            t = clip.Duration - t;
        List<SceneAssets.Node> nodes = _assets.ModelParts(o.Model!);
        List<(MeshGpu mesh, SN.Matrix4x4 part)> meshes = UnitModel(o.Model!);
        static string Leaf(string n) => n[(n.LastIndexOf('\\') + 1)..];
        // aucune pièce animée par ce clip (portes ordinaires) : la porte pivote de 90° comme avant
        if (clip == null || !nodes.Any(n => clip.Tracks.ContainsKey(Leaf(n.Mesh))))
        {
            foreach ((MeshGpu? mesh, SN.Matrix4x4 part) in meshes)
                DrawMesh(mesh, (part * (o.State == OpeningState.Open && !o.IsWindow ? SN.Matrix4x4.CreateRotationZ(-MathF.PI / 2) : SN.Matrix4x4.Identity) * o.World).X());
            return;
        }
        for (int i = 0; i < meshes.Count && i < nodes.Count; i++)
        {
            SN.Matrix4x4 w = meshes[i].part;
            if (clip.Tracks.TryGetValue(Leaf(nodes[i].Mesh), out AnimClip.Track? tr))
            {
                SN.Vector3 pos = tr.Pos.Length > 0 ? TrackPos(tr, t) : w.Translation;
                if (tr.Rot.Length > 0)
                    w = SN.Matrix4x4.CreateFromQuaternion(TrackRot(tr, t));
                w.Translation = pos;
            }
            DrawMesh(meshes[i].mesh, (w * o.World).X());
        }
    }

    private static SN.Quaternion TrackRot(AnimClip.Track tr, float tick)
    {
        (float t, SN.Quaternion v)[] k = tr.Rot;
        if (tick <= k[0].t)
            return k[0].v;
        for (int i = 1; i < k.Length; i++)
            if (tick <= k[i].t)
            {
                float f = (tick - k[i - 1].t) / MathF.Max(1e-3f, k[i].t - k[i - 1].t);
                return SN.Quaternion.Slerp(k[i - 1].v, k[i].v, f);
            }
        return k[^1].v;
    }

    private static SN.Vector3 TrackPos(AnimClip.Track tr, float tick)   // tick : secondes
    {
        (float t, SN.Vector3 v)[] k = tr.Pos;
        if (tick <= k[0].t)
            return k[0].v;
        for (int i = 1; i < k.Length; i++)
            if (tick <= k[i].t)
            {
                float f = (tick - k[i - 1].t) / MathF.Max(1e-3f, k[i].t - k[i - 1].t);
                return SN.Vector3.Lerp(k[i - 1].v, k[i].v, f);
            }
        return k[^1].v;
    }

    // feu (lueur + flammes qui montent) et fumée : des disques adoucis toujours tournés vers la caméra
    private readonly List<VertexPositionColorTexture> _pv = [];
    private void P(SN.Vector3 p, float size, SN.Vector4 c, SN.Vector3 right, SN.Vector3 up)
    {
        SN.Vector3 r = right * (size / 2);
        SN.Vector3 u = up * (size / 2);
        Color col = c.C();
        Vector3 a = (p - r - u).X();
        Vector3 b = (p + r - u).X();
        Vector3 cc = (p + r + u).X();
        Vector3 d = (p - r + u).X();
        _pv.Add(new(a, col, new Vector2(0, 1)));
        _pv.Add(new(b, col, new Vector2(1, 1)));
        _pv.Add(new(cc, col, new Vector2(1, 0)));
        _pv.Add(new(a, col, new Vector2(0, 1)));
        _pv.Add(new(cc, col, new Vector2(1, 0)));
        _pv.Add(new(d, col, new Vector2(0, 0)));
    }

    /// <summary>Durée (secondes) de la pluie du bombardier d'eau sur la zone arrosée, à partir du largage.</summary>
    private const float AirRainSeconds = 2f;

    // largage du bombardier d'eau : pendant AirRainSeconds, une averse (comme les sprinklers, en plus dense) tombe de 8 m
    // sur tout le disque arrosé ([AIRSTRIKE] RADIUS), puis s'arrête
    private void AirDropRain(float time, SN.Vector3 right, SN.Vector3 up)
    {
        UnitManager um = _session.Units;
        if (um.Strike is not { Dropped: true } st)
            return;
        float since = _session.Time - st.Pass;
        if (since < 0 || since > AirRainSeconds)
            return;
        float fade = since < 0.2f ? since / 0.2f : MathF.Min(1, (AirRainSeconds - since) / 0.5f);
        float radius = MathF.Min(um.AirRadius, 2500f);
        int count = Math.Clamp((int)(radius * radius / 9000f), 150, 700);
        for (int q = 0; q < count; q++)
        {
            float ph = Frac(q * 0.618034f), a = q * 2.39996f, r = radius * MathF.Sqrt(Frac(q * 0.7548777f));
            float t = Frac(time * 1.6f + ph);
            SN.Vector2 xy = st.Drop + new SN.Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
            float ground = um.GroundZ(xy);
            SN.Vector3 dp = new SN.Vector3(xy, ground + 800 - 790 * t);
            // une goutte qui tombe vite : un trait vertical (petits points serrés, plus pâles vers le haut)
            for (int k = 0; k < 5; k++)
                P(dp + new SN.Vector3(0, 0, k * 22), 20, new SN.Vector4(0.80f, 0.92f, 1f, 0.55f * fade * (1 - k * 0.17f)), right, up);
            // éclaboussure au sol, en fin de chute
            if (t > 0.85f && (q & 3) == 0)
                P(new SN.Vector3(xy, ground + 20), 110, new SN.Vector4(0.88f, 0.95f, 1f, 0.5f * fade), right, up);
        }
    }

    private void RenderParticles(float time)
    {
        _pv.Clear();
        SN.Vector3 right = new SN.Vector3(_view.M11, _view.M21, _view.M31);
        SN.Vector3 up = new SN.Vector3(_view.M12, _view.M22, _view.M32);
        if (_smokeOn)
            foreach (SmokePoint s in _session.Smoke.Points)
            {
                if (s.Intensity < 0.5f)
                    continue;
                float k = Math.Min(1, s.Intensity / s.Max);
                float hs = s.Class.InfluenceRange * (0.95f + k);
                SN.Vector3 hp = s.Position + new SN.Vector3(0, 0, 250);
                if (s.Room.Length == 0)
                {
                    P(hp, hs, new SN.Vector4(0.36f, 0.36f, 0.38f, (0.32f * k + 0.1f) * NearFade(hp, hs)), right, up);
                    continue;
                }
                // dans une pièce : plus sombre et plus opaque à mesure qu'elle se remplit, et une seconde couche plus basse
                // (la fumée descend du plafond vers le sol quand la pièce s'enfume)
                P(hp, hs, new SN.Vector4(0.3f, 0.3f, 0.32f, (0.5f * k + 0.12f) * NearFade(hp, hs)), right, up);
                if (k > 0.25f)
                {
                    SN.Vector3 low = s.Position + new SN.Vector3(0, 0, 250 - 140 * k);
                    P(low, hs * 0.85f, new SN.Vector4(0.27f, 0.27f, 0.29f, 0.4f * (k - 0.25f) / 0.75f * NearFade(low, hs)), right, up);
                }
            }
        // cercle d'action sous les rouages d'un portail (clic droit dessus : ouvrir / fermer)
        foreach (Opening o in _session.Units.Openings.Where(o => o.Lever != null && o.State != OpeningState.Broken))
        {
            SN.Vector2 lv = o.Lever!.Value;
            P(new SN.Vector3(lv, _session.Units.GroundZ(lv) + 15), 220, new SN.Vector4(1f, 0.85f, 0.2f, 0.45f), right, up);
        }
        int smokeOnly = _pv.Count;   // la nuit, seule la fumée est assombrie (pas les repères qui suivent)
        foreach (Civilian c in _session.Units.Civilians.Where(c => !c.Hidden && c.Carrier == null && (c.State == CivilianState.Unconscious || c.Leader != null)))
            P(c.Position + new SN.Vector3(0, 0, 230), 120, c.State == CivilianState.Unconscious ? new SN.Vector4(1f, 0.2f, 0.2f, 0.9f) : new SN.Vector4(0.3f, 1f, 0.4f, 0.9f), right, up);
        // pompier inconscient (fumée, backdraft) : le même point rouge que pour un civil, en attendant qu'un collègue le ranime
        foreach (Unit u in _session.Units.Active.Where(u => !u.IsVehicle && u.Unconscious && !u.Destroyed && !u.OnBoard))
            P(PoseOf(u, u.Position, u.Heading).p + new SN.Vector3(0, 0, 230), 120, new SN.Vector4(1f, 0.2f, 0.2f, 0.9f), right, up);
        foreach (Unit u in _session.Units.Active.Where(u => u.Target != null && !u.Moving))
        {
            // lance : à la main pour un pompier, à l'avant (sur le toit) pour un véhicule
            SN.Vector3 ja = u.IsWaterTower ? UnitManager.BoomTip(u) + new SN.Vector3(0, 0, 80) : u.IsVehicle ? u.Position + new SN.Vector3(MathF.Cos(u.Heading) * 330, MathF.Sin(u.Heading) * 330, 300) : u.Position + new SN.Vector3(0, 0, 120);
            SN.Vector3 jb = u.Target!.Position + new SN.Vector3(0, 0, 40);
            // jet bien visible : un filet continu (gouttes serrées), qui s'élargit en gerbe, et des éclaboussures au point visé
            float span = SN.Vector3.Distance(ja, jb), arc = MathF.Min(260, 60 + span * 0.12f);
            int nq = Math.Clamp((int)(span / 45), 16, 60);
            for (int q = 0; q < nq; q++)
            {
                float t = Frac(time * 1.4f + (float)q / nq);
                SN.Vector3 p = SN.Vector3.Lerp(ja, jb, t) + new SN.Vector3(0, 0, MathF.Sin(t * MathF.PI) * arc);
                bool big = u.IsVehicle || u.IsCanon;   // canon : le gros jet des camions (sprinkler_pumper)
                float size = (big ? 70 : 45) + (big ? 150 : 90) * t;
                P(p, size, new SN.Vector4(0.82f, 0.93f, 1f, 0.85f * (1 - t * 0.45f)), right, up);
                if ((q & 1) == 0)
                    P(p, size * 0.45f, new SN.Vector4(1f, 1f, 1f, 0.9f * (1 - t * 0.5f)), right, up);   // cœur blanc du jet
            }
            for (int q = 0; q < 6; q++)
            {
                float t = Frac(time * 2.3f + q / 6f), a = q * 1.7f + time;
                SN.Vector3 sp = jb + new SN.Vector3(MathF.Cos(a) * 90 * t, MathF.Sin(a) * 90 * t, 60 * MathF.Sin(t * MathF.PI));
                P(sp, 90 + 160 * t, new SN.Vector4(0.85f, 0.94f, 1f, 0.7f * (1 - t)), right, up);
            }
        }
        // sprinklers du plafond (FIR_HPSetSprinkler) : une pluie fine qui tombe à 3 m au-dessus de chaque foyer arrosé
        foreach (HotPoint h in _session.Fire.HotPoints.Where(h => h.Sprinkler > 0))
        {
            int seed = h.GetHashCode() & 0xFFFF;
            for (int q = 0; q < 12; q++)
            {
                float ph = Frac(q * 0.618f + seed * 0.0137f), t = Frac(time * 1.3f + ph);
                float a = ph * 40f, r = 40 + 110 * Frac(ph * 7.3f);
                SN.Vector3 dp = h.Position + new SN.Vector3(MathF.Cos(a) * r * (0.4f + 0.6f * t), MathF.Sin(a) * r * (0.4f + 0.6f * t), 300 - 290 * t);
                P(dp, 35 + 45 * t, new SN.Vector4(0.82f, 0.93f, 1f, 0.7f * (1 - 0.5f * t)), right, up);
            }
        }
        FpsFreeJet(time, right, up);   // vue FPS : l'eau lancée devant soi
        AirDropRain(time, right, up);
        ExplosionSmoke(right, up);
        if (_smokeOn)
            SmokeColumns(time, right, up);
        Texture2D? flames = FlameTexture(DefaultFlameModel);
        if (flames != null)
            Soot(right, up);
        int smokeCount = _pv.Count;
        ExplosionFire(right, up);
        int hpIndex = 0;
        foreach (List<VertexPositionColorTexture> batch in _fv.Values.Concat(_fvSoot.Values))
            batch.Clear();
        bool particles = _settings.FireParticles && flames != null;   // feu en particules (OpenFDGame.FireParticles.cs)
        float fireDt = FireParticlesDt(time);
        // véhicule à moitié détruit (ou plus) : un petit feu sur la carrosserie, qui grandit avec les dégâts
        if (flames != null)
            foreach (Unit v in _session.Units.Active.Where(v => v.IsVehicle && v.LifeMax > 0 && v.Life > 0 && v.Life <= v.LifeMax * 0.5f))   // détruit : carcasse noire, sans feu
            {
                float dmg = 1 - v.Life / (v.LifeMax * 0.5f);   // 0 à mi-vie, 1 détruit
                SN.Vector3 vp = PoseOf(v, v.Position, v.Heading).p;
                P(vp + new SN.Vector3(0, 0, 260), 300 + 200 * dmg, new SN.Vector4(0.9f, 0.35f, 0.08f, 0.06f), right, up);
                // posé vers le toit, sinon caché dans la carrosserie
                if (particles)
                    FireEmitAt((v, -1), vp + new SN.Vector3(0, 0, 230), (1000f, SN.Vector2.Zero), 0.2f + 0.35f * dmg, 'A', 160, VehicleFireVolume, null, fireDt, SN.Vector3.Zero);
                else
                    FlamesAt(vp + new SN.Vector3(0, 0, 230), (1000f, SN.Vector2.Zero), 7919 + v.Id, 0.2f + 0.35f * dmg, time, right, up, 'A', 160, VehicleFireVolume, null);
                // d'autres feux ailleurs sur la carrosserie : un de plus à 40 %, 30 %, 20 % et 10 % de vie
                float cos = MathF.Cos(v.Heading), sin = MathF.Sin(v.Heading);
                for (int k = 0; k < VehicleExtraFlames.Length; k++)
                {
                    (float at, float fx, float fy) = VehicleExtraFlames[k];
                    if (v.Life > v.LifeMax * at)
                        break;
                    SN.Vector3 off = new SN.Vector3(fx * cos - fy * sin, fx * sin + fy * cos, 210);
                    float grow = Math.Clamp(1 - v.Life / (v.LifeMax * at), 0, 1);
                    if (particles)
                        FireEmitAt((v, k), vp + off, (1000f, SN.Vector2.Zero), 0.18f + 0.25f * grow, 'A', 140, VehicleFireVolume, null, fireDt, SN.Vector3.Zero);
                    else
                        FlamesAt(vp + off, (1000f, SN.Vector2.Zero), 7919 + v.Id * 7 + k + 1, 0.18f + 0.25f * grow, time, right, up, 'A', 140, VehicleFireVolume, null);
                }
            }
        // jets de flammes (FlameJet.cs : la canalisation de propane de la station-service FD1) : une gerbe en ligne droite
        if (flames != null)
            foreach (FlameJet jet in _session.Units.FlameJets.Where(j => j.Zone.Active))
            {
                if (particles)
                    FireJetEmit(jet, fireDt);
                FlameJetFlames(jet, time, right, up, !particles);   // la lueur orange, et sans particules les flammes en images
            }
        foreach (HotPoint h in _session.Fire.HotPoints)
        {
            hpIndex++;
            if (!h.OpenFlames)   // (feu qui couve dans une pièce fermée : pas de flammes avant le backdraft)
                continue;
            float k = Math.Min(1, h.Intensity / h.Class.IntensityMax);
            (float clr0, _) = FireRoom(h);
            bool chem = h.Class.FireType == 'D';   // feu chimique (type D, agent anti-métal) : flammes vertes
            bool foam = h.Class.FireType == 'B';   // feu à la mousse (type B, hydrocarbures) : flammes très rouges
            SN.Vector4 glow = chem ? new SN.Vector4(0.2f, 0.85f, 0.25f, flames != null ? 0.035f : 0.45f)
                : foam ? new SN.Vector4(1f, 0.08f, 0.04f, flames != null ? 0.045f : 0.5f)
                : new SN.Vector4(0.9f, 0.35f, 0.08f, flames != null ? 0.035f : 0.45f);
            P(h.Position + new SN.Vector3(0, 0, 60), MathF.Min(260 + 500 * k, clr0 * 1.6f + 120), glow, right, up);
            if (particles)
            {
                FireEmit(h, k, fireDt);
                continue;
            }
            if (flames != null)
            {
                Flames(h, hpIndex, k, time, right, up);
                continue;
            }
            for (int q = 0; q < 7; q++)
            {
                float ph = Frac(q * 0.618f + hpIndex * 0.137f), t = Frac(time * 0.9f + ph);
                float ox = MathF.Sin(ph * 40) * (40 + 90 * k) * (1 - 0.6f * t), oy = MathF.Cos(ph * 53) * (40 + 90 * k) * (1 - 0.6f * t);
                ox += MathF.Sin(time * 7 + ph * 20) * 12 * t;
                oy += MathF.Cos(time * 6 + ph * 13) * 12 * t;
                SN.Vector4 col = chem
                    ? SN.Vector4.Lerp(new SN.Vector4(0.75f, 1f, 0.5f, 0.9f), new SN.Vector4(0.1f, 0.7f, 0.15f, 0.9f), Math.Clamp((t - 0.1f) / 0.7f, 0, 1))
                    : foam ? SN.Vector4.Lerp(new SN.Vector4(1f, 0.3f, 0.15f, 0.9f), new SN.Vector4(0.8f, 0.02f, 0.02f, 0.9f), Math.Clamp((t - 0.1f) / 0.7f, 0, 1))
                    : SN.Vector4.Lerp(new SN.Vector4(1f, 0.9f, 0.45f, 0.9f), new SN.Vector4(0.95f, 0.25f, 0.05f, 0.9f), Math.Clamp((t - 0.1f) / 0.7f, 0, 1));
                col.W *= 1 - t;
                P(h.Position + new SN.Vector3(ox, oy, 20 + t * (120 + 380 * k)), (90 + 240 * k) * (1 - 0.7f * t), col, right, up);
            }
        }
        if (particles)
            FireParticlesStep(fireDt, time, right, up);
        PerfSec(11);
        if (_pv.Count == 0 && _fv.Values.All(b => b.Count == 0))
            return;
        GraphicsDevice gd = GraphicsDevice;
        gd.DepthStencilState = DepthStencilState.DepthRead;
        gd.SamplerStates[0] = SamplerState.LinearClamp;
        VertexPositionColorTexture[] arr = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pv).ToArray();
        _part.World = Matrix.Identity;
        _part.Texture = Tex.Soft;
        if (smokeCount > 0)
        {
            gd.BlendState = BlendState.NonPremultiplied;
            // la nuit : fumée sombre ; les repères (points rouges des inconscients, cercles des portails) et les jets comme de jour
            int dark = Math.Min(smokeOnly, smokeCount);
            foreach ((int from, int n, float dim) in new[] { (0, dark, _nightDim), (dark, smokeCount - dark, 1f) })
            {
                if (n < 3)
                    continue;
                _part.DiffuseColor = new Vector3(dim);
                foreach (EffectPass pass in _part.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _partStream.Draw(gd, arr, from, n / 3);
                }
            }
            _part.DiffuseColor = Vector3.One;
        }
        if (arr.Length > smokeCount)
        {
            gd.BlendState = BlendState.Additive;                    // feu : couleurs additionnées
            foreach (EffectPass pass in _part.CurrentTechnique.Passes)
            {
                pass.Apply();
                _partStream.Draw(gd, arr, smokeCount, (arr.Length - smokeCount) / 3);
            }
        }
        // flammes : images animées du jeu (Gfx\Effect\Shaders\<modèle>0.dds), d'abord posées (teintées, un peu transparentes),
        // puis leur lumière ajoutée : là où beaucoup de flammes se superposent, le feu devient jaune puis presque blanc
        foreach (KeyValuePair<string, List<VertexPositionColorTexture>> batch in _fv)
        {
            if (batch.Value.Count == 0 || FlameTexture(batch.Key) is not { } ft)
                continue;
            VertexPositionColorTexture[] fa = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch.Value).ToArray();
            _part.Texture = ft;
            gd.BlendState = BlendState.NonPremultiplied;
            // d'abord la suie : une copie sombre de chaque flamme, un peu plus grande, qui dépasse en bords et en pointes sombres
            if (_fvSoot.TryGetValue(batch.Key, out List<VertexPositionColorTexture>? soot) && soot.Count > 0)
            {
                VertexPositionColorTexture[] sa = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(soot).ToArray();
                foreach (EffectPass pass in _part.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _partStream.Draw(gd, sa, 0, sa.Length / 3);
                }
            }
            foreach (EffectPass pass in _part.CurrentTechnique.Passes)
            {
                pass.Apply();
                _partStream.Draw(gd, fa, 0, fa.Length / 3);
            }
            gd.BlendState = BlendState.Additive;
            _part.Alpha = _settings.FireParticles ? FireParticleGlow : FlameGlow;
            foreach (EffectPass pass in _part.CurrentTechnique.Passes)
            {
                pass.Apply();
                _partStream.Draw(gd, fa, 0, fa.Length / 3);
            }
            _part.Alpha = 1f;
        }
        gd.DepthStencilState = DepthStencilState.Default;
        gd.BlendState = BlendState.Opaque;
    }

    // ---- flammes animées ----
    // Comme dans le jeu : chaque classe de foyer dit, dans [DISPLAY_FIRE1] et [DISPLAY_COMMON], combien de flammes poser
    // (densité par m²), leur taille (rayon min, max), leur décalage en hauteur, l'étendue du feu (par rapport à sa portée,
    // au départ et à pleine intensité) et son opacité minimale. Les flammes remplissent toute l'étendue du foyer : celles des
    // foyers voisins se chevauchent et forment un seul tapis de feu. Chaque flamme est une image animée tournée vers la
    // caméra (comme les particules du jeu) : elle ne paraît plus plate quand la vue plonge.
    private readonly Dictionary<string, List<VertexPositionColorTexture>> _fv = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<VertexPositionColorTexture>> _fvSoot = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Sommets des particules, flammes et jets, envoyés à la carte graphique à chaque image (StreamVertices.cs).</summary>
    private readonly StreamVertices<VertexPositionColorTexture> _partStream = new();
    private readonly Dictionary<string, Texture2D?> _flameTex = new(StringComparer.OrdinalIgnoreCase);
    private const int FlameCols = 4, FlameRows = 8;   // 32 images de 128 × 128 dans une texture de 512 × 1024
    private const string DefaultFlameModel = "fire_classic1";
    private const float FlameGlow = 0.1f;            // part de lumière ajoutée par chaque flamme (plus : les feux denses tournent au blanc)
    private const int MaxFlamesPerFire = 30;
    private const float FlameMinOpacity = 0.6f;      // même un feu naissant reste assez opaque (comme dans le jeu)
    private const float SootAlpha = 0.6f;            // opacité de la copie sombre de chaque flamme
    private static readonly SN.Vector3 SootColor = new SN.Vector3(0.09f, 0.05f, 0.03f);
    private const float FlameScale = 3f;             // largeur de l'image d'une flamme / rayon de la flamme (la flamme n'occupe pas toute l'image)
    private static readonly FireLook DefaultFireLook = new FireLook(DefaultFlameModel, 1.5f, 50, 100, -30, true);
    private static readonly FireVolume VehicleFireVolume = new FireVolume(0.6f, 0, 1, 0, "cylinder", 0.4f);

    /// <summary>Images d'un modèle de flammes (Gfx\Effect\Shaders\&lt;modèle&gt;0.dds) ; à défaut celles de fire_classic1.</summary>
    private Texture2D? FlameTexture(string model)
    {
        if (_flameTex.TryGetValue(model, out Texture2D? known))
            return known;
        Texture2D? tex = null;
        if (Environment.GetEnvironmentVariable("FD3_FEU_SIMPLE") == null)
            try
            {
                if (_files.TryRead($"Gfx\\Effect\\Shaders\\{model}0.dds") is { } d)
                    tex = Tex.Dds(GraphicsDevice, d);
            }
            catch { }
        if (tex == null && !model.Equals(DefaultFlameModel, StringComparison.OrdinalIgnoreCase))
            tex = FlameTexture(DefaultFlameModel);
        else
            Console.WriteLine(tex != null ? $"Flammes {model} : images du jeu {tex.Width}×{tex.Height}" : $"Flammes {model} : images du jeu absentes");
        _flameTex[model] = tex;
        return tex;
    }

    private static readonly FireVolume JetVolume = new FireVolume(1, 0, 1, 0, "cylinder", 0.75f);

    /// <summary>
    /// Gerbe d'un jet de flammes : des flammes posées tout le long, petites à la sortie du tuyau et de plus en plus grosses
    /// jusqu'au bout ; elles avancent le long du jet (le propane qui sort), avec une lueur orange.
    /// </summary>
    private void FlameJetFlames(FlameJet jet, float time, SN.Vector3 right, SN.Vector3 up, bool flames)
    {
        float len = SN.Vector3.Distance(jet.Start, jet.End);
        int n = Math.Clamp((int)(len / 55), 2, 60);
        float flow = Frac(time * 1.6f);
        for (int i = 0; i < n; i++)
        {
            float t = (i + flow) / n;
            SN.Vector3 pos = SN.Vector3.Lerp(jet.Start, jet.End, t);
            pos.Z += 12 * MathF.Sin(time * 9 + i * 1.7f) * t;
            float r = Lerp(22, MathF.Max(40, jet.Width / 2), MathF.Sqrt(t));
            FireLook look = new FireLook(DefaultFlameModel, 60, r * 0.7f, r, 0, true);
            if (flames)
                FlamesAt(pos, (1000f, SN.Vector2.Zero), (int)(jet.Id * 131 + i), 0.85f, time, right, up, 'A', r * 0.4f, JetVolume, look);
            if (i % 3 == 0)
                P(pos, 160 + 260 * t, new SN.Vector4(0.95f, 0.45f, 0.1f, 0.05f), right, up);
        }
    }

    private void Flames(HotPoint h, int seed, float k, float time, SN.Vector3 right, SN.Vector3 camUp) =>
        FlamesAt(h.Position, FireRoom(h), seed, k, time, right, camUp, h.Class.FireType, h.Class.LifeDamageRange, h.Class.Volume, h.Class.Fire1);

    /// <summary>
    /// Feux de plus sur un véhicule abîmé (en plus de celui du toit, dès la mi-vie) : part de vie où il s'allume, place
    /// sur la carrosserie (cm, vers l'avant, vers la gauche).
    /// </summary>
    private static readonly (float at, float fx, float fy)[] VehicleExtraFlames =
    [
        (0.4f, 220, 0), (0.3f, -220, 0), (0.2f, 110, 80), (0.1f, -110, -80),
    ];

    /// <summary>Flammes d'un foyer (ou d'un véhicule en feu) posées en <paramref name="pos"/> ; room : place libre autour (murs).</summary>
    private void FlamesAt(SN.Vector3 pos, (float clear, SN.Vector2 away) room0, int seed, float k, float time, SN.Vector3 right, SN.Vector3 camUp,
        char fireType, float reach, FireVolume vol, FireLook? look)
    {
        look ??= DefaultFireLook;
        // arcs électriques : dessinés à part ; éclats (fire_burst*) : leurs images finissent en boule de feu, qui tournerait en boucle
        if (look.Model.StartsWith("electric", StringComparison.OrdinalIgnoreCase) || look.Model.StartsWith("fire_burst", StringComparison.OrdinalIgnoreCase))
            look = look with { Model = DefaultFlameModel };
        SN.Vector3 flat = new SN.Vector3(right.X, right.Y, 0);
        flat = flat.LengthSquared() > 1e-6f ? SN.Vector3.Normalize(flat) : SN.Vector3.UnitX;
        // haut de l'image : le haut de l'écran (la flamme se redresse vers la caméra quand la vue plonge)
        SN.Vector3 upDir = camUp.Z > 0.05f ? SN.Vector3.Normalize(camUp) : SN.Vector3.UnitZ;
        float spread = MathF.Max(30, reach * Lerp(vol.StartXY, vol.SizeXY, k));
        float tall = MathF.Max(0, reach * Lerp(vol.StartZ, vol.SizeZ, k));
        // foyer près d'un mur : les flammes sont poussées vers l'intérieur de la pièce et ne dépassent pas trop le mur
        (float clear, SN.Vector2 away) = room0;
        float shift = MathF.Min(140, MathF.Max(0, 120 - clear));
        SN.Vector3 centre0 = pos + new SN.Vector3(away * shift, 0);
        float room = clear + shift;
        spread = MathF.Min(spread, MathF.Max(20, room - 40));
        bool box = vol.Shape == "box";
        float areaM2 = (box ? 4 * spread * spread : MathF.PI * spread * spread) / 10000f;
        int n = Math.Clamp((int)MathF.Round(look.Density * areaM2 * (0.4f + 0.6f * k)), 2, MaxFlamesPerFire);
        float opacity = Lerp(MathF.Max(vol.MinOpacity, FlameMinOpacity), 1, k);
        if (!_fv.TryGetValue(look.Model, out List<VertexPositionColorTexture>? list))
            _fv[look.Model] = list = [];
        if (!_fvSoot.TryGetValue(look.Model, out List<VertexPositionColorTexture>? sootList))
            _fvSoot[look.Model] = sootList = [];
        for (int q = 0; q < n; q++)
        {
            float r1 = Rnd(seed, q, 1), r2 = Rnd(seed, q, 2), r3 = Rnd(seed, q, 3), r4 = Rnd(seed, q, 4), r5 = Rnd(seed, q, 5);
            SN.Vector2 off;
            if (q == 0)
                off = SN.Vector2.Zero;   // la première au centre
            else if (box)
                off = new SN.Vector2((r1 * 2 - 1) * spread, (r2 * 2 - 1) * spread);
            else
                off = new SN.Vector2(MathF.Cos(r2 * MathF.Tau), MathF.Sin(r2 * MathF.Tau)) * MathF.Sqrt(r1) * spread;
            float rad = Lerp(look.MinRadius, look.MaxRadius, r4) * (0.7f + 0.3f * k);
            rad *= 1 + 0.06f * MathF.Sin(time * (1.5f + r5) + r3 * 9);   // la flamme respire un peu
            rad = MathF.Min(rad, MathF.Max(40, room - off.Length()));
            float w = rad * FlameScale, hgt = rad * FlameScale * 1.15f;
            // animation fondue : l'image suivante apparaît pendant que l'autre s'efface
            float ft = time * (_flameFps + _flameFpsVar * r5) + r3 * 32;
            int f0 = (int)MathF.Floor(ft);
            float blend = ft - f0;
            // faible : rouge et pâle ; fort, et vers le centre du foyer : orange puis jaune
            float hot = Math.Clamp(0.2f + 0.6f * k + 0.35f * (0.4f + 0.6f * k) * (1 - off.Length() / spread) - 0.2f * r5, 0, 1);
            SN.Vector3 tintRgb = FlameTint(fireType, hot);
            // pas enfoncée dans le sol (HeightOffset négatif) : le sol couperait la flamme d'un trait net ; le bas en fondu suffit
            SN.Vector3 bottom = centre0 + new SN.Vector3(off, r1 * tall + MathF.Max(0, look.HeightOffset) + 5);
            SN.Vector3 r = flat * (w / 2);
            SN.Vector3 up = upDir * hgt;
            Vector3 a = (bottom - r).X();
            Vector3 b = (bottom + r).X();
            Vector3 c = (bottom + r + up).X();
            Vector3 d = (bottom - r + up).X();
            // la copie sombre : plus large et plus haute (la fumée noire monte au-dessus des flammes)
            SN.Vector3 sr = r * 1.15f;
            SN.Vector3 su = up * 1.3f;
            Vector3 sa = (bottom - sr).X();
            Vector3 sb = (bottom + sr).X();
            Vector3 sc = (bottom + sr + su).X();
            Vector3 sd = (bottom - sr + su).X();
            bool mirror = r4 > 0.5f;   // une flamme sur deux retournée : moins de répétition
            for (int layer = 0; layer < 2; layer++)
            {
                int frame = ((f0 + layer) % (FlameCols * FlameRows) + FlameCols * FlameRows) % (FlameCols * FlameRows);
                float alpha = (layer == 0 ? 1 - blend : blend) * opacity;
                if (alpha < 0.02f)
                    continue;
                float u0 = (frame % FlameCols) / (float)FlameCols, v0 = (frame / FlameCols) / (float)FlameRows;
                float u1 = u0 + 1f / FlameCols, v1 = v0 + 1f / FlameRows;
                if (mirror)
                    (u0, u1) = (u1, u0);
                Quad(sootList, sa, sb, sc, sd, new Color(SootColor.X, SootColor.Y, SootColor.Z, alpha * SootAlpha), u0, v0, u1, v1);
                Quad(list, a, b, c, d, new Color(tintRgb.X, tintRgb.Y, tintRgb.Z, alpha), u0, v0, u1, v1);
            }
        }
    }

    /// <summary>
    /// Une image de flamme (a, b en bas ; c, d en haut). Le bas s'efface en fondu : pas d'arête droite là où l'image
    /// coupe le sol.
    /// </summary>
    private static void Quad(List<VertexPositionColorTexture> list, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color tint, float u0, float v0, float u1, float v1)
    {
        const float Fade = 0.25f;   // part basse de l'image en fondu
        Vector3 ma = Vector3.Lerp(a, d, Fade);
        Vector3 mb = Vector3.Lerp(b, c, Fade);
        float vm = v1 + (v0 - v1) * Fade;
        Color clear = new Color(tint.R, tint.G, tint.B, (byte)0);
        list.Add(new(a, clear, new Vector2(u0, v1)));
        list.Add(new(b, clear, new Vector2(u1, v1)));
        list.Add(new(mb, tint, new Vector2(u1, vm)));
        list.Add(new(a, clear, new Vector2(u0, v1)));
        list.Add(new(mb, tint, new Vector2(u1, vm)));
        list.Add(new(ma, tint, new Vector2(u0, vm)));
        list.Add(new(ma, tint, new Vector2(u0, vm)));
        list.Add(new(mb, tint, new Vector2(u1, vm)));
        list.Add(new(c, tint, new Vector2(u1, v0)));
        list.Add(new(ma, tint, new Vector2(u0, vm)));
        list.Add(new(c, tint, new Vector2(u1, v0)));
        list.Add(new(d, tint, new Vector2(u0, v0)));
    }

    /// <summary>
    /// Teinte d'une flamme selon le type de feu : chimique (D) vert, carburant (B) rouge vif, sinon rouge, orange, puis
    /// jaune pâle au cœur des feux forts.
    /// </summary>
    private static SN.Vector3 FlameTint(char fireType, float hot)
    {
        (SN.Vector3 cold, SN.Vector3 warm, SN.Vector3 core) = fireType switch
        {
            'D' => (new SN.Vector3(0.15f, 0.7f, 0.2f), new SN.Vector3(0.45f, 1f, 0.35f), new SN.Vector3(0.8f, 1f, 0.65f)),
            'B' => (new SN.Vector3(0.85f, 0.06f, 0.03f), new SN.Vector3(1f, 0.24f, 0.1f), new SN.Vector3(1f, 0.42f, 0.22f)),
            _ => (new SN.Vector3(0.95f, 0.3f, 0.1f), new SN.Vector3(1f, 0.5f, 0.16f), new SN.Vector3(1f, 0.8f, 0.45f)),
        };
        return hot < 0.65f ? SN.Vector3.Lerp(cold, warm, hot / 0.65f) : SN.Vector3.Lerp(warm, core, (hot - 0.65f) / 0.35f);
    }

    // suie : des volutes sombres, basses, entre les flammes des foyers forts (comme dans le jeu)
    private void Soot(SN.Vector3 right, SN.Vector3 up)
    {
        int index = 0;
        foreach (HotPoint h in _session.Fire.HotPoints)
        {
            index++;
            if (!h.OpenFlames)
                continue;
            float k = Math.Min(1, h.Intensity / h.Class.IntensityMax);
            if (k < 0.45f || h.Class.Fire1 == null)
                continue;
            float reach = MathF.Max(60, h.Class.LifeDamageRange * Lerp(h.Class.Volume.StartXY, h.Class.Volume.SizeXY, k));
            SN.Vector2 off = new SN.Vector2(Rnd(index, 0, 7) * 2 - 1, Rnd(index, 0, 8) * 2 - 1) * reach * 0.5f;
            P(h.Position + new SN.Vector3(off, 110 + 60 * k), reach * 1.4f, new SN.Vector4(0.07f, 0.06f, 0.05f, 0.32f * (k - 0.35f)), right, up);
        }
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>Taille des zones (unités) où les foyers voisins sont réunis en une colonne de fumée.</summary>
    private const float SmokeCell = 500f;
    private readonly Dictionary<(int x, int y), (float sum, SN.Vector3 at, float top)> _smokeCells = [];

    /// <summary>
    /// Colonnes de fumée au-dessus des feux (comme dans le jeu : grises, elles montent haut et dérivent avec le vent).
    /// Les foyers voisins sont réunis par zones : plus la zone brûle fort, plus il y a de bouffées, plus elles sont épaisses
    /// et plus elles montent haut. Chaque bouffée part foncée du haut des flammes, s'éclaircit, grossit et s'efface en montant.
    /// </summary>
    private void SmokeColumns(float time, SN.Vector3 right, SN.Vector3 up)
    {
        _smokeCells.Clear();
        foreach (HotPoint h in _session.Fire.HotPoints)
        {
            if (!h.IsBurning)
                continue;
            float k = Math.Min(1, h.Intensity / MathF.Max(1, h.Class.IntensityMax));
            if (k < 0.15f)
                continue;
            (int, int) key = ((int)MathF.Floor(h.Position.X / SmokeCell), (int)MathF.Floor(h.Position.Y / SmokeCell));
            _smokeCells.TryGetValue(key, out (float sum, SN.Vector3 at, float top) c);
            _smokeCells[key] = (c.sum + k, c.at + h.Position * k, MathF.Max(c.top, h.Position.Z));
        }
        SN.Vector3 wind = _session.Fire.Settings.WindDirection;
        if (Environment.GetEnvironmentVariable("FD3_DEBUG_FUMEE") != null && _frame % 120 == 0)
            Console.WriteLine($"fumée : {_smokeCells.Count} zones, {_smokeCells.Count(c => c.Value.sum >= 0.4f)} colonnes, somme max {(_smokeCells.Count > 0 ? _smokeCells.Max(c => c.Value.sum) : 0):0.00} en {(_smokeCells.Count > 0 ? _smokeCells.MaxBy(c => c.Value.sum).Value.at / _smokeCells.MaxBy(c => c.Value.sum).Value.sum : SN.Vector3.Zero)}");
        // beaucoup de colonnes (Paris, Port : tout un quartier en feu) : chacune plus légère, pour que l'on voie encore la scène
        int columns = _smokeCells.Count(c => c.Value.sum >= 0.4f);
        float budget = Math.Clamp(16f / MathF.Max(1, columns), 0.6f, 1f);
        foreach (((int x, int y) key, (float sum, SN.Vector3 at, float top) c) in _smokeCells)
        {
            if (c.sum < 0.4f)
                continue;
            float dense = MathF.Min(1, c.sum / 3);
            SN.Vector3 baseAt = c.at / c.sum;
            int seed = key.x * 7919 + key.y * 104729;
            int n = Math.Clamp((int)MathF.Round(3 + 4 * c.sum), 3, 14);
            float rise = 900 + 1600 * dense, drift = 300 + 500 * dense;
            for (int q = 0; q < n; q++)
            {
                float ph = Rnd(seed, q, 11), life = 6 + 3 * Rnd(seed, q, 12);
                float t = Frac(time / life + ph);
                SN.Vector2 spread = new SN.Vector2(Rnd(seed, q, 13) * 2 - 1, Rnd(seed, q, 14) * 2 - 1) * SmokeCell * 0.35f;
                SN.Vector3 p = new SN.Vector3(baseAt.X + spread.X, baseAt.Y + spread.Y, c.top + 250 + t * rise)
                    + wind * (t * t * drift) + new SN.Vector3(MathF.Sin(time * 0.7f + q) * 40 * t, MathF.Cos(time * 0.6f + q) * 40 * t, 0);
                float size = (250 + 350 * dense) * (0.7f + 1.8f * t);
                float g = 0.3f + 0.18f * t;
                float alpha = (0.3f + 0.25f * dense) * budget * MathF.Min(1, t * 4) * MathF.Pow(1 - t, 0.9f) * NearFade(p, size);
                P(p, size, new SN.Vector4(g, g, g * 1.04f, alpha), right, up);
            }
        }
    }

    /// <summary>
    /// Fumée tout près de la caméra (vue rapprochée, ou caméra dans une colonne) : elle s'efface au lieu de couvrir l'écran.
    /// </summary>
    private float NearFade(SN.Vector3 p, float size) => Math.Clamp((SN.Vector3.Distance(p, _eye) - size * 0.6f) / (size * 1.2f), 0f, 1f);

    /// <summary>Nombre pseudo-aléatoire stable (0 à 1) pour la flamme q du foyer seed.</summary>
    private static float Rnd(int seed, int q, int salt) => Frac(MathF.Sin(seed * 12.9898f + q * 78.233f + salt * 37.719f) * 43758.547f);
    private static float Frac(float x) => x - MathF.Floor(x);

    // place libre autour d'un foyer : distance au mur le plus proche (cases fermées de la grille) et direction qui s'en éloigne
    private readonly Dictionary<uint, (float clear, SN.Vector2 away)> _fireRoom = [];
    private (float clear, SN.Vector2 away) FireRoom(HotPoint h)
    {
        if (_fireRoom.TryGetValue(h.Id, out (float clear, SN.Vector2 away) r))
            return r;
        r = (1000f, SN.Vector2.Zero);
        if (_session.Grid is { } g && Environment.GetEnvironmentVariable("FD3_FEU_SANS_MURS") == null)
        {
            (int cx, int cy) = g.CellOf(h.Position);
            const float Cell = OpenFD.Formats.Grid.CellSize;
            if (g.Inside(cx, cy) && g.ZoneA[g.Index(cx, cy)] != 0)   // foyer posé dans une case ouverte (sinon : toit, hors de la grille…)
            {
                SN.Vector2 hp = new SN.Vector2(h.Position.X, h.Position.Y);
                float best = 1000f;
                SN.Vector2 push = SN.Vector2.Zero;
                for (int oy = -6; oy <= 6; oy++)
                    for (int ox = -6; ox <= 6; ox++)
                    {
                        int x = cx + ox, y = cy + oy;
                        if (!g.Inside(x, y) || g.ZoneA[g.Index(x, y)] != 0)
                            continue;
                        SN.Vector2 c = new SN.Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell);
                        float d = MathF.Max(1, SN.Vector2.Distance(hp, c) - Cell / 2);
                        if (d < best)
                            best = d;
                        push += (hp - c) / MathF.Max(1, SN.Vector2.DistanceSquared(hp, c));
                    }
                r = (best, push.LengthSquared() > 1e-12f ? SN.Vector2.Normalize(push) : SN.Vector2.Zero);
            }
        }
        return _fireRoom[h.Id] = r;
    }

    // ------------------------------------------------------------------ carte vue de dessus
    private SN.Vector2 MapToScreen(float x, float y) => new(_fbW / 2f + (x - _mapCenter.X) * _mapScale, _fbH / 2f - (y - _mapCenter.Y) * _mapScale);
    private SN.Vector2 ScreenToMap(float sx, float sy) => new(_mapCenter.X + (sx - _fbW / 2f) / _mapScale, _mapCenter.Y - (sy - _fbH / 2f) / _mapScale);

    private void RenderMap()
    {
        if (_mapScale <= 0)
            _mapScale = MathF.Min(_fbW / MathF.Max(1, _sceneMax.X - _sceneMin.X), _fbH / MathF.Max(1, _sceneMax.Y - _sceneMin.Y)) * 0.92f;
        GraphicsDevice.Clear(new Color(0.07f, 0.07f, 0.08f));
        float px = _scale;   // traits et repères un peu plus gros sur les écrans à forte densité
        if (_gridTex != null)
        {
            _ui.Begin(SamplerState.PointClamp);
            SN.Vector2 a = MapToScreen(0, _gridH);
            _ui.Image(_gridTex, a.X, a.Y, _gridW * _mapScale, _gridH * _mapScale, SN.Vector4.One);
            _ui.End();
        }
        _ui.Begin();
        if (_roofs)
            foreach (Rooms.Room r in _session.RoomList)
            {
                SN.Vector2 a = MapToScreen(r.Min.X, r.Max.Y);
                _ui.Frame(a.X, a.Y, (r.Max.X - r.Min.X) * _mapScale, (r.Max.Y - r.Min.Y) * _mapScale, new SN.Vector4(0.37f, 0.66f, 0.83f, 0.5f), px);
            }
        if (_smokeOn)
            foreach (SmokePoint s in _session.Smoke.Points)
            {
                if (s.Intensity < 0.5f)
                    continue;
                SN.Vector2 p = MapToScreen(s.Position.X, s.Position.Y);
                _ui.Disc(p.X, p.Y, MathF.Max(3 * px, s.Class.InfluenceRange * 0.5f * _mapScale), new SN.Vector4(0.8f, 0.8f, 0.85f, 0.35f * Math.Min(1, s.Intensity / s.Max)));
            }
        HashSet<HotPoint> sprayed = _session.Sprayers.Select(x => x.target).ToHashSet();
        foreach (HotPoint h in _session.Fire.HotPoints.OrderBy(h => h.Intensity))
        {
            SN.Vector2 p = MapToScreen(h.Position.X, h.Position.Y);
            if (h.IsBurning)
            {
                float k = Math.Min(1, h.Intensity / h.Class.IntensityMax), r = MathF.Max(3 * px, (25 + 55 * k) * _mapScale);
                _ui.Disc(p.X, p.Y, r * 2.2f, new SN.Vector4(1, 0.55f, 0.15f, 0.25f));
                _ui.Disc(p.X, p.Y, r, new SN.Vector4(0.89f + 0.11f * k, 0.25f + 0.57f * k, 0.11f + 0.14f * k, 1));
            }
            else if (_objects)
                _ui.Disc(p.X, p.Y, MathF.Max(2 * px, 25 * _mapScale), h.State == HotPointState.Heating ? new SN.Vector4(0.48f, 0.36f, 1, 1)
                    : h.State == HotPointState.Consumed ? new SN.Vector4(0.16f, 0.16f, 0.18f, 1) : new SN.Vector4(0.23f, 0.23f, 0.27f, 1));
            if (sprayed.Contains(h))
                _ui.Disc(p.X, p.Y, MathF.Max(5 * px, 50 * _mapScale), new SN.Vector4(0.32f, 0.71f, 1, 0.5f));
        }
        foreach (Opening o in _session.Units.Openings.Where(o => o.OnGround || _objects))
        {
            SN.Vector2 p = MapToScreen(o.Center.X, o.Center.Y);
            float r = MathF.Max(2.5f * px, 45 * _mapScale);
            SN.Vector4 col = o.State == OpeningState.Broken ? new SN.Vector4(0.45f, 0.45f, 0.48f, 1) : o.State == OpeningState.Open ? new SN.Vector4(0.4f, 0.85f, 0.4f, 1)
                : o.IsWindow ? new SN.Vector4(0.55f, 0.8f, 1f, 1) : new SN.Vector4(0.95f, 0.6f, 0.2f, 1);
            _ui.Rect(p.X - r, p.Y - r, 2 * r, 2 * r, col);
        }
        foreach (Civilian c in _session.Units.Civilians.Where(c => !c.Hidden && c.State != CivilianState.Rescued))
        {
            SN.Vector2 p = MapToScreen(c.Position.X, c.Position.Y);
            _ui.Disc(p.X, p.Y, MathF.Max(3 * px, 55 * _mapScale), c.State == CivilianState.Unconscious ? new SN.Vector4(1, 0.25f, 0.25f, 1)
                : c.State == CivilianState.Dead ? new SN.Vector4(0.3f, 0.3f, 0.3f, 1) : new SN.Vector4(0.35f, 0.95f, 0.45f, 1));
        }
        foreach (Unit u in _session.Units.Active)
        {
            SN.Vector2 p = MapToScreen(u.Position.X, u.Position.Y);
            float r = MathF.Max((u.IsVehicle ? 5 : 3) * px, (u.IsVehicle ? 200 : 60) * _mapScale);
            if (_sel.Contains(u))
                _ui.Disc(p.X, p.Y, r + 4 * px, new SN.Vector4(1, 1, 1, 0.9f));
            if (u.IsVehicle)
                _ui.Rect(p.X - r, p.Y - r * 0.6f, 2 * r, 1.2f * r, new SN.Vector4(0.85f, 0.15f, 0.15f, 1));
            else
                _ui.Disc(p.X, p.Y, r, new SN.Vector4(0.3f, 0.75f, 1f, 1));
            if (u.Target != null)
            {
                SN.Vector2 q = MapToScreen(u.Target.Position.X, u.Target.Position.Y);
                for (int k = 1; k < 8; k++)
                {
                    SN.Vector2 m = SN.Vector2.Lerp(p, q, k / 8f);
                    _ui.Disc(m.X, m.Y, 1.5f * px, new SN.Vector4(0.5f, 0.8f, 1, 0.8f));
                }
            }
        }
        _ui.End();
    }

    // ------------------------------------------------------------------ interface
    private void RenderHud()
    {
        RenderHudCore();
        RenderPauseButton();   // mode tactile : icône « pause » en haut à droite
        RenderMuteIcon();      // son coupé (touche S) : haut-parleur barré, dessous
        RenderRadial();        // mode tactile : cercle des actions possibles
        RenderPadHud();        // manette : le sélecteur au centre, l'objectif visé
        RenderNetHud();
        RenderReplayBar();
        RenderHelpPanel();     // aide (touche H) : par-dessus tout
    }

    private void RenderHudCore()
    {
        if (_cineOn || _cineBars > 0.01f)
        {
            RenderCinema();
            return;
        }
        _ui.Begin();
        RenderSupplyLinks((float)_session.Time);
        RenderRopes();
        RenderElectricArcs();
        RenderFireHover();
        RenderDebugCircles();
        _ui.End();
        _uiClock += 1f / 60f;
        _ui.Begin();
        RenderFireBars();
        RenderCivilianBars();
        RenderDefenseIcons();
        RenderClickMarks();
        _ui.End();
        RenderHudPanels();
        _ui.Begin();
        RenderSelectionPanel();
        _ui.End();
        RenderPreviewHud();
        RenderFpsCrosshair();
        _ui.Begin();
        RenderObjectives();
        RenderMessages();
        RenderExitIcon();
        _ui.End();
        RenderCinema();   // sous-titres hors cinématique
        _ui.Begin();
        RenderEndScreen();
        _ui.End();
    }

    private void RenderHudPanels()
    {
        _ui.Begin();
        SN.Vector4 panel = new SN.Vector4(0.09f, 0.09f, 0.11f, 0.88f);
        SN.Vector4 txt = new SN.Vector4(0.91f, 0.9f, 0.89f, 1);
        SN.Vector4 muted = new SN.Vector4(0.6f, 0.59f, 0.56f, 1);
        SN.Vector4 accent = new SN.Vector4(1f, 0.48f, 0.18f, 1);
        int t = (int)_session.Time;
        List<(string s, SN.Vector4 c)> lines =
        [
            ($"{_mission} · {DiffName}", accent),
            // vitesse : réglable seulement en débogage (touches 1 à 4), affichée seulement alors
            ($"{t / 60}:{t % 60:00}{(_paused ? "   " + Hud("HudPaused") : _debugAi ? "   " + Hud("HudSpeed", _speed.ToString("0")) : "")}", txt),
            (Hud("HudFires", _session.Fire.HotPoints.Count(h => h.IsBurning), _session.Smoke.Total.ToString("0")), txt),
        ];
        foreach ((Extinguisher? u, HotPoint? target) in _session.Sprayers)
            lines.Add((Hud("HudSpraying", target.Name, u.Reserve.ToString("0")), new SN.Vector4(0.45f, 0.75f, 1, 1)));
        List<Civilian> civs = _session.Units.Civilians.Where(c => !c.Hidden).ToList();
        lines.Add((Hud("HudCivilians", civs.Count(c => c.State == CivilianState.Rescued), civs.Count, civs.Count(c => c.State == CivilianState.Unconscious)), txt));
        lines.Add((Hud("HudUnits", _session.Units.Active.Count, _sel.Count), txt));
        // ordres en cours des unités choisies (option « Afficher les ordres en cours »)
        if (ShowOrdersNow)
            foreach (Unit u in _sel.Take(6))
                lines.Add(($"  {UnitLabel(u)} : {StatusShown(u.Status)}{UnitExtra(u)}", new SN.Vector4(0.45f, 0.75f, 1, 1)));
        if (_debugAi)
        {
            // commandes de débogage (seulement dans ce mode)
            lines.Add(("", txt));
            lines.Add((Hud("DebugTitle"), accent));
            foreach (string dh in DebugHelp)
                lines.Add((Hud(dh), (_debugExtinguish && dh == "DebugF4") || (_debugTeleport && dh == "DebugF5") || (_debugSave && dh == "DebugF6") ? accent : muted));
        }
        if (_shadowMap != null && Environment.GetEnvironmentVariable("FD3_VOIR_OMBRES") != null)
            _ui.Image(_shadowMap, _fbW - 410, 10, 400, 400, SN.Vector4.One);
        if (SelectionRect() is { } sr)
        {
            _ui.Rect(sr.x, sr.y, sr.w, sr.h, new SN.Vector4(0.3f, 0.75f, 1f, 0.15f));
            _ui.Frame(sr.x, sr.y, sr.w, sr.h, new SN.Vector4(0.45f, 0.85f, 1f, 0.9f), MathF.Max(1, _scale));
        }
        // barre de vie des portes et fenêtres entamées : sous les cadres de l'interface
        if (!_map)
            foreach (Opening o in _session.Units.Openings.Where(o => o.State != OpeningState.Broken && o.Life < o.MaxLife))
                if (Project(o.Center + new SN.Vector3(0, 0, 160)) is { } bp && bp.X > 0 && bp.Y > 0 && bp.X < _fbW && bp.Y < _fbH)
                {
                    float bw = 60 * _scale, k = Math.Clamp(o.Life / o.MaxLife, 0, 1);
                    _ui.Rect(bp.X - bw / 2 - 2 * _scale, bp.Y - 2 * _scale, bw + 4 * _scale, 10 * _scale, new SN.Vector4(0, 0, 0, 0.7f));
                    _ui.Rect(bp.X - bw / 2, bp.Y, bw * k, 6 * _scale, new SN.Vector4(1 - k, 0.3f + 0.6f * k, 0.2f, 1));
                }
        float m = 12 * _scale, pad = 14 * _scale;
        float lh = _ui.LineHeight + 4 * _scale, w = lines.Max(l => _ui.Measure(l.s)) + 2 * pad, h = lines.Count * lh + 20 * _scale;
        // option « Afficher la batterie » : sa charge sur la ligne de la mission, calée à droite du cadre
        string? battery = _settings.ShowBattery && Battery.Percent() is { } charge ? Hud("HudBattery", charge) : null;
        if (battery != null)
            w = MathF.Max(w, _ui.Measure(lines[0].s) + _ui.Measure(battery) + 2 * pad + 24 * _scale);
        float px0 = _fbW - w - m;   // en haut à droite (les objectifs sont à gauche)
        if (PauseButtonShown || MuteIconShown)
            px0 -= PauseButtonRect().w + m;   // mode tactile : l'icône « pause » prend le coin ; son coupé : le haut-parleur barré
        _ui.Rect(px0, m, w, h, panel);
        _helpAt = (px0 + w, m + h + 8 * _scale);   // aide (touche H) : juste dessous, à droite (RenderHelpPanel)
        float y = m + 10 * _scale;
        if (battery != null)
            _ui.Text(px0 + w - pad - _ui.Measure(battery), y, battery, Battery.Percent() <= 20 ? new SN.Vector4(1f, 0.35f, 0.3f, 1) : txt);
        foreach ((string? s, SN.Vector4 c) in lines)
        {
            _ui.Text(px0 + pad, y, s, c);
            y += lh;
        }
        if (_log.Count > 0 && _debugAi)   // journal (feux, arrivées, explosions…) : seulement avec les infos de débogage (touche D)
        {
            // journal : en haut, au centre de l'écran
            SN.Vector4 red = new SN.Vector4(1f, 0.35f, 0.3f, 1);
            float lw = MathF.Min(_log.Max(l => _ui.Measure(l.text)) + 2 * pad, _fbW * 0.5f), lhh = _log.Count * lh + 16 * _scale;
            float lx = (_fbW - lw) / 2;
            _ui.Rect(lx, m, lw, lhh, panel);
            float yy = m + 8 * _scale;
            foreach ((string l, bool err) in _log)
            {
                _ui.Text(lx + pad, yy, l, err ? red : muted);
                yy += lh;
            }
        }
        _ui.End();
        if (!_map)
            RenderWindSock(px0, m);
        RenderMinimap();
        RenderObjButton();
        RenderSenseButton();
    }

    private string UnitLabel(Unit u) => u.ClassPath.ToLowerInvariant() switch
    {
        string c when c.Contains("medic") => Hud("UnitMedic"),
        string c when c.Contains("ambulance") => Hud("UnitAmbulance"),
        string c when c.Contains("pumper") => Hud("UnitPumper"),
        string c when c.Contains("aerial") => Hud("UnitAerial"),
        string c when c.Contains("franc") => Hud("UnitChief"),
        string c when c.Contains("fireman") => Hud("UnitFireman"),
        _ => u.Name,
    };

    /// <summary>Fin de la ligne d'une unité choisie : canon relié ou non, agent et réserve, citerne, places à bord.</summary>
    private string UnitExtra(Unit u)
    {
        string s = "";
        if (u.Nozzle != null && !UnitManager.HasHoseWater(u))
            s = " · " + Hud("HudNoHose");   // option des tuyaux : pas de tuyau, pas d'eau (canon compris)
        else if (u.IsCanon)
            s = " · " + Hud(u.FeedTruck != null || u.Hose != null ? "HudLinked" : "HudNoTruck");
        else if (u.Nozzle != null && !UnitManager.HasHoseWater(u))
            s = " · " + Hud("HudNoHose");   // option des tuyaux : pas de tuyau, pas d'eau
        else if (u.Nozzle != null)
            s = $" · {AgentShown(UnitManager.AgentName(u.Nozzle.Agent))} {u.Nozzle.Reserve:0}/{u.Nozzle.ReserveMax:0}";
        else if (u.TankMax > 0)
            s = " · " + Hud("HudTank", AgentShown(UnitManager.AgentName(u.SupplyAgent)), u.TankReserve.ToString("0"), u.TankMax.ToString("0"));
        if (u.Seats > 0)
            s += " · " + Hud("HudAboard", u.Passengers.Count, u.Seats);
        return s;
    }

    // capture d'écran (essais) : image TGA 32 bits
    private void Capture(string path)
    {
        Color[] px = new Color[_fbW * _fbH];
        GraphicsDevice.GetBackBufferData(px);
        using FileStream f = File.Create(path);
        byte[] hdr = new byte[18];
        hdr[2] = 2;
        BitConverter.GetBytes((ushort)_fbW).CopyTo(hdr, 12);
        BitConverter.GetBytes((ushort)_fbH).CopyTo(hdr, 14);
        hdr[16] = 32;
        hdr[17] = 8 | 0x20;
        f.Write(hdr);
        byte[] row = new byte[_fbW * 4];
        for (int y = 0; y < _fbH; y++)
        {
            for (int x = 0; x < _fbW; x++)
            {
                Color c = px[y * _fbW + x];
                row[x * 4] = c.B;
                row[x * 4 + 1] = c.G;
                row[x * 4 + 2] = c.R;
                row[x * 4 + 3] = 255;
            }
            f.Write(row);
        }
        Console.WriteLine("Image enregistrée : " + path);
        if (_session != null)
            foreach (Unit u in _session.Units.Units.Take(12))
            {
                Grid g = _session.Grid!;
                (int cx, int cy) = g.CellOf(u.Position);
                Console.WriteLine($"unité {u.Name} [{u.Status}] feu le plus proche {_session.Fire.HotPoints.Where(h => h.IsBurning).Select(h => SN.Vector2.Distance(new(h.Position.X, h.Position.Y), new(u.Position.X, u.Position.Y))).DefaultIfEmpty(-1).Min():0} portée {u.Nozzle?.RangeMax} {_session.Units.AutoDiag(u)} pos {u.Position} sol {GroundAt(u.Position.X, u.Position.Y)} grille {string.Join(" ", Enumerable.Range(-2, 5).Select(d => g.Inside(cx + d, cy) ? g.GroundHeight[g.Index(cx + d, cy)].ToString("0") + "/" + g.ZoneA[g.Index(cx + d, cy)] : "-"))}");
            }
        if (_session?.Scripts is { } sc)
        {
            Console.WriteLine("Fonctions non simulées : " + string.Join(", ", sc.UnknownCalls.OrderByDescending(k => k.Value).Select(k => $"{k.Key}×{k.Value}")));
            foreach (string l in sc.Log.Distinct().Take(15))
                Console.WriteLine("  script : " + l);
        }
    }
}
