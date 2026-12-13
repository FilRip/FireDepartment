using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

using OpenFD.Game;

using SN = System.Numerics;

namespace OpenFD.MG;

// Manette (option « Utiliser la manette », onglet « Commandes »). Noms des boutons d'une manette Xbox ; une manette
// PlayStation marche de la même façon, boutons au même endroit (croix = A, rond = B, carré = X, triangle = Y,
// Share / Create = Back, Options = Start). Pas de pointeur :
//  • menus : stick gauche ou croix pour se déplacer, A pour valider, Back ou B pour revenir (pas sur l'écran principal,
//    où revenir quitterait le jeu), LB / RB : onglet précédent / suivant des options, X : normal / nuit (choix de la
//    mission, serveur) ; sauvegardes et replays : X efface celui choisi (après confirmation) ; dans la pause, Start reprend ;
//  • multijoueur : gauche / droite passent d'un bouton du bas à l'autre, haut / bas choisissent le serveur, A appuie sur
//    le bouton ; Start : changer le pseudo, avec un clavier visuel (AZERTY en français, QWERTZ en allemand, QWERTY sinon :
//    A tape la touche, B efface, X majuscules, Y espace, Start ou la touche Entrée valident, Back ferme le clavier) ;
//    le clavier sert aussi à l'adresse de « Rejoindre IP » ; serveur : gauche / droite pour la difficulté ;
//  • vidéo d'ouverture, briefing, cinématiques : Start les passe ;
//  • en jeu, le « sélecteur » (cercle vert au centre de l'écran) vise :
//    – A : l'unité sous le sélecteur s'ajoute au choix ; un véhicule, des pompiers à pied étant choisis : ses ordres en
//      cercle (recharger, monter, soigner, le choisir) ; ailleurs : l'ordre (aller…), ou, s'il y en a plusieurs possibles
//      à 2 m, le cercle des ordres : stick pour en choisir un, A pour le donner, B pour annuler (la caméra ne bouge pas
//      tant que le cercle est ouvert) ;
//    – B (relâché) : plus aucune unité choisie ; B tenu 1 seconde, des pompiers choisis portant un civil, en emmenant un
//      ou tenant une lance (option des tuyaux) : le cercle de leurs ordres (aller à l'ambulance, poser le civil, poser le
//      tuyau) ;
//      X, pour les unités choisies : un véhicule fait descendre ses passagers ; celles qui
//      portent quelqu'un, emmènent un civil ou
//      ont moins de 10 % de vie vont à l'ambulance (ou au poste de soins) la plus proche, celles à court d'agent vont se
//      recharger au véhicule le plus proche qui le fournit ; Y : tous les pompiers à pied ; Y tenu 1 seconde : toutes les
//      unités, véhicules compris ;
//    – stick gauche : déplacer la caméra ; stick droit : la tourner (et l'incliner) ; LT / RT : zoom arrière / avant ;
//    – LB / RB : la caméra va sur l'unité précédente / suivante de la barre du bas (le choix ne change pas) ;
//    – clic d'un stick : la vue du début de la mission (zoom, angle), sur une unité choisie ;
//    – Back : la liste des objectifs (haut / bas : la caméra va sur chacun ; Back : retour au jeu) ; Start : la pause ;
//    – haut / bas de la croix : un cadre rouge passe sur les noms des casernes, en bas ; A : le renfort accordé de cette
//      caserne est accepté (il arrive), sinon toutes ses unités sont choisies (retour au jeu) ; B : retour au jeu.
// Dès qu'on se sert de la manette, le sélecteur paraît ; la souris qui bouge, une touche du clavier ou un doigt sur
// l'écran le cachent.
public sealed partial class OpenFDGame
{
    [Flags]
    private enum PadB
    {
        None = 0, A = 1, B = 2, X = 4, Y = 8, LB = 16, RB = 32, Back = 64, Start = 128, L3 = 256, R3 = 512,
        Up = 1024, Down = 2048, Left = 4096, Right = 8192,
    }

    private PadB _padNow, _padPrev;
    private SN.Vector2 _padL, _padR;            // sticks (vers le haut : y positif)
    private float _padLT, _padRT;               // gâchettes, de 0 à 1
    private bool _padActive;                    // la manette a la main (sélecteur affiché, souris ignorée en jeu)
    private readonly List<Keys> _padKeys = [];   // touches données par la manette à cette image (menus, vidéos)
    private double _padClock;
    private readonly Dictionary<Keys, double> _padRepeat = [];
    private bool _padFireUp, _padFireDown, _padFireLeft, _padFireRight;   // direction à prendre à cette image (avec répétition)
    private int _padMouseX = int.MinValue, _padMouseY;
    private bool _padHidMouse;
    private Session? _padHomeOf;
    private (float yaw, float pitch, float dist)? _padHome;   // vue du début de la mission
    private Unit? _padUnit;                     // dernière unité visée par LB / RB
    private int _padObj = -1;                   // liste des objectifs (Back) : objectif visé ; -1 : en jeu
    private int _padPick;                       // cercle des ordres : ordre choisi au stick
    private int _padTeam = -1;                  // casernes (haut / bas de la croix) : ligne de la barre du bas ; -1 : en jeu
    private int _padNetBtn = 7;                 // multijoueur : bouton visé (les 3 onglets, puis ceux du bas, de gauche à droite) : « Créer »
    private (float x, float y, float w, float h)? _padBtnRect;   // ce bouton, dessiné comme survolé
    private bool _padKbd;                       // clavier visuel ouvert (pseudo, adresse IP)
    private int _padKbRow = 1, _padKbCol;       // touche visée
    private bool _padKbShift;                   // majuscules
    private Cur _padCur = Cur.Normal;           // ce que ferait A sous le sélecteur (icône à côté de lui)

    private bool PadOn => (_settings.Gamepad || Environment.GetEnvironmentVariable("FD3_MANETTE") != null) && !EditorMode;

    /// <summary>Le sélecteur est affiché : la manette a la main, en jeu.</summary>
    private bool PadShown => PadOn && _padActive && _session != null && !_menu && !_cineOn && !_ended && !_map && _fps == null && _replay == null && _briefing == null;

    private bool PadHit(PadB b) => (_padNow & b) != 0 && (_padPrev & b) == 0;
    private bool PadHeld(PadB b) => (_padNow & b) != 0;
    private bool PadReleased(PadB b) => (_padNow & b) == 0 && (_padPrev & b) != 0;

    /// <summary>
    /// Clavier vu par le jeu : le vrai, plus les touches données par la manette à cette image (menus : flèches, Entrée,
    /// Échap… ; vidéos : Échap).
    /// </summary>
    private KeyboardState KeyState()
    {
        KeyboardState k = Keyboard.GetState();
        if (_padKeys.Count == 0)
            return k;
        List<Keys> all = [.. k.GetPressedKeys()];
        all.AddRange(_padKeys);
        return new KeyboardState([.. all]);
    }

    /// <summary>Début de chaque image : l'état de la manette, qui a la main, et les touches qu'elle donne.</summary>
    private void PadFrame(float dt)
    {
        _padClock += dt;
        _padPrev = _padNow;
        _padKeys.Clear();
        _padBtnRect = null;
        _sysBack = _sysBackPending;
        _sysBackPending = false;
        ReadPad();
        PadInputFrame();   // appuis simples et longs, pour les commandes redéfinissables (OpenFDGame.Bindings.cs)
        SystemBack();
        if (!PadOn)
        {
            _padNow = PadB.None;
            _padActive = false;
            PadMouseVisible();
            return;
        }
        if (_padNow != PadB.None || _padL.Length() > 0.3f || _padR.Length() > 0.3f || _padLT > 0.2f || _padRT > 0.2f)
            _padActive = true;
        // la souris qui bouge (ou un clic), une touche du clavier, un doigt sur l'écran : la manette n'a plus la main
        MouseState ms = Mouse.GetState();
        bool moved = _padMouseX != int.MinValue && (ms.X != _padMouseX || ms.Y != _padMouseY);
        (_padMouseX, _padMouseY) = (ms.X, ms.Y);
        if (moved || ms.LeftButton == ButtonState.Pressed || ms.RightButton == ButtonState.Pressed || RealKeyPressed() || TouchActive)
            _padActive = false;
        PadMouseVisible();
        // directions : croix, ou stick gauche (l'axe le plus poussé) ; tenue, elle se répète
        bool sx = MathF.Abs(_padL.X) > MathF.Abs(_padL.Y);
        _padFireUp = PadRepeat(Keys.Up, PadHeld(PadB.Up) || (!sx && _padL.Y > 0.5f));
        _padFireDown = PadRepeat(Keys.Down, PadHeld(PadB.Down) || (!sx && _padL.Y < -0.5f));
        _padFireLeft = PadRepeat(Keys.Left, PadHeld(PadB.Left) || (sx && _padL.X < -0.5f));
        _padFireRight = PadRepeat(Keys.Right, PadHeld(PadB.Right) || (sx && _padL.X > 0.5f));
        // vue du début de la mission (clic d'un stick) : prise à la première image jouable
        if (!ReferenceEquals(_session, _padHomeOf))
        {
            _padHomeOf = _session;
            _padHome = null;
            _padObj = -1;
            _padUnit = null;
            _padTeam = -1;
        }
        if (_padHome == null && _session != null && !_menu && !_cineOn && _briefing == null && _session.Time > 1)
            _padHome = (_yaw, _pitch, _dist);
        if (!_padActive)
            return;
        // touches données par la manette
        if (_intro != null || _splash != null)
        {
            if (PadHit(PadB.Start))
                _padKeys.Add(Keys.Escape);
        }
        else if (_menu)
        {
            if (_padKbd && (_textFocus == 0 || _screen != 6))
                _padKbd = false;
            bool keyboard = _padKbd;
            if (keyboard)
                PadKeyboard();
            else if (_screen == 6)
                PadNetHome();
            else
            {
                PadDirectionKeys();
                if (PadHit(PadB.A))
                    _padKeys.Add(Keys.Enter);
                if (PadHit(PadB.X))
                    _padKeys.Add(_screen is 4 or 10 ? Keys.Delete : Keys.N);   // sauvegardes, replays, touches : effacer ; sinon normal / nuit
                if (PadHit(PadB.LB))
                    _padKeys.Add(Keys.PageUp);
                if (PadHit(PadB.RB))
                    _padKeys.Add(Keys.PageDown);
            }
            // Back ou B : retour (pas sur l'écran principal : Échap y quitte le jeu) ; dans la pause, Start reprend aussi
            // (sur l'écran principal, Back et B répondent « Non » à la question « Quitter ? »)
            if (!keyboard && (((_screen != 0 || _pauseAsk != null) && (PadHit(PadB.Back) || PadHit(PadB.B))) || (PadHit(PadB.Start) && _screen == 3)))
                _padKeys.Add(Keys.Escape);
        }
        else if (_briefing != null || _briefWaiting)
        {
            if (PadHit(PadB.Start))
                _padKeys.Add(Keys.Escape);
        }
        else if (_session != null)
        {
            if (_cineOn && _replay == null)
            {
                if (PadHit(PadB.Start))
                    _padKeys.Add(Keys.Escape);
            }
            else if (_ended)
            {
                // fin de mission : A comme Entrée (rejouer), Back comme Échap (retour au menu), haut / bas : défiler
                if (PadHit(PadB.A))
                    _padKeys.Add(Keys.Enter);
                if (PadHit(PadB.Back))
                    _padKeys.Add(Keys.Escape);
                if (_padFireUp)
                    _padKeys.Add(Keys.Up);
                if (_padFireDown)
                    _padKeys.Add(Keys.Down);
            }
        }
    }

    /// <summary>
    /// Android : bouton « retour » du système (en bas de l'écran, ou le geste), appuyé à cette image. MonoGame le donne
    /// comme le bouton Back d'une manette n° 1 non branchée, une seule fois par appui (lu par ReadPad).
    /// </summary>
    private bool _sysBack, _sysBackPending;

    /// <summary>
    /// Android : le bouton « retour » reçu par l'activité (quand la vue du jeu ne l'a pas pris) ; compté à l'image suivante,
    /// comme celui que donne MonoGame.
    /// </summary>
    public void SystemBackPressed() => _sysBackPending = true;

    private void SysBackRead(GamePadState s)
    {
        if (OperatingSystem.IsAndroid() && !s.IsConnected && s.Buttons.Back == ButtonState.Pressed)
            _sysBack = true;
    }

    /// <summary>
    /// Le bouton « retour » d'Android : comme Échap (menu précédent, passer une vidéo ou le briefing ; en partie : la
    /// pause, qui met le jeu en pause ; dans la pause : reprendre), sauf sur l'écran principal, où Échap quitterait le jeu.
    /// </summary>
    private void SystemBack()
    {
        if (!_sysBack || (_menu && _screen == 0 && _pauseAsk == null && _intro == null && _splash == null))
            return;
        _padKeys.Add(Keys.Escape);
    }

    private void PadDirectionKeys()
    {
        if (_padFireUp)
            _padKeys.Add(Keys.Up);
        if (_padFireDown)
            _padKeys.Add(Keys.Down);
        if (_padFireLeft)
            _padKeys.Add(Keys.Left);
        if (_padFireRight)
            _padKeys.Add(Keys.Right);
    }

    /// <summary>Direction tenue : vraie à l'image où elle commence, puis après 0,4 s, puis toutes les 0,1 s.</summary>
    private bool PadRepeat(Keys key, bool held)
    {
        if (!held)
        {
            _padRepeat.Remove(key);
            return false;
        }
        if (!_padRepeat.TryGetValue(key, out double next))
        {
            _padRepeat[key] = _padClock + 0.4;
            return true;
        }
        if (_padClock < next)
            return false;
        _padRepeat[key] = _padClock + 0.1;
        return true;
    }

    /// <summary>
    /// En jeu, la manette ayant la main : le pointeur de la souris est caché (le sélecteur le remplace) ; il est caché de
    /// nouveau si quelque chose l'a remontré.
    /// </summary>
    private void PadMouseVisible()
    {
        if (_fps != null)
            return;   // vue FPS : elle gère elle-même la souris
        bool hide = _padActive && PadOn && _session != null && !_menu;
        if (hide)
        {
            _padHidMouse = true;
            if (IsMouseVisible)
                IsMouseVisible = false;
            return;
        }
        if (!_padHidMouse)
            return;
        _padHidMouse = false;
        IsMouseVisible = true;
    }

    /// <summary>Une vraie touche du clavier est enfoncée (pas une touche « manette » de Windows : PadVirtualKey).</summary>
    private static bool RealKeyPressed()
    {
        foreach (Keys k in Keyboard.GetState().GetPressedKeys())
            if (!PadVirtualKey(k))
                return true;
        return false;
    }

    /// <summary>
    /// Touche que Windows envoie pour la manette (Xbox, UWP : chaque bouton arrive aussi au clavier, « GamepadA »,
    /// « GamepadDPadUp »… codes 195 à 218, et touches de navigation 136 à 143) : ce n'est pas le clavier qui reprend la main.
    /// </summary>
    private static bool PadVirtualKey(Keys k) => (int)k is >= 136 and <= 143 or >= 195 and <= 218;

    /// <summary>État de la manette (toutes les manettes branchées ensemble) ; essais : FD3_MANETTE.</summary>
    private void ReadPad()
    {
        _padNow = PadB.None;
        _padL = _padR = SN.Vector2.Zero;
        _padLT = _padRT = 0;
        if (PadTestRead())
            return;
        if (!PadOn)
        {
            // Android : le bouton « retour » du système passe par la manette n° 1 (même sans manette)
            if (OperatingSystem.IsAndroid())
                SysBackRead(GamePad.GetState(PlayerIndex.One));
            return;
        }
        for (int i = 0; i < 4; i++)
        {
            GamePadState s;
            try
            {
                s = GamePad.GetState((PlayerIndex)i);
            }
            catch (Exception)
            {
                return;
            }
            if (!s.IsConnected)
            {
                if (i == 0)
                    SysBackRead(s);
                continue;
            }
            PadB b = PadB.None;
            if (s.Buttons.A == ButtonState.Pressed)
                b |= PadB.A;
            if (s.Buttons.B == ButtonState.Pressed)
                b |= PadB.B;
            if (s.Buttons.X == ButtonState.Pressed)
                b |= PadB.X;
            if (s.Buttons.Y == ButtonState.Pressed)
                b |= PadB.Y;
            if (s.Buttons.LeftShoulder == ButtonState.Pressed)
                b |= PadB.LB;
            if (s.Buttons.RightShoulder == ButtonState.Pressed)
                b |= PadB.RB;
            if (s.Buttons.Back == ButtonState.Pressed)
                b |= PadB.Back;
            if (s.Buttons.Start == ButtonState.Pressed)
                b |= PadB.Start;
            if (s.Buttons.LeftStick == ButtonState.Pressed)
                b |= PadB.L3;
            if (s.Buttons.RightStick == ButtonState.Pressed)
                b |= PadB.R3;
            if (s.DPad.Up == ButtonState.Pressed)
                b |= PadB.Up;
            if (s.DPad.Down == ButtonState.Pressed)
                b |= PadB.Down;
            if (s.DPad.Left == ButtonState.Pressed)
                b |= PadB.Left;
            if (s.DPad.Right == ButtonState.Pressed)
                b |= PadB.Right;
            _padNow |= b;
            SN.Vector2 l = new(s.ThumbSticks.Left.X, s.ThumbSticks.Left.Y), r = new(s.ThumbSticks.Right.X, s.ThumbSticks.Right.Y);
            if (l.Length() > _padL.Length())
                _padL = l;
            if (r.Length() > _padR.Length())
                _padR = r;
            _padLT = MathF.Max(_padLT, s.Triggers.Left);
            _padRT = MathF.Max(_padRT, s.Triggers.Right);
        }
    }

    // ------------------------------------------------------------------ multijoueur

    /// <summary>Boutons du bas de l'écran multijoueur, de gauche à droite : (cadre, utilisable, action).</summary>
    private List<((float x, float y, float w, float h) r, bool enabled, Action act)> NetHomeButtons()
    {
        float bw = 210 * _scale;
        bool canJoin = _serverIndex >= 0 && _serverIndex < _serverList.Count && !_serverList[_serverIndex].Playing;
        return
        [
            // onglets de la liste (LAN, IP, Internet)
            (NetTabRect(0), true, () => SetNetTab(0)),
            (NetTabRect(1), true, () => SetNetTab(1)),
            (NetTabRect(2), true, () => SetNetTab(2)),
            (BottomLeft(bw), true, () =>
            {
                _textFocus = 0;
                _screen = 0;
            }),
            (BottomRight(3, bw), _serverTask == null, RefreshServers),
            (BottomRight(2, bw), true, () =>
            {
                _ipDialog = true;
                _textFocus = 2;
                _netNote = null;
                PadOpenKeyboard();
            }),
            (BottomRight(1, bw), canJoin, () => JoinListed(_serverList[_serverIndex])),
            (BottomRight(0, bw), true, OpenCreateDialog),
        ];
    }

    /// <summary>Écran multijoueur : gauche / droite visent un bouton, haut / bas un serveur, A appuie, Start : le pseudo.</summary>
    private void PadNetHome()
    {
        // « Créer une partie » : X coche « Privé », A tape le mot de passe (clavier visuel), Start crée (B, Back : retour)
        if (_createDialog)
        {
            _padBtnRect = null;
            if (PadHit(PadB.X))
                _createPrivate = !_createPrivate;
            if (PadHit(PadB.A) && _createPrivate)
            {
                _textFocus = 3;
                PadOpenKeyboard();
            }
            if (PadHit(PadB.Start))
                CreateFromDialog();
            return;
        }
        // « Partie privée » : A rouvre le clavier visuel du mot de passe, Start rejoint
        if (_passDialog)
        {
            _padBtnRect = null;
            if (PadHit(PadB.A))
            {
                _textFocus = 4;
                PadOpenKeyboard();
            }
            if (PadHit(PadB.Start))
                PassJoin();
            return;
        }
        if (_ipDialog)
        {
            // « Rejoindre IP » sans clavier visuel : A le rouvre (Back ou B ferment la fenêtre)
            if (PadHit(PadB.A))
            {
                _textFocus = 2;
                PadOpenKeyboard();
            }
            return;
        }
        List<((float x, float y, float w, float h) r, bool enabled, Action act)> buttons = NetHomeButtons();
        if (_padFireLeft)
            _padNetBtn--;
        if (_padFireRight)
            _padNetBtn++;
        _padNetBtn = Math.Clamp(_padNetBtn, 0, buttons.Count - 1);
        if (_serverList.Count > 0)
        {
            if (_padFireUp)
                _serverIndex = Math.Max(0, _serverIndex - 1);
            if (_padFireDown)
                _serverIndex = Math.Min(_serverList.Count - 1, _serverIndex + 1);
        }
        _padBtnRect = buttons[_padNetBtn].r;
        if (PadHit(PadB.A) && buttons[_padNetBtn].enabled)
        {
            buttons[_padNetBtn].act();
            return;
        }
        if (PadHit(PadB.Start))
        {
            _textFocus = 1;
            PadOpenKeyboard();
        }
    }

    private void PadOpenKeyboard()
    {
        _padKbd = true;
        _padKbRow = 1;
        _padKbCol = 0;
        _padKbShift = false;
    }

    /// <summary>Touches du clavier visuel, ligne par ligne (la dernière ligne : Maj, Espace, Effacer, Entrée).</summary>
    private string[] PadKbRows() => CurrentLanguage() switch
    {
        "FRA" => ["1234567890", "azertyuiop", "qsdfghjklm", "wxcvbn-_.@"],
        "GER" => ["1234567890", "qwertzuiop", "asdfghjkl-", "yxcvbnm_.@"],
        _ => ["1234567890", "qwertyuiop", "asdfghjkl-", "zxcvbnm_.@"],
    };

    private const int PadKbCols = 10, PadKbSpecials = 4;

    /// <summary>Clavier visuel : la croix (ou le stick) choisit la touche, A la tape, B efface, X majuscules, Y espace, Start valide, Back ferme.</summary>
    private void PadKeyboard()
    {
        string[] rows = PadKbRows();
        int last = rows.Length;   // ligne des touches spéciales
        if (_padFireUp && _padKbRow > 0)
        {
            if (_padKbRow == last)
                _padKbCol = Math.Min(PadKbCols - 1, _padKbCol * PadKbCols / PadKbSpecials + 1);
            _padKbRow--;
        }
        if (_padFireDown && _padKbRow < last)
        {
            _padKbRow++;
            if (_padKbRow == last)
                _padKbCol = Math.Min(PadKbSpecials - 1, _padKbCol * PadKbSpecials / PadKbCols);
        }
        int cols = _padKbRow == last ? PadKbSpecials : rows[_padKbRow].Length;
        if (_padFireLeft)
            _padKbCol = (_padKbCol + cols - 1) % cols;
        if (_padFireRight)
            _padKbCol = (_padKbCol + 1) % cols;
        _padKbCol = Math.Clamp(_padKbCol, 0, cols - 1);
        if (PadHit(PadB.Back))
        {
            _padKbd = false;   // le texte tapé reste
            _textFocus = 0;
            return;
        }
        if (PadHit(PadB.Start))
        {
            PadKbValidate();
            return;
        }
        if (PadHit(PadB.B))
            NetText('\b');
        if (PadHit(PadB.X))
            _padKbShift = !_padKbShift;
        if (PadHit(PadB.Y))
            NetText(' ');
        if (!PadHit(PadB.A))
            return;
        if (_padKbRow < last)
        {
            char c = rows[_padKbRow][_padKbCol];
            NetText(_padKbShift ? char.ToUpperInvariant(c) : c);
            return;
        }
        switch (_padKbCol)
        {
            case 0:
                _padKbShift = !_padKbShift;
                break;
            case 1:
                NetText(' ');
                break;
            case 2:
                NetText('\b');
                break;
            default:
                PadKbValidate();
                break;
        }
    }

    /// <summary>Entrée : le pseudo est gardé (l'adresse IP : on la rejoint) ; le clavier se ferme.</summary>
    private void PadKbValidate()
    {
        NetText('\r');
        _padKbd = false;
    }

    /// <summary>Clavier visuel, en bas de l'écran multijoueur.</summary>
    private void DrawPadKeyboard()
    {
        if (!_padKbd || !_padActive)
            return;
        string[] rows = PadKbRows();
        float key = 46 * _scale, gap = 6 * _scale, pad = 14 * _scale;
        float w = PadKbCols * key + (PadKbCols - 1) * gap + 2 * pad;
        float help = _ui.LineHeight + 8 * _scale;
        float h = (rows.Length + 1) * (key + gap) - gap + 2 * pad + help;
        float x0 = (_fbW - w) / 2, y0 = _fbH - 16 * _scale - h;
        _ui.Rect(x0, y0, w, h, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.97f));
        _ui.Frame(x0, y0, w, h, new SN.Vector4(1f, 0.48f, 0.18f, 1), MathF.Max(1, 2 * _scale));
        SN.Vector4 txt = new(0.95f, 0.94f, 0.92f, 1), keyBg = new(0.16f, 0.16f, 0.19f, 1), pick = new(0.85f, 0.35f, 0.1f, 1);
        void Key(float x, float y, float kw, string label, bool on, bool lit)
        {
            _ui.Rect(x, y, kw, key, on ? pick : lit ? new SN.Vector4(0.25f, 0.45f, 0.25f, 1) : keyBg);
            _ui.Frame(x, y, kw, key, new SN.Vector4(1, 1, 1, on ? 0.9f : 0.2f), MathF.Max(1, _scale));
            _ui.Text(x + (kw - _ui.Measure(label)) / 2, y + (key - _ui.LineHeight) / 2, label, txt);
        }
        float y = y0 + pad;
        for (int r = 0; r < rows.Length; r++)
        {
            for (int c = 0; c < rows[r].Length; c++)
            {
                string s = rows[r][c].ToString();
                Key(x0 + pad + c * (key + gap), y, key, _padKbShift ? s.ToUpperInvariant() : s, r == _padKbRow && c == _padKbCol, false);
            }
            y += key + gap;
        }
        string[] specials = [Hud("PadKbShift"), Hud("PadKbSpace"), Hud("PadKbDel"), Hud("PadKbEnter")];
        float sw = (w - 2 * pad - (PadKbSpecials - 1) * gap) / PadKbSpecials;
        for (int i = 0; i < PadKbSpecials; i++)
            Key(x0 + pad + i * (sw + gap), y, sw, specials[i], _padKbRow == rows.Length && _padKbCol == i, i == 0 && _padKbShift);
        y += key + gap;
        string hint = Hud("PadKbHelp");
        _ui.Text(x0 + (w - _ui.Measure(hint)) / 2, y + 2 * _scale, hint, new SN.Vector4(0.65f, 0.65f, 0.68f, 1));
    }

    // ------------------------------------------------------------------ en jeu

    /// <summary>En jeu : la manette, si elle a la main. Vrai : la souris ne fait rien à cette image.</summary>
    private bool PadGame(float dt)
    {
        if (!PadOn || !_padActive || _session == null)
            return false;
        if (_padKeys.Count > 0)
            return true;   // ces boutons ont déjà servi à cette image (Start qui vient de passer le briefing…)
        _dragL = _dragR = _dragM = _dragMini = false;
        float cx = _winW / 2f, cy = _winH / 2f;   // le sélecteur (fenêtre)
        // Start : la pause, toujours (en plus de la touche choisie pour « Pause », qui passe par les commandes plus bas)
        if (PadHit(PadB.Start) && _replay == null)
        {
            CloseRadial();
            _padObj = -1;
            OpenPause();
            return true;
        }
        if (_replay != null)
        {
            PadCamera(dt);   // partie revue : seulement la caméra
            return true;
        }
        if (_padObj >= 0)
        {
            PadObjectives();
            return true;
        }
        if (_radial != null)
        {
            PadRadial();
            return true;
        }
        PadCamera(dt);
        if (_map)
            return true;
        if (_padTeam >= 0)
        {
            PadTeams();
            return true;
        }
        if (_frame % 3 == 0)
            _padCur = CursorAt(cx, cy);
        // visée du bombardier d'eau : A vise au sélecteur, B annule
        if (_airTargeting)
        {
            if (PadHit(PadB.A))
                AirTargetInput(new KeyboardStateLike(false), true, false, cx, cy);
            else if (PadHit(PadB.B))
                AirTargetInput(new KeyboardStateLike(true), false, false, cx, cy);
            return true;
        }
        // commandes à un coup (touches redéfinissables, OpenFDGame.Bindings.cs ; par défaut : A choisir ou donner l'ordre,
        // B relâché vite plus aucune unité choisie, B tenu 1 seconde poser le civil ou le tuyau, X recharger / soigner,
        // Y les pompiers à pied, Y tenu toutes les unités, LB / RB unité précédente / suivante, clic du stick gauche la vue
        // du début, Back les objectifs)
        foreach (GameCommand c in KeyBindings.All)
        {
            if (KeyBindings.Held(c) || !KeyBindings.InView(c, false) || !PadCmdHit(c))
                continue;
            DoCommand(c, true, cx, cy);
            if (_radial != null || _padObj >= 0 || _menu)
                return true;   // le cercle des ordres, la liste des objectifs ou un menu vient de s'ouvrir
        }
        // haut / bas de la croix (s'ils ne servent pas à une commande) : le cadre rouge sur les casernes, en partant de celle du bas
        bool teamKeys = (PadHit(PadB.Up) && !PadBound(InputBinding.PadInput.DUp)) || (PadHit(PadB.Down) && !PadBound(InputBinding.PadInput.DDown));
        if (teamKeys && SelectionPanelRect() != null && PanelRows().Count > 0)
            _padTeam = 0;
        return true;
    }

    /// <summary>
    /// B tenu : pour les pompiers choisis, le cercle de leurs ordres (FiremanItems : aller à l'ambulance, poser le civil,
    /// poser le tuyau) : stick pour choisir, A pour le donner, B pour fermer. Rien si aucun n'est concerné.
    /// </summary>
    private void PadPutDownRadial(float cx, float cy)
    {
        List<RadialItem> items = FiremanItems(_sel, cx, cy);
        if (items.Count == 0)
            return;
        (float fx, float fy) = Fb(cx, cy);
        _radial = (fx, fy, items, _touchClock);
        _padPick = 0;
    }

    /// <summary>
    /// Ordres propres aux pompiers (B tenu à la manette, appui long sur un pompier à l'écran tactile) : aller à
    /// l'ambulance ou au poste de soins le plus proche (ceux qui portent un civil ou en emmènent un), poser le civil
    /// (ceux qui en portent un), poser la lance et le tuyau (option des tuyaux). Comme le double clic à la souris.
    /// </summary>
    private List<RadialItem> FiremanItems(IEnumerable<Unit> who, float x, float y)
    {
        List<Unit> men = [.. who.Where(u => !u.IsVehicle && !u.Unconscious && !u.OnBoard && !u.Destroyed)];
        List<Unit> rescuers = [.. men.Where(u => u.IsCarrying || _session.Units.Civilians.Any(c => c.Leader == u && c.State == CivilianState.Conscious))];
        List<Unit> carriers = [.. men.Where(u => u.IsCarrying)];
        List<Unit> hoses = [.. men.Where(u => u.Hose != null)];
        List<RadialItem> items = [];
        if (rescuers.Count > 0)
            items.Add(new RadialItem(Cur.Heal, false, x, y, null, () => SendToShelter(rescuers), Hud("PadShelter")));
        if (carriers.Count > 0)
            items.Add(new RadialItem(Cur.Unit, false, x, y, null, () => PadPutDown(carriers, false), Hud("PadPutDown")));
        if (hoses.Count > 0)
            items.Add(new RadialItem(Cur.HosePick, false, x, y, null, () => PadPutDown(hoses, true), Hud("PadDropHose")));
        return items;
    }

    /// <summary>Ces pompiers vont à l'ambulance ou au poste de soins le plus proche (PadToShelter).</summary>
    private void SendToShelter(List<Unit> units)
    {
        int n = units.Count(PadToShelter);
        if (n > 0)
        {
            Acknowledge();
            BottomNote(Hud("PadRescue", n));
        }
        else
            BottomNote(Hud("PadNoShelter"));
    }

    /// <summary>Ces pompiers posent au sol, là où ils sont, le civil qu'ils portent (ou leur lance et leur tuyau si hose).</summary>
    private void PadPutDown(List<Unit> units, bool hose)
    {
        foreach (Unit u in units)
        {
            if (u.Unconscious)
                continue;
            if (hose && u.Hose != null)
                DoDropHose(u);
            else if (!hose && u.IsCarrying)
                DoPutDown(u);
            else
                continue;
            Log($"{UnitLabel(u)} : {u.Status}");
        }
    }

    /// <summary>
    /// Casernes : haut / bas de la croix pour passer de l'une à l'autre ; A accepte son renfort accordé (ou appelle le
    /// bombardier d'eau), sinon choisit toutes ses unités et revient au jeu ; B revient au jeu.
    /// </summary>
    private void PadTeams()
    {
        List<(string team, List<Unit> units)> rows = PanelRows();
        if (rows.Count == 0 || SelectionPanelRect() == null || PadHit(PadB.B))
        {
            _padTeam = -1;
            return;
        }
        // les lignes vont de bas en haut : haut monte d'une ligne
        if (PadHit(PadB.Up))
            _padTeam++;
        if (PadHit(PadB.Down))
            _padTeam--;
        _padTeam = Math.Clamp(_padTeam, 0, rows.Count - 1);
        if (!PadHit(PadB.A))
            return;
        string team = rows[_padTeam].team;
        if (AirTabPress(team))
        {
            _padTeam = -1;   // visée : A au sélecteur, B pour annuler
            return;
        }
        if (_session.Units.ChoosableTeams.Contains(team))
        {
            DoChooseReinforcement(team);   // le renfort arrive ; le cadre reste
            return;
        }
        List<Unit> units = [.. rows[_padTeam].units.Where(u => !u.Destroyed && !u.OnBoard && !u.Unconscious)];
        _padTeam = -1;
        if (units.Count == 0)
            return;
        _sel.Clear();
        foreach (Unit u in units)
            _sel.Add(u);
        if (units.Any(u => !u.IsVehicle))
            _audio?.PlayAny(Enumerable.Range(1, 6).Select(i => $"VOCAL_SELECTION{i}"));
    }

    /// <summary>Stick gauche : déplacer la vue ; stick droit : la tourner et l'incliner ; LT / RT : zoom arrière / avant.</summary>
    private void PadCamera(float dt)
    {
        // touches redéfinissables (par défaut : stick gauche déplacer, stick droit tourner, LT / RT zoom arrière / avant)
        SN.Vector2 l = new(PadAmount(GameCommand.CamRight) - PadAmount(GameCommand.CamLeft), PadAmount(GameCommand.CamForward) - PadAmount(GameCommand.CamBack));
        float zoom = PadAmount(GameCommand.ZoomOut) - PadAmount(GameCommand.ZoomIn);
        if (_map)
        {
            if (l.Length() > 0.01f)
                _mapCenter += l * (600 * _scale / _mapScale) * dt;
            if (MathF.Abs(zoom) > 0.05f)
                _mapScale *= MathF.Exp(-zoom * 1.6f * dt);
            return;
        }
        if (l.Length() > 0.01f)
        {
            StopFollow();   // la vue change de place : le suivi caméra s'arrête
            SN.Vector3 back = new(MathF.Cos(_yaw), MathF.Sin(_yaw), 0);
            SN.Vector3 right = new(-back.Y, back.X, 0);
            _target += (right * l.X - back * l.Y) * (_dist * 0.8f) * dt;
        }
        float rx = PadAmount(GameCommand.RotRight) - PadAmount(GameCommand.RotLeft), ry = PadAmount(GameCommand.RotUp) - PadAmount(GameCommand.RotDown);
        if (MathF.Abs(rx) > 0.01f)
            _yaw -= rx * 1.8f * dt * (_settings.InvertX ? -1 : 1);
        if (MathF.Abs(ry) > 0.01f)
            _pitch = Math.Clamp(_pitch - ry * 1.1f * dt * (_settings.InvertY ? -1 : 1), 0.08f, 1.5f);
        float up = PadAmount(GameCommand.CamUp) - PadAmount(GameCommand.CamDown);
        if (MathF.Abs(up) > 0.01f)
        {
            float eyeZ = _target.Z + _dist * MathF.Sin(_pitch);
            float ground = MathF.Max(0, GroundAt(_target.X, _target.Y));
            float speed = MathF.Max(200, 0.5f * (eyeZ - ground));
            _target.Z += Math.Clamp(eyeZ + up * speed * dt, ground + 100, 60000) - eyeZ;
        }
        if (MathF.Abs(zoom) > 0.05f)
            _dist = Math.Clamp(_dist * MathF.Exp(zoom * 1.6f * dt), 300, 60000);
    }

    /// <summary>
    /// « Choisir » (A), au sélecteur : choisir l'unité ; si « Actions » n'a pas de touche à la manette (orders), A donne
    /// aussi les ordres : ceux d'un véhicule (des pompiers à pied étant choisis), ou l'ordre là où il vise (PadOrder).
    /// </summary>
    private void PadA(float cx, float cy, bool orders)
    {
        Unit? who = UnitAt(cx, cy);
        bool walkers = _sel.Any(u => !u.IsVehicle && !u.Unconscious);
        if (orders && walkers && who is { IsVehicle: true })
        {
            PadOrder(cx, cy);
            return;
        }
        if (who is { Unconscious: false })
        {
            if (!_sel.Contains(who))
                Select(cx, cy, true);   // ajoutée au choix
            return;
        }
        if (orders)
            PadOrder(cx, cy);
    }

    /// <summary>
    /// « Actions », au sélecteur : les ordres d'un véhicule (des pompiers à pied étant choisis), ou l'ordre là où il vise
    /// (en cercle s'il y en a plusieurs possibles).
    /// </summary>
    private void PadOrder(float cx, float cy)
    {
        Unit? who = UnitAt(cx, cy);
        bool walkers = _sel.Any(u => !u.IsVehicle && !u.Unconscious);
        if (walkers && who is { IsVehicle: true } v)
        {
            OpenVehicleRadial(cx, cy, v);
            _padPick = 0;
            return;
        }
        if (_sel.Count == 0)
            return;
        List<RadialItem> items = RadialItemsAround(cx, cy);
        if (items.Count >= 2)
        {
            (float fx, float fy) = Fb(cx, cy);
            _radial = (fx, fy, items, _touchClock);
            _padPick = 0;
        }
        else if (items.Count == 1)
            RadialDo(items[0], true);
        else
            CommandWithFeedback(cx, cy);
    }

    /// <summary>Cercle des ordres ouvert : le stick (ou la croix) choisit, A donne l'ordre, B ferme le cercle.</summary>
    private void PadRadial()
    {
        if (_radial is not { } r)
            return;
        List<(RadialItem item, float x, float y)> layout = RadialLayout(out _);
        if (layout.Count == 0)
        {
            CloseRadial();
            return;
        }
        _padPick = Math.Clamp(_padPick, 0, layout.Count - 1);
        SN.Vector2 s = _padL.Length() >= _padR.Length() ? _padL : _padR;
        if (s.Length() > 0.5f && layout.Count > 1)
        {
            float want = MathF.Atan2(-s.Y, s.X);   // à l'écran, y vers le bas
            float best = float.MaxValue;
            for (int i = 0; i < layout.Count; i++)
            {
                float a = MathF.Atan2(layout[i].y - r.cy, layout[i].x - r.cx);
                float d = MathF.Abs(MathF.IEEERemainder(a - want, MathF.Tau));
                if (d < best)
                {
                    best = d;
                    _padPick = i;
                }
            }
        }
        else if (PadHit(PadB.Right) || PadHit(PadB.Down))
            _padPick = (_padPick + 1) % layout.Count;
        else if (PadHit(PadB.Left) || PadHit(PadB.Up))
            _padPick = (_padPick + layout.Count - 1) % layout.Count;
        if (PadHit(PadB.A))
        {
            RadialItem item = layout[_padPick].item;
            CloseRadial();
            RadialDo(item, true);
        }
        else if (PadHit(PadB.B))
            CloseRadial();
    }

    /// <summary>
    /// X, pour les unités choisies : celles qui portent quelqu'un, qui emmènent un civil conscient ou qui ont moins de
    /// 10 % de vie vont à l'ambulance ou au poste de soins le plus proche ; les autres, à court d'agent (10 % au plus),
    /// vont se recharger au véhicule le plus proche qui le fournit.
    /// </summary>
    private void PadRefill()
    {
        List<string> notes = [];
        // véhicules choisis avec des pompiers à bord : ils descendent (comme l'icône à droite de la mini-carte)
        List<Unit> loaded = _sel.Where(v => v.IsVehicle && !v.Destroyed && v.Passengers.Count > 0).ToList();
        if (loaded.Count > 0)
        {
            int waiting = loaded.Sum(v => v.Passengers.Count);
            int down = loaded.Sum(DoUnload);
            if (_netGame)
                down = waiting;   // en réseau, l'ordre part au serveur
            notes.Add(down > 0 ? Hud("PadUnload", down) : Hud("PadUnloadStop"));
        }
        List<Unit> walkers = _sel.Where(u => !u.IsVehicle && !u.Unconscious && !u.OnBoard && !u.Destroyed).ToList();
        List<Unit> trucks = [.. _session.Units.Active.Where(v => v.IsVehicle && !v.Destroyed && !v.IsCivilianCar && v.ResupplyPower > 0)];
        int rescue = 0, refill = 0;
        bool dry = false;
        foreach (Unit u in walkers)
        {
            bool leads = _session.Units.Civilians.Any(c => c.Leader == u && c.State == CivilianState.Conscious);
            bool hurt = u.Stamina < u.StaminaMax * 0.1f;
            if (u.IsCarrying || leads || hurt)
            {
                if (PadToShelter(u))
                    rescue++;
                continue;
            }
            if (u.Nozzle is not { InfiniteReserve: false } n || n.Reserve > n.ReserveMax * 0.1f)
                continue;
            dry = true;
            Unit? truck = trucks.Where(v => UnitManager.SupplyAgentOf(v) == n.Agent).OrderBy(v => SN.Vector3.Distance(v.Position, u.Position)).FirstOrDefault();
            if (truck == null)
                continue;
            DoGoToVehicle(u, truck);
            refill++;
        }
        if (rescue > 0)
            notes.Add(Hud("PadRescue", rescue));
        if (refill > 0)
            notes.Add(Hud("PadRefill", refill));
        else if (dry)
            notes.Add(Hud("PadNoTruck"));
        if (notes.Count == 0)
        {
            BottomNote(Hud("PadNoRefill"));
            return;
        }
        Acknowledge();
        BottomNote(string.Join(" · ", notes));
    }

    /// <summary>L'unité va à l'ambulance ou au poste de soins le plus proche ; faux s'il n'y en a pas.</summary>
    private bool PadToShelter(Unit u)
    {
        SN.Vector2 me = new(u.Position.X, u.Position.Y);
        Unit? amb = _session.Units.Active.Where(v => v.IsAmbulance && !v.Destroyed).OrderBy(v => SN.Vector3.Distance(v.Position, u.Position)).FirstOrDefault();
        HealPoint? hp = _session.Units.HealPoints.Where(_session.Units.HealPointActive).OrderBy(h => SN.Vector2.Distance(me, new SN.Vector2(h.Position.X, h.Position.Y))).FirstOrDefault();
        float da = amb != null ? SN.Vector3.Distance(amb.Position, u.Position) : float.MaxValue;
        float dh = hp != null ? SN.Vector2.Distance(me, new SN.Vector2(hp.Position.X, hp.Position.Y)) : float.MaxValue;
        if (amb != null && da <= dh)
        {
            DoGoToVehicle(u, amb);
            return true;
        }
        if (hp != null)
            return DoOrder(u, new SN.Vector2(hp.Position.X, hp.Position.Y));
        return false;
    }

    /// <summary>Unités de la barre du bas, dans son ordre, sur le terrain.</summary>
    private List<Unit> PadUnits() => [.. PanelRows().SelectMany(r => r.units).Where(u => !u.Destroyed && !u.OnBoard && !u.Hidden)];

    /// <summary>Y : tous les pompiers à pied ; avec les véhicules si vehicles.</summary>
    private void PadSelectAll(bool vehicles)
    {
        List<Unit> pick = [.. PadUnits().Where(u => !u.Unconscious && (vehicles || !u.IsVehicle))];
        _sel.Clear();
        foreach (Unit u in pick)
            _sel.Add(u);
        if (pick.Any(u => !u.IsVehicle))
            _audio?.PlayAny(Enumerable.Range(1, 6).Select(i => $"VOCAL_SELECTION{i}"));
    }

    /// <summary>LB / RB : la caméra va sur l'unité précédente / suivante de la barre du bas (le choix ne change pas).</summary>
    private void PadNextUnit(bool next)
    {
        List<Unit> list = PadUnits();
        if (list.Count == 0)
            return;
        int i = _padUnit != null ? list.IndexOf(_padUnit) : -1;
        if (i < 0)
            i = next ? 0 : list.Count - 1;
        else
            i = (i + (next ? 1 : -1) + list.Count) % list.Count;
        _padUnit = list[i];
        StopFollow();
        _target.X = _padUnit.Position.X;
        _target.Y = _padUnit.Position.Y;
    }

    /// <summary>Clic d'un stick : zoom et angle du début de la mission, la vue sur une unité choisie.</summary>
    private void PadHomeView()
    {
        if (_padHome is { } h)
            (_yaw, _pitch, _dist) = h;
        if (PreviewUnit() is { } u)
        {
            StopFollow();
            _target.X = u.Position.X;
            _target.Y = u.Position.Y;
        }
    }

    /// <summary>Objectifs, dans l'ordre du panneau (sinon celui de la mission).</summary>
    private List<MissionHost.Objective> PadObjectiveList()
    {
        List<MissionHost.Objective> list = [.. _objectiveRows.Select(r => r.o).Distinct()];
        return list.Count > 0 ? list : Host?.Objectives.ToList() ?? [];
    }

    /// <summary>Liste des objectifs (Back) : haut / bas pour passer de l'un à l'autre (la caméra y va), Back ou B pour revenir.</summary>
    private void PadObjectives()
    {
        if (PadHit(PadB.Back) || PadHit(PadB.B))
        {
            _padObj = -1;   // retour au jeu ; la caméra reste où elle est
            return;
        }
        List<MissionHost.Objective> list = PadObjectiveList();
        if (list.Count == 0)
        {
            _padObj = -1;
            return;
        }
        int was = _padObj;
        if (_padFireDown)
            _padObj++;
        if (_padFireUp)
            _padObj--;
        _padObj = Math.Clamp(_padObj, 0, list.Count - 1);
        if (_padObj != was)
            PadObjectiveLook();
    }

    private void PadObjectiveLook()
    {
        List<MissionHost.Objective> list = PadObjectiveList();
        if (_padObj < 0 || _padObj >= list.Count)
            return;
        MissionHost.Objective o = list[_padObj];
        if (o.Positions.Count > 0)
            MiniLook(new SN.Vector2(o.Positions[0].x, o.Positions[0].y));
    }

    /// <summary>Point du sol sous le sélecteur (pour son cercle vert), ou null.</summary>
    private SN.Vector3? PadSelectorGround()
    {
        if (!PadShown || _padObj >= 0 || _radial != null || _airTargeting)
            return null;
        if (Ground(_winW / 2f, _winH / 2f) is not { } g)
            return null;
        return new SN.Vector3(g, _session!.Units.GroundZ(g) + 8);
    }

    /// <summary>Sélecteur : un point au centre et, à côté, l'icône de ce que ferait A ; objectif visé dans la liste.</summary>
    private void RenderPadHud()
    {
        if (!PadShown)
            return;
        _ui.Begin();
        float x = _fbW / 2f, y = _fbH / 2f;
        if (_padObj < 0 && _radial == null)
        {
            _ui.Disc(x, y, 4.5f * _scale, new SN.Vector4(0, 0, 0, 0.5f));
            _ui.Disc(x, y, 3 * _scale, new SN.Vector4(0.25f, 1f, 0.3f, 0.95f));
            if (_padCur != Cur.Normal && _cursorImg.TryGetValue(_padCur, out Texture2D? tex))
            {
                float s = 36 * _scale;
                _ui.Image(tex, x + 16 * _scale, y + 10 * _scale, s, s, SN.Vector4.One);
            }
        }
        // casernes : cadre rouge autour du nom de la caserne visée
        if (_padTeam >= 0 && SelectionPanelRect() is { } pr && _padTeam < PanelRows().Count)
        {
            float ty = pr.y - _padTeam * pr.rowH, b = MathF.Max(2, 3 * _scale);
            _ui.Frame(pr.x - b, ty - b, pr.tabW + 2 * b, pr.iconH + 2 * b, new SN.Vector4(1f, 0.15f, 0.1f, 1), b);
        }
        if (_padObj >= 0)
        {
            List<MissionHost.Objective> list = PadObjectiveList();
            if (_padObj < list.Count)
                foreach ((float rx, float ry, float rw, float rh, MissionHost.Objective o) in _objectiveRows)
                    if (o == list[_padObj])
                        _ui.Frame(rx - 4 * _scale, ry - 2 * _scale, rw + 8 * _scale, rh + 4 * _scale, new SN.Vector4(1f, 0.88f, 0.2f, 1), MathF.Max(1, 2 * _scale));
        }
        _ui.End();
    }

    // ---- essais (captures) : FD3_MANETTE="image:A+LB[,images]|image:LX=0.8+RT=1,30|…" → à cette image, ces boutons
    // (A B X Y LB RB BACK START L3 R3 HAUT BAS GAUCHE DROITE) et ces axes (LX LY RX RY LT RT) sont tenus pendant ce nombre
    // d'images (2 par défaut : la durée d'une image varie trop pendant les captures pour compter en secondes) ----
    private int _padTestNext;
    private static readonly Dictionary<string, PadB> PadTestButtons = new()
    {
        ["A"] = PadB.A,
        ["B"] = PadB.B,
        ["X"] = PadB.X,
        ["Y"] = PadB.Y,
        ["LB"] = PadB.LB,
        ["RB"] = PadB.RB,
        ["BACK"] = PadB.Back,
        ["START"] = PadB.Start,
        ["L3"] = PadB.L3,
        ["R3"] = PadB.R3,
        ["HAUT"] = PadB.Up,
        ["BAS"] = PadB.Down,
        ["GAUCHE"] = PadB.Left,
        ["DROITE"] = PadB.Right,
    };
    private readonly List<(PadB b, SN.Vector2 l, SN.Vector2 r, float lt, float rt, int until)> _padTest = [];

    private bool PadTestRead()
    {
        if (Environment.GetEnvironmentVariable("FD3_MANETTE") is not { Length: > 0 } spec)
            return false;
        string[] steps = spec.Split('|');
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        while (_padTestNext < steps.Length)
        {
            string[] head = steps[_padTestNext].Split(':', 2);
            if (head.Length < 2 || !int.TryParse(head[0], out int at) || _frame < at)
                break;
            _padTestNext++;
            string[] v = head[1].Split(',');
            int hold = v.Length > 1 && int.TryParse(v[1], out int hv) ? hv : 2;
            PadB b = PadB.None;
            SN.Vector2 l = SN.Vector2.Zero, r = SN.Vector2.Zero;
            float lt = 0, rt = 0;
            foreach (string t in v[0].Split('+'))
            {
                string[] kv = t.Split('=');
                float f = kv.Length > 1 && float.TryParse(kv[1], System.Globalization.NumberStyles.Float, inv, out float fv) ? fv : 1;
                string name = kv[0].Trim().ToUpperInvariant();
                if (PadTestButtons.TryGetValue(name, out PadB pb))
                    b |= pb;
                else if (name == "LX")
                    l.X = f;
                else if (name == "LY")
                    l.Y = f;
                else if (name == "RX")
                    r.X = f;
                else if (name == "RY")
                    r.Y = f;
                else if (name == "LT")
                    lt = f;
                else if (name == "RT")
                    rt = f;
            }
            _padTest.Add((b, l, r, lt, rt, _frame + hold));
            Console.WriteLine($"ESSAI manette : image {_frame}, {head[1]}");
        }
        _padTest.RemoveAll(p => _frame >= p.until);
        foreach ((PadB b, SN.Vector2 l, SN.Vector2 r, float lt, float rt, int until) p in _padTest)
        {
            _padNow |= p.b;
            _padL += p.l;
            _padR += p.r;
            _padLT = MathF.Max(_padLT, p.lt);
            _padRT = MathF.Max(_padRT, p.rt);
        }
        return true;
    }
}
