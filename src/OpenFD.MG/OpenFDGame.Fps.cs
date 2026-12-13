using OpenFD.Fire;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

// Vue FPS (touche F) : la caméra se met dans la tête de l'unité choisie, la souris sert à regarder et Z Q S D (W A S D
// en QWERTY) à se déplacer. Clic gauche maintenu : la lance arrose le feu visé (ou de l'eau devant soi). Clic droit : action
// sur l'objet visé (porte, fenêtre, armoire, civil, véhicule…), ou poser le civil porté. L'intelligence de l'unité est
// coupée (elle n'attaque plus les feux d'elle-même). Vue à la troisième personne pendant qu'elle soulève ou pose un civil,
// sur une échelle, et pour un véhicule (caméra en retrait et en hauteur). F à nouveau : retour à la vue normale.
public sealed partial class OpenFDGame
{
    private Unit? _fps;                    // unité conduite en vue FPS, ou null
    private Unit? _fpsDrivenBody;          // véhicule où elle est montée, conduit lui aussi par le joueur
    private float _fpsYaw, _fpsPitch;      // regard (radians) : cap, et hauteur (positive : vers le haut)
    private bool _fpsMouseReady;           // la souris est au centre de la fenêtre (le déplacement suivant compte)
    private bool _fpsInputDone;            // les commandes FPS ont été lues à cette image (sinon : souris rendue)
    private Unit? _fpsAimer;               // unité (pompier ou camion) qui arrose le feu choisi par la visée (à lâcher avec le bouton)
    private SN.Vector3? _fpsJetEnd;        // eau lancée devant soi, sans feu visé : bout du jet
    private Unit? _fpsJetUnit;             // unité d'où part ce jet
    private SN.Vector3 _fpsEye, _fpsLook;  // caméra calculée à chaque image
    private SN.Vector3 _fpsFromEye, _fpsFromLook;
    private float _fpsBlend = 1;           // passage d'une vue à l'autre (0 → 1 en FpsBlendSeconds)
    private bool _fpsWasThird;
    private bool _fpsThirdChosen;          // vue à la troisième personne choisie (touche F depuis la vue FPS)

    private const float FpsEyeHeight = 165f;
    private const float FpsSensitivity = 0.0025f;
    private const float FpsBlendSeconds = 0.4f;
    private const float FpsFov = 70f;
    private const float FpsTurnRate = 1.3f;    // véhicule : virage au clavier (radians par seconde)
    private const float FpsRunFactor = 2f;     // Maj : course
    private const float FpsPadTurn = 2.4f;     // regard à la manette : virage (radians par seconde, stick à fond)
    private const float FpsPadPitch = 1.6f;    // et hauteur
    private bool _fpsSprayWas;                 // « arroser » tenu à l'image précédente

    /// <summary>Corps qui se déplace : le véhicule où l'unité est montée, ou l'unité elle-même.</summary>
    private Unit? FpsBody => _fps == null ? null : _fps.InVehicle ?? _fps;

    /// <summary>Geste montré à la troisième personne : civil soulevé ou posé, porte ou fenêtre (cassée, ouverte), échelle, escalier, unité à terre.</summary>
    private bool FpsAnim => _fps != null && (_fps.Carry == CarryPhase.Lifting || _fps.Carry == CarryPhase.Dropping
        || _fps.OnLadder != null || _fps.Stairs != null || _fps.Unconscious || (_fps.Opening != null && !_fps.Moving));

    /// <summary>Vue à la troisième personne : véhicule, vue choisie par le joueur, ou pendant un geste (FpsAnim).</summary>
    private bool FpsThird => _fps != null && (FpsBody!.IsVehicle || _fpsThirdChosen || FpsAnim);

    /// <summary>Caméra dans la tête de l'unité (son corps n'est pas dessiné, seulement la lance quand elle arrose).</summary>
    private bool FpsFirst => _fps != null && !FpsThird && !_map;

    /// <summary>
    /// Touche F : vue normale → vue FPS sur l'unité choisie (la première de la sélection) → vue à la troisième personne →
    /// vue normale. Un véhicule n'a pas de vue FPS : vue normale → troisième personne → vue normale.
    /// </summary>
    private void ToggleFps()
    {
        if (_fps != null)
        {
            if (_fpsThirdChosen || FpsBody!.IsVehicle)
                ExitFps();
            else
                _fpsThirdChosen = true;   // passage doux de la tête à la vue de derrière (FpsCamera)
            return;
        }
        if (_session == null || _netGame || _map || _cineOn || _ended || _replay != null)
            return;
        Unit? u = _sel.FirstOrDefault(s => !s.Destroyed && !s.Unconscious);
        if (u == null)
        {
            BottomNote(Hud("FpsChoose"));
            return;
        }
        StopFollow();
        _fps = u;
        u.PlayerDriven = true;
        if (u.Carry != CarryPhase.Lifting && u.Carry != CarryPhase.Dropping && u.OnLadder == null && u.Stairs == null)
            _session.Units.StopOrders(u);   // il s'arrête là où il est (pas au milieu d'un geste)
        u.Target = null;
        _sel.Clear();
        _sel.Add(u);
        _fpsYaw = (FpsBody ?? u).Heading;
        _fpsPitch = FpsBody!.IsVehicle ? -0.35f : 0;
        _fpsMouseReady = false;
        _fpsBlend = 0;
        _fpsFromEye = _eye;
        _fpsFromLook = _target;
        _fpsThirdChosen = false;
        _fpsWasThird = FpsThird;
        _bottomNote = null;
    }

    /// <summary>Retour à la vue normale : l'unité retrouve son intelligence, la caméra se place au-dessus d'elle.</summary>
    private void ExitFps()
    {
        if (_fps is not { } u)
            return;
        u.PlayerDriven = false;
        u.ManualMove = false;
        FpsStopAim();
        if (_fpsDrivenBody != null)
        {
            _fpsDrivenBody.PlayerDriven = false;
            _fpsDrivenBody.ManualMove = false;
        }
        Unit body = FpsBody ?? u;
        _fps = null;
        _fpsThirdChosen = false;
        _fpsDrivenBody = null;
        _fpsJetEnd = null;
        _fpsJetUnit = null;
        IsMouseVisible = true;
        _target = body.Position;
        _yaw = _fpsYaw + MathF.PI;   // la vue normale regarde dans la même direction
        _pitch = Math.Clamp(_pitch, 0.5f, 1.4f);
    }

    /// <summary>Après la lecture des commandes : la souris est rendue si la vue FPS n'a pas lu les siennes (menu, scène…).</summary>
    private void FpsAfterInput()
    {
        if (_fps == null)
            return;
        if (!_fpsInputDone)
        {
            IsMouseVisible = true;
            _fpsMouseReady = false;
        }
        _fpsInputDone = false;
    }

    /// <summary>Commandes de la vue FPS (à la place de la caméra et des clics de la vue normale).</summary>
    private void FpsInput(KeyboardState k, MouseState m, float dt)
    {
        if (_fps is not { } u || _session == null)
            return;
        if (u.Destroyed || _ended || _map || !_session.Units.Units.Contains(u))
        {
            if (_fpsTestKeys != null)
                Console.WriteLine($"essai FPS : fin (détruit {u.Destroyed}, fini {_ended}, carte {_map})");
            ExitFps();
            return;
        }
        _fpsInputDone = true;
        if (_fpsTestKeys != null)
        {
            k = new KeyboardState(_fpsTestKeys.Where(t => t != Keys.None).ToArray());
            int mx = _winW / 2, my = _winH / 2;
            m = new MouseState(mx + _fpsTestTurn, my, 0, _fpsTestFire ? ButtonState.Pressed : ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
        }
        // curseur du jeu au centre de l'écran : montré seulement s'il annonce une action (porte, civil, armoire…)
        IsMouseVisible = FpsCursorShown;
        Unit body = FpsBody!;
        // le véhicule où elle est montée : conduit par le joueur lui aussi (son intelligence coupée)
        if (body != u && _fpsDrivenBody != body)
        {
            if (_fpsDrivenBody != null)
                _fpsDrivenBody.PlayerDriven = false;
            _fpsDrivenBody = body;
            body.PlayerDriven = true;
        }
        else if (body == u && _fpsDrivenBody != null)
        {
            _fpsDrivenBody.PlayerDriven = false;
            _fpsDrivenBody.ManualMove = false;
            _fpsDrivenBody = null;
        }
        // regard : la souris revient au centre de la fenêtre à chaque image, son déplacement tourne la vue
        int cx = _winW / 2, cy = _winH / 2;
        if (_fpsMouseReady)
        {
            _fpsYaw -= (m.X - cx) * FpsSensitivity;
            _fpsPitch -= (m.Y - cy) * FpsSensitivity;
            _fpsPitch = Math.Clamp(_fpsPitch, -1.35f, 1.35f);
        }
        Mouse.SetPosition(cx, cy);
        _fpsMouseReady = true;
        // regard à la manette (stick droit par défaut) ou au clavier : touches redéfinissables
        float lookX = FpsAmount(GameCommand.FpsLookRight, k, m) - FpsAmount(GameCommand.FpsLookLeft, k, m);
        float lookY = FpsAmount(GameCommand.FpsLookUp, k, m) - FpsAmount(GameCommand.FpsLookDown, k, m);
        _fpsYaw -= lookX * FpsPadTurn * dt * (_settings.InvertX ? -1 : 1);
        _fpsPitch = Math.Clamp(_fpsPitch + lookY * FpsPadPitch * dt * (_settings.InvertY ? -1 : 1), -1.35f, 1.35f);
        // déplacement (touches redéfinissables : Z Q S D sur un clavier français, W A S D sinon, stick gauche)
        float fwd = FpsAmount(GameCommand.FpsForward, k, m) - FpsAmount(GameCommand.FpsBack, k, m);
        float side = FpsAmount(GameCommand.FpsRight, k, m) - FpsAmount(GameCommand.FpsLeft, k, m);
        float step = _paused ? 0 : dt * _speed;
        bool moved = false;
        SN.Vector3 bodyFrom = body.Position;
        float headFrom = body.Heading;
        if (body.IsVehicle)
        {
            // véhicule : avancer, reculer, tourner (en marche arrière, le volant tourne à l'envers)
            if (fwd != 0 && step > 0)
            {
                body.Heading -= side * FpsTurnRate * step * MathF.Sign(fwd);
                SN.Vector2 dir = new SN.Vector2(MathF.Cos(body.Heading), MathF.Sin(body.Heading));
                float speed = fwd > 0 ? body.Speed : body.Speed * 0.5f;
                moved = _session.Units.ManualStep(body, dir * fwd * speed * step);
            }
        }
        else if ((fwd != 0 || side != 0) && step > 0)
        {
            SN.Vector2 f = new SN.Vector2(MathF.Cos(_fpsYaw), MathF.Sin(_fpsYaw));
            SN.Vector2 r = new SN.Vector2(MathF.Sin(_fpsYaw), -MathF.Cos(_fpsYaw));
            // stick à demi poussé : il marche moins vite
            float push = MathF.Min(1, MathF.Sqrt(fwd * fwd + side * side));
            SN.Vector2 dir = SN.Vector2.Normalize(f * fwd + r * side);
            // Maj : il court (vitesse × 2), sauf s'il porte un civil
            bool run = (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift)) && !u.IsCarrying;
            float speed = u.Speed * (u.Carry == CarryPhase.Walking ? UnitManager.CarrySpeed : 1f) * (run ? FpsRunFactor : 1f) * push;
            moved = _session.Units.ManualStep(u, dir * speed * step);
            if (moved)
                u.Heading = MathF.Atan2(dir.Y, dir.X);
        }
        FpsShiftPose(body, bodyFrom, headFrom);
        if (!body.IsVehicle && !moved && !u.Moving && u.Target == null && !FpsAnim)
            u.Heading = _fpsYaw;   // à l'arrêt : il se tourne vers où le joueur regarde
        body.ManualMove = moved;
        if (body != u)
            u.ManualMove = false;
        _target = body.Position;   // ombres, sons, toits : autour de l'unité
        FpsCamera(dt);
        bool spray = FpsAmount(GameCommand.FpsSpray, k, m) > 0.5f;
        FpsSpray(spray, spray && !_fpsSprayWas);
        _fpsSprayWas = spray;
        // « FPS : action » à la souris (clic droit par défaut) ; au clavier et à la manette : DoCommand
        if (MouseHits(m, true).Contains(GameCommand.FpsAction))
            FpsAct();
    }

    /// <summary>
    /// « FPS : action » : poser le civil porté ; à bord, descendre du véhicule ; sinon agir sur ce qui est visé au centre
    /// de l'écran.
    /// </summary>
    private void FpsAct()
    {
        if (_fps is not { } u)
            return;
        if (u.IsCarrying && u.Carry == CarryPhase.Walking)
        {
            DoPutDown(u);
            Log($"{UnitLabel(u)} : {u.Status}");
        }
        else if (u.InVehicle is { } car)
            DoUnload(car);
        else
            CommandWithFeedback(_winW / 2, _winH / 2);
    }

    /// <summary>
    /// Clic gauche maintenu : la lance arrose le feu visé ; sans feu dans le viseur, l'eau part devant soi. Dans un camion à
    /// lance conduit par le joueur, c'est la lance du camion qui arrose, vers où regarde la caméra (dans l'angle de la lance).
    /// </summary>
    private void FpsSpray(bool held, bool pressed)
    {
        Unit u = _fps!;
        Unit shooter = FpsBody!;
        bool truck = shooter.IsVehicle;
        _fpsJetEnd = null;
        bool able = truck ? shooter.Nozzle != null && !shooter.Moving && !shooter.Destroyed
            : !_map && !FpsAnim && u.Nozzle != null && !u.IsCarrying && u.Opening == null && u.UseTarget == null && !u.Moving;
        if (_fpsAimer != null && _fpsAimer != shooter)
            FpsStopAim();
        if (!held || !able)
        {
            FpsStopAim();
            return;
        }
        Extinguisher nozzle = shooter.Nozzle!;
        if (!nozzle.InfiniteReserve && nozzle.Reserve <= 0)
        {
            if (pressed)
                BottomNote(Hud("FpsEmpty"));
            FpsStopAim();
            return;
        }
        // camion, ou pompier vu de derrière : visée à plat suivant le cap de la caméra (la hauteur ne compte pas)
        bool flat = truck || !FpsFirst;
        SN.Vector3 dir = flat ? new SN.Vector3(MathF.Cos(_fpsYaw), MathF.Sin(_fpsYaw), 0) : FpsDir();
        SN.Vector3 eye = flat ? shooter.Position + new SN.Vector3(0, 0, truck ? 180 : FpsEyeHeight) : _fpsEye;
        HotPoint? h = _session!.Units.AimedFire(shooter, eye, dir, flat);
        if (h != null)
        {
            shooter.Target = h;
            _fpsAimer = shooter;
            return;
        }
        FpsStopAim();
        if (truck && MathF.Abs(MathF.IEEERemainder(_fpsYaw - shooter.Heading, 2 * MathF.PI)) > UnitManager.CannonAngle)
            return;   // hors de l'angle de la lance du camion : pas d'eau
        // le jet part de devant le camion : sa propre carrosserie n'arrête pas l'eau
        SN.Vector3 end = FpsAimPoint(eye, dir, MathF.Max(300, nozzle.RangeMax), truck ? 400 : 40);
        if (flat)
            end = new SN.Vector3(end.X, end.Y, _session.Units.GroundZ(new SN.Vector2(end.X, end.Y)));
        _fpsJetEnd = end;
        _fpsJetUnit = shooter;
    }

    /// <summary>La lance arrêtée : l'unité qui arrosait le feu visé le lâche.</summary>
    private void FpsStopAim()
    {
        if (_fpsAimer != null)
            _fpsAimer.Target = null;
        _fpsAimer = null;
    }

    /// <summary>
    /// Pas fait au clavier, hors des pas de la simulation : la position précédente (qui sert à dessiner l'unité en douceur
    /// entre deux pas) bouge d'autant, sinon l'unité est dessinée en retard puis rattrape d'un coup (le camion « saute »).
    /// </summary>
    private void FpsShiftPose(Unit body, SN.Vector3 from, float headFrom)
    {
        if (!_prevPose.TryGetValue(body, out (SN.Vector3 p, float h) prev))
            return;
        _prevPose[body] = (prev.p + (body.Position - from), prev.h + MathF.IEEERemainder(body.Heading - headFrom, 2 * MathF.PI));
    }

    /// <summary>Curseur du jeu en vue FPS : montré seulement quand il annonce une action (pas la simple flèche).</summary>
    private bool FpsCursorShown => (int)_cur >= 0 && _cur != Cur.Normal && _cur != Cur.Unit;

    /// <summary>Direction du regard.</summary>
    private SN.Vector3 FpsDir() => new SN.Vector3(MathF.Cos(_fpsPitch) * MathF.Cos(_fpsYaw), MathF.Cos(_fpsPitch) * MathF.Sin(_fpsYaw), MathF.Sin(_fpsPitch));

    /// <summary>
    /// Bout du jet lancé devant soi : là où le regard touche le sol ou un mur (l'eau passe par-dessus les véhicules), au plus
    /// loin la portée de la lance ; la recherche commence à <paramref name="start"/> devant l'œil.
    /// </summary>
    private SN.Vector3 FpsAimPoint(SN.Vector3 eye, SN.Vector3 dir, float range, float start)
    {
        SN.Vector3 p = eye + dir * start;
        for (float d = start; d <= range; d += 40)
        {
            SN.Vector3 q = eye + dir * d;
            SN.Vector2 q2 = new SN.Vector2(q.X, q.Y);
            if (q.Z <= _session!.Units.GroundZ(q2))
                return new SN.Vector3(q2, _session.Units.GroundZ(q2));
            if (_session.Grid is { } g)
            {
                (int gx, int gy) = g.CellOf(q);
                if (!g.Inside(gx, gy) || (!_session.Units.WaterPasses(gx, gy) && q.Z < _session.Units.GroundZ(q2) + 300))
                    return p;
            }
            p = q;
        }
        return p;
    }

    /// <summary>
    /// Caméra : dans la tête (un peu en avant, pour ne pas voir l'intérieur du casque), ou en retrait et en hauteur
    /// (véhicule : assez loin pour le voir en entier ; civil soulevé : juste derrière). Passage doux d'une vue à l'autre.
    /// </summary>
    private void FpsCamera(float dt)
    {
        Unit u = _fps!;
        Unit body = FpsBody!;
        SN.Vector3 pos = PoseOf(body, body.Position, body.Heading).p;
        SN.Vector3 eye, look;
        bool third = FpsThird;
        if (third)
        {
            float back = body.IsVehicle ? 950 + body.ReachExtra * 0.8f : 340;
            float pitch = Math.Clamp(_fpsPitch, -1.2f, 0.1f);
            if (!body.IsVehicle)
                pitch = MathF.Min(pitch, -0.25f);
            look = pos + new SN.Vector3(0, 0, body.IsVehicle ? 180 : 130);
            SN.Vector3 d = new SN.Vector3(MathF.Cos(pitch) * MathF.Cos(_fpsYaw), MathF.Cos(pitch) * MathF.Sin(_fpsYaw), MathF.Sin(pitch));
            eye = look - d * back + new SN.Vector3(0, 0, body.IsVehicle ? 150 : 60);
        }
        else
        {
            SN.Vector3 f = new SN.Vector3(MathF.Cos(_fpsYaw), MathF.Sin(_fpsYaw), 0);
            eye = pos + new SN.Vector3(0, 0, FpsEyeHeight) + f * 22;
            look = eye + FpsDir() * 100;
        }
        if (third != _fpsWasThird)
        {
            _fpsFromEye = _fpsEye;
            _fpsFromLook = _fpsLook;
            _fpsBlend = 0;
            _fpsWasThird = third;
        }
        if (_fpsBlend < 1)
        {
            _fpsBlend = MathF.Min(1, _fpsBlend + dt / FpsBlendSeconds);
            float t = _fpsBlend * _fpsBlend * (3 - 2 * _fpsBlend);
            eye = SN.Vector3.Lerp(_fpsFromEye, eye, t);
            look = SN.Vector3.Lerp(_fpsFromLook, look, t);
        }
        _fpsEye = eye;
        _fpsLook = look;
    }

    /// <summary>Jet de la lance quand rien n'est visé : de la main jusqu'au point regardé (comme le jet vers un feu).</summary>
    private void FpsFreeJet(float time, SN.Vector3 right, SN.Vector3 up)
    {
        if (_fps == null || _fpsJetUnit is not { } u || _fpsJetEnd is not { } jb || u.Target != null)
            return;
        // lance : à la main pour un pompier, à l'avant (sur le toit) pour un camion, comme le jet vers un feu
        SN.Vector3 ja = u.IsWaterTower ? UnitManager.BoomTip(u) + new SN.Vector3(0, 0, 80)
            : u.IsVehicle ? u.Position + new SN.Vector3(MathF.Cos(u.Heading) * 330, MathF.Sin(u.Heading) * 330, 300)
            : u.Position + new SN.Vector3(MathF.Cos(u.Heading) * 40, MathF.Sin(u.Heading) * 40, 120);
        float span = SN.Vector3.Distance(ja, jb), arc = MathF.Min(u.IsVehicle ? 260 : 200, 40 + span * 0.1f);
        int nq = Math.Clamp((int)(span / 45), 12, 50);
        for (int q = 0; q < nq; q++)
        {
            float t = Frac(time * 1.4f + (float)q / nq);
            SN.Vector3 p = SN.Vector3.Lerp(ja, jb, t) + new SN.Vector3(0, 0, MathF.Sin(t * MathF.PI) * arc);
            float size = u.IsVehicle ? 70 + 150 * t : 45 + 90 * t;
            P(p, size, new SN.Vector4(0.82f, 0.93f, 1f, 0.85f * (1 - t * 0.45f)), right, up);
            if ((q & 1) == 0)
                P(p, size * 0.45f, new SN.Vector4(1f, 1f, 1f, 0.9f * (1 - t * 0.5f)), right, up);
        }
    }

    /// <summary>Viseur au centre de l'écran en vue FPS.</summary>
    private void RenderFpsCrosshair()
    {
        if (!FpsFirst)
            return;
        float cx = _fbW / 2f, cy = _fbH / 2f, s = 9 * _scale, w = MathF.Max(1, 2 * _scale), gap = 3 * _scale;
        SN.Vector4 shadow = new SN.Vector4(0, 0, 0, 0.6f);
        SN.Vector4 col = _fps!.Target != null ? new SN.Vector4(1f, 0.48f, 0.18f, 1) : new SN.Vector4(1, 1, 1, 0.9f);
        _ui.Begin();
        foreach ((SN.Vector4 c, float o) in new[] { (shadow, w), (col, 0f) })
        {
            _ui.Rect(cx - s - gap + o, cy - w / 2 + o, s, w, c);
            _ui.Rect(cx + gap + o, cy - w / 2 + o, s, w, c);
            _ui.Rect(cx - w / 2 + o, cy - s - gap + o, w, s, c);
            _ui.Rect(cx - w / 2 + o, cy + gap + o, w, s, c);
        }
        _ui.End();
    }

    // ---- essai automatique (--capture) : FD3_FPS=camion|pompier[,secondes] passe en vue FPS sur le premier camion à lance
    // (ou pompier à pied) ; FD3_FPS_TOUCHES=Z,D,LeftShift,Clic,Tourne<n> : touches tenues ensuite (Clic : bouton gauche,
    // Troisieme : vue à la troisième personne, Vise : regard vers le feu le plus proche, Tourne<n> : la souris se déplace
    // de n pixels par image) ; FD3_FPS_MESURE : position à l'écran de l'unité, à chaque image
    private Keys[]? _fpsTestKeys;
    private bool _fpsTestFire, _fpsTestDone;
    private int _fpsTestTurn;
    private SN.Vector2? _fpsTestLast;

    private void FpsTestHook()
    {
        if (_fpsTestDone || _menu || _session == null || Environment.GetEnvironmentVariable("FD3_FPS") is not { Length: > 0 } spec)
            return;
        string[] parts = spec.Split(',');
        float at = parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec) ? sec : 15;
        if (_session.Time < at)
            return;
        bool truck = parts[0].Equals("camion", StringComparison.OrdinalIgnoreCase);
        Unit? u = _session.Units.Active.FirstOrDefault(x => x.Nozzle != null && x.IsVehicle == truck && !x.Destroyed && !x.IsWaterTower);
        if (u == null)
            return;
        _sel.Clear();
        _sel.Add(u);
        ToggleFps();
        if (_fps == null)
            return;   // pas encore possible (scène d'ouverture…) : nouvel essai à l'image suivante
        _fpsTestDone = true;
        List<Keys> keys = new List<Keys>();
        foreach (string t in (Environment.GetEnvironmentVariable("FD3_FPS_TOUCHES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (t.Equals("Clic", StringComparison.OrdinalIgnoreCase))
                _fpsTestFire = true;
            else if (t.Equals("Troisieme", StringComparison.OrdinalIgnoreCase))
                ToggleFps();   // touche F une seconde fois : vue à la troisième personne
            else if (t.Equals("Vise", StringComparison.OrdinalIgnoreCase)
                && _session.Fire.HotPoints.Where(h => h.Lit).OrderBy(h => SN.Vector2.Distance(new SN.Vector2(h.Position.X, h.Position.Y), new SN.Vector2(u.Position.X, u.Position.Y))).FirstOrDefault() is { } aim)
                _fpsYaw = MathF.Atan2(aim.Position.Y - u.Position.Y, aim.Position.X - u.Position.X);   // regard tourné vers le feu le plus proche
            else if (t.StartsWith("Tourne", StringComparison.OrdinalIgnoreCase) && int.TryParse(t[6..], out int turn))
                _fpsTestTurn = turn;
            else if (Enum.TryParse(t, true, out Keys key))
                keys.Add(key);
        }
        _fpsTestKeys = keys.ToArray();
        Console.WriteLine($"essai FPS : {u.Name} ({(truck ? "camion" : "pompier")}), touches {string.Join(" ", keys)}");
    }

    /// <summary>Essai (FD3_FPS_MESURE) : où l'unité conduite est dessinée à l'écran, et son écart avec l'image précédente.</summary>
    private void FpsTestMeasure()
    {
        if (_fps == null || Environment.GetEnvironmentVariable("FD3_FPS_MESURE") == null)
            return;
        Unit body = FpsBody!;
        SN.Vector3 p = PoseOf(body, body.Position, body.Heading).p;
        SN.Vector4 c = SN.Vector4.Transform(new SN.Vector4(p, 1), _view * _proj);
        SN.Vector2 s = new SN.Vector2((c.X / c.W * 0.5f + 0.5f) * _fbW, (0.5f - c.Y / c.W * 0.5f) * _fbH);
        float jump = _fpsTestLast is { } last ? SN.Vector2.Distance(last, s) : 0;
        _fpsTestLast = s;
        HotPoint? nf = _session!.Fire.HotPoints.Where(h => h.Lit).OrderBy(h => SN.Vector2.Distance(new SN.Vector2(h.Position.X, h.Position.Y), new SN.Vector2(body.Position.X, body.Position.Y))).FirstOrDefault();
        string near = nf == null ? "-" : $"{nf.Name} d={SN.Vector2.Distance(new SN.Vector2(nf.Position.X, nf.Position.Y), new SN.Vector2(body.Position.X, body.Position.Y)):0} angle={MathF.Atan2(nf.Position.Y - body.Position.Y, nf.Position.X - body.Position.X):0.00} cap={body.Heading:0.00} regard={MathF.IEEERemainder(_fpsYaw, 2 * MathF.PI):0.00} portee={body.Nozzle?.RangeMax:0}";
        Console.WriteLine($"mesure FPS : {near} t={_session!.Time:0.000} écran=({s.X:0.0},{s.Y:0.0}) écart={jump:0.00} pos=({body.Position.X:0},{body.Position.Y:0}) cible={(_fpsAimer?.Target?.Name ?? "-")} jet={(_fpsJetEnd is { } je ? $"{je.X:0},{je.Y:0},{je.Z:0}" : "-")} curseur={_cur}");
    }
}
