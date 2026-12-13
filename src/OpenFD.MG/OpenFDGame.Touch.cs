using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using OpenFD.Game;
using SN = System.Numerics;

namespace OpenFD.MG;

// Écran tactile (option « Utiliser l'écran tactile », onglet « Commandes ») : les doigts lus dans SDL (Touch.cs).
// Règle générale : rien ne se passe quand le doigt se pose, tout se passe quand il se lève.
//  • menus : le doigt est une souris dont le clic part au lever du doigt ; glisser fait défiler (comme la molette) ;
//  • en jeu :
//    – toucher une unité : elle seule est choisie ; un doigt posé n'importe où et un deuxième qui touche une unité :
//      elle s'ajoute au choix ;
//    – toucher ailleurs : l'ordre du clic droit (aller, éteindre, casser la porte…) ;
//    – toucher un véhicule, des pompiers étant choisis : les ordres possibles en cercle (recharger en eau, monter à bord…) ;
//    – appui d'une seconde : toutes les actions possibles à 2 m autour du doigt, en cercle (la hache, l'échelle…) ;
//    – glisser un doigt : déplacer la vue ; deux doigts : pincer pour le zoom, tourner pour la rotation, monter ou
//      descendre ensemble pour l'inclinaison ; sur la mini-carte : la vue suit le doigt ;
//    – icône « pause » en haut à droite.
// La souris et le clavier marchent toujours : la souris reprend la main une demi-seconde après le dernier doigt.
public sealed partial class OpenFDGame
{
    private sealed class Finger
    {
        public long Id;
        public float X, Y, StartX, StartY, FrameX, FrameY;   // fenêtre (pixels) ; FrameX/Y : position à l'image précédente
        public double Start;
        public bool Moved;     // a glissé : ni toucher, ni appui long
        public bool Used;      // déjà pris (appui long, deux doigts, mini-carte) : rien au lever
        public bool Others;    // un autre doigt était posé pendant ce toucher
        public bool Classified, OnMini;
    }

    private readonly Dictionary<long, Finger> _fingers = new();
    private double _touchClock, _touchLast = -10;
    private (float x, float y, bool others)? _tap;   // doigt levé à cette image (toucher, sans glisser)
    private bool _doubleTap;                         // deuxième toucher rapide au même endroit, à cette image
    private double _lastTapAt = -10;
    private float _lastTapX, _lastTapY;
    private const double DoubleTapTime = 0.4;        // secondes au plus entre les deux touchers
    private bool _touchBack;                         // menus : deux doigts touchent ensemble l'écran → retour (comme Échap)
    private bool _pairTapOk;                         // les doigts posés depuis le premier n'ont fait que toucher (ni glisser, ni rester)
    private const double PairTapTime = 0.6;          // secondes au plus pour chaque doigt du toucher à deux doigts
    private bool _vClick;                            // clic de la souris « virtuelle » à cette image (lever du doigt)
    private float _vX, _vY;
    private int _vWheel;                             // molette « virtuelle » (glisser dans les menus), ajoutée à la vraie
    private float _vWheelRest;
    private bool _touchCtrl;                         // ordre donné comme avec Ctrl (monter à bord, soigner un pompier…)

    private const double LongPress = 1.0;            // appui long : une seconde
    private const float RadialRange = 200;           // appui long : actions à 2 m autour du doigt

    private bool TouchOn => (TouchWanted || Environment.GetEnvironmentVariable("FD3_TOUCHER") != null) && !EditorMode;

    /// <summary>Jouer au doigt : l'option, s'il y a un écran tactile ; sous Android, toujours.</summary>
    private bool TouchWanted => (_settings.TouchScreen && TouchAvailable) || AppPlatform.Mobile;

    /// <summary>Un écran tactile est là (demandé une fois au système).</summary>
    private static bool TouchAvailable => _touchAvailable ??= TouchScreen.Available();
    private static bool? _touchAvailable;

    /// <summary>Le tactile a la main : un doigt est posé, ou s'est levé il y a moins d'une demi-seconde.</summary>
    private bool TouchActive => TouchOn && (_fingers.Count > 0 || _touchClock - _touchLast < 0.5);

    /// <summary>Ctrl enfoncé, ou ordre tactile « comme avec Ctrl » (choisi dans le cercle des actions).</summary>
    private bool CtrlHeld()
    {
        KeyboardState k = Keyboard.GetState();
        return _touchCtrl || k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
    }

    /// <summary>
    /// La souris vue par le jeu : la vraie, ou, quand le tactile a la main, une souris « virtuelle » au dernier doigt, dont
    /// le bouton gauche n'est enfoncé que pendant l'image où le doigt se lève. La molette du glisser s'ajoute toujours.
    /// </summary>
    private MouseState PointerState()
    {
        MouseState r = Mouse.GetState();
        if (!TouchActive)
            return _vWheel == 0 ? r : new MouseState(r.X, r.Y, r.ScrollWheelValue + _vWheel, r.LeftButton, r.MiddleButton, r.RightButton, r.XButton1, r.XButton2);
        return new MouseState((int)_vX, (int)_vY, r.ScrollWheelValue + _vWheel, _vClick ? ButtonState.Pressed : ButtonState.Released,
            ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
    }

    /// <summary>Début de chaque image : les doigts posés, déplacés, levés depuis la précédente.</summary>
    private void TouchFrame(float dt)
    {
        _touchClock += dt;
        _tap = null;
        _doubleTap = false;
        _touchBack = false;
        _vClick = false;
        List<TouchScreen.Event> events = TouchScreen.Drain();
        TouchTestHooks(events);
        if (!TouchOn)
        {
            _fingers.Clear();
            return;
        }
        bool inGame = !_menu && _session != null && !EditorMode;
        float slop = 14 * _scale;   // un doigt bouge toujours un peu : au-delà, c'est un glisser
        foreach (TouchScreen.Event e in events)
        {
            float px = Math.Clamp(e.X, 0, 1) * _winW, py = Math.Clamp(e.Y, 0, 1) * _winH;
            _touchLast = _touchClock;
            switch (e.Kind)
            {
                case TouchScreen.Kind.Down:
                    if (_fingers.Count == 0)
                        _pairTapOk = true;   // nouveau geste
                    foreach (Finger o in _fingers.Values)
                        o.Others = true;
                    _fingers[e.Finger] = new Finger { Id = e.Finger, X = px, Y = py, StartX = px, StartY = py, FrameX = px, FrameY = py, Start = _touchClock, Others = _fingers.Count > 0 };
                    if (_fingers.Count == 1)
                        (_vX, _vY) = (px, py);
                    break;
                case TouchScreen.Kind.Move:
                    if (!_fingers.TryGetValue(e.Finger, out Finger? f))
                        break;
                    float oldY = f.Y;
                    f.X = px;
                    f.Y = py;
                    if (MathF.Abs(px - f.StartX) + MathF.Abs(py - f.StartY) > slop)
                        f.Moved = true;
                    if (_fingers.Count == 1)
                    {
                        (_vX, _vY) = (px, py);
                        // menus : glisser fait défiler les listes, comme la molette
                        if (!inGame && f.Moved)
                        {
                            _vWheelRest += (py - oldY) * 2.5f / MathF.Max(0.5f, _scale);
                            int notches = (int)_vWheelRest;
                            _vWheel += notches;
                            _vWheelRest -= notches;
                        }
                    }
                    break;
                case TouchScreen.Kind.Up:
                    if (!_fingers.Remove(e.Finger, out Finger? u))
                        break;
                    u.X = px;
                    u.Y = py;
                    (_vX, _vY) = (px, py);
                    // menus, plusieurs doigts : pas de clic ; tous levés vite sans glisser → retour
                    if (!inGame && (u.Others || _fingers.Count > 0))
                    {
                        if (u.Moved || _touchClock - u.Start > PairTapTime)
                            _pairTapOk = false;
                        if (_fingers.Count == 0 && _pairTapOk)
                            _touchBack = true;
                        break;
                    }
                    if (!u.Moved && !u.Used)
                    {
                        _tap = (px, py, u.Others || _fingers.Count > 0);
                        _vClick = true;   // menus, panneau du replay, fin de mission : un clic au lever du doigt
                        // double toucher : le deuxième, vite et près du premier (passer le briefing, une cinématique)
                        _doubleTap = _touchClock - _lastTapAt < DoubleTapTime && MathF.Abs(px - _lastTapX) + MathF.Abs(py - _lastTapY) < 60 * _scale;
                        _lastTapAt = _doubleTap ? -10 : _touchClock;
                        (_lastTapX, _lastTapY) = (px, py);
                    }
                    break;
            }
        }
    }

    /// <summary>En jeu : le tactile, s'il a la main (sinon la souris). Vrai : la souris ne fait rien à cette image.</summary>
    private bool TouchGame()
    {
        if (!TouchActive)
            return false;
        _dragL = _dragR = _dragM = false;
        List<Finger> fs = _fingers.Values.ToList();
        foreach (Finger f in fs.Where(f => !f.Classified))
        {
            f.Classified = true;
            f.OnMini = MiniToWorld(f.StartX, f.StartY) != null;
        }
        // mini-carte : la vue suit le doigt
        foreach (Finger f in fs.Where(f => f.OnMini))
        {
            f.Used = true;
            if (MiniToWorld(f.X, f.Y) is { } mw)
                MiniLook(mw);
        }
        List<Finger> free = fs.Where(f => !f.OnMini).ToList();
        if (free.Count >= 2)
        {
            // deux doigts qui bougent : pincer (zoom), tourner (rotation), glisser ensemble (inclinaison)
            Finger a = free[0], b = free[1];
            if (a.Moved || b.Moved)
            {
                SN.Vector2 pa = new SN.Vector2(a.FrameX, a.FrameY), pb = new SN.Vector2(b.FrameX, b.FrameY);
                SN.Vector2 ca = new SN.Vector2(a.X, a.Y), cb = new SN.Vector2(b.X, b.Y);
                float d0 = SN.Vector2.Distance(pa, pb), d1 = SN.Vector2.Distance(ca, cb);
                if (d0 > 10 && d1 > 10)
                    _dist = Math.Clamp(_dist * d0 / d1, 300, 60000);
                float ang0 = MathF.Atan2(pb.Y - pa.Y, pb.X - pa.X), ang1 = MathF.Atan2(cb.Y - ca.Y, cb.X - ca.X);
                float dAng = MathF.IEEERemainder(ang1 - ang0, MathF.Tau);
                _yaw += dAng * (_settings.InvertX ? -1 : 1);
                float midDy = ((ca.Y + cb.Y) - (pa.Y + pb.Y)) / 2 / MathF.Max(0.5f, _scale);
                _pitch = Math.Clamp(_pitch + midDy * 0.006f * (_settings.InvertY ? -1 : 1), 0.08f, 1.5f);
                a.Used = b.Used = true;
                CloseRadial();
            }
        }
        else if (free.Count == 1)
        {
            Finger f = free[0];
            if (f.Moved && !f.Used)
            {
                // un doigt qui glisse : la vue se déplace (comme le clic droit glissé)
                Drag((f.X - f.FrameX) / _scale, (f.Y - f.FrameY) / _scale);
                CloseRadial();
            }
            else if (!f.Moved && !f.Used && !f.Others && _touchClock - f.Start >= LongPress)
            {
                // appui d'une seconde : les actions possibles autour du doigt
                f.Used = true;
                OpenRadialAround(f.StartX, f.StartY);
            }
        }
        foreach (Finger f in fs)
            (f.FrameX, f.FrameY) = (f.X, f.Y);
        if (_tap is { } t)
            TouchTap(t.x, t.y, t.others);
        return true;
    }

    /// <summary>Doigt levé sans avoir glissé : ce que ferait un clic, suivant ce qui est touché.</summary>
    private void TouchTap(float x, float y, bool others)
    {
        if (_radial != null)
        {
            RadialTap(x, y);
            return;
        }
        if (PauseButtonHit(x, y))
        {
            OpenPause();
            return;
        }
        if (MuteIconHit(x, y))
        {
            ToggleMute();   // haut-parleur barré : le son revient
            return;
        }
        // panneaux du jeu, comme un clic gauche (barre des unités : avec un autre doigt posé, comme avec Maj)
        if (PreviewPress((int)x, (int)y, true) || SelectionPanelPress(x, y, others) || ObjButtonPress(x, y) || ObjectivePress(x, y) || SenseButtonPress(x, y) || ExitIconHit(x, y))
            return;
        if (MiniPress(x, y, false))
        {
            _dragMini = false;
            return;
        }
        if (AirTargetInput(new KeyboardStateLike(false), true, false, x, y))
            return;   // visée du bombardier d'eau
        Unit? who = UnitAt(x, y);
        // deux doigts : un posé n'importe où, l'autre touche une unité : elle s'ajoute au choix
        if (others)
        {
            if (who is { Unconscious: false })
                Select(x, y, true);
            return;
        }
        bool walkers = _sel.Any(u => !u.IsVehicle && !u.Unconscious);
        // véhicule touché, des pompiers à pied choisis : les ordres possibles en cercle
        if (walkers && who is { IsVehicle: true } v)
        {
            OpenVehicleRadial(x, y, v);
            return;
        }
        // une unité (pas couchée) : elle seule est choisie ; rien de choisi : le toucher choisit (ou vide le choix)
        if (who is { Unconscious: false } || _sel.Count == 0)
        {
            Select(x, y, false);
            return;
        }
        CommandWithFeedback(x, y);
    }

    // ---- cercle des actions possibles ----

    /// <summary>
    /// Une action du cercle : son icône (curseur du jeu), l'ordre (clic droit, avec ou sans Ctrl, à ce point de la
    /// fenêtre) ou l'unité à choisir ; ou une action à part (Do, avec son texte Label : poser le civil, le tuyau) ;
    /// Img remplace l'icône du curseur (le bouclier du mode défense), On l'entoure de vert (déjà activé).
    /// </summary>
    private sealed record RadialItem(Cur Icon, bool Ctrl, float X, float Y, Unit? Choose, Action? Do = null, string? Label = null,
        Texture2D? Img = null, bool On = false);

    private (float cx, float cy, List<RadialItem> items, double opened)? _radial;

    private void CloseRadial() => _radial = null;

    /// <summary>Ce que ferait le clic droit en ce point de la fenêtre, avec ou sans Ctrl.</summary>
    private Cur CursorWith(double x, double y, bool ctrl)
    {
        bool keep = _touchCtrl;
        _touchCtrl = ctrl;
        try
        {
            return CursorAt(x, y);
        }
        finally
        {
            _touchCtrl = keep;
        }
    }

    private static bool Useful(Cur c) => c is not (Cur.Normal or Cur.Unit or Cur.Forbidden);

    /// <summary>
    /// Appui long : l'écran est sondé point par point dans un disque de 2 m (au sol) autour du doigt ; chaque action
    /// différente trouvée (celle que montrerait le curseur, avec ou sans Ctrl) garde le point le plus proche du doigt.
    /// </summary>
    private void OpenRadialAround(float x, float y)
    {
        List<RadialItem> items = RadialItemsAround(x, y);
        // sur un pompier : d'abord ses ordres à lui (aller à l'ambulance, poser le civil, poser le tuyau : FiremanItems),
        // comme le double clic à la souris
        if (UnitAt(x, y) is { IsVehicle: false } man)
        {
            items.InsertRange(0, FiremanItems(new[] { man }, x, y));
            if (!man.Unconscious && !man.Destroyed)
                items.Insert(0, DefenseItem(man, x, y));
        }
        if (items.Count == 0)
            return;   // rien à faire autour du doigt
        (float cx, float cy) = Fb(x, y);
        _radial = (cx, cy, items, _touchClock);
    }

    /// <summary>Actions possibles à 2 m (au sol) autour de ce point de la fenêtre, la plus proche d'abord.</summary>
    private List<RadialItem> RadialItemsAround(float x, float y)
    {
        (float cx, float cy) = Fb(x, y);
        float r = 60 * _scale;
        if (Ground(x, y) is { } g)
        {
            SN.Vector3 p = new SN.Vector3(g, _session.Units.GroundZ(g));
            if (Project(p) is { } c0)
            {
                float rx = Project(p + new SN.Vector3(RadialRange, 0, 0)) is { } c1 ? SN.Vector2.Distance(c0, c1) : 0;
                float ry = Project(p + new SN.Vector3(0, RadialRange, 0)) is { } c2 ? SN.Vector2.Distance(c0, c2) : 0;
                r = Math.Clamp(MathF.Max(rx, ry), 20 * _scale, MathF.Min(_fbW, _fbH) * 0.3f);
            }
        }
        float step = MathF.Max(6 * _scale, r / 7);
        Dictionary<(Cur, bool), (float x, float y, float d)> best = new();
        float kx = _winW / (float)Math.Max(1, _fbW), ky = _winH / (float)Math.Max(1, _fbH);
        for (float sy = -r; sy <= r; sy += step)
            for (float sx = -r; sx <= r; sx += step)
            {
                float d = MathF.Sqrt(sx * sx + sy * sy);
                if (d > r)
                    continue;
                float wx = (cx + sx) * kx, wy = (cy + sy) * ky;
                Cur plain = CursorWith(wx, wy, false), ctrl = CursorWith(wx, wy, true);
                foreach ((Cur c, bool isCtrl) in new[] { (plain, false), (ctrl, true) })
                {
                    if (!Useful(c) || (isCtrl && c == plain))
                        continue;
                    if (!best.TryGetValue((c, isCtrl), out (float x, float y, float d) b) || d < b.d)
                        best[(c, isCtrl)] = (wx, wy, d);
                }
            }
        // la même icône avec et sans Ctrl : celle sans Ctrl suffit
        return best.Where(kv => !(kv.Key.Item2 && best.ContainsKey((kv.Key.Item1, false))))
            .OrderBy(kv => kv.Value.d).Select(kv => new RadialItem(kv.Key.Item1, kv.Key.Item2, kv.Value.x, kv.Value.y, null)).ToList();
    }

    /// <summary>Véhicule touché, des pompiers choisis : ses ordres (aller y remplir l'eau, monter à bord…) et le choisir lui.</summary>
    private void OpenVehicleRadial(float x, float y, Unit v)
    {
        (float cx, float cy) = Fb(x, y);
        List<RadialItem> items = new List<RadialItem>();
        Cur plain = CursorWith(x, y, false), ctrl = CursorWith(x, y, true);
        if (Useful(plain))
            items.Add(new RadialItem(plain, false, x, y, null));
        if (Useful(ctrl) && ctrl != plain)
            items.Add(new RadialItem(ctrl, true, x, y, null));
        items.Add(new RadialItem(Cur.Unit, false, x, y, v));   // ou choisir ce véhicule
        _radial = (cx, cy, items, _touchClock);
    }

    /// <summary>
    /// Mode défense de ce pompier (appui long sur lui) : le bouclier ; déjà en défense, l'icône est cerclée de vert et
    /// la toucher le remet en attaque (comportement normal).
    /// </summary>
    private RadialItem DefenseItem(Unit man, float x, float y)
    {
        bool on = man.Defensive;
        string label = on ? O("TouchDefenseOn") : O("TouchDefense");
        return new RadialItem(Cur.Unit, false, x, y, null, () =>
        {
            DoDefense(man, !man.Defensive);
            Log(man.Defensive ? $"Mode défense : {UnitLabel(man)}" : $"Comportement normal : {UnitLabel(man)}");
        }, label, DefenseShield(), on);
    }

    /// <summary>Icônes du cercle : centres (écran) et rayon d'une icône.</summary>
    private List<(RadialItem item, float x, float y)> RadialLayout(out float iconR)
    {
        List<(RadialItem, float, float)> res = new();
        iconR = 30 * _scale;
        if (_radial is not { } r)
            return res;
        int n = r.items.Count;
        float ring = n == 1 ? 0 : MathF.Max(70 * _scale, n * iconR * 2.4f / MathF.Tau);
        for (int i = 0; i < n; i++)
        {
            float a = -MathF.PI / 2 + i * MathF.Tau / n;
            float x = Math.Clamp(r.cx + MathF.Cos(a) * ring, iconR, _fbW - iconR), y = Math.Clamp(r.cy + MathF.Sin(a) * ring - (n == 1 ? 60 * _scale : 0), iconR, _fbH - iconR);
            res.Add((r.items[i], x, y));
        }
        return res;
    }

    /// <summary>Toucher pendant que le cercle est ouvert : une icône fait son action ; ailleurs, le cercle se ferme.</summary>
    private void RadialTap(float x, float y)
    {
        (float fx, float fy) = Fb(x, y);
        List<(RadialItem item, float x, float y)> layout = RadialLayout(out float iconR);
        CloseRadial();
        foreach ((RadialItem item, float ix, float iy) in layout)
        {
            if (SN.Vector2.Distance(new SN.Vector2(ix, iy), new SN.Vector2(fx, fy)) > iconR * 1.25f)
                continue;
            RadialDo(item, false);
            return;
        }
    }

    /// <summary>Une action du cercle : l'ordre, ou choisir l'unité (seule, ou ajoutée au choix si add).</summary>
    private void RadialDo(RadialItem item, bool add)
    {
        if (item.Do is { } act)
        {
            act();
            return;
        }
        if (item.Choose is { } u)
        {
            if (!add)
                _sel.Clear();
            _sel.Add(u);
            return;
        }
        _touchCtrl = item.Ctrl;
        try
        {
            CommandWithFeedback(item.X, item.Y);
        }
        finally
        {
            _touchCtrl = false;
        }
    }

    private static string RadialKey(Cur c) => c switch
    {
        Cur.Axe => "TouchAxe", Cur.Ladder => "TouchLadder", Cur.Water => "TouchWater", Cur.Enter => "TouchEnter",
        Cur.Heal => "TouchHeal", Cur.Syringe => "TouchSyringe", Cur.Target => "TouchExtinguish", Cur.Use => "TouchUse",
        Cur.Grapple => "TouchGrapple", Cur.HosePick => "TouchHose", Cur.Bulldozer => "TouchClear", Cur.Extricate => "TouchExtricate",
        Cur.Move => "TouchGo", Cur.Unit => "TouchSelect", _ => "TouchGo",
    };

    private void RenderRadial()
    {
        if (_radial is not { } r || _session == null || _menu)
            return;
        List<(RadialItem item, float x, float y)> layout = RadialLayout(out float iconR);
        float grow = (float)Math.Clamp((_touchClock - r.opened) / 0.12, 0.3, 1);   // ouverture rapide
        _ui.Begin();
        for (int i = 0; i < layout.Count; i++)
        {
            (RadialItem item, float x, float y) = layout[i];
            // manette : l'ordre choisi au stick, plus grand et cerclé de jaune
            bool picked = _padActive && i == _padPick;
            float ix = r.cx + (x - r.cx) * grow, iy = r.cy + (y - r.cy) * grow, rr = picked ? iconR * 1.2f : iconR;
            _ui.Rect(ix - rr, iy - rr, rr * 2, rr * 2, new SN.Vector4(0.08f, 0.08f, 0.1f, 0.88f));
            SN.Vector4 frame = picked ? new SN.Vector4(1f, 0.9f, 0.2f, 1) : item.On ? new SN.Vector4(0.3f, 0.9f, 0.35f, 1) : new SN.Vector4(1f, 0.48f, 0.18f, 1);
            _ui.Frame(ix - rr, iy - rr, rr * 2, rr * 2, frame, MathF.Max(1, (picked || item.On ? 3 : 2) * _scale));
            if (item.Img is { } img)
            {
                // image à part (bouclier) : dans le carré de l'icône, proportions gardées
                float k = rr * 1.5f / MathF.Max(img.Width, img.Height), iw = img.Width * k, ih = img.Height * k;
                _ui.Image(img, ix - iw / 2, iy - ih / 2, iw, ih, SN.Vector4.One);
            }
            else if (_cursorImg.TryGetValue(item.Icon, out Texture2D? tex))
                _ui.Image(tex, ix - rr * 0.75f, iy - rr * 0.75f, rr * 1.5f, rr * 1.5f, SN.Vector4.One);
            string label = item.Label ?? Hud(RadialKey(item.Icon));
            float lw = _ui.Measure(label);
            _ui.Rect(ix - lw / 2 - 4 * _scale, iy + rr + 2 * _scale, lw + 8 * _scale, _ui.LineHeight + 4 * _scale, new SN.Vector4(0, 0, 0, 0.7f));
            _ui.Text(ix - lw / 2, iy + rr + 4 * _scale, label, new SN.Vector4(0.95f, 0.94f, 0.92f, 1));
        }
        // point touché
        _ui.Rect(r.cx - 4 * _scale, r.cy - 4 * _scale, 8 * _scale, 8 * _scale, new SN.Vector4(1f, 0.48f, 0.18f, 0.9f));
        _ui.End();
    }

    // ---- bouton « pause » en haut à droite (mode tactile, hors replay) ----

    private bool PauseButtonShown => TouchOn && _session != null && _replay == null && !_ended && !_cineOn;

    private (float x, float y, float w, float h) PauseButtonRect()
    {
        float s = 48 * _scale, m = 12 * _scale;
        return (_fbW - s - m, m, s, s);
    }

    private bool PauseButtonHit(double x, double y)
    {
        if (!PauseButtonShown)
            return false;
        (float fx, float fy) = Fb(x, y);
        return Inside(PauseButtonRect(), fx, fy);
    }

    private void RenderPauseButton()
    {
        if (!PauseButtonShown)
            return;
        (float x, float y, float w, float h) = PauseButtonRect();
        _ui.Begin();
        _ui.Rect(x, y, w, h, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.88f));
        _ui.Frame(x, y, w, h, new SN.Vector4(0.45f, 0.45f, 0.48f, 1), MathF.Max(1, _scale));
        float ih = h * 0.46f, bw = ih * 0.28f;
        SN.Vector4 c = new SN.Vector4(0.93f, 0.92f, 0.9f, 1);
        _ui.Rect(x + w / 2 - bw * 1.35f, y + (h - ih) / 2, bw, ih, c);
        _ui.Rect(x + w / 2 + bw * 0.35f, y + (h - ih) / 2, bw, ih, c);
        _ui.End();
    }

    // ---- son coupé (touche S) : un haut-parleur barré en haut à droite, sous l'icône « pause » s'il y en a une ; le
    // toucher (ou le cliquer) remet le son ----

    private bool MuteIconShown => _muted && _session != null && !_menu && !_ended;

    private (float x, float y, float w, float h) MuteIconRect()
    {
        float s = 48 * _scale, m = 12 * _scale;
        float y = PauseButtonShown ? m + s + 8 * _scale : m;
        return (_fbW - s - m, y, s, s);
    }

    private bool MuteIconHit(double x, double y)
    {
        if (!MuteIconShown)
            return false;
        (float fx, float fy) = Fb(x, y);
        return Inside(MuteIconRect(), fx, fy);
    }

    private void RenderMuteIcon()
    {
        if (!MuteIconShown)
            return;
        (float x, float y, float w, float h) = MuteIconRect();
        _ui.Begin();
        _ui.Rect(x, y, w, h, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.88f));
        _ui.Frame(x, y, w, h, new SN.Vector4(0.45f, 0.45f, 0.48f, 1), MathF.Max(1, _scale));
        SN.Vector4 c = new SN.Vector4(0.93f, 0.92f, 0.9f, 1);
        // haut-parleur : le boîtier, puis le pavillon qui s'ouvre vers la droite (colonnes de plus en plus hautes)
        _ui.Rect(x + w * 0.2f, y + h * 0.38f, w * 0.14f, h * 0.24f, c);
        float x1 = x + w * 0.34f, x2 = x + w * 0.6f, step = MathF.Max(1, _scale);
        for (float cx = x1; cx < x2; cx += step)
        {
            float k = (cx - x1) / (x2 - x1), half = h * (0.12f + 0.2f * k);
            _ui.Rect(cx, y + h / 2 - half, step, half * 2, c);
        }
        // barré : un trait rouge (liseré sombre dessous)
        float ax = x + w * 0.16f, ay = y + h * 0.84f, bx = x + w * 0.84f, by = y + h * 0.16f;
        _ui.Line(ax, ay, bx, by, new SN.Vector4(0, 0, 0, 0.8f), 6 * _scale);
        _ui.Line(ax, ay, bx, by, new SN.Vector4(0.95f, 0.2f, 0.15f, 1), 3.5f * _scale);
        _ui.End();
    }

    // ---- essais (captures) : FD3_TOUCHER="image:x,y[,secondes];x,y…|image:…" → à cette image, des doigts posés là
    // (fractions de la fenêtre), levés après la durée (0,1 s par défaut) ; plusieurs doigts séparés par « ; », plusieurs
    // moments par « | » ----
    private int _touchTestNext;
    private readonly List<(long id, float x, float y, double up)> _touchTest = new();

    private void TouchTestHooks(List<TouchScreen.Event> events)
    {
        if (Environment.GetEnvironmentVariable("FD3_TOUCHER") is not { Length: > 0 } spec || _session == null || _menu)
            return;
        string[] steps = spec.Split('|');
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        while (_touchTestNext < steps.Length)
        {
            string[] head = steps[_touchTestNext].Split(':', 2);
            if (head.Length < 2 || !int.TryParse(head[0], out int at) || _frame < at)
                break;
            _touchTestNext++;
            long id = 9000 + _touchTestNext * 10;
            foreach (string part in head[1].Split(';'))
            {
                string[] v = part.Split(',');
                if (v.Length < 2 || !float.TryParse(v[0], inv, out float x) || !float.TryParse(v[1], inv, out float y))
                    continue;
                double hold = v.Length > 2 && double.TryParse(v[2], inv, out double hv) ? hv : 0.1;
                events.Add(new TouchScreen.Event(TouchScreen.Kind.Down, id, x, y));
                _touchTest.Add((id, x, y, _touchClock + hold));
                id++;
            }
            Console.WriteLine($"ESSAI tactile : image {_frame}, {head[1]}");
        }
        for (int i = _touchTest.Count - 1; i >= 0; i--)
            if (_touchClock >= _touchTest[i].up)
            {
                events.Add(new TouchScreen.Event(TouchScreen.Kind.Up, _touchTest[i].id, _touchTest[i].x, _touchTest[i].y));
                _touchTest.RemoveAt(i);
            }
    }
}
