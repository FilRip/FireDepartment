using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SN = System.Numerics;

namespace OpenFD.MG;

// tuyaux (option Gameplay.EnableHoses) : dessin en 3D de l'état du jeu (FireHoses.cs, SupplyHoses.cs) ;
//  • jaunes : du flanc du camion (ou d'un enrouleur) au pompier qui tient le tuyau (sous sa bouteille), canon compris,
//    ou au bout qui revient pendant le rembobinage, ou au bout posé à terre ;
//  • rouges : d'une bouche d'incendie (ou d'un lac) branchée par un pompier jusqu'aux camions à sa portée ; d'un
//    camion-citerne jusqu'au camion qu'il remplit.
// Le tuyau est souple : ses coins sont arrondis (il tourne vite, mais jamais à angle droit), et il n'est jamais tout
// droit : il ondule un peu de part et d'autre, tous les 60 cm environ.
public sealed partial class OpenFDGame
{
    /// <summary>Rayon du tuyau (cm) : 16 cm de diamètre, pour qu'on le voie de haut.</summary>
    private const float HoseRadius = 8f;

    /// <summary>Faces autour du tuyau.</summary>
    private const int HoseSides = 8;

    /// <summary>Ondulation : écart (cm) au plus de part et d'autre de la ligne, et longueur (cm) d'une ondulation.</summary>
    private const float HoseWiggle = 9f, HoseWiggleStep = 60f;

    private static readonly SN.Vector3 HoseYellow = new SN.Vector3(0.95f, 0.78f, 0.12f);
    private static readonly SN.Vector3 HoseRed = new SN.Vector3(0.78f, 0.1f, 0.08f);

    private BasicEffect? _hoseFx;
    private readonly List<VertexPositionNormalTexture> _hoseVerts = new();
    private readonly List<int> _hoseIdx = new();
    private readonly List<(int start, int count, SN.Vector3 color)> _hoseRuns = new();

    // essai : FD3_TUYAUX force l'option des tuyaux, quel que soit le réglage
    private static readonly bool HosesTest = Environment.GetEnvironmentVariable("FD3_TUYAUX") != null;

    private bool HosesOn => UnitManager.EnableHoses && _session != null && !_map;

    // essais (captures) des tuyaux, une fois chacun (s : secondes de partie) :
    //  FD3_PRENDRE=s → les pompiers qui ont besoin d'un tuyau vont en prendre un au camion le plus proche ;
    //  FD3_POSER=s → le premier pompier qui tient un tuyau le pose à terre ;
    //  FD3_REPRENDRE=s → le premier pompier sans tuyau va reprendre un tuyau à terre ;
    //  FD3_RETOUR=s → le premier pompier qui tient un tuyau est renvoyé à son camion (rembobinage) ;
    //  FD3_BRANCHER=s → le pompier à pied le plus proche de la bouche la plus proche va la brancher ;
    //  FD3_CAMION_ALLER=s,x,y → le premier camion qui donne des tuyaux roule jusqu'en (x, y)
    private readonly HashSet<string> _hoseTestsDone = new();

    private void HoseTests()
    {
        if (_session == null || _menu)
            return;
        float t = (float)_session.Time;
        UnitManager um = _session.Units;
        bool Due(string name, out float[] args)
        {
            args = Array.Empty<float>();
            if (_hoseTestsDone.Contains(name) || Environment.GetEnvironmentVariable(name) is not { } v)
                return false;
            args = v.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return t > args[0];
        }
        List<Unit> walkers = um.Active.Where(u => !u.IsVehicle && !u.OnBoard && !u.Hidden && !u.Unconscious).ToList();
        if (Due("FD3_PRENDRE", out _) && walkers.Count > 0)
        {
            _hoseTestsDone.Add("FD3_PRENDRE");
            foreach (Unit u in walkers.Where(u => UnitManager.NeedsHose(u) && u.Hose == null))
                if (um.Active.Where(UnitManager.HoseTruck).OrderBy(v => SN.Vector3.Distance(v.Position, u.Position)).FirstOrDefault() is { } tk)
                    DoGoToVehicle(u, tk);
            Console.WriteLine("essai tuyaux : les pompiers vont prendre un tuyau");
        }
        if (Due("FD3_POSER", out _) && walkers.FirstOrDefault(u => u.Hose is { State: HoseState.Held }) is { } dropper)
        {
            _hoseTestsDone.Add("FD3_POSER");
            DoDropHose(dropper);
            if (Environment.GetEnvironmentVariable("FD3_POSER_PARTIR") != null)
                um.Order(dropper, new SN.Vector2(dropper.Position.X - 250, dropper.Position.Y));   // essai : il s'éloigne, on voit la lance
            Console.WriteLine($"essai tuyaux : {dropper.Name} pose son tuyau ({dropper.Status}) en ({dropper.Position.X:0}, {dropper.Position.Y:0}, {dropper.Position.Z:0}) ; caméra {_yaw:0.00} {_pitch:0.00} {_dist:0}");
        }
        if (Due("FD3_REPRENDRE", out _) && um.Hoses.FirstOrDefault(h => h.State == HoseState.Dropped) is { } loose
            && walkers.Where(u => UnitManager.NeedsHose(u) && u.Hose == null).OrderBy(u => SN.Vector3.Distance(u.Position, loose.End)).FirstOrDefault() is { } picker)
        {
            _hoseTestsDone.Add("FD3_REPRENDRE");
            DoPickHose(picker, loose);
            Console.WriteLine($"essai tuyaux : {picker.Name} va reprendre le tuyau ({picker.Status})");
        }
        if (Due("FD3_RETOUR", out _) && walkers.FirstOrDefault(u => u.Hose is { State: HoseState.Held }) is { } back)
        {
            _hoseTestsDone.Add("FD3_RETOUR");
            if (back.Hose!.Truck is { } tkBack)
                DoGoToVehicle(back, tkBack);
            else
                DoGoToReel(back, back.Hose.Reel!);
            Console.WriteLine($"essai tuyaux : {back.Name} renvoyé à son camion ({back.Status})");
        }
        if (Due("FD3_BRANCHER", out _))
        {
            Unit? who = null;
            SupplyPoint? best = null;
            float bd = float.MaxValue;
            foreach (Unit u in walkers)
                foreach (SupplyPoint sp in um.Supplies)
                    if (SN.Vector3.Distance(u.Position, sp.Position) is float d && d < bd)
                    {
                        bd = d;
                        who = u;
                        best = sp;
                    }
            // (pompiers cachés pendant une cinématique : on attend qu'ils soient là)
            if (who != null && best != null)
            {
                _hoseTestsDone.Add("FD3_BRANCHER");
                DoGoToSupply(who, best);
                Console.WriteLine($"essai brancher : {who.Name} → {best.Name} ({who.Status})");
            }
        }
        // FD3_CANON_ALLER=s,dx,dy → le premier pompier « canon » à pied marche de (dx, dy)
        if (Due("FD3_CANON_ALLER", out float[] ca) && ca.Length == 3 && walkers.FirstOrDefault(u => u.IsCanon) is { } cn)
        {
            _hoseTestsDone.Add("FD3_CANON_ALLER");
            Console.WriteLine($"essai canon : {cn.Name} part de ({cn.Position.X:0}, {cn.Position.Y:0}, {cn.Position.Z:0})");
            um.Order(cn, new SN.Vector2(cn.Position.X + ca[1], cn.Position.Y + ca[2]));
            _follow = cn;   // la caméra le suit
        }
        if (Due("FD3_CAMION_ALLER", out float[] c) && c.Length == 3 && um.Active.FirstOrDefault(UnitManager.HoseTruck) is { } tk2)
        {
            _hoseTestsDone.Add("FD3_CAMION_ALLER");
            DoDrive(tk2, new SN.Vector2(c[1], c[2]));
            Console.WriteLine($"essai camion : {tk2.Name} → ({c[1]}, {c[2]})");
        }
    }

    /// <summary>À chaque image de la partie (Update, aussi pendant les captures) : les essais.</summary>
    private void HoseTick()
    {
        if (Host == null)
            _session?.Units.Notices.Clear();   // sans script de mission, pas de panneau des messages (UpdateCinema)
        if (HosesOn || Environment.GetEnvironmentVariable("FD3_CANON_ALLER") != null)
            HoseTests();
    }

    /// <summary>Sol (au rayon du tuyau près) sous un point.</summary>
    private SN.Vector3 OnGround(SN.Vector3 p) => new SN.Vector3(p.X, p.Y, _session!.Units.GroundZ(new SN.Vector2(p.X, p.Y)) + HoseRadius);

    /// <summary>Dessine les tuyaux (après le décor et les unités : le tampon de profondeur cache ce qui passe derrière).</summary>
    private void RenderHoses(Matrix viewProj)
    {
        if (!HosesOn || _cineOn)
            return;
        _hoseVerts.Clear();
        _hoseIdx.Clear();
        _hoseRuns.Clear();
        UnitManager um = _session!.Units;
        // jaunes : tuyaux des pompiers
        foreach (Hose h in um.Hoses)
        {
            SN.Vector3 outlet = UnitManager.HoseSource(h);
            List<SN.Vector3> line = new List<SN.Vector3>(h.Points.Count + 8) { outlet };
            // du raccord jusqu'au premier point posé : au sol (le camion a pu rouler)
            if (h.Points.Count > 0)
                line.AddRange(GroundLine(OnGround(outlet), Lift(h.Points[0])));
            line.AddRange(h.Points.Skip(1).Select(Lift));
            if (h.State == HoseState.Held && h.Holder is { } u)
            {
                // le tuyau monte du sol, derrière le pompier, jusque sous la bouteille qu'il porte dans le dos (sinon,
                // modèle sans bouteille : à sa main)
                SN.Vector2 fwd = new SN.Vector2(MathF.Cos(u.Heading), MathF.Sin(u.Heading));
                SN.Vector3? attach = !u.OnBoard && !u.Hidden && _chars.TryGetValue(u, out CharAnim? ca) ? ca.HoseAttach : null;
                SN.Vector3 foot = attach is { } at
                    ? new SN.Vector3(at.X, at.Y, u.Position.Z + HoseRadius) - new SN.Vector3(fwd * 35, 0)
                    : u.Position + new SN.Vector3(0, 0, HoseRadius);
                if (SN.Vector3.Distance(line[^1], foot) > 1)
                    line.Add(foot);
                line.Add(attach ?? u.Position + new SN.Vector3(fwd * 25, 85));
            }
            else if (DroppedNozzle(h) is { } nz)
            {
                // posé à terre : le tuyau entre un peu dans l'arrière de la lance (pas de trou entre les deux)
                line.Add(nz.joint);
            }
            else
                line.Add(Lift(h.End));
            AddHose(line, HoseYellow, h.Id * 7919);
        }
        // rouges : bouche (ou lac) branchée jusqu'aux camions qui y sont reliés, ou jusqu'au bout de son tuyau resté à terre ;
        // camion-citerne jusqu'au camion qu'il remplit
        foreach ((uint spId, SN.Vector3 loose) in um.SupplyHoseEnds)
            if (um.Supplies.FirstOrDefault(s => s.Id == spId) is { } spl)
                AddHose(GroundLine(spl.Position + new SN.Vector3(0, 0, 40), Lift(loose)), HoseRed, (int)spId * 17);
        foreach (Unit v in um.Active.Where(u => u.IsVehicle && !u.Destroyed && (u.Nozzle is { InfiniteReserve: false } || (u.Nozzle == null && u.TankMax > 0))))
        {
            SN.Vector2 vp = new SN.Vector2(v.Position.X, v.Position.Y);
            bool hydrant = false;
            foreach (SupplyPoint sp in um.Supplies)
            {
                if (v.SupplyLink != sp.Id)
                    continue;
                SN.Vector3 outlet = UnitManager.HoseOutlet(v, UnitManager.HoseSideOf(v, sp.Position));
                List<SN.Vector3> line = GroundLine(sp.Position + new SN.Vector3(0, 0, 40), OnGround(outlet));
                line.Add(outlet);
                AddHose(line, HoseRed, (int)sp.Id + v.Id * 31);
                hydrant = true;
            }
            if (!hydrant && !v.Moving && um.VehicleDonor(v) is { } donor && SN.Vector2.Distance(new SN.Vector2(donor.Position.X, donor.Position.Y), vp) > 300)
            {
                SN.Vector3 a = UnitManager.HoseOutlet(donor, UnitManager.HoseSideOf(donor, v.Position)), b = UnitManager.HoseOutlet(v, UnitManager.HoseSideOf(v, donor.Position));
                List<SN.Vector3> line = new List<SN.Vector3> { a };
                line.AddRange(GroundLine(OnGround(a), OnGround(b)));
                line.Add(b);
                AddHose(line, HoseRed, donor.Id * 131 + v.Id);
            }
        }
        if (_hoseIdx.Count == 0)
            return;
        _hoseFx ??= new BasicEffect(GraphicsDevice) { LightingEnabled = true, VertexColorEnabled = false, TextureEnabled = false, PreferPerPixelLighting = false };
        _hoseFx.World = Matrix.Identity;
        _hoseFx.View = Matrix.Identity;
        _hoseFx.Projection = viewProj;
        _hoseFx.AmbientLightColor = new Vector3(0.45f, 0.45f, 0.45f) * _nightDim;
        _hoseFx.DirectionalLight0.Enabled = true;
        _hoseFx.DirectionalLight0.Direction = new Vector3(_sunDir.X, _sunDir.Y, _sunDir.Z);
        _hoseFx.DirectionalLight0.DiffuseColor = new Vector3(0.7f, 0.7f, 0.7f) * _nightDim;
        _hoseFx.DirectionalLight0.SpecularColor = new Vector3(0.15f, 0.15f, 0.15f) * _nightDim;
        _hoseFx.DirectionalLight1.Enabled = false;
        _hoseFx.DirectionalLight2.Enabled = false;
        _hoseFx.SpecularPower = 16;
        GraphicsDevice gd = GraphicsDevice;
        gd.BlendState = BlendState.Opaque;
        gd.DepthStencilState = DepthStencilState.Default;
        gd.RasterizerState = RasterizerState.CullNone;
        // une couleur par appel (BasicEffect sans couleur de sommet) : chaque tuyau est un morceau de _hoseRuns
        VertexPositionNormalTexture[] verts = _hoseVerts.ToArray();
        int[] idx = _hoseIdx.ToArray();
        foreach ((int start, int count, SN.Vector3 color) in _hoseRuns)
        {
            _hoseFx.DiffuseColor = new Vector3(color.X, color.Y, color.Z);
            foreach (EffectPass pass in _hoseFx.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, verts, 0, verts.Length, idx, start, count / 3);
            }
        }
    }

    /// <summary>
    /// Forme de la lance (pièce « launchfire » du modèle du pompier), dans le repère de la pièce : axe (de l'arrière vers
    /// la sortie de l'eau), dessus, centre de son arrière (là où le tuyau entre : moyenne des sommets des 3 derniers cm),
    /// et creux le plus bas sous cet arrière (pour qu'elle ne s'enfonce pas dans le sol). Null : pas de lance dans ce modèle.
    /// </summary>
    private readonly Dictionary<string, (CharacterRig.Part part, SN.Vector3 axis, SN.Vector3 up, SN.Vector3 tail, float below)?> _nozzleShapes = new(StringComparer.OrdinalIgnoreCase);

    private (CharacterRig.Part part, SN.Vector3 axis, SN.Vector3 up, SN.Vector3 tail, float below)? NozzleShape(Unit u, CharAnim a)
    {
        if (_nozzleShapes.TryGetValue(u.Model, out (CharacterRig.Part part, SN.Vector3 axis, SN.Vector3 up, SN.Vector3 tail, float below)? known))
            return known;
        _nozzleShapes[u.Model] = null;
        CharacterRig? rig = a.Rig;
        CharacterRig.Part? part = rig?.Parts.FirstOrDefault(p => p.Skin == null && rig.Names[p.Node].Contains("launchfire", StringComparison.OrdinalIgnoreCase));
        if (rig == null || part == null)
            return null;
        float[] pos;
        try { pos = _assets.LoadMesh(_mission, part.Mesh, "gfx").Mesh.Positions; } catch { return null; }
        if (pos.Length < 3)
            return null;
        List<SN.Vector3> verts = new List<SN.Vector3>(pos.Length / 3);
        for (int i = 0; i + 2 < pos.Length; i += 3)
            verts.Add(new SN.Vector3(pos[i], pos[i + 1], pos[i + 2]));
        SN.Vector3 lo = new SN.Vector3(float.MaxValue), hi = new SN.Vector3(float.MinValue);
        foreach (SN.Vector3 v in verts)
        {
            lo = SN.Vector3.Min(lo, v);
            hi = SN.Vector3.Max(hi, v);
        }
        SN.Vector3 size = hi - lo;
        SN.Vector3[] axes = { SN.Vector3.UnitX, SN.Vector3.UnitY, SN.Vector3.UnitZ };
        float[] ext = { size.X, size.Y, size.Z };
        int k = ext[0] >= ext[1] && ext[0] >= ext[2] ? 0 : ext[1] >= ext[2] ? 1 : 2;
        // sens de la sortie de l'eau : pose « arroser » du pompier, qui regarde vers −Y (CharYaw) ; la lance pointe devant lui
        SN.Matrix4x4 w = SN.Matrix4x4.Identity;
        if (a.Tags.TryGetValue("ATTACKFIRE", out string? file) && Clip(file) is { } clip)
            w = rig.Pose(clip, 0)[part.Node];
        SN.Vector3 axis = axes[k];
        if (SN.Vector3.Dot(SN.Vector3.TransformNormal(axis, w), -SN.Vector3.UnitY) < 0)
            axis = -axis;
        // dessus : des deux autres axes, celui qui monte le plus dans cette pose
        int j1 = (k + 1) % 3, j2 = (k + 2) % 3;
        float z1 = SN.Vector3.TransformNormal(axes[j1], w).Z, z2 = SN.Vector3.TransformNormal(axes[j2], w).Z;
        int j = MathF.Abs(z1) >= MathF.Abs(z2) ? j1 : j2;
        SN.Vector3 up = axes[j] * (SN.Vector3.TransformNormal(axes[j], w).Z < 0 ? -1 : 1);
        // arrière : là où entre le tuyau (le morceau de tuyau de la lance) ; centre de la section des 6 derniers cm (milieu
        // de leur étendue de côté et en hauteur), sur le plan du bout
        float back = verts.Min(v => SN.Vector3.Dot(v, axis));
        List<SN.Vector3> rear = verts.Where(v => SN.Vector3.Dot(v, axis) <= back + 6).ToList();
        SN.Vector3 across = SN.Vector3.Cross(axis, up);
        float upMid = (rear.Min(v => SN.Vector3.Dot(v, up)) + rear.Max(v => SN.Vector3.Dot(v, up))) / 2;
        float sideMid = (rear.Min(v => SN.Vector3.Dot(v, across)) + rear.Max(v => SN.Vector3.Dot(v, across))) / 2;
        SN.Vector3 tail = axis * back + up * upMid + across * sideMid;
        float below = verts.Max(v => -SN.Vector3.Dot(v - tail, up));
        (CharacterRig.Part part, SN.Vector3 axis, SN.Vector3 up, SN.Vector3 tail, float below) shape = (part, axis, up, tail, below);
        if (Environment.GetEnvironmentVariable("FD3_POSER") != null)
            Console.WriteLine($"essai lance : {part.Mesh} longueur {ext[k]:0} ; arrière {rear.Count} sommets, section {rear.Max(v => SN.Vector3.Dot(v, up)) - rear.Min(v => SN.Vector3.Dot(v, up)):0.0} × {rear.Max(v => SN.Vector3.Dot(v, across)) - rear.Min(v => SN.Vector3.Dot(v, across)):0.0} cm, écart {rear.Max(v => SN.Vector3.Distance(v, tail)):0.0} cm du centre ; creux sous l'arrière {below:0.0} cm");
        _nozzleShapes[u.Model] = shape;
        return shape;
    }

    /// <summary>
    /// Lance au bout d'un tuyau posé à terre : son maillage, sa place (pièce → monde) et le point où le tuyau y entre (le
    /// tuyau jaune s'arrête là, sans trou). Null : tuyau tenu, pas de lance dans le modèle.
    /// </summary>
    private (MeshGpu mesh, SN.Matrix4x4 world, SN.Vector3 joint)? DroppedNozzle(Hose h)
    {
        if (h.State != HoseState.Dropped || h.LastHolder is not { } u)
            return null;
        CharAnim a = Char(u, u.Model, "Design\\Unit\\" + u.ClassPath + ".class");
        if (NozzleShape(u, a) is not { } s)
            return null;
        if (!_partMeshes.TryGetValue(s.part.Mesh, out MeshGpu? mesh))
        {
            try { mesh = Upload(_assets.LoadMesh(_mission, s.part.Mesh, "gfx")); } catch { mesh = null; }
            _partMeshes[s.part.Mesh] = mesh;
        }
        if (mesh == null)
            return null;
        // sens du tuyau au bout : du dernier point posé (à plus de 10 cm) vers le bout ; sinon, en s'éloignant du camion
        SN.Vector2 end = new SN.Vector2(h.End.X, h.End.Y);
        SN.Vector3 src = UnitManager.HoseSource(h);
        SN.Vector2 d = end - new SN.Vector2(src.X, src.Y);
        for (int i = h.Points.Count - 1; i >= 0; i--)
        {
            SN.Vector2 p = new SN.Vector2(h.Points[i].X, h.Points[i].Y);
            if (SN.Vector2.Distance(p, end) > 10)
            {
                d = end - p;
                break;
            }
        }
        d = d.LengthSquared() > 1e-4f ? SN.Vector2.Normalize(d) : SN.Vector2.UnitX;
        SN.Vector3 dir = new SN.Vector3(d, 0);
        SN.Vector3 side = SN.Vector3.Cross(s.axis, s.up), sideW = SN.Vector3.Cross(dir, SN.Vector3.UnitZ);
        // pièce → monde : axe de la lance → sens du tuyau, dessus → vertical ; l'arrière au bout du tuyau, à la hauteur
        // du tuyau (ou plus haut si la lance toucherait le sol)
        SN.Matrix4x4 from = new SN.Matrix4x4(s.axis.X, s.axis.Y, s.axis.Z, 0, s.up.X, s.up.Y, s.up.Z, 0, side.X, side.Y, side.Z, 0, 0, 0, 0, 1);
        SN.Matrix4x4 to = new SN.Matrix4x4(dir.X, dir.Y, dir.Z, 0, 0, 0, 1, 0, sideW.X, sideW.Y, sideW.Z, 0, 0, 0, 0, 1);
        SN.Vector3 joint = h.End + new SN.Vector3(0, 0, MathF.Max(HoseRadius, s.below + 0.5f));
        SN.Matrix4x4 world = SN.Matrix4x4.CreateTranslation(-s.tail) * SN.Matrix4x4.Transpose(from) * to * SN.Matrix4x4.CreateTranslation(joint);
        // le tuyau jaune (plus gros) recouvre les premiers centimètres du bout rouge de la lance : pas de jour entre les deux
        return (mesh, world, joint + dir * 12);
    }

    /// <summary>
    /// Tuyaux posés à terre : la lance du dernier pompier qui le tenait est couchée au bout, dans le sens du tuyau (elle
    /// disparaît quand un pompier le reprend : il la tient alors, cachée hors arrosage comme d'habitude).
    /// </summary>
    private void RenderDroppedNozzles()
    {
        if (!HosesOn || _cineOn || _ghostPass)
            return;
        foreach (Hose h in _session!.Units.Hoses)
            if (DroppedNozzle(h) is { } n)
                DrawMesh(n.mesh, n.world.X());
    }

    /// <summary>Bas de la bouteille (pièce rigide, repère de la pièce) : centre des sommets les plus bas (3 cm) en pose de repos. Null : pièce illisible.</summary>
    private readonly Dictionary<string, SN.Vector3?> _bottleBottoms = new(StringComparer.OrdinalIgnoreCase);

    private SN.Vector3? BottleBottom(CharacterRig rig, CharacterRig.Part part)
    {
        if (_bottleBottoms.TryGetValue(part.Mesh, out SN.Vector3? known))
            return known;
        _bottleBottoms[part.Mesh] = null;
        float[] pos;
        try { pos = _assets.LoadMesh(_mission, part.Mesh, "gfx").Mesh.Positions; } catch { return null; }
        if (pos.Length < 3)
            return null;
        SN.Matrix4x4 rest = rig.Pose(null, 0)[part.Node];
        List<(SN.Vector3 local, float z)> verts = new List<(SN.Vector3 local, float z)>(pos.Length / 3);
        for (int i = 0; i + 2 < pos.Length; i += 3)
        {
            SN.Vector3 v = new SN.Vector3(pos[i], pos[i + 1], pos[i + 2]);
            verts.Add((v, SN.Vector3.Transform(v, rest).Z));
        }
        float low = verts.Min(v => v.z);
        List<SN.Vector3> bottom = verts.Where(v => v.z <= low + 3).Select(v => v.local).ToList();
        SN.Vector3 lo = bottom.Aggregate(new SN.Vector3(float.MaxValue), SN.Vector3.Min), hi = bottom.Aggregate(new SN.Vector3(float.MinValue), SN.Vector3.Max);
        SN.Vector3? res = (lo + hi) / 2;
        _bottleBottoms[part.Mesh] = res;
        return res;
    }

    /// <summary>Point du sol (tel que le jeu le pose) relevé du rayon du tuyau : le tuyau repose sur le sol.</summary>
    private static SN.Vector3 Lift(SN.Vector3 p) => p + new SN.Vector3(0, 0, HoseRadius);

    /// <summary>Ligne posée au sol entre deux points (hauteur du sol tous les 50 cm ; pas sur un toit : la ligne droite alors).</summary>
    private List<SN.Vector3> GroundLine(SN.Vector3 from, SN.Vector3 to)
    {
        List<SN.Vector3> line = new List<SN.Vector3> { from };
        SN.Vector2 a = new SN.Vector2(from.X, from.Y), b = new SN.Vector2(to.X, to.Y);
        float d = SN.Vector2.Distance(a, b);
        float z0 = _session!.Units.GroundZ(a), z1 = _session.Units.GroundZ(b);
        int n = Math.Max(1, (int)(d / 50));
        for (int i = 1; i < n; i++)
        {
            float t = i / (float)n;
            SN.Vector2 c = SN.Vector2.Lerp(a, b, t);
            float zLine = z0 + (z1 - z0) * t;
            float zg = _session.Units.GroundZ(c);
            line.Add(new SN.Vector3(c, (MathF.Abs(zg - zLine) > 80 ? zLine : zg) + HoseRadius));
        }
        line.Add(to);
        return line;
    }

    /// <summary>
    /// Ondulation du tuyau : la ligne est reprise tous les 20 cm et chaque point écarté de côté (à plat) d'une valeur qui
    /// varie doucement le long du sol (bruit continu, propre à chaque tuyau par sa graine) ; rien aux deux bouts, qui
    /// restent à leur place. Le même endroit du sol donne le même écart d'une image à l'autre : le tuyau ne tremble pas.
    /// </summary>
    private static List<SN.Vector3> Wiggle(List<SN.Vector3> line, int seed)
    {
        List<SN.Vector3> res = new List<SN.Vector3>();
        float total = 0;
        for (int i = 1; i < line.Count; i++)
            total += SN.Vector3.Distance(line[i - 1], line[i]);
        if (total < 1)
            return line;
        const float Sample = 20f;
        float walked = 0;
        res.Add(line[0]);
        for (int i = 1; i < line.Count; i++)
        {
            SN.Vector3 a = line[i - 1], b = line[i];
            float seg = SN.Vector3.Distance(a, b);
            if (seg < 1e-3f)
                continue;
            SN.Vector3 dir = (b - a) / seg;
            SN.Vector3 side = SN.Vector3.Cross(SN.Vector3.UnitZ, dir);
            side = side.LengthSquared() > 1e-4f ? SN.Vector3.Normalize(side) : SN.Vector3.UnitX;
            int steps = Math.Max(1, (int)(seg / Sample));
            for (int s = 1; s <= steps; s++)
            {
                float t = s / (float)steps;
                SN.Vector3 p = SN.Vector3.Lerp(a, b, t);
                float at = walked + seg * t;
                // plein écart au-delà de 60 cm des bouts, rien sur les bouts
                float fade = MathF.Min(1, MathF.Min(at, total - at) / HoseWiggleStep);
                float n = Noise(p.X / HoseWiggleStep, p.Y / HoseWiggleStep, seed);
                res.Add(p + side * (n * HoseWiggle * fade));
            }
            walked += seg;
        }
        res[^1] = line[^1];
        return res;
    }

    /// <summary>Bruit continu de -1 à 1 sur le plan (valeurs au hasard aux nœuds d'une grille, adoucies entre eux).</summary>
    private static float Noise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return (a + (b - a) * fx) * (1 - fy) + (c + (d - c) * fx) * fy;
    }

    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFF) / 32767.5f - 1f;
        }
    }

    /// <summary>
    /// Ajoute un tuyau (tube rond autour de la ligne) aux sommets à dessiner : coins d'abord arrondis (trois passes, le
    /// tuyau tourne en courbe, jamais à angle droit), puis ondulé, puis adouci une dernière fois.
    /// </summary>
    private void AddHose(List<SN.Vector3> raw, SN.Vector3 color, int seed)
    {
        if (raw.Count < 2)
            return;
        List<SN.Vector3> line = Smooth(Wiggle(Smooth(raw, 3), seed), 1);
        int first = _hoseVerts.Count, idxStart = _hoseIdx.Count;
        SN.Vector3 prevSide = SN.Vector3.UnitX;
        int rings = 0;
        for (int i = 0; i < line.Count; i++)
        {
            SN.Vector3 dir = i < line.Count - 1 ? line[i + 1] - line[i] : line[i] - line[i - 1];
            if (dir.LengthSquared() < 1e-4f)
                continue;
            dir = SN.Vector3.Normalize(dir);
            // repère autour de la ligne, gardé d'un point à l'autre (pas de torsion)
            SN.Vector3 side = SN.Vector3.Cross(SN.Vector3.UnitZ, dir);
            if (side.LengthSquared() < 1e-4f)
                side = prevSide;
            side = SN.Vector3.Normalize(side);
            prevSide = side;
            SN.Vector3 up = SN.Vector3.Normalize(SN.Vector3.Cross(dir, side));
            for (int k = 0; k < HoseSides; k++)
            {
                float a = k * MathF.Tau / HoseSides;
                SN.Vector3 n = side * MathF.Cos(a) + up * MathF.Sin(a);
                SN.Vector3 p = line[i] + n * HoseRadius;
                _hoseVerts.Add(new VertexPositionNormalTexture(new Vector3(p.X, p.Y, p.Z), new Vector3(n.X, n.Y, n.Z), Vector2.Zero));
            }
            rings++;
            if (rings == 1)
                continue;
            int r0 = first + (rings - 2) * HoseSides, r1 = first + (rings - 1) * HoseSides;
            for (int k = 0; k < HoseSides; k++)
            {
                int k1 = (k + 1) % HoseSides;
                _hoseIdx.Add(r0 + k);
                _hoseIdx.Add(r1 + k);
                _hoseIdx.Add(r1 + k1);
                _hoseIdx.Add(r0 + k);
                _hoseIdx.Add(r1 + k1);
                _hoseIdx.Add(r0 + k1);
            }
        }
        if (_hoseIdx.Count > idxStart)
            _hoseRuns.Add((idxStart, _hoseIdx.Count - idxStart, color));
    }

    /// <summary>Ligne adoucie (coins coupés, Chaikin) : le tuyau fait des courbes, pas des angles.</summary>
    private static List<SN.Vector3> Smooth(List<SN.Vector3> pts, int passes)
    {
        List<SN.Vector3> cur = pts;
        for (int p = 0; p < passes && cur.Count > 2; p++)
        {
            List<SN.Vector3> next = new List<SN.Vector3>(cur.Count * 2) { cur[0] };
            for (int i = 0; i < cur.Count - 1; i++)
            {
                next.Add(SN.Vector3.Lerp(cur[i], cur[i + 1], 0.25f));
                next.Add(SN.Vector3.Lerp(cur[i], cur[i + 1], 0.75f));
            }
            next.Add(cur[^1]);
            cur = next;
        }
        return cur;
    }
}
