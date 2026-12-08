using OpenFD.Fire;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

// clavier, souris, choix des unités, ordres, curseurs
public sealed partial class OpenFDGame
{
    private KeyboardState _kPrev;
    private MouseState _mPrev;
    // gauche : choisir (clic) ou encadrer (glisser) ; milieu : tourner la vue ; droit : ordre (clic) ou déplacer la vue (glisser)
    private bool _dragL, _dragR, _dragM, _moved;
    private double _mx, _my, _downX, _downY;

    private bool Pressed(KeyboardState k, Keys key) => k.IsKeyDown(key) && !_kPrev.IsKeyDown(key);

    /// <summary>
    /// Menus : revenir à l'écran précédent, avec Échap ou un clic droit (right : false là où le clic droit ne doit rien
    /// faire, l'écran principal, la pause et ce qui s'ouvre depuis elle).
    /// </summary>
    /// <summary>Retour dans un menu : Échap, le clic droit (si right), ou deux doigts qui touchent l'écran ensemble (si touch).</summary>
    private bool MenuBack(KeyboardState k, MouseState m, bool right = true, bool touch = true) =>
        Pressed(k, Keys.Escape) || (right && m.RightButton == ButtonState.Pressed && _mPrev.RightButton == ButtonState.Released) || (touch && _touchBack);

    private void HandleInput(float dt)
    {
        KeyboardState k = KeyState();
        MouseState m = PointerState();
        _sel.RemoveWhere(u => u.OnBoard || u.Unconscious);   // pompiers montés dans un véhicule, ou tombés inconscients
        // replay : pause, vitesse, ±30 s, boutons et barre (OpenFDGame.Replay.cs) ; la souris sur son panneau ne va pas au jeu
        if (ReplayInput(k, m))
        {
            _dragL = _dragR = _dragM = _dragMini = false;
            _kPrev = k;
            _mPrev = m;
            return;
        }
        // cinématique : le joueur regarde (Échap, Entrée ou Espace la passent)
        if (CinemaKeys(k))
        {
            _dragL = _dragR = _dragM = _dragMini = false;
            _kPrev = k;
            _mPrev = m;
            return;
        }
        // fin de mission : Entrée rejoue, Échap revient au menu
        if (_ended)
        {
            EndInput(k, m);
            _dragL = _dragR = _dragM = _dragMini = false;
            _kPrev = k;
            _mPrev = m;
            return;
        }
        // visée du bombardier d'eau : Échap l'annule (sans ouvrir la pause)
        if (_airTargeting && Pressed(k, Keys.Escape))
        {
            AirTargetInput(new KeyboardStateLike(true), false, false, m.X, m.Y);
            _kPrev = k;
            _mPrev = m;
            return;
        }
        if (Pressed(k, Keys.Escape) || (Pressed(k, Keys.Space) && _replay == null))   // replay : Espace met en pause la lecture
        {
            OpenPause();
            _kPrev = k;
            _mPrev = m;
            return;
        }
        if ((Pressed(k, Keys.D1) || Pressed(k, Keys.NumPad1)) && NetCanControlTime && _debugAi && _replay == null)
        {
            _speed = 1;
            _paused = false;
        }
        if ((Pressed(k, Keys.D2) || Pressed(k, Keys.NumPad2)) && NetCanControlTime && _debugAi && _replay == null)
        {
            _speed = 4;
            _paused = false;
        }
        if ((Pressed(k, Keys.D3) || Pressed(k, Keys.NumPad3)) && NetCanControlTime && _debugAi && _replay == null)
        {
            _speed = 16;
            _paused = false;
        }
        if ((Pressed(k, Keys.D4) || Pressed(k, Keys.NumPad4)) && NetCanControlTime && _debugAi && _replay == null)
        {
            _speed = 64;
            _paused = false;
        }
        if (Pressed(k, Keys.Tab))
            _map = !_map;
        if (QuickSaveKeys(k))
        {
            _kPrev = k;
            _mPrev = m;
            return;
        }
        // Ctrl + D : infos de débogage ; les touches F1 à F6 ne marchent que dans ce mode
        bool ctrlKey = k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
        // Ctrl + A : tous les pompiers sur le terrain sont choisis
        if (ctrlKey && Pressed(k, Keys.A) && !_cineOn)
        {
            _sel.Clear();
            foreach (Unit u in _session.Units.Active.Where(u => !u.IsVehicle && !u.Unconscious))
                _sel.Add(u);
        }
        if (ctrlKey && Pressed(k, Keys.D))
        {
            _debugAi = !_debugAi;
            _debugExtinguish = false;
            _debugTeleport = false;
            _debugSave = false;
            // T, O, F (toits, objets, fumée) ne marchent qu'en débogage : en sortant, tout redevient visible
            if (!_debugAi)
            {
                _speed = 1;   // vitesse du jeu : réglable seulement en débogage, revient à la normale en sortant
                _roofs = !NoRoofs;
                _objects = true;
                _smokeOn = true;
            }
            Log(_debugAi ? "Débogage : portée des pompiers (vert) et propagation des feux (orange)" : "Débogage : non");
        }
        if (_debugAi && !_netGame)
            DebugKeys(k);
        // vue FPS (touche F) : souris pour regarder, Z Q S D pour avancer, clics pour arroser et agir (OpenFDGame.Fps.cs)
        if (_fps != null)
        {
            FpsInput(k, m, dt);
            _kPrev = k;
            _mPrev = m;
            return;
        }
        HandleArrows(k, dt);
        HandleHeight(k, dt);
        UpdateFollow(k, dt);
        // écran tactile (OpenFDGame.Touch.cs) : tant qu'un doigt a la main, la souris ne fait rien
        if (TouchGame())
        {
            _kPrev = k;
            _mPrev = m;
            return;
        }
        // manette (OpenFDGame.Gamepad.cs) : tant qu'elle a la main, la souris ne fait rien
        if (PadGame(dt))
        {
            _kPrev = k;
            _mPrev = m;
            return;
        }

        // molette : zoom
        int wheel = m.ScrollWheelValue - _mPrev.ScrollWheelValue;
        if (wheel != 0)
        {
            float dy = wheel / 120f;
            if (_map)
            {
                SN.Vector2 before = ScreenToMap(m.X, m.Y);
                _mapScale *= MathF.Exp(dy * 0.15f);
                SN.Vector2 after = ScreenToMap(m.X, m.Y);
                _mapCenter += before - after;
            }
            else
                _dist = Math.Clamp(_dist * MathF.Exp(-dy * 0.12f), 300, 60000);
        }

        bool inside = m.X >= 0 && m.Y >= 0 && m.X < _winW && m.Y < _winH;
        bool shift = k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift) || k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);   // Maj ou Ctrl + clic : ajouter à la sélection
        // boutons : appui / relâchement
        bool pressL = inside && m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        bool pressR = inside && m.RightButton == ButtonState.Pressed && _mPrev.RightButton == ButtonState.Released;
        // mini-carte : prend les clics faits sur elle
        // débogage (F5) : ce clic téléporte les unités choisies (en cercle autour du point, chacune sur une case libre)
        if (pressL && _debugTeleport)
        {
            _debugTeleport = false;
            pressL = false;
            if (Ground(m.X, m.Y) is { } at)
            {
                List<Unit> who = _sel.Where(u => !u.Destroyed && !u.OnBoard && u.OnLadder == null).ToList();
                for (int i = 0; i < who.Count; i++)
                {
                    Unit u = who[i];
                    float ang = i * MathF.Tau / Math.Max(1, who.Count);
                    SN.Vector2 p = i == 0 ? at : at + new SN.Vector2(MathF.Cos(ang), MathF.Sin(ang)) * (u.IsVehicle ? 500 : 120);
                    u.Target = null;
                    u.Opening = null;
                    u.Stairs = null;
                    u.GoTo = null;
                    _session.Units.Teleport(u, _session.Units.Paths.Walkable(p));
                }
                Log($"Débogage : {who.Count} unité(s) téléportée(s)");
            }
        }
        // débogage (F6) : ce clic sauve le civil visé (compté comme sauvé, il disparaît sans aller à l'ambulance)
        if (pressL && _debugSave)
        {
            _debugSave = false;
            pressL = false;
            if (CivilianAt(m.X, m.Y) is { } sc && _session.Units.DebugSave(sc))
                Log($"Débogage : {sc.Name} sauvé");
            else
                Log("Débogage : pas de civil à cet endroit");
        }
        // débogage (F4) : ce clic éteint le feu visé, sans rien sélectionner
        if (pressL && _debugExtinguish)
        {
            _debugExtinguish = false;
            pressL = false;
            if (FireAt(m.X, m.Y) is { } hp)
            {
                _session.Fire.Extinguish(hp);
                Log($"Débogage : {hp.Name} éteint");
            }
            else
                Log("Débogage : pas de feu à cet endroit");
        }
        if (pressL && PauseButtonHit(m.X, m.Y))
        {
            OpenPause();   // icône « pause » du mode tactile, cliquée à la souris
            _kPrev = k;
            _mPrev = m;
            return;
        }
        if (pressL && MuteIconHit(m.X, m.Y))
        {
            ToggleMute();   // haut-parleur barré, cliqué : le son revient
            pressL = false;
        }
        if (pressL && PreviewPress(m.X, m.Y, true))
            pressL = false;   // aperçu en bas à droite : la vue va sur l'unité
        if (pressR && PreviewPress(m.X, m.Y, false))
            pressR = false;
        if (pressL && SelectionPanelPress(m.X, m.Y))
            pressL = false;
        if (pressL && ObjButtonPress(m.X, m.Y))
            pressL = false;   // bouton « i » : panneau des objectifs
        if (pressL && ObjectivePress(m.X, m.Y))
            pressL = false;   // clic sur un objectif : la caméra va sur son repère
        if (pressL && SenseButtonPress(m.X, m.Y))
            pressL = false;   // bouton « flairer » du maître-chien
        if (pressL && MiniPress(m.X, m.Y, false))
            pressL = false;
        if (pressL && ExitIconHit(m.X, m.Y))
            pressL = false;   // icône « faire descendre » du véhicule choisi
        if (pressR && MiniPress(m.X, m.Y, true))
            pressR = false;
        if (_dragMini)
        {
            if (m.LeftButton == ButtonState.Released)
                _dragMini = false;
            else if (MiniToWorld(m.X, m.Y) is { } mw)
                MiniLook(mw);
        }
        if (pressL)
        {
            _dragL = true;
            _downX = _mx = m.X;
            _downY = _my = m.Y;
            _moved = false;
        }
        if (pressR)
        {
            _dragR = true;
            _downX = _mx = m.X;
            _downY = _my = m.Y;
            _moved = false;
        }
        if (inside && m.MiddleButton == ButtonState.Pressed && _mPrev.MiddleButton == ButtonState.Released)
        {
            _dragM = true;
            _downX = _mx = m.X;
            _downY = _my = m.Y;
            _moved = false;
        }
        if (_dragL || _dragR || _dragM)
        {
            float dx = (float)(m.X - _mx), dyy = (float)(m.Y - _my);
            _mx = m.X;
            _my = m.Y;
            if (Math.Abs(m.X - _downX) + Math.Abs(m.Y - _downY) > 4 * _scale)
                _moved = true;
            if (_moved && !_dragL)
                Drag(dx / _scale, dyy / _scale);
        }
        if (_dragM && m.MiddleButton == ButtonState.Released)
            _dragM = false;
        if (_dragL && m.LeftButton == ButtonState.Released)
        {
            // (clic de visée du bombardier d'eau : pris par AirTargetInput)
            if (_moved)
                SelectBox(_downX, _downY, m.X, m.Y, shift);
            else if (!AirTargetInput(new KeyboardStateLike(false), true, false, m.X, m.Y))
            {
                DoubleClickPutDown(m.X, m.Y);
                Select(m.X, m.Y, shift);
            }
            _dragL = false;
        }
        if (_dragR && m.RightButton == ButtonState.Released)
        {
            // (clic droit pendant la visée du bombardier : annule la visée, pas d'ordre)
            if (!_moved && !AirTargetInput(new KeyboardStateLike(false), false, true, m.X, m.Y))
                CommandWithFeedback(m.X, m.Y);
            _dragR = false;
        }
        _kPrev = k;
        _mPrev = m;
    }

    private static bool CtrlDown()
    {
        KeyboardState k = Keyboard.GetState();
        return k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
    }

    // lettres : reçues comme caractères tapés, donc justes quel que soit le clavier (AZERTY, QWERTY…)
    private void OnChar(char ch)
    {
        if (EditorMode)
        {
            EditorChar(ch);
            return;
        }
        if (NetText(ch))
            return;
        // S : couper / remettre tout le son, aussi pendant les scènes du jeu
        if (IsActive && _session != null && char.ToLowerInvariant(ch) == 's' && _fps == null)
        {
            ToggleMute();
            return;
        }
        if (!IsActive || _session == null || _cineOn)
            return;
        // Maj + F : fumée (débogage) ; F : vue FPS
        if (ch == 'F' && _debugAi)
        {
            _smokeOn = !_smokeOn;
            return;
        }
        if (char.ToLowerInvariant(ch) == 'f')
        {
            ToggleFps();
            return;
        }
        // vue FPS : les lettres de déplacement (Z Q S D, W A S D) ne servent qu'à avancer
        if (_fps != null && "zqsdwa".Contains(char.ToLowerInvariant(ch)))
            return;
        switch (char.ToLowerInvariant(ch))
        {
            // toits, objets : seulement en débogage (Ctrl + D)
            case 't' when _debugAi:
                _roofs = !_roofs;
                break;
            case 'o' when _debugAi:
                _objects = !_objects;
                break;
            case 'm':
                _miniHidden = !_miniHidden;   // montrer / cacher la mini-carte
                break;
            case 'i':
                ToggleObjectives();           // comme le bouton « i » au-dessus de la mini-carte
                break;
            case 'v':
                _windSockHidden = !_windSockHidden;   // montrer / cacher la manche à air
                break;
            case 'p':
                _settings.Preview = !_settings.Preview;   // montrer / cacher la caméra aperçu (comme dans les options)
                _settings.Save();
                break;
            case 'h':
                _help = !_help;
                break;
            // D : mode défense des unités choisies (elles n'arrosent que les feux à leur portée, sans bouger d'elles-mêmes) ;
            // A : comportement normal (pas avec Ctrl : Ctrl + A choisit tout le monde, Ctrl + D le débogage)
            case 'd' when !CtrlDown():
            case 'a' when !CtrlDown():
            {
                bool on = char.ToLowerInvariant(ch) == 'd';
                List<Unit> chosen = _sel.Where(u => !u.Destroyed && (u.Nozzle != null || !u.IsVehicle)).ToList();
                foreach (Unit u in chosen.Where(u => u.Defensive != on))
                    DoDefense(u, on);
                if (chosen.Count > 0)
                    Log(on ? $"Mode défense : {chosen.Count} unité(s)" : $"Comportement normal : {chosen.Count} unité(s)");
                break;
            }
        }
    }

    /// <summary>Commandes de débogage (Ctrl + D), affichées dans le panneau de droite (clés des textes, voir HudTexts).</summary>
    private static readonly string[] DebugHelp = { "DebugSpeed", "DebugF1", "DebugF2", "DebugF3", "DebugF4", "DebugF5", "DebugF6", "DebugView" };

    // F4 : le prochain clic gauche sur un feu l'éteint ; F5 : le prochain clic gauche y téléporte les unités choisies ;
    // F6 : le prochain clic gauche sur un civil le sauve
    private bool _debugExtinguish, _debugTeleport, _debugSave;

    private void DebugKeys(KeyboardState k)
    {
        if (Pressed(k, Keys.F1))
            LoadMission(_mission, _difficulty switch { "EASY" => "NORMAL", "NORMAL" => "HARD", _ => "EASY" });   // difficulté suivante
        if (Pressed(k, Keys.F2) && _sel.Count > 0)
        {
            foreach (Unit u in _sel)
            {
                u.Stamina = u.StaminaMax;
                if (!u.IsVehicle)
                {
                    u.Destroyed = false;
                    u.DiedAt = -1;
                }
                u.Unconscious = false;
                u.CriticalWarned = false;
                if (u.IsVehicle && !u.Destroyed)
                    u.Life = u.LifeMax;
            }
            Log($"Débogage : {_sel.Count} unité(s) soignée(s) à 100 %");
        }
        if (Pressed(k, Keys.F3) && _sel.Count > 0)
        {
            int n = 0;
            foreach (Unit u in _sel.Where(u => u.Nozzle != null))
            {
                UnitManager.SetReserve(u, u.Nozzle!.ReserveMax);
                n++;
            }
            Log($"Débogage : agent rempli à 100 % pour {n} unité(s)");
        }
        if (Pressed(k, Keys.F5))
        {
            _debugTeleport = !_debugTeleport && _sel.Count > 0;
            _debugExtinguish = false;
            _debugSave = false;
            Log(_debugTeleport ? "Débogage : cliquez où téléporter les unités choisies" : _sel.Count == 0 ? "Débogage : aucune unité choisie" : "Débogage : téléportation annulée");
        }
        if (Pressed(k, Keys.F4))
        {
            _debugTeleport = false;
            _debugSave = false;
            _debugExtinguish = !_debugExtinguish;
            Log(_debugExtinguish ? "Débogage : cliquez sur un feu pour l'éteindre" : "Débogage : extinction annulée");
        }
        if (Pressed(k, Keys.F6))
        {
            _debugTeleport = false;
            _debugExtinguish = false;
            _debugSave = !_debugSave;
            Log(_debugSave ? "Débogage : cliquez sur un civil pour le sauver" : "Débogage : sauvetage annulé");
        }
    }

    // flèches du clavier : déplacent la vue (en 3D, dans la direction où regarde la caméra)
    private float _arrowShift = 4.8f;

    // largeur (pixels de la fenêtre) du bord qui fait défiler la caméra (option EdgeScroll)
    private const int EdgeBand = 2;

    private void HandleArrows(KeyboardState k, float dt)
    {
        float x = (k.IsKeyDown(Keys.Right) ? 1 : 0) - (k.IsKeyDown(Keys.Left) ? 1 : 0);
        if (_replay != null && !(k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl)))
            x = 0;   // replay : les flèches gauche et droite reculent ou avancent de 30 s (Ctrl + flèche tourne toujours la vue)
        // Ctrl + flèche droite : la caméra tourne autour du point visé dans le sens des aiguilles d'une montre ; Ctrl + gauche : en sens inverse
        if (k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl))
        {
            if (!_map)
                _yaw -= x * 1.4f * dt;
            x = 0;
        }
        float y = (k.IsKeyDown(Keys.Up) ? 1 : 0) - (k.IsKeyDown(Keys.Down) ? 1 : 0);
        // option « déplacer la caméra par la souris aux limites de l'écran » : la souris tout au bord de la fenêtre agit
        // comme la flèche de ce côté (en haut : en avant ; en bas : en arrière), même avec Ctrl enfoncé
        if (_settings.EdgeScroll && IsActive && !_dragL && !_dragM && !_dragR && !_padActive)
        {
            MouseState ms = PointerState();
            if (ms.X >= 0 && ms.Y >= 0 && ms.X < _winW && ms.Y < _winH)
            {
                if (x == 0)
                    x = ms.X <= EdgeBand ? -1 : ms.X >= _winW - 1 - EdgeBand ? 1 : 0;
                if (y == 0)
                    y = ms.Y <= EdgeBand ? 1 : ms.Y >= _winH - 1 - EdgeBand ? -1 : 0;
            }
        }
        if (x == 0 && y == 0)
            return;
        StopFollow();   // la vue change de place : le suivi caméra s'arrête
        // Maj : défilement plus rapide (options : Gameplay.ArrowShiftSpeed, 4,8 fois par défaut)
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift))
            dt *= _arrowShift;
        if (_map)
        {
            _mapCenter += new SN.Vector2(x, y) * (600 * _scale / _mapScale) * dt;
            return;
        }
        SN.Vector3 back = new SN.Vector3(MathF.Cos(_yaw), MathF.Sin(_yaw), 0);
        SN.Vector3 right = new SN.Vector3(-back.Y, back.X, 0);
        _target += (right * x - back * y) * (_dist * 0.8f) * dt;
    }

    /// <summary>
    /// Page précédente : la caméra monte tout droit, sans changer d'angle (elle regarde dans la même direction : la vue
    /// glisse vers le haut de l'écran) ; Page suivante : elle descend. Maj : plus vite (comme les flèches). Le point visé
    /// (autour duquel elle tourne et zoome) monte et descend avec elle.
    /// </summary>
    private void HandleHeight(KeyboardState k, float dt)
    {
        float up = (k.IsKeyDown(Keys.PageUp) ? 1 : 0) - (k.IsKeyDown(Keys.PageDown) ? 1 : 0);
        if (up == 0 || _map)
            return;
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift))
            dt *= _arrowShift;
        float eyeZ = _target.Z + _dist * MathF.Sin(_pitch);
        float ground = MathF.Max(0, GroundAt(_target.X, _target.Y));
        // vitesse : la moitié de la hauteur au-dessus du sol par seconde (au moins 2 m/s) ; l'œil reste à 1 m du sol au moins
        float speed = MathF.Max(200, 0.5f * (eyeZ - ground));
        float newEye = Math.Clamp(eyeZ + up * speed * dt, ground + 100, 60000);
        _target.Z += newEye - eyeZ;
    }

    private void Drag(float dx, float dy)
    {
        // axe X : la souris vers la droite fait défiler le terrain vers la gauche (demande du joueur)
        if (_map)
        {
            _mapCenter += new SN.Vector2(dx * _scale / _mapScale, dy * _scale / _mapScale);
            return;
        }
        if (_dragM)
        {
            _yaw += dx * 0.006f * (_settings.InvertX ? -1 : 1);
            _pitch = Math.Clamp(_pitch + dy * 0.006f * (_settings.InvertY ? -1 : 1), 0.08f, 1.5f);
        }
        else
        {
            StopFollow();   // bouton droit glissé : la vue change de place, le suivi caméra s'arrête
            SN.Vector3 fwd = SN.Vector3.Normalize(new SN.Vector3(MathF.Cos(_yaw), MathF.Sin(_yaw), 0));
            SN.Vector3 right = new SN.Vector3(-fwd.Y, fwd.X, 0);
            float s = _dist * 0.0012f;
            _target += -right * dx * s - fwd * dy * s;   // bouton droit : souris à droite → la vue part à gauche
        }
    }

    // rectangle de sélection (bouton gauche glissé) : toutes les unités et véhicules dedans
    private void SelectBox(double x0, double y0, double x1, double y1, bool add)
    {
        (float ax, float ay) = Fb(Math.Min(x0, x1), Math.Min(y0, y1));
        (float bx, float by) = Fb(Math.Max(x0, x1), Math.Max(y0, y1));
        if (!add)
            _sel.Clear();
        int n = 0;
        foreach (Unit u in _session.Units.Active.Where(u => !u.Unconscious))   // un inconscient ne se choisit pas
            if (Project(u.Position + new SN.Vector3(0, 0, u.IsVehicle ? 150 : 90)) is { } p && p.X >= ax && p.X <= bx && p.Y >= ay && p.Y <= by)
            {
                _sel.Add(u);
                n++;
            }
        if (_sel.Any(u => !u.IsVehicle) && n > 0)
            _audio?.PlayAny(Enumerable.Range(1, 6).Select(i => $"VOCAL_SELECTION{i}"));
    }

    /// <summary>Rectangle en cours de tracé (pour l'affichage), ou null.</summary>
    private (float x, float y, float w, float h)? SelectionRect()
    {
        if (!_dragL || !_moved)
            return null;
        MouseState m = PointerState();
        (float ax, float ay) = Fb(Math.Min(_downX, m.X), Math.Min(_downY, m.Y));
        (float bx, float by) = Fb(Math.Max(_downX, m.X), Math.Max(_downY, m.Y));
        return (ax, ay, bx - ax, by - ay);
    }

    // position écran (pixels) d'un point du monde
    private SN.Vector2? Project(SN.Vector3 w)
    {
        if (_map)
            return MapToScreen(w.X, w.Y);
        SN.Vector4 c = SN.Vector4.Transform(new SN.Vector4(w, 1), _viewProj);
        if (c.W <= 0)
            return null;
        return new((c.X / c.W * 0.5f + 0.5f) * _fbW, (1 - (c.Y / c.W * 0.5f + 0.5f)) * _fbH);
    }

    private (float sx, float sy) Fb(double x, double y) => ((float)(x * _fbW / Math.Max(1, _winW)), (float)(y * _fbH / Math.Max(1, _winH)));
    // au doigt : des cibles plus larges qu'à la souris
    private float Tol(float px) => px * _scale * (TouchActive ? 1.6f : 1f);

    // point du sol visé (plan z = 0)
    private SN.Vector2? Ground(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        if (_map)
            return ScreenToMap(sx, sy);
        if (!SN.Matrix4x4.Invert(_viewProj, out SN.Matrix4x4 inv))
            return null;
        float nx = sx / _fbW * 2 - 1, ny = 1 - sy / _fbH * 2;
        SN.Vector4 a = SN.Vector4.Transform(new SN.Vector4(nx, ny, 0, 1), inv);
        SN.Vector4 b = SN.Vector4.Transform(new SN.Vector4(nx, ny, 1, 1), inv);
        SN.Vector3 o = new SN.Vector3(a.X, a.Y, a.Z) / a.W;
        SN.Vector3 d = new SN.Vector3(b.X, b.Y, b.Z) / b.W - o;
        if (MathF.Abs(d.Z) < 1e-6f)
            return null;
        // plancher en hauteur (FD1 Entrepot : le bureau à 15 m) : le premier sol où l'on marche que le rayon rencontre,
        // pas le sol plus bas que l'on verrait à travers (sinon un clic dans le bureau vise la cour, sous lui)
        if (FirstFloorHit(o, d) is { } floorHit)
            return floorHit;
        // le sol n'est pas toujours à la hauteur 0 (Eurotunnel : -4 m, en sous-sol) : on suit sa hauteur pas à pas
        float z = _session?.Units.GroundZ(new(_target.X, _target.Y)) ?? 0;
        SN.Vector2? hit = null;
        for (int it = 0; it < 4; it++)
        {
            float t = (z - o.Z) / d.Z;
            if (t <= 0)
                return hit;
            hit = new SN.Vector2(o.X + d.X * t, o.Y + d.Y * t);
            float nz = _session?.Units.GroundZ(hit.Value) ?? 0;
            if (MathF.Abs(nz - z) < 1)
                break;
            z = nz;
        }
        return hit;
    }

    // hauteurs extrêmes des sols où l'on marche (grille de la partie en cours) : bornes de la recherche le long du rayon
    private OpenFD.Formats.Grid? _pickGrid;
    private float _pickTop, _pickBottom;

    /// <summary>
    /// Premier point du rayon (origine o, direction d) sous le sol d'une case (case fermée : la hauteur de la grille, pas
    /// celle du dessus du décor), en descendant le rayon par pas de 25 cm à plat, puis précisé par dichotomie. null : pas de grille, ou rien
    /// rencontré entre le plus haut et le plus bas des sols ; seulement utile s'il y a un étage (plus de 3 m d'écart).
    /// </summary>
    private SN.Vector2? FirstFloorHit(SN.Vector3 o, SN.Vector3 d)
    {
        if (_session?.Grid is not { } g || d.Z >= 0)
            return null;
        if (!ReferenceEquals(_pickGrid, g))
        {
            _pickGrid = g;
            _pickTop = float.MinValue;
            _pickBottom = float.MaxValue;
            for (int k = 0; k < g.ZoneA.Length; k++)
                if (g.ZoneA[k] != 0)
                {
                    _pickTop = MathF.Max(_pickTop, g.GroundHeight[k]);
                    _pickBottom = MathF.Min(_pickBottom, g.GroundHeight[k]);
                }
        }
        if (_pickTop - _pickBottom < 300)
            return null;
        float Floor(float t)
        {
            SN.Vector2 p = new SN.Vector2(o.X + d.X * t, o.Y + d.Y * t);
            (int cx, int cy) = g.CellOf(new SN.Vector3(p, 0));
            if (!g.Inside(cx, cy))
                return float.MinValue;
            // case fermée (mur, étagère) : la hauteur de la grille, sans le dessus du décor
            return g.ZoneA[g.Index(cx, cy)] == 0 ? g.GroundHeight[g.Index(cx, cy)] : _session.Units.GroundZ(p);
        }
        float t0 = MathF.Max(0, (_pickTop + 50 - o.Z) / d.Z);
        float t1 = (_pickBottom - 50 - o.Z) / d.Z;
        if (t1 <= t0)
            return null;
        float flat = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        float step = flat > 1e-6f ? 25f / flat : (t1 - t0) / 200;
        step = MathF.Max(step, (t1 - t0) / 4000);
        float prev = t0;
        for (float t = t0; t <= t1; t += step)
        {
            if (o.Z + d.Z * t > Floor(t))
            {
                prev = t;
                continue;
            }
            float lo = prev, hi = t;
            for (int i = 0; i < 12; i++)
            {
                float mid = (lo + hi) / 2;
                if (o.Z + d.Z * mid > Floor(mid))
                    lo = mid;
                else
                    hi = mid;
            }
            return new SN.Vector2(o.X + d.X * hi, o.Y + d.Y * hi);
        }
        return null;
    }

    // double-clic (deux clics sur la même unité en moins de 0,4 s) sur une unité qui porte un civil : elle le pose au sol
    private Unit? _lastClickUnit;
    private DateTime _lastClickTime;

    private void DoubleClickPutDown(double x, double y)
    {
        Unit? u = UnitAt(x, y);
        DateTime now = DateTime.UtcNow;
        bool twice = u != null && u == _lastClickUnit && (now - _lastClickTime).TotalSeconds < 0.4;
        _lastClickUnit = twice ? null : u;
        _lastClickTime = now;
        if (twice && u!.IsCarrying && !u.Unconscious)
        {
            DoPutDown(u);
            Log($"{UnitLabel(u)} : {u.Status}");
        }
        else if (twice && u!.Hose != null && !u.Unconscious)
        {
            // option des tuyaux : il pose sa lance et son tuyau à terre, là où il est
            DoDropHose(u);
            Log($"{UnitLabel(u)} : {u.Status}");
        }
    }

    private void Select(double x, double y, bool add)
    {
        Unit? best = UnitAt(x, y);
        if (best is { Unconscious: true })
            return;   // pompier ou médecin inconscient : ne se choisit pas (clic droit dessus : le ranimer)
        if (!add)
            _sel.Clear();
        if (best != null)
        {
            if (add && _sel.Contains(best))
                _sel.Remove(best);
            else
                _sel.Add(best);
            if (!best.IsVehicle && _sel.Contains(best))
                _audio?.PlayAny(Enumerable.Range(1, 6).Select(i => $"VOCAL_SELECTION{i}"));
        }
    }

    // clic droit : les unités choisies vont au point visé, ou agissent sur ce qui est visé
    private void Command(double x, double y)
    {
        if (_sel.Count == 0)
            return;
        // Ctrl + clic droit, médecin choisi : il va soigner le pompier (lui-même compris) ou le civil visé, où qu'il soit
        if (CareTarget(x, y) is { } care)
        {
            DoTreat(care.medic, care.unit, care.civilian);
            Log($"{UnitLabel(care.medic)} : {care.medic.Status}");
            return;
        }
        // collègue inconscient (backdraft) : le pompier choisi le plus proche va le ranimer
        if (UnitAt(x, y) is { Unconscious: true, Destroyed: false } victim)
        {
            Unit? who = _sel.Where(u => !u.IsVehicle && !u.Unconscious && u != victim).OrderBy(u => SN.Vector3.Distance(u.Position, victim.Position)).FirstOrDefault();
            if (who != null)
            {
                DoRevive(who, victim);
                Log($"{UnitLabel(who)} : {who.Status}");
            }
            return;
        }
        Civilian? civ = CivilianAt(x, y);
        if (civ != null)
        {
            Unit? who = _sel.Where(u => !u.IsVehicle).OrderBy(u => civ.State == CivilianState.Unconscious && !u.CanHeal ? 1 : 0).FirstOrDefault();
            if (who != null)
            {
                DoFetch(who, civ);
                Log($"{UnitLabel(who)} : {who.Status}");
            }
            else if (LedgeTruck(new SN.Vector2(civ.Position.X, civ.Position.Y)) is { } ct)
            {
                // civil en haut d'un lieu sans fenêtre (Stadium : le haut des gradins) : le camion échelle y dresse son échelle
                DoLedge(ct, new SN.Vector2(civ.Position.X, civ.Position.Y));
                Log($"{UnitLabel(ct)} : {ct.Status}");
            }
            return;
        }
        Unit? veh = _sel.Any(u => !u.IsVehicle) ? VehicleAt(x, y) : null;
        // voiture civile : une unité à pied y monte (Ctrl + clic droit), puis on la conduit comme un véhicule de pompiers
        bool carCtrl = CtrlHeld() || _fps != null;   // vue FPS : clic droit seul
        uint? car = carCtrl && veh == null && _sel.Any(u => !u.IsVehicle && !u.Unconscious && !u.OnBoard) ? CivilianCarAt(x, y) : null;
        if (car != null || (carCtrl && veh is { IsCivilianCar: true }))
        {
            Unit? driver = _sel.Where(u => !u.IsVehicle && !u.Unconscious && !u.OnBoard && !u.IsCarrying)
                .OrderBy(u => SN.Vector3.Distance(u.Position, veh?.Position ?? _session.Explosions.ById[car!.Value].Position)).FirstOrDefault();
            if (driver == null)
            {
                _ignoredOrder = true;
                return;
            }
            if (veh is { } taken && taken.Passengers.Count >= taken.Seats)
            {
                Log("Ce véhicule n'a plus de place");
                return;
            }
            DoTakeCar(driver, car ?? (uint)veh!.Id);
            Log($"{UnitLabel(driver)} : {driver.Status}");
            return;
        }
        if (veh != null)
        {
            List<Unit> walkers = _sel.Where(u => !u.IsVehicle && !u.Unconscious).ToList();
            if (CtrlHeld() || _fps != null)
            {
                // Ctrl + clic droit (vue FPS : clic droit seul) : monter à bord
                if (veh.Seats <= 0)
                {
                    Log("Ce véhicule n'a pas de place");
                    return;
                }
                // un pompier qui porte un civil sur son dos refuse de monter à bord
                List<Unit> carriers = walkers.Where(u => u.IsCarrying).ToList();
                if (carriers.Count > 0)
                    RefuseCarrying(carriers);
                walkers.RemoveAll(u => u.IsCarrying);
                if (walkers.Count == 0)
                {
                    _ignoredOrder = true;   // ni repère, ni « bien reçu » : seule la voix du refus
                    return;
                }
                foreach (Unit u in walkers)
                    DoBoard(u, veh);
                Log($"{walkers.Count} pompier(s) vont monter à bord ({veh.Seats - veh.Passengers.Count} place(s) libre(s))");
                return;
            }
            // clic droit : aller au véhicule (y déposer les civils qui suivent, s'y recharger en eau)
            foreach (Unit u in walkers)
                DoGoToVehicle(u, veh);
            Log(veh.IsAmbulance && walkers.Any(u => _session.Units.Civilians.Any(c => c.Leader == u)) ? "Direction l'ambulance"
                : veh.ResupplyPower > 0 ? "Direction le camion pour remplir l'eau" : "Direction le véhicule");
            return;
        }
        if (WaterReelAt(x, y) is { } reel && _sel.Any(u => !u.IsVehicle && u.Nozzle != null && !u.Unconscious))
        {
            // enrouleur de tuyau : les pompiers choisis y vont remplir leur réserve
            List<Unit> fillers = _sel.Where(u => !u.IsVehicle && u.Nozzle != null && !u.Unconscious).ToList();
            foreach (Unit u in fillers)
                DoGoToReel(u, reel);
            Log("Direction l'enrouleur pour remplir l'eau");
            return;
        }
        if (HosesOn && SupplyAt(x, y) is { } sp && _sel.Any(u => !u.IsVehicle && !u.Unconscious))
        {
            // bouche d'incendie (ou lac) : le pompier choisi le plus proche va y brancher un tuyau (il doit en tenir un),
            // ou la débrancher si elle l'est déjà (option des tuyaux)
            Unit? who = _sel.Where(u => _session.Units.CanGoToSupply(u, sp)).OrderBy(u => SN.Vector3.Distance(u.Position, sp.Position)).FirstOrDefault();
            if (who == null)
            {
                _audio?.Play("VOCAL_NO_SKILLS_FOR_THIS_ACTION");
                _ignoredOrder = true;
                Log(Hud("HudNoHose"));
                return;
            }
            DoGoToSupply(who, sp);
            Log($"{UnitLabel(who)} : {who.Status}");
            return;
        }
        if (GrappleAt(x, y) is { } gp)
        {
            // flèche jaune du grappin : le scout va au pied du mur et passe de l'autre côté
            Unit? who = _sel.Where(u => u.CanGrapple && !u.Unconscious).OrderBy(u => SN.Vector3.Distance(u.Position, gp.Top)).FirstOrDefault();
            if (who == null)
            {
                Log("Il faut un pompier avec un grappin (scout)");
                _audio?.Play("VOCAL_NO_SKILLS_FOR_THIS_ACTION");
                return;
            }
            DoGrapple(who, gp);
            Log($"{UnitLabel(who)} : {who.Status}");
            return;
        }
        if (UsableAt(x, y) is { } obj)
        {
            // objet utilisable (armoire électrique…) ou à réparer : le technicien d'abord pour une réparation
            Unit? who = _sel.Where(u => _session.Units.CanWorkOn(u, obj)).OrderBy(u => obj.CanBeRepaired && u.CanRepair ? 0 : 1)
                .ThenBy(u => SN.Vector3.Distance(u.Position, obj.Position)).FirstOrDefault();
            if (who == null)
            {
                Log(obj.CanBeRepaired && !obj.CanBeUsed ? "Il faut un technicien pour réparer cela" : "Aucun pompier choisi ne peut utiliser cet objet");
                // refus dit à voix haute, sans repère ni « bien reçu » (comme le jeu : bombe ou armoire à réparer sans technicien)
                _audio?.Play("VOCAL_NO_SKILLS_FOR_THIS_ACTION");
                _ignoredOrder = true;
                return;
            }
            DoUse(who, obj);
            Log($"{UnitLabel(who)} : {who.Status}");
            return;
        }
        if (OpeningAt(x, y) is { } door)
        {
            // portail à découper : le désincarcérateur choisi (les autres n'y peuvent rien)
            if (door.Extricate && door.State != OpeningState.Broken)
            {
                Unit? cutter = _sel.FirstOrDefault(u => u.CanExtricate && !u.Unconscious) ?? _sel.FirstOrDefault(u => !u.IsVehicle);
                if (cutter != null)
                {
                    DoOpening(cutter, door);
                    Log($"{UnitLabel(cutter)} : {cutter.Status}");
                }
                return;
            }
            // débris : le bulldozer choisi va les dégager à coups de pelle
            if (door.Demolish && _sel.FirstOrDefault(u => u.CanDemolish && !u.Destroyed) is { } dozer)
            {
                DoOpening(dozer, door);
                Log($"{UnitLabel(dozer)} : {dozer.Status}");
                return;
            }
            // fenêtre d'étage : le camion échelle choisi va dresser son échelle devant ; les pompiers choisis y montent ensuite
            if (_session.Units.IsHighWindow(door) && _sel.FirstOrDefault(u => u.IsAerial && !u.Destroyed) is { } aerial)
            {
                DoLadder(aerial, door);
                Log($"{UnitLabel(aerial)} : {aerial.Status}");
                if (_session.Units.LadderAt(door) == null)
                    return;
            }
            bool wantBreak = door.Breakable && (door.IsWindow || door.State == OpeningState.Closed);
            // casser une porte ou une fenêtre : pas un pompier qui porte un civil sur son dos
            List<Unit> able = _sel.Where(u => !u.IsVehicle && !(wantBreak && u.IsCarrying)).ToList();
            Unit? who = able.Where(u => wantBreak && u.CanBreak || door.Usable && u.CanUse)
                .OrderBy(u => wantBreak && u.CanBreak ? 0 : 1).FirstOrDefault() ?? able.FirstOrDefault();
            if (who == null && wantBreak && _sel.Any(u => !u.IsVehicle && u.IsCarrying))
            {
                RefuseCarrying(_sel.Where(u => !u.IsVehicle && u.IsCarrying).ToList());
                _ignoredOrder = true;   // ni repère, ni « bien reçu » : seule la voix du refus
                return;
            }
            if (who != null)
            {
                DoOpening(who, door);
                Log($"{UnitLabel(who)} : {who.Status}");
            }
            return;
        }
        // haut lieu sans fenêtre (le haut des gradins de Stadium) : le camion échelle choisi y dresse son échelle
        if (Ground(x, y) is { } lg && LedgeTruck(lg) is { } lt)
        {
            // clic sur le balcon ou l'appui d'une fenêtre d'étage (à côté de son centre) : l'échelle va devant la fenêtre
            if (_session.Units.HighWindowNear(lg) is { } near)
            {
                DoLadder(lt, near);
                Log($"{UnitLabel(lt)} : {lt.Status}");
                return;
            }
            DoLedge(lt, lg);
            Log($"{UnitLabel(lt)} : {lt.Status}");
            return;
        }
        // vue FPS : les feux s'arrosent au clic gauche, et le clic droit ne fait pas marcher (Z Q S D)
        if (_fps != null)
        {
            _ignoredOrder = true;
            return;
        }
        // option des tuyaux : bout d'un tuyau à terre : le pompier choisi sans tuyau le plus proche va le reprendre
        if (HoseEndAt(x, y) is { } loose && _sel.Where(u => UnitManager.NeedsHose(u) && u.Hose == null && !u.Unconscious)
                .OrderBy(u => SN.Vector3.Distance(u.Position, loose.End)).FirstOrDefault() is { } picker)
        {
            DoPickHose(picker, loose);
            Log($"{UnitLabel(picker)} : {picker.Status}");
            return;
        }
        HotPoint? fire = FireAt(x, y);
        if (fire != null)
        {
            // option des tuyaux : un pompier sans tuyau n'a pas d'eau : « pas cette compétence »
            List<Unit> dry = _sel.Where(u => u.Nozzle != null && !UnitManager.HasHoseWater(u)).ToList();
            if (dry.Count > 0 && dry.Count == _sel.Count(u => u.Nozzle != null))
            {
                _audio?.Play("VOCAL_NO_SKILLS_FOR_THIS_ACTION");
                _ignoredOrder = true;
                Log(Hud("HudNoHose"));
                return;
            }
            int n = 0;
            // ceux qui arrosent déjà ce feu ne font rien (ni déplacement, ni voix) ; si ce sont tous, l'ordre est ignoré
            List<Unit> already = _sel.Where(u => u.Nozzle != null && u.Target == fire && !u.Moving && u.Path.Count == 0).ToList();
            if (already.Count > 0 && already.Count == _sel.Count(u => u.Nozzle != null))
            {
                _ignoredOrder = true;
                return;
            }
            foreach (Unit u in _sel.Where(u => u.Nozzle != null && !already.Contains(u) && UnitManager.HasHoseWater(u)))
            {
                DoAttack(u, fire);
                n++;
            }
            Log(n > 0 ? $"{n} unité(s) envoyée(s) sur {fire.Name}" : "Ces unités ne peuvent pas éteindre un feu");
            return;
        }
        // icône verte d'un escalier : tous les pompiers choisis y vont et le prennent (pas de dispersion en cercle autour)
        if (StairIconAt(x, y) is { } stair)
        {
            foreach (Unit u in _sel.Where(u => !u.IsVehicle))
                if (!DoOrder(u, stair))
                    Log($"{UnitLabel(u)} : {u.Status}");
            return;
        }
        if (Ground(x, y) is not { } g)
            return;
        MoveSelection(g);
    }

    /// <summary>
    /// Icône d'escalier visée par le curseur : la plus proche à l'écran (à moins de 45 pixels de son centre, un peu au-dessus
    /// du plancher, où elle est dessinée), sinon celle près du point du sol visé. Rend la position de l'icône.
    /// </summary>
    private SN.Vector2? StairIconAt(double x, double y)
    {
        if (_session == null)
            return null;
        SN.Vector2? best = null;
        float bd = Tol(45);
        foreach (SN.Vector3 e in _session.Units.UsableTeleportEnds())
        {
            // l'icône (et son pied) : le clic peut tomber sur l'une ou l'autre selon l'angle de la caméra
            foreach (float up in new[] { 0f, 60f })
                if (Project(e + new SN.Vector3(0, 0, up)) is { } s && SN.Vector2.Distance(s, new SN.Vector2((float)x, (float)y)) < bd)
                {
                    bd = SN.Vector2.Distance(s, new SN.Vector2((float)x, (float)y));
                    best = new SN.Vector2(e.X, e.Y);
                }
        }
        if (best != null)
            return best;
        if (Ground(x, y) is { } p && _session.Units.TeleportEndNear(p))
            return p;
        return null;
    }

    /// <summary>Ordre refusé : ces pompiers portent un civil sur leur dos (voix « VOCAL_CARRYING_VICTIM »).</summary>
    private void RefuseCarrying(List<Unit> carriers)
    {
        Log(carriers.Count == 1 ? $"{UnitLabel(carriers[0])} porte un civil : ordre refusé" : $"{carriers.Count} pompiers portent un civil : ordre refusé");
        _audio?.Play("VOCAL_CARRYING_VICTIM");
    }

    // les unités choisies vont au point g (pompiers en cercle autour, véhicules côte à côte)
    private void MoveSelection(SN.Vector2 g)
    {
        int i = 0;
        foreach (Unit u in _sel.Where(u => !u.IsVehicle))
        {
            float a = i * 2.39996f, r = i == 0 ? 0 : 120 + 40 * MathF.Sqrt(i);
            SN.Vector2 spot = g + new SN.Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            // à l'étage (ou sur un toit) : chacun reste au niveau du point visé ; un décalage qui tomberait dans la rue, ou
            // dont la case libre la plus proche y est, est rapproché du point visé (sinon le pompier redescend aussitôt)
            for (int k = 1; k <= 3 && !SameFloor(g, spot); k++)
                spot = g + new SN.Vector2(MathF.Cos(a), MathF.Sin(a)) * r * (1 - k / 3f);
            if (!DoOrder(u, spot))
                Log($"{UnitLabel(u)} : {u.Status}");
            i++;
        }
        // véhicules : côte à côte, en gardant leur gabarit
        int j = 0;
        foreach (Unit v in _sel.Where(u => u.IsVehicle))
        {
            float a = j * 2.39996f, r = j == 0 ? 0 : 450 * MathF.Sqrt(j);
            DoDrive(v, g + new SN.Vector2(MathF.Cos(a), MathF.Sin(a)) * r);
            j++;
            if (v.Status != "en route")
                Log($"{UnitLabel(v)} : {v.Status}");
        }
    }

    /// <summary>Le point b (et la case libre où l'on irait) est au même étage que le point visé a.</summary>
    private bool SameFloor(SN.Vector2 a, SN.Vector2 b) =>
        _session.Units.SameLevel(a, b) && _session.Units.SameLevel(a, _session.Units.Paths.Walkable(b));

    // civil visé : sur toute sa hauteur (de ses pieds au repère coloré au-dessus de lui), ou au sol tout près
    /// <summary>
    /// Ctrl enfoncé, un médecin choisi, la souris sur un pompier à pied (le médecin lui-même compris, inconscient ou non,
    /// pas un mort) ou sur un civil (conscient ou inconscient, pas porté) : le médecin choisi le plus proche, et sa cible.
    /// </summary>
    private (Unit medic, Unit? unit, Civilian? civilian)? CareTarget(double x, double y)
    {
        if (!CtrlHeld())
            return null;
        List<Unit> medics = _sel.Where(UnitManager.CanTreat).ToList();
        if (medics.Count == 0)
            return null;
        if (UnitAt(x, y) is { IsVehicle: false, Destroyed: false, OnBoard: false } u)
        {
            Unit medic = medics.Contains(u) ? u : medics.OrderBy(m => SN.Vector3.Distance(m.Position, u.Position)).First();
            return (medic, u, null);
        }
        if (CivilianAt(x, y) is { Carrier: null } c && c.State is CivilianState.Conscious or CivilianState.Unconscious)
            return (medics.OrderBy(m => SN.Vector3.Distance(m.Position, c.Position)).First(), null, c);
        return null;
    }

    private Civilian? CivilianAt(double x, double y)
    {
        (float csx, float csy) = Fb(x, y);
        Civilian? civ = null;
        SN.Vector2 mouse = new SN.Vector2(csx, csy);
        float cd = Tol(30) * 1.4f;
        foreach (Civilian c in _session.Units.Civilians.Where(c => !c.Hidden && (c.State == CivilianState.Conscious || c.State == CivilianState.Unconscious)))
        {
            if (Project(c.Position) is not { } a || Project(c.Position + new SN.Vector3(0, 0, 240)) is not { } b)
                continue;
            SN.Vector2 ab = b - a;
            float t = ab.LengthSquared() > 1e-3f ? Math.Clamp(SN.Vector2.Dot(mouse - a, ab) / ab.LengthSquared(), 0, 1) : 0;
            if (SN.Vector2.Distance(mouse, a + ab * t) is float d && d < cd)
            {
                cd = d;
                civ = c;
            }
        }
        if (civ == null && Ground(x, y) is { } gp)
        {
            float gd = 180;
            foreach (Civilian c in _session.Units.Civilians.Where(c => !c.Hidden && (c.State == CivilianState.Conscious || c.State == CivilianState.Unconscious)))
                if (SN.Vector2.Distance(new(c.Position.X, c.Position.Y), gp) is float d && d < gd)
                {
                    gd = d;
                    civ = c;
                }
        }
        return civ;
    }

    // véhicule visé : n'importe où sur sa carrosserie (le rayon de la souris traverse son gabarit entre le sol et le toit)
    /// <summary>Voiture civile du décor (pas encore prise) sous la souris : son numéro dans le niveau ; null : aucune.</summary>
    private uint? CivilianCarAt(double x, double y)
    {
        (float csx, float csy) = Fb(x, y);
        float vd = Tol(48);
        uint? best = null;
        List<OpenFD.Game.ExplosiveItem> cars = _session.Explosions.Items.Where(it => !it.Exploded && _session.Units.IsDrivableCar(it.Id)).ToList();
        foreach (OpenFD.Game.ExplosiveItem it in cars)
            if (Project(it.Position + new SN.Vector3(0, 0, 100)) is { } p && SN.Vector2.Distance(p, new(csx, csy)) is float d && d < vd)
            {
                vd = d;
                best = it.Id;
            }
        if (best != null)
            return best;
        // sinon une case qu'il couvre sous la souris, au sol, à mi-hauteur ou sur le toit (un long camion-citerne : n'importe
        // où sur sa carrosserie)
        if (_session.Grid is { } grid)
            foreach (float z in new[] { 300f, 150f, 0f })
                foreach (OpenFD.Game.ExplosiveItem it in cars)
                    if (RayAtZ(x, y, it.Position.Z + z) is { } gz && grid.CellOf(new SN.Vector3(gz, 0)) is var (gx, gy) && grid.Inside(gx, gy)
                        && _session.Units.Paths.ObjectCells.TryGetValue(it.Id, out List<int>? cells) && cells.Contains(grid.Index(gx, gy)))
                        return it.Id;
        // sinon le sol (ou le toit de la voiture) sous la souris, à moins de 2,5 m de son milieu
        float bd = 250;
        foreach (OpenFD.Game.ExplosiveItem it in cars)
            foreach (float z in new[] { 150f, 0f })
                if (RayAtZ(x, y, it.Position.Z + z) is { } g && SN.Vector2.Distance(g, new(it.Position.X, it.Position.Y)) is float d && d < bd)
                {
                    bd = d;
                    best = it.Id;
                }
        return best;
    }

    /// <summary>Bout d'un tuyau à terre sous la souris (option des tuyaux), ou null.</summary>
    private Hose? HoseEndAt(double x, double y)
    {
        if (_session == null || !UnitManager.EnableHoses)
            return null;
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        float best = Tol(30);
        Hose? hit = null;
        foreach (Hose h in _session.Units.Hoses.Where(h => h.State == HoseState.Dropped))
            if (Project(h.End + new SN.Vector3(0, 0, 10)) is { } p && SN.Vector2.Distance(p, m) is float d && d < best)
            {
                best = d;
                hit = h;
            }
        return hit;
    }

    /// <summary>Bouche d'incendie (ou lac, tout point de ravitaillement) sous la souris : près de son pied à l'écran, ou null.</summary>
    private SupplyPoint? SupplyAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        float best = Tol(40);
        SupplyPoint? hit = null;
        foreach (SupplyPoint sp in _session.Units.Supplies)
            foreach (float z in new[] { 0f, 50f, 100f })
                if (Project(sp.Position + new SN.Vector3(0, 0, z)) is { } p && SN.Vector2.Distance(p, m) is float d && d < best)
                {
                    best = d;
                    hit = sp;
                }
        return hit;
    }

    /// <summary>Enrouleur de tuyau sous la souris (près de son pied ou de sa hauteur à l'écran), ou null.</summary>
    private WaterReel? WaterReelAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        float best = Tol(40);
        WaterReel? hit = null;
        foreach (WaterReel r in _session.Units.WaterReels.Where(_session.Units.WaterReelActive))
            foreach (float z in new[] { 0f, 60f, 120f })
                if (Project(r.Position + new SN.Vector3(0, 0, z)) is { } p && SN.Vector2.Distance(p, m) is float d && d < best)
                {
                    best = d;
                    hit = r;
                }
        return hit;
    }

    private Unit? VehicleAt(double x, double y)
    {
        (float csx, float csy) = Fb(x, y);
        float vd = Tol(48);
        Unit? veh = null;
        foreach (Unit v in _session.Units.Active.Where(v => v.IsVehicle))
            if (Project(v.Position + new SN.Vector3(0, 0, 150)) is { } p && SN.Vector2.Distance(p, new(csx, csy)) is float d && d < vd)
            {
                vd = d;
                veh = v;
            }
        if (veh != null)
            return veh;
        float best = float.MaxValue;
        foreach (Unit v in _session.Units.Active.Where(v => v.IsVehicle))
            foreach (float z in new[] { 300f, 200f, 100f, 0f })
                if (RayAtZ(x, y, v.Position.Z + z) is { } g && _session.Units.VehicleContains(v, g, 30))
                {
                    float d = SN.Vector2.Distance(g, new(v.Position.X, v.Position.Y));
                    if (d < best)
                    {
                        best = d;
                        veh = v;
                    }
                    break;
                }
        return veh;
    }

    // point visé sur le plan horizontal de hauteur z
    private SN.Vector2? RayAtZ(double x, double y, float z)
    {
        (float sx, float sy) = Fb(x, y);
        if (_map)
            return ScreenToMap(sx, sy);
        if (!SN.Matrix4x4.Invert(_viewProj, out SN.Matrix4x4 inv))
            return null;
        float nx = sx / _fbW * 2 - 1, ny = 1 - sy / _fbH * 2;
        SN.Vector4 a = SN.Vector4.Transform(new SN.Vector4(nx, ny, 0, 1), inv);
        SN.Vector4 b = SN.Vector4.Transform(new SN.Vector4(nx, ny, 1, 1), inv);
        SN.Vector3 o = new SN.Vector3(a.X, a.Y, a.Z) / a.W;
        SN.Vector3 d = new SN.Vector3(b.X, b.Y, b.Z) / b.W - o;
        if (MathF.Abs(d.Z) < 1e-6f)
            return null;
        float t = (z - o.Z) / d.Z;
        return t > 0 ? new SN.Vector2(o.X + d.X * t, o.Y + d.Y * t) : null;
    }

    private Unit? UnitAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        Unit? best = null;
        float bd = Tol(28);
        foreach (Unit u in _session.Units.Active)
            // allongé (inconscient) : visé au sol, là où il est couché
            if (Project(u.Position + new SN.Vector3(0, 0, u.IsVehicle ? 150 : u.Unconscious ? 25 : 90)) is { } p && SN.Vector2.Distance(p, new(sx, sy)) is float d && d < bd * (u.Unconscious ? 1.4f : 1f))
            {
                bd = d;
                best = u;
            }
        // pas de pompier tout près du clic : un véhicule, sur toute sa carrosserie
        return best ?? VehicleAt(x, y);
    }

    // porte ou fenêtre visée : sur la hauteur du battant, ou au sol tout près (portes du rez-de-chaussée)
    // objet utilisable sous la souris : près de son pied ou de sa hauteur d'homme à l'écran
    /// <summary>
    /// Objet utilisable visible : un objet que le script a caché (ENT_SetVisibility(…, 0)) ne se propose plus à la souris
    /// (Institute : bomb84, la bombe de démonstration qui saute dans la cinématique ; la vraie est bomb19).
    /// </summary>
    private bool UsableShown(UsableObject o) => Host?.Visibility.TryGetValue(o.Id, out bool shown) != true || shown;

    private UsableObject? UsableAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        // objets sous la souris : près du pied de leur repère (pivot), ou souris sur l'emprise du modèle (le pivot peut être
        // à un bout de l'objet : générateur de Mriya) ; rang : 0 près du pivot, puis la taille de l'emprise
        List<(UsableObject o, float rank)> hits = new List<(UsableObject o, float rank)>();
        float tol = Tol(30);
        foreach (UsableObject o in _session.Units.Usables.Where(o => o.Enabled && UsableShown(o)))
        {
            if (Project(o.Position) is not { } a || Project(o.Position + new SN.Vector3(0, 0, 160)) is not { } b)
                continue;
            SN.Vector2 ab = b - a;
            float t = ab.LengthSquared() > 1e-3f ? Math.Clamp(SN.Vector2.Dot(m - a, ab) / ab.LengthSquared(), 0, 1) : 0;
            float d = SN.Vector2.Distance(m, a + ab * t);
            if (d < tol)
                hits.Add((o, d / tol));
        }
        // (pas sur un feu : le feu posé sur le générateur de Mriya doit pouvoir être arrosé avant la réparation)
        if (hits.Count == 0 && FireAt(x, y) != null)
            return null;
        if (Ground(x, y) is { } gp)
            foreach (UsableObject o in _session.Units.Usables.Where(o => o.Enabled && UsableShown(o) && Inside(gp, o.BoxMin, o.BoxMax, 40) && o.BoxMax.X - o.BoxMin.X < 3000 && o.BoxMax.Y - o.BoxMin.Y < 3000))
                if (!hits.Any(h => h.o == o))
                    hits.Add((o, 1 + (o.BoxMax.X - o.BoxMin.X) * (o.BoxMax.Y - o.BoxMin.Y) / 1e7f));
        if (hits.Count <= 1)
            return hits.Count == 1 ? hits[0].o : null;
        // plusieurs objets (Mriya : le calendrier posé sur le transformateur du hangar) : d'abord celui que les pompiers
        // choisis peuvent travailler, une réparation en premier si un technicien est choisi
        List<Unit> walkers = _sel.Where(u => !u.IsVehicle).ToList();
        bool repairer = walkers.Any(u => u.CanRepair);
        int Pref(UsableObject o) => repairer && o.CanBeRepaired && !o.Repaired ? 0 : walkers.Any(u => _session.Units.CanWorkOn(u, o)) ? 1 : 2;
        return hits.OrderBy(h => Pref(h.o)).ThenBy(h => h.rank).First().o;
    }

    // flèche du grappin visée : près du repère en haut du mur, ou de sa base
    private GrapplePoint? GrappleAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        GrapplePoint? best = null;
        float bd = Tol(34);
        foreach (GrapplePoint gp in _session.Units.Grapples)
        {
            if (Project(gp.Top + new SN.Vector3(0, 0, 60)) is not { } a || Project(gp.Top - new SN.Vector3(0, 0, 120)) is not { } b)
                continue;
            SN.Vector2 ab = b - a;
            float t = ab.LengthSquared() > 1e-3f ? Math.Clamp(SN.Vector2.Dot(m - a, ab) / ab.LengthSquared(), 0, 1) : 0;
            if (SN.Vector2.Distance(m, a + ab * t) is float d && d < bd)
            {
                bd = d;
                best = gp;
            }
        }
        return best;
    }

    /// <summary>Ouverture visible (le script peut cacher des éboulis jusqu'à l'effondrement).</summary>
    private bool ShownOpening(Opening o) => (Host?.Visibility.TryGetValue(o.Id, out bool v) != true || v) && !_session.Units.WaitsForScript(o);

    /// <summary>Objet à découper sous la souris : son icône de scie (à l'écran), ou une case de la grille qu'il couvre.</summary>
    private Opening? ExtricableAt(SN.Vector2 m, double x, double y)
    {
        List<Opening> cut = _session.Units.Openings.Where(o => o.Extricate && o.State != OpeningState.Broken && ShownOpening(o)).ToList();
        foreach (Opening o in cut)
            if (o.SawMark is { } sm && Project(sm) is { } q && SN.Vector2.Distance(q, m) < Tol(30))
                return o;
        if (Ground(x, y) is not { } g || _session.Grid is not { } grid)
            return null;
        (int cx, int cy) = grid.CellOf(new SN.Vector3(g, 0));
        if (!grid.Inside(cx, cy))
            return null;
        int i = grid.Index(cx, cy);
        return cut.FirstOrDefault(o => o.Cells.Contains(i));
    }

    /// <summary>Camion échelle choisi, si <paramref name="p"/> est en haut d'un lieu sans fenêtre où dresser l'échelle ; sinon null.</summary>
    private Unit? LedgeTruck(SN.Vector2 p) =>
        _sel.FirstOrDefault(u => u.IsAerial && !u.Destroyed) is { } t && _session.Units.FindLedge(p, out _, out _, out _) ? t : null;

    /// <summary>Ouverture sur laquelle une unité peut agir : la casser, l'ouvrir, la dégager au bulldozer, ou son mécanisme.</summary>
    private static bool Actionable(Opening o) => o.Breakable || o.Usable || o.Demolish || o.Lever != null;

    /// <summary>Le point est-il dans l'enveloppe convexe de ces points (à l'écran) ?</summary>
    private static bool InsideHull(List<SN.Vector2> pts, SN.Vector2 m)
    {
        // enveloppe (chaîne monotone), puis le point doit être du même côté de chaque bord
        List<SN.Vector2> sorted = pts.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        static float Cross(SN.Vector2 o, SN.Vector2 a, SN.Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        List<SN.Vector2> hull = new List<SN.Vector2>();
        foreach (SN.Vector2 p in sorted)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        int lower = hull.Count + 1;
        for (int i = sorted.Count - 2; i >= 0; i--)
        {
            while (hull.Count >= lower && Cross(hull[^2], hull[^1], sorted[i]) <= 0)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(sorted[i]);
        }
        hull.RemoveAt(hull.Count - 1);
        if (hull.Count < 3)
            return false;
        for (int i = 0; i < hull.Count; i++)
            if (Cross(hull[i], hull[(i + 1) % hull.Count], m) < 0)
                return false;
        return true;
    }

    private Opening? OpeningAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        Opening? best = null;
        float bd = Tol(26);
        // fenêtre d'étage déjà cassée : le camion échelle choisi peut encore y dresser son échelle
        bool aerial = _sel.Any(u => u.IsAerial && !u.Destroyed);
        foreach (Opening o in _session.Units.Openings.Where(o => (o.State != OpeningState.Broken || _session.Units.LadderAt(o) != null
            || (aerial && o.IsWindow && o.Model != null && _session.Units.IsHighWindow(o))) && (o.OnGround || o.IsWindow) && ShownOpening(o)))
        {
            if (Project(o.Center - new SN.Vector3(0, 0, 90)) is not { } a || Project(o.Center + new SN.Vector3(0, 0, 90)) is not { } b)
                continue;
            SN.Vector2 ab = b - a;
            float t = ab.LengthSquared() > 1e-3f ? Math.Clamp(SN.Vector2.Dot(m - a, ab) / ab.LengthSquared(), 0, 1) : 0;
            if (SN.Vector2.Distance(m, a + ab * t) is float d && d < bd)
            {
                bd = d;
                best = o;
            }
        }
        // portail à mécanisme (Jail) : un petit cercle au sol, sous les rouages
        foreach (Opening o in _session.Units.Openings.Where(o => o.Lever != null && o.State != OpeningState.Broken))
        {
            SN.Vector2 lv = o.Lever!.Value;
            SN.Vector3 lp = new SN.Vector3(lv, _session.Units.GroundZ(lv) + 10);
            if (Project(lp) is not { } c || Project(lp + new SN.Vector3(110, 0, 0)) is not { } e)
                continue;
            float rr = MathF.Max(Tol(14), SN.Vector2.Distance(c, e));
            if (SN.Vector2.Distance(c, m) < rr)
                return o;
        }
        // grand portail sans mécanisme : tout le modèle est cliquable, du sol jusqu'à 3 m (la forme du portail vue à
        // l'écran, pas le rectangle qui l'entoure : un long portail vu en biais couvrirait le sol devant lui). Un portail
        // sur lequel personne ne peut rien (Mriya : la porte du hangar, ouverte par un interrupteur) n'est pas cliquable.
        if (best == null)
            foreach (Opening o in _session.Units.Openings.Where(o => o.Lever == null && o.OnGround && !o.IsWindow && o.State != OpeningState.Broken && Actionable(o) && o.BoxMax.X - o.BoxMin.X + o.BoxMax.Y - o.BoxMin.Y > 400))
            {
                List<SN.Vector2> corners = new List<SN.Vector2>(8);
                foreach (float cx in new[] { o.BoxMin.X, o.BoxMax.X })
                    foreach (float cy in new[] { o.BoxMin.Y, o.BoxMax.Y })
                        foreach (float cz in new[] { o.Center.Z - 100, o.Center.Z + 200 })
                            if (Project(new SN.Vector3(cx, cy, cz)) is { } q)
                                corners.Add(q);
                if (corners.Count == 8 && InsideHull(corners, m))
                {
                    best = o;
                    break;
                }
            }
        // objet à découper (Stadium : les tuyaux, les éboulis de la scène) : son icône de scie, ou une case qu'il couvre
        best ??= ExtricableAt(m, x, y);
        if (best == null && Ground(x, y) is { } g)
        {
            float gd = 90;
            foreach (Opening o in _session.Units.Openings.Where(o => o.OnGround && !o.IsWindow && o.State != OpeningState.Broken && ShownOpening(o) && Actionable(o)))
                if (SN.Vector2.Distance(new(o.Center.X, o.Center.Y), g) is float d && d < gd)
                {
                    gd = d;
                    best = o;
                }
        }
        return best;
    }

    // feu visé : on vise n'importe où sur la hauteur des flammes, ou au sol tout près du feu
    private HotPoint? FireAt(double x, double y)
    {
        (float sx, float sy) = Fb(x, y);
        SN.Vector2 m = new SN.Vector2(sx, sy);
        HotPoint? best = null;
        float bd = Tol(45);
        foreach (HotPoint h in _session.Fire.HotPoints.Where(h => h.IsBurning))
        {
            float k = Math.Min(1, h.Intensity / h.Class.IntensityMax), top = 120 + 380 * k;
            if (Project(h.Position) is not { } a || Project(h.Position + new SN.Vector3(0, 0, top)) is not { } b)
                continue;
            SN.Vector2 ab = b - a;
            float t = ab.LengthSquared() > 1e-3f ? Math.Clamp(SN.Vector2.Dot(m - a, ab) / ab.LengthSquared(), 0, 1) : 0;
            float d = SN.Vector2.Distance(m, a + ab * t);
            if (d < bd)
            {
                bd = d;
                best = h;
            }
        }
        if (best == null && Ground(x, y) is { } g)
        {
            float gd = 250;
            foreach (HotPoint h in _session.Fire.HotPoints.Where(h => h.IsBurning))
                if (SN.Vector2.Distance(new(h.Position.X, h.Position.Y), g) is float d && d < gd)
                {
                    gd = d;
                    best = h;
                }
        }
        return best;
    }

    // ---- curseurs du jeu (Gfx\Textures\_cache\MouseCursors.dds, 8 par ligne ; cases de 32 × 32 dans le jeu, plus grandes
    // si la texture a été agrandie : la taille d'une case vient de la largeur de l'image) ----
    private enum Cur { Syringe = 7, Grapple = 12, Normal = 0, Unit = 1, Use = 2, Heal = 3, Axe = 4, Move = 5, Target = 8, Rescue = 3, Forbidden = 13, Enter = 14, Water = 15, Ladder = 11, HosePick = 10, Bulldozer = 20, Extricate = 16 }
    private readonly Dictionary<Cur, MouseCursor> _cursors = new();
    private readonly List<Texture2D> _cursorTex = new();
    private readonly Dictionary<Cur, Texture2D> _cursorImg = new();
    private Cur _cur = (Cur)(-1);
    private float _cursorScale;

    /// <summary>
    /// Image d'une case de MouseCursors.dds (8 cases par ligne, carrées) réduite ou agrandie à size × size pixels :
    /// chaque pixel est la moyenne des pixels de la case qu'il couvre (une texture agrandie reste nette une fois réduite).
    /// </summary>
    private static Color[] CursorCell((int w, int h, byte[] rgba) im, int index, int size)
    {
        float cell = im.w / 8f;
        int ox = (int)(index % 8 * cell), oy = (int)(index / 8 * cell), last = Math.Max(0, (int)cell - 1);
        float step = cell / size;
        Color[] px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int x0 = Math.Min(last, (int)(x * step)), y0 = Math.Min(last, (int)(y * step));
                int x1 = Math.Clamp((int)MathF.Ceiling((x + 1) * step), x0 + 1, last + 1), y1 = Math.Clamp((int)MathF.Ceiling((y + 1) * step), y0 + 1, last + 1);
                float r = 0, gr = 0, b = 0, a = 0;
                int n = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int px0 = Math.Min(im.w - 1, ox + sx), py0 = Math.Min(im.h - 1, oy + sy);
                        int o = (py0 * im.w + px0) * 4;
                        float al = im.rgba[o + 3] / 255f;
                        r += im.rgba[o] * al;   // couleurs pondérées par l'opacité : pas de liseré sombre au bord
                        gr += im.rgba[o + 1] * al;
                        b += im.rgba[o + 2] * al;
                        a += al;
                        n++;
                    }
                px[y * size + x] = a > 0 ? new Color((int)(r / a), (int)(gr / a), (int)(b / a), (int)(255 * a / n)) : Color.Transparent;
            }
        return px;
    }

    // taille des curseurs suivant l'échelle d'affichage de l'écran (200 % → 64 × 64 pixels), quelle que soit la taille des
    // cases de la texture
    private void LoadCursors()
    {
        (int w, int h, byte[] rgba)? img = _files.TryRead("Gfx\\Textures\\_cache\\MouseCursors.dds") is { } d ? Tex.DecodeDdsRgba(d) : null;
        if (img is not { } im)
            return;
        float scale = _scale;
        _cursorScale = scale;
        int size = Math.Max(16, (int)MathF.Round(32 * scale));
        foreach (MouseCursor c in _cursors.Values)
            c.Dispose();
        foreach (Texture2D t in _cursorTex)
            t.Dispose();
        _cursors.Clear();
        _cursorTex.Clear();
        _cursorImg.Clear();
        _cur = (Cur)(-1);
        foreach (Cur c in Enum.GetValues<Cur>())
        {
            Color[] px = CursorCell(im, (int)c, size);
            try
            {
                Texture2D tex = new Texture2D(GraphicsDevice, size, size);
                tex.SetData(px);
                _cursorTex.Add(tex);
                _cursorImg[c] = tex;   // aussi dessinés dans le cercle des actions du mode tactile (et sous Android, sans souris)
                if (!OperatingSystem.IsAndroid())
                    _cursors[c] = MouseCursor.FromTexture2D(tex, 0, 0);
            }
            catch (Exception e) { Console.WriteLine("Curseur : " + e.Message); }
        }
    }

    // ce que ferait un clic droit à cet endroit, d'après les unités choisies
    /// <summary>Menus, pause : le pointeur normal du système (le curseur du jeu revient en partie).</summary>
    private void MenuCursor()
    {
        if (_arrowShown)
            return;
        _arrowShown = true;
        _cur = (Cur)(-1);
        try { Mouse.SetCursor(MouseCursor.Arrow); } catch { }
    }
    private bool _arrowShown;

    /// <summary>
    /// Échelle de l'écran (100 %, 150 %…) : relue régulièrement, au menu comme en jeu. Au lancement, Windows peut donner
    /// 100 % tant que la fenêtre n'est pas encore affichée ; la bonne valeur arrive quelques images plus tard.
    /// </summary>
    private void RefreshScale()
    {
        _dpiScale = Display.Scale(Window.Handle);
        float s = _dpiScale * HudFactor;   // option « Taille du HUD » : tout l'affichage 2D (HUD, menus)
        if (MathF.Abs(s - _scale) <= 0.01f && MathF.Abs(s - _cursorScale) <= 0.01f)
            return;
        _scale = s;
        _ui.Scale = s;
        LoadCursors();
    }

    /// <summary>Option « Taille du HUD » : de 10 à 200 %, soit de 0,1 à 2.</summary>
    private float HudFactor => Math.Clamp(_settings.HudScale, 10, 200) / 100f;

    private void UpdateCursor()
    {
        _arrowShown = false;
        if (_cursors.Count == 0 || _session == null)
            return;
        MouseState ms = PointerState();
        Cur want = CursorAt(ms.X, ms.Y);
        if (want == _cur)
            return;
        _cur = want;
        try { Mouse.SetCursor(_cursors.TryGetValue(want, out MouseCursor? c) ? c : MouseCursor.Arrow); } catch { }
    }

    /// <summary>Ce que ferait un clic droit en ce point de la fenêtre (son curseur), d'après les unités choisies et Ctrl.</summary>
    private Cur CursorAt(double x, double y)
    {
        List<Unit> walkers = _sel.Where(u => !u.IsVehicle).ToList();
        Cur want = Cur.Normal;
        walkers = walkers.Where(u => !u.Unconscious).ToList();
        if (_debugSave)
            want = CivilianAt(x, y) != null ? Cur.Rescue : Cur.Normal;   // débogage (F6) : viser le civil à sauver
        else if (_debugExtinguish)
            want = Cur.Target;   // débogage (F4) : viser le feu à éteindre
        else if (_debugTeleport)
            want = Cur.Move;     // débogage (F5) : l'endroit où téléporter
        else if (MiniToWorld(x, y) != null)
            want = Cur.Normal;
        else if (CareTarget(x, y) != null)
            want = Cur.Syringe;     // Ctrl, médecin choisi : soigner ce pompier (ou lui-même) ou ce civil
        else if (_sel.Any(u => u.CanDemolish && !u.Destroyed) && OpeningAt(x, y) is { Demolish: true })
            want = Cur.Bulldozer;   // débris : le bulldozer les dégage
        else if (_sel.Any(u => u.IsAerial && !u.Destroyed) && OpeningAt(x, y) is { } hw && _session.Units.IsHighWindow(hw))
            want = Cur.Ladder;      // fenêtre d'étage : dresser l'échelle
        else if (_sel.Any(u => u.IsAerial && !u.Destroyed) && (CivilianAt(x, y) is { } lc ? (walkers.Count == 0 ? LedgeTruck(new SN.Vector2(lc.Position.X, lc.Position.Y)) : null) : Ground(x, y) is { } lp ? LedgeTruck(lp) : null) != null)
            want = Cur.Ladder;      // haut lieu sans fenêtre : dresser l'échelle
        else if (walkers.Count > 0 && StairIconAt(x, y) != null)
            want = Cur.Enter;       // icône d'escalier : y entrer (il ressort par l'autre)
        else if (walkers.Count == 0)
            want = UnitAt(x, y) != null ? Cur.Unit : Cur.Normal;
        else if (GrappleAt(x, y) != null)
            want = walkers.Any(u => u.CanGrapple) ? Cur.Grapple : Cur.Forbidden;
        else if (UnitAt(x, y) is { Unconscious: true, Destroyed: false })
            want = Cur.Heal;   // pompier ou médecin inconscient : le ranimer
        else if (CivilianAt(x, y) is { } civ)
            want = civ.State == CivilianState.Unconscious && walkers.Any(u => u.CanHeal) ? Cur.Heal : Cur.Rescue;   // inconscient : le médecin le soigne, un pompier le porte
        else if (CtrlHeld() && walkers.Any(u => !u.OnBoard && !u.IsCarrying) && CivilianCarAt(x, y) != null)
            want = Cur.Enter;   // Ctrl : véhicule civil pas encore pris (CivilianCars.cs) : un pompier y monte
        else if (VehicleAt(x, y) is { } v)
            want = CtrlHeld() ? (v.Seats > 0 ? Cur.Enter : Cur.Forbidden)
                : v.IsAmbulance ? Cur.Heal   // ambulance : soins (Ctrl : y monter)
                : v.ResupplyPower > 0 && walkers.Any(u => u.Nozzle != null) ? Cur.Water : Cur.Move;
        else if (HoseEndAt(x, y) != null && walkers.Any(u => UnitManager.NeedsHose(u) && u.Hose == null))
            want = Cur.HosePick;   // option des tuyaux : reprendre le tuyau à terre
        else if (WaterReelAt(x, y) != null && walkers.Any(u => u.Nozzle != null))
            want = Cur.Water;   // enrouleur de tuyau : remplir sa réserve
        else if (HosesOn && walkers.Count > 0 && SupplyAt(x, y) is { } spc)
            want = walkers.Any(u => _session.Units.CanGoToSupply(u, spc)) ? Cur.Water : Cur.Forbidden;   // bouche : brancher (avec un tuyau) ou débrancher
        else if (UsableAt(x, y) is { } uo)
            want = walkers.Any(u => _session.Units.CanWorkOn(u, uo)) ? Cur.Use : Cur.Forbidden;
        else if (OpeningAt(x, y) is { } o)
        {
            bool brk = o.Breakable && o.State != OpeningState.Broken && (o.IsWindow || o.State == OpeningState.Closed);
            bool ladder = _session.Units.LadderAt(o) != null && walkers.Any(u => u.CanLadder);
            want = o.Extricate ? (walkers.Any(u => u.CanExtricate) ? Cur.Extricate : Cur.Forbidden)   // portail : le désincarcérateur
                : o.Demolish ? Cur.Forbidden   // débris : seul le bulldozer
                : brk && walkers.Any(u => u.CanBreak) ? Cur.Axe
                : ladder ? Cur.Ladder           // échelle dressée devant la fenêtre ouverte : y monter
                : o.Usable && walkers.Any(u => u.CanUse) ? Cur.Use : Cur.Forbidden;
        }
        else if (FireAt(x, y) != null)
            want = walkers.Any(u => u.Nozzle != null) ? Cur.Target : Cur.Forbidden;
        else if (UnitAt(x, y) != null)
            want = Cur.Unit;
        return want;
    }
}
