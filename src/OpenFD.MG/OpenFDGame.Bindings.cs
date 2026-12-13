using Microsoft.Xna.Framework.Input;
using OpenFD.Game;
using static OpenFD.MG.InputBinding;

namespace OpenFD.MG;

// Commandes redéfinissables (GameCommand, KeyBindings ; écran « Redéfinir les touches » : OpenFDGame.KeysScreen.cs) :
// à chaque image, ce que donnent le clavier, la souris et la manette pour chaque commande.
//  • clavier : la touche enfoncée, avec exactement ses Ctrl et Alt (Maj en plus est permis : il accélère la caméra) ; si
//    une autre commande a la même touche avec plus de Ctrl / Maj / Alt, et qu'ils sont enfoncés, c'est elle qui l'a.
//    Ctrl, Maj ou Alt seul : au relâchement, s'il n'a servi avec aucune autre touche (Alt + Entrée…) ;
//  • souris : l'appui du bouton (un double clic : le second appui dans les 0,4 s) ; la molette : chaque cran ;
//  • manette : l'appui (un bouton qui a aussi un appui long : au relâchement, avant 1 seconde) ; appui long : tenu
//    1 seconde ; gâchette ou direction d'un stick : poussée à plus de moitié (tenue : de combien elle est poussée).
public sealed partial class OpenFDGame
{
    private KeyBindings _binds = KeyBindings.Defaults();

    private void LoadBindings() => _binds = KeyBindings.Load(_settings.Controls);

    private void SaveBindings()
    {
        _settings.Controls = _binds.Save();
        _settings.Save();
    }

    // ---- clavier ----

    private static Mods ModsOf(KeyboardState k)
    {
        Mods m = Mods.None;
        if (k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl))
            m |= Mods.Ctrl;
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift))
            m |= Mods.Shift;
        if (k.IsKeyDown(Keys.LeftAlt) || k.IsKeyDown(Keys.RightAlt))
            m |= Mods.Alt;
        return m;
    }

    private static bool IsModifierKey(Keys k) => k is Keys.LeftControl or Keys.RightControl or Keys.LeftShift or Keys.RightShift or Keys.LeftAlt or Keys.RightAlt;

    /// <summary>La touche (avec ses Ctrl / Maj / Alt) est tenue, et aucune autre commande plus précise ne la prend.</summary>
    private bool KeyActive(InputBinding b, KeyboardState k)
    {
        if (b.Kind != Source.Key || b.ModifierOnly || !k.IsKeyDown(b.Key))
            return false;
        Mods now = ModsOf(k);
        if ((now & b.Modifiers) != b.Modifiers)
            return false;
        // Ctrl ou Alt en trop : pas cette commande (Maj en trop est permis)
        if ((now & ~b.Modifiers & (Mods.Ctrl | Mods.Alt)) != 0)
            return false;
        foreach ((GameCommand _, InputBinding o) in _binds.KeyBound(_fps != null))
            if (o.Code == b.Code && o.Modifiers != b.Modifiers && (o.Modifiers & b.Modifiers) == b.Modifiers && (now & o.Modifiers) == o.Modifiers)
                return false;
        return true;
    }

    // Ctrl, Maj ou Alt seul : enfoncé sans autre touche depuis son appui
    private readonly bool[] _modAlone = new bool[3];
    private readonly bool[] _modHit = new bool[3];

    private static readonly Mods[] ModOrder = { Mods.Ctrl, Mods.Shift, Mods.Alt };

    /// <summary>Début de chaque image en partie : quels Ctrl, Maj ou Alt viennent d'être relâchés seuls.</summary>
    private void ModifierFrame(KeyboardState k)
    {
        Mods now = ModsOf(k), before = ModsOf(_kPrev);
        bool other = k.GetPressedKeys().Any(key => !IsModifierKey(key) && !PadVirtualKey(key));
        for (int i = 0; i < 3; i++)
        {
            Mods m = ModOrder[i];
            bool down = (now & m) != 0, was = (before & m) != 0;
            _modHit[i] = false;
            if (down && !was)
                _modAlone[i] = (now & ~m) == 0 && !other;
            if (down && (other || (now & ~m) != 0))
                _modAlone[i] = false;
            if (!down && was && _modAlone[i])
                _modHit[i] = true;
            if (!down)
                _modAlone[i] = false;
        }
    }

    private bool KeyHit(GameCommand c, KeyboardState k)
    {
        InputBinding b = _binds.Get(c, 0);
        if (b.IsEmpty)
            return false;
        if (b.ModifierOnly)
            return _modHit[Array.IndexOf(ModOrder, b.Modifiers)];
        return KeyActive(b, k) && !KeyActive(b, _kPrev);
    }

    private float KeyAmount(GameCommand c, KeyboardState k) => KeyActive(_binds.Get(c, 0), k) ? 1 : 0;

    // ---- souris ----

    private readonly double[] _mouseLastPress = Enumerable.Repeat(-10.0, 8).ToArray();

    private static bool MouseDown(MouseState m, MouseButton b) => b switch
    {
        MouseButton.Left => m.LeftButton == ButtonState.Pressed,
        MouseButton.Right => m.RightButton == ButtonState.Pressed,
        MouseButton.Middle => m.MiddleButton == ButtonState.Pressed,
        MouseButton.X1 => m.XButton1 == ButtonState.Pressed,
        MouseButton.X2 => m.XButton2 == ButtonState.Pressed,
        _ => false,
    };

    /// <summary>Bouton de la souris de cette commande (simple clic), ou None : Choisir et Actions gardent leur glisser.</summary>
    private MouseButton MouseOf(GameCommand c) => _binds.Get(c, 1) is { Kind: Source.Mouse, Double: false } b && b.Button is not (MouseButton.WheelUp or MouseButton.WheelDown) ? b.Button : MouseButton.None;

    /// <summary>
    /// Appuis de la souris à cette image : les commandes de la vue (fps : vue FPS) qu'ils donnent (simple ou double clic).
    /// Vue normale : les boutons de « Choisir » et « Actions » (simple clic) n'en font pas partie, ils ont leur propre
    /// traitement (glisser, cadre).
    /// </summary>
    private List<GameCommand> MouseHits(MouseState m, bool fps = false)
    {
        List<GameCommand> hits = new List<GameCommand>();
        MouseButton sel = fps ? MouseButton.None : MouseOf(GameCommand.Select), act = fps ? MouseButton.None : MouseOf(GameCommand.Action);
        for (MouseButton b = MouseButton.Left; b <= MouseButton.X2; b++)
        {
            if (!MouseDown(m, b) || MouseDown(_mPrev, b))
                continue;
            bool twice = _padClock - _mouseLastPress[(int)b] < 0.4;
            _mouseLastPress[(int)b] = twice ? -10 : _padClock;
            foreach (GameCommand c in KeyBindings.All)
            {
                InputBinding mb = _binds.Get(c, 1);
                if (mb.Kind != Source.Mouse || mb.Button != b || KeyBindings.Held(c) || !KeyBindings.InView(c, fps))
                    continue;
                if (mb.Double ? twice : b != sel && b != act)
                    hits.Add(c);
            }
        }
        return hits;
    }

    /// <summary>Crans de molette de cette image vers le haut (positif) ou le bas (négatif).</summary>
    private int WheelNotches(MouseState m)
    {
        int wheel = m.ScrollWheelValue - _mPrev.ScrollWheelValue;
        return wheel == 0 ? 0 : Math.Sign(wheel) * Math.Max(1, Math.Abs(wheel) / 120);
    }

    private float MouseAmount(GameCommand c, MouseState m) => _binds.Get(c, 1) is { Kind: Source.Mouse } b && MouseDown(m, b.Button) ? 1 : 0;

    // ---- manette ----

    private const int PadInputs = (int)PadInput.RSRight + 1;
    private readonly double[] _pinAt = new double[PadInputs];
    private readonly bool[] _pinNow = new bool[PadInputs], _pinPrev = new bool[PadInputs], _pinLongDone = new bool[PadInputs];
    private readonly bool[] _pinShort = new bool[PadInputs], _pinLong = new bool[PadInputs];
    private readonly bool[] _pinSkip = new bool[PadInputs];   // appui commencé hors de la partie (menu, vidéo) : ne compte pas

    /// <summary>De combien l'entrée de la manette est poussée (0 à 1) : bouton 1, gâchette, direction d'un stick.</summary>
    private float PadValue(PadInput p)
    {
        float Dir(float v) => v > 0.15f ? (v - 0.15f) / 0.85f : 0;
        return p switch
        {
            PadInput.A => PadHeld(PadB.A) ? 1 : 0,
            PadInput.B => PadHeld(PadB.B) ? 1 : 0,
            PadInput.X => PadHeld(PadB.X) ? 1 : 0,
            PadInput.Y => PadHeld(PadB.Y) ? 1 : 0,
            PadInput.LB => PadHeld(PadB.LB) ? 1 : 0,
            PadInput.RB => PadHeld(PadB.RB) ? 1 : 0,
            PadInput.Back => PadHeld(PadB.Back) ? 1 : 0,
            PadInput.Start => PadHeld(PadB.Start) ? 1 : 0,
            PadInput.L3 => PadHeld(PadB.L3) ? 1 : 0,
            PadInput.R3 => PadHeld(PadB.R3) ? 1 : 0,
            PadInput.DUp => PadHeld(PadB.Up) ? 1 : 0,
            PadInput.DDown => PadHeld(PadB.Down) ? 1 : 0,
            PadInput.DLeft => PadHeld(PadB.Left) ? 1 : 0,
            PadInput.DRight => PadHeld(PadB.Right) ? 1 : 0,
            PadInput.LT => _padLT,
            PadInput.RT => _padRT,
            PadInput.LSUp => Dir(_padL.Y),
            PadInput.LSDown => Dir(-_padL.Y),
            PadInput.LSLeft => Dir(-_padL.X),
            PadInput.LSRight => Dir(_padL.X),
            PadInput.RSUp => Dir(_padR.Y),
            PadInput.RSDown => Dir(-_padR.Y),
            PadInput.RSLeft => Dir(-_padR.X),
            PadInput.RSRight => Dir(_padR.X),
            _ => 0,
        };
    }

    /// <summary>
    /// Après ReadPad, à chaque image : appuis simples et longs de chaque entrée de la manette. Une entrée qui a aussi un
    /// appui long (dans les touches) ne donne son appui simple qu'au relâchement, avant 1 seconde.
    /// </summary>
    private void PadInputFrame()
    {
        // hors de la partie (menus, vidéos, briefing, cinématique) : un appui y commence, il ne compte pas en jeu (B qui ferme
        // la pause ne vide pas le choix en étant relâché)
        bool inGame = _session != null && !_menu && _briefing == null && !_briefWaiting && !_cineOn && !_ended && _intro == null;
        for (int i = 1; i < PadInputs; i++)
        {
            PadInput p = (PadInput)i;
            _pinPrev[i] = _pinNow[i];
            _pinNow[i] = PadValue(p) > 0.5f;
            _pinShort[i] = _pinLong[i] = false;
            if (_pinNow[i] && !_pinPrev[i])
            {
                _pinAt[i] = _padClock;
                _pinLongDone[i] = false;
                _pinSkip[i] = !inGame;
            }
            if (!inGame && _pinNow[i])
                _pinSkip[i] = true;
            if (_pinSkip[i])
            {
                _pinLongDone[i] = true;
                continue;
            }
            bool hasLong = _binds.PadHasLong(p, _fps != null);
            if (_pinNow[i] && !_pinLongDone[i] && _padClock - _pinAt[i] >= 1)
            {
                _pinLongDone[i] = true;
                _pinLong[i] = hasLong;
            }
            if (hasLong ? !_pinNow[i] && _pinPrev[i] && !_pinLongDone[i] : _pinNow[i] && !_pinPrev[i])
                _pinShort[i] = true;
        }
    }

    private bool PadCmdHit(GameCommand c)
    {
        InputBinding b = _binds.Get(c, 2);
        if (b.Kind != Source.Pad)
            return false;
        return b.Long ? _pinLong[(int)b.Pad] : _pinShort[(int)b.Pad];
    }

    private float PadAmount(GameCommand c) => _binds.Get(c, 2) is { Kind: Source.Pad } b ? PadValue(b.Pad) : 0;

    /// <summary>Cette entrée de la manette sert à une commande (sinon elle garde son rôle fixe : haut / bas de la croix…).</summary>
    private bool PadBound(PadInput p) => KeyBindings.All.Any(c => KeyBindings.InView(c, false) && _binds.Get(c, 2) is { Kind: Source.Pad } b && b.Pad == p);

    // ---- les commandes ----

    /// <summary>
    /// Une commande à un coup, donnée par le clavier, la souris ou la manette (pad : en (x, y), le sélecteur ; sinon la
    /// souris). Choisir et Actions au clavier visent ce qui est sous la souris.
    /// </summary>
    private void DoCommand(GameCommand c, bool pad, float x, float y, bool mouse = false)
    {
        switch (c)
        {
            case GameCommand.Select:
                if (pad)
                    PadA(x, y, !PadBoundCommand(GameCommand.Action));
                else
                    Select(x, y, ModsOf(Keyboard.GetState()) != Mods.None);
                break;
            case GameCommand.Action:
                if (pad)
                    PadOrder(x, y);
                else
                    CommandWithFeedback(x, y);
                break;
            case GameCommand.Deselect:
                _sel.Clear();
                break;
            case GameCommand.PrevUnit:
            case GameCommand.NextUnit:
                PadNextUnit(c == GameCommand.NextUnit);
                break;
            case GameCommand.Defense:
            case GameCommand.Attack:
                SetDefense(c == GameCommand.Defense);
                break;
            case GameCommand.Mute:
                ToggleMute();
                break;
            case GameCommand.Minimap:
                _miniHidden = !_miniHidden;   // montrer / cacher la mini-carte
                break;
            case GameCommand.Objectives:
                if (pad && Host is { } h && h.Objectives.Count > 0)
                {
                    _showObjectives = true;   // manette : la liste, haut / bas pour aller sur chaque objectif
                    _padObj = 0;
                    PadObjectiveLook();
                }
                else if (!pad)
                    ToggleObjectives();       // comme le bouton « i » au-dessus de la mini-carte
                break;
            case GameCommand.TopView:
                _map = !_map;
                break;
            case GameCommand.FpsView:
                ToggleFps();
                break;
            case GameCommand.Preview:
                _settings.Preview = !_settings.Preview;   // montrer / cacher la caméra aperçu (comme dans les options)
                _settings.Save();
                break;
            case GameCommand.Follow:
                if (!_map)
                {
                    _follow = _follow != null ? null : PreviewUnit();
                    _bottomNote = null;   // le suivi caméra prend la place du message
                }
                break;
            case GameCommand.SelectAllOnFoot:
                if (pad)
                    PadSelectAll(false);
                else
                {
                    _sel.Clear();
                    foreach (Unit u in _session.Units.Active.Where(u => !u.IsVehicle && !u.Unconscious))
                        _sel.Add(u);
                }
                break;
            case GameCommand.SelectAll:
                PadSelectAll(true);
                break;
            case GameCommand.PutDown:
                if (pad)
                    PadPutDownRadial(x, y);
                else
                    PutDownAt(x, y, !mouse);
                break;
            case GameCommand.Refill:
                PadRefill();
                break;
            case GameCommand.HomeView:
                PadHomeView();
                break;
            case GameCommand.WindSock:
                _windSockHidden = !_windSockHidden;   // montrer / cacher la manche à air
                break;
            case GameCommand.Help:
                _help = !_help;
                break;
            case GameCommand.FpsAction:
                FpsAct();
                break;
            case GameCommand.Pause:
                if (_replay == null)
                    OpenPause();   // replay : Espace met en pause la lecture (OpenFDGame.Replay.cs)
                break;
            case GameCommand.QuickSave:
                QuickSave();
                break;
            case GameCommand.QuickLoad:
                QuickLoad();
                break;
        }
    }

    private bool PadBoundCommand(GameCommand c) => _binds.Get(c, 2).Kind == Source.Pad;

    /// <summary>
    /// D : mode défense des unités choisies (elles n'arrosent que les feux à leur portée, sans bouger d'elles-mêmes) ;
    /// A : comportement normal.
    /// </summary>
    private void SetDefense(bool on)
    {
        List<Unit> chosen = _sel.Where(u => !u.Destroyed && (u.Nozzle != null || !u.IsVehicle)).ToList();
        foreach (Unit u in chosen.Where(u => u.Defensive != on))
            DoDefense(u, on);
        if (chosen.Count > 0)
            Log(on ? $"Mode défense : {chosen.Count} unité(s)" : $"Comportement normal : {chosen.Count} unité(s)");
    }

    /// <summary>
    /// « Poser un corps ou un tuyau » à la souris ou au clavier : le pompier sous la souris (au clavier, sinon les pompiers
    /// choisis) pose le civil qu'il porte, ou sa lance et son tuyau (option des tuyaux).
    /// </summary>
    private void PutDownAt(float x, float y, bool orChosen)
    {
        List<Unit> who = UnitAt(x, y) is { IsVehicle: false } u ? new List<Unit> { u } : orChosen ? _sel.Where(s => !s.IsVehicle).ToList() : new List<Unit>();
        foreach (Unit w in who.Where(w => !w.Unconscious))
        {
            if (w.IsCarrying)
                DoPutDown(w);
            else if (w.Hose != null)
                DoDropHose(w);
            else
                continue;
            Log($"{UnitLabel(w)} : {w.Status}");
        }
    }

    /// <summary>
    /// Commandes à un coup du clavier, à cette image (en partie). Les commandes FPS ne servent qu'en vue FPS ; en vue FPS,
    /// une commande de la vue normale dont la touche sert à une commande FPS (S : couper le son, et reculer) ne compte
    /// pas. Rend les commandes, dans l'ordre de la liste.
    /// </summary>
    private List<GameCommand> KeyHits(KeyboardState k)
    {
        List<GameCommand> hits = new List<GameCommand>();
        bool fps = _fps != null;
        foreach (GameCommand c in KeyBindings.All)
        {
            if (KeyBindings.Held(c) || (!fps && KeyBindings.FpsOnly(c)) || !KeyHit(c, k))
                continue;
            InputBinding b = _binds.Get(c, 0);
            if (fps && !KeyBindings.InView(c, true) && KeyBindings.All.Any(f => KeyBindings.FpsOnly(f) && _binds.Get(f, 0) is { Kind: Source.Key } fb && fb.Code == b.Code && fb.Code != 0))
                continue;
            hits.Add(c);
        }
        return hits;
    }

    /// <summary>Vue FPS : combien la commande tenue est demandée (clavier, souris, manette ; 0 à 1).</summary>
    private float FpsAmount(GameCommand c, KeyboardState k, MouseState m) => MathF.Min(1, KeyAmount(c, k) + MouseAmount(c, m) + PadAmount(c));

    /// <summary>
    /// Vue FPS, la manette : Start la pause, et ses commandes à un coup (changer de vue, agir). Le reste (avancer,
    /// regarder, arroser) : FpsInput.
    /// </summary>
    private void FpsPad()
    {
        if (!PadOn || !_padActive || _padKeys.Count > 0)
            return;
        // Start : la pause, toujours (en plus de la touche choisie pour « Pause »)
        if (PadHit(PadB.Start))
        {
            OpenPause();
            return;
        }
        foreach (GameCommand c in KeyBindings.All)
        {
            if (KeyBindings.Held(c) || !KeyBindings.InView(c, true) || !PadCmdHit(c))
                continue;
            DoCommand(c, true, _winW / 2f, _winH / 2f);
            if (_fps == null || _menu)
                return;
        }
    }
}
