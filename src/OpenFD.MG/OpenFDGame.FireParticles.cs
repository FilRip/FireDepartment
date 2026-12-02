using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OpenFD.Fire;
using OpenFD.Game;
using SN = System.Numerics;

namespace OpenFD.MG;

// Feu en particules (option « Feu en particules », essai) : chaque foyer émet sans cesse des flammèches qui naissent au sol
// dans l'étendue du foyer, montent en ondulant, grandissent puis rétrécissent, passent du jaune pâle à l'orange puis au rouge
// sombre et s'éteignent. Chacune porte les images animées des flammes du jeu (comme le feu en images) ; là où beaucoup se
// superposent, la lumière ajoutée rend le cœur du feu jaune et presque blanc. Le dessin reprend celui des flammes en images
// (suie, flammes teintées, lumière ajoutée). Purement visuel : la simulation (et donc les replays) n'en dépend pas.
public sealed partial class OpenFDGame
{
    private struct FireParticle
    {
        public SN.Vector3 Pos, Vel;
        public float Age, Life, Size, Heat, Frame, Wobble;
        public char Type;
        public bool Mirror;
        public bool Jet;          // flammèche d'un jet de propane : file droit, à plat, de la sortie du tuyau jusqu'au bout
        public float SizeEnd;     // jet : taille au bout du jet (Size : à la sortie du tuyau)
        public string Model;
    }

    private readonly List<FireParticle> _fireParticles = new();
    private readonly Dictionary<object, float> _fireEmitDebt = new();   // flammèches dues par source (fraction gardée d'une image à l'autre)
    private readonly HashSet<object> _fireEmitSeen = new();             // sources qui ont émis à cette image (les autres sont oubliées)
    private readonly Random _fireRandom = new Random(1234);
    private float _fireParticlesTime = -1;

    private const int MaxFireParticles = 9000;
    private const float FireParticleLifeMin = 0.7f, FireParticleLifeMax = 1.3f;
    private const float FireParticleCoverage = 4f;     // flammèches visibles à la fois / flammes du feu en images
    private const float FireParticleRise = 90f;        // vitesse de départ vers le haut (cm/s, pour une flamme d'un mètre)
    private const float FireParticleBuoyancy = 160f;   // l'air chaud accélère la montée (cm/s², même échelle)
    private const float FireParticleDrag = 1.6f;       // freinage (par seconde)
    private const float FireParticleGlow = 0.2f;       // lumière ajoutée par flammèche (le feu en images : FlameGlow)
    private const float FireParticleSize = 1.05f;      // taille d'une flammèche / taille d'une flamme du feu en images

    /// <summary>Un foyer en particules : les flammèches dues pendant <paramref name="dt"/> naissent dans son étendue.</summary>
    private void FireEmit(HotPoint h, float k, float dt) =>
        FireEmitAt(h, h.Position, FireRoom(h), k, h.Class.FireType, h.Class.LifeDamageRange, h.Class.Volume, h.Class.Fire1, dt, SN.Vector3.Zero);

    /// <summary>
    /// Une source de flammèches (foyer, feu sur un véhicule abîmé, point d'un jet de flammes), mêmes réglages que les flammes
    /// en images (FlamesAt) ; <paramref name="key"/> la désigne d'une image à l'autre. <paramref name="push"/> : vitesse de
    /// départ en plus (le propane qui sort du tuyau).
    /// </summary>
    private void FireEmitAt(object key, SN.Vector3 pos, (float clear, SN.Vector2 away) room0, float k, char fireType, float reach, FireVolume vol,
        FireLook? look0, float dt, SN.Vector3 push)
    {
        _fireEmitSeen.Add(key);
        if (dt <= 0 || _fireParticles.Count >= MaxFireParticles)
            return;
        FireLook look = look0 ?? DefaultFireLook;
        if (look.Model.StartsWith("electric", StringComparison.OrdinalIgnoreCase) || look.Model.StartsWith("fire_burst", StringComparison.OrdinalIgnoreCase))
            look = look with { Model = DefaultFlameModel };
        float spread = MathF.Max(30, reach * Lerp(vol.StartXY, vol.SizeXY, k));
        float tall = MathF.Max(0, reach * Lerp(vol.StartZ, vol.SizeZ, k));
        // près d'un mur : poussé vers l'intérieur de la pièce, sans trop dépasser le mur (comme les flammes en images)
        (float clear, SN.Vector2 away) = room0;
        float shift = MathF.Min(140, MathF.Max(0, 120 - clear));
        SN.Vector3 centre = pos + new SN.Vector3(away * shift, 0);
        float room = clear + shift;
        spread = MathF.Min(spread, MathF.Max(20, room - 40));
        bool box = vol.Shape == "box";
        float areaM2 = (box ? 4 * spread * spread : MathF.PI * spread * spread) / 10000f;
        float flames = Math.Clamp(look.Density * areaM2 * (0.4f + 0.6f * k), 2, MaxFlamesPerFire);
        float meanLife = (FireParticleLifeMin + FireParticleLifeMax) / 2;
        float due = (_fireEmitDebt.TryGetValue(key, out float debt) ? debt : 0) + flames * FireParticleCoverage / meanLife * dt;
        int n = (int)due;
        _fireEmitDebt[key] = due - n;
        float opacity = Lerp(MathF.Max(vol.MinOpacity, FlameMinOpacity), 1, k);
        for (int q = 0; q < n && _fireParticles.Count < MaxFireParticles; q++)
        {
            float r1 = (float)_fireRandom.NextDouble(), r2 = (float)_fireRandom.NextDouble(), r3 = (float)_fireRandom.NextDouble();
            SN.Vector2 off = box
                ? new SN.Vector2((r1 * 2 - 1) * spread, (r2 * 2 - 1) * spread)
                : new SN.Vector2(MathF.Cos(r2 * MathF.Tau), MathF.Sin(r2 * MathF.Tau)) * MathF.Sqrt(r1) * spread;
            float rad = Lerp(look.MinRadius, look.MaxRadius, r3) * (0.7f + 0.3f * k);
            rad = MathF.Min(rad, MathF.Max(40, room - off.Length()));
            // cœur du foyer et feu fort : plus chaud (jaune pâle) ; bord et feu faible : rouge
            float hot = Math.Clamp(0.35f + 0.6f * k + 0.4f * (1 - off.Length() / spread) - 0.2f * (float)_fireRandom.NextDouble(), 0, 1);
            float scale = rad / 100f;   // une flamme d'un mètre de rayon : vitesses telles quelles
            _fireParticles.Add(new FireParticle
            {
                Pos = centre + new SN.Vector3(off, (float)_fireRandom.NextDouble() * tall * 0.5f + MathF.Max(0, look.HeightOffset)),
                Vel = new SN.Vector3(((float)_fireRandom.NextDouble() - 0.5f) * 30 * scale, ((float)_fireRandom.NextDouble() - 0.5f) * 30 * scale,
                    FireParticleRise * scale * (0.7f + 0.6f * (float)_fireRandom.NextDouble())) + push * (0.8f + 0.4f * (float)_fireRandom.NextDouble()),
                Age = 0,
                Life = Lerp(FireParticleLifeMin, FireParticleLifeMax, (float)_fireRandom.NextDouble()) * (0.8f + 0.4f * k),
                Size = rad * FlameScale * FireParticleSize,
                Heat = hot * opacity,
                Frame = (float)_fireRandom.NextDouble() * FlameCols * FlameRows,
                Wobble = (float)_fireRandom.NextDouble() * 100,
                Type = fireType,
                Mirror = _fireRandom.NextDouble() < 0.5,
                Model = look.Model,
            });
        }
    }

    /// <summary>
    /// Les flammèches avancent de <paramref name="dt"/> (montée, ondulation, refroidissement), puis sont posées dans les
    /// listes des flammes (_fv, _fvSoot) : dessinées comme le feu en images.
    /// </summary>
    private void FireParticlesStep(float dt, float time, SN.Vector3 right, SN.Vector3 camUp)
    {
        if (_fireParticles.Count == 0)
            return;
        SN.Vector3 flat = new SN.Vector3(right.X, right.Y, 0);
        flat = flat.LengthSquared() > 1e-6f ? SN.Vector3.Normalize(flat) : SN.Vector3.UnitX;
        SN.Vector3 upDir = camUp.Z > 0.05f ? SN.Vector3.Normalize(camUp) : SN.Vector3.UnitZ;
        int frames = FlameCols * FlameRows;
        float drag = MathF.Exp(-FireParticleDrag * dt);
        for (int i = _fireParticles.Count - 1; i >= 0; i--)
        {
            FireParticle p = _fireParticles[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                _fireParticles[i] = _fireParticles[^1];
                _fireParticles.RemoveAt(_fireParticles.Count - 1);
                continue;
            }
            float t = p.Age / p.Life;
            float w, hgt, alpha;
            SN.Vector3 tint;
            if (p.Jet)
            {
                // jet de propane : file droit, à plat, en s'élargissant ; il ne monte qu'un peu vers le bout
                p.Vel.Z += 60 * dt;
                p.Pos += p.Vel * dt;
                p.Frame += dt * (_flameFps + _flameFpsVar * Frac(p.Wobble)) * 1.5f;
                _fireParticles[i] = p;
                w = Lerp(p.Size, p.SizeEnd, MathF.Sqrt(t));
                hgt = w * 1.05f;
                tint = FlameTint(p.Type, Math.Clamp(1 - 0.55f * t, 0, 1));   // jaune pâle à la sortie, orange au bout
                alpha = t < 0.05f ? t / 0.05f : t > 0.8f ? (1 - t) / 0.2f : 1;
            }
            else
            {
                float scale = p.Size / (100 * FlameScale * FireParticleSize);
                // l'air chaud monte de plus en plus vite ; il ondule de côté (tourbillons)
                p.Vel.Z += FireParticleBuoyancy * scale * dt;
                p.Vel.X += MathF.Sin(time * 3.1f + p.Wobble) * 70 * scale * dt;
                p.Vel.Y += MathF.Cos(time * 2.7f + p.Wobble * 1.3f) * 70 * scale * dt;
                p.Vel *= drag;
                p.Pos += p.Vel * dt;
                p.Frame += dt * (_flameFps + _flameFpsVar * Frac(p.Wobble));
                _fireParticles[i] = p;
                // taille : grandit vite, puis s'amincit en montant ; étirée vers le haut
                float grow = t < 0.25f ? Lerp(0.55f, 1f, t / 0.25f) : Lerp(1f, 0.45f, (t - 0.25f) / 0.75f);
                w = p.Size * grow;
                hgt = p.Size * grow * Lerp(1.1f, 1.6f, t);
                // couleur : chaude pendant la première moitié de sa vie, puis refroidit (jaune pâle → orange → rouge sombre) ;
                // apparaît vite, s'efface à la fin
                tint = FlameTint(p.Type, Math.Clamp(p.Heat * (t < 0.4f ? 1 : 1 - 0.8f * (t - 0.4f) / 0.6f), 0, 1));
                alpha = (t < 0.12f ? t / 0.12f : t > 0.55f ? (1 - t) / 0.45f : 1) * MathF.Min(1, 0.55f + p.Heat * 0.6f);
            }
            if (alpha < 0.02f)
                continue;
            if (!_fv.TryGetValue(p.Model, out List<VertexPositionColorTexture>? list))
                _fv[p.Model] = list = new List<VertexPositionColorTexture>();
            if (!_fvSoot.TryGetValue(p.Model, out List<VertexPositionColorTexture>? soot))
                _fvSoot[p.Model] = soot = new List<VertexPositionColorTexture>();
            SN.Vector3 bottom = p.Pos - upDir * (hgt * 0.2f);
            SN.Vector3 r = flat * (w / 2);
            SN.Vector3 up = upDir * hgt;
            int frame = (((int)p.Frame) % frames + frames) % frames;
            float u0 = (frame % FlameCols) / (float)FlameCols, v0 = (frame / FlameCols) / (float)FlameRows;
            float u1 = u0 + 1f / FlameCols, v1 = v0 + 1f / FlameRows;
            if (p.Mirror)
                (u0, u1) = (u1, u0);
            // suie : seulement en haut de la vie de la flammèche (la fumée sombre au-dessus des flammes)
            if (t > 0.45f)
            {
                SN.Vector3 sr = r * 1.15f, su = up * 1.3f;
                float sootA = alpha * SootAlpha * Math.Clamp((t - 0.45f) / 0.3f, 0, 1);
                Quad(soot, (bottom - sr).X(), (bottom + sr).X(), (bottom + sr + su).X(), (bottom - sr + su).X(),
                    new Color(SootColor.X, SootColor.Y, SootColor.Z, sootA), u0, v0, u1, v1);
            }
            Quad(list, (bottom - r).X(), (bottom + r).X(), (bottom + r + up).X(), (bottom - r + up).X(),
                new Color(tint.X, tint.Y, tint.Z, alpha), u0, v0, u1, v1);
            // halo doux autour des flammèches jeunes et chaudes : le volume lumineux, jaune orangé, du cœur du feu
            if (t < 0.5f && (i & 1) == 0)
                P(p.Pos + upDir * (hgt * 0.35f), w * 1.2f, new SN.Vector4(tint.X, tint.Y * 0.85f, tint.Z * 0.6f, 0.07f * alpha * p.Heat), flat, upDir);
        }
        // sources éteintes (foyer, véhicule, jet) : plus de flammèches dues
        if (_fireEmitDebt.Count > _fireEmitSeen.Count)
            foreach (object key in _fireEmitDebt.Keys.Where(key => !_fireEmitSeen.Contains(key)).ToList())
                _fireEmitDebt.Remove(key);
        _fireEmitSeen.Clear();
    }

    /// <summary>
    /// Jet de flammes en particules : un seul jet, à plat, qui sort du tuyau et va jusqu'au bout des cases qu'il ferme
    /// (FlameJet.End). Les flammèches partent toutes de la sortie du tuyau, filent droit le long du jet en s'élargissant
    /// jusqu'à sa largeur, et s'éteignent au bout.
    /// </summary>
    private void FireJetEmit(FlameJet jet, float dt)
    {
        _fireEmitSeen.Add(jet);
        float len = SN.Vector3.Distance(jet.Start, jet.End);
        if (dt <= 0 || len < 1 || _fireParticles.Count >= MaxFireParticles)
            return;
        SN.Vector3 dir = (jet.End - jet.Start) / len;
        float width = MathF.Max(80, jet.Width);
        float life = Math.Clamp(len / 900f, 0.35f, 1.2f);   // le propane file vite : environ 9 m/s
        float speed = len / life;
        float startSize = width * 0.6f, endSize = width * 1.9f;
        // une flammèche tous les quarts de flamme le long du jet : le jet reste continu
        float due = (_fireEmitDebt.TryGetValue(jet, out float debt) ? debt : 0) + speed / (startSize * 0.25f) * dt;
        int n = (int)due;
        _fireEmitDebt[jet] = due - n;
        SN.Vector3 side = SN.Vector3.Normalize(SN.Vector3.Cross(dir, SN.Vector3.UnitZ) + new SN.Vector3(1e-4f, 0, 0));
        for (int q = 0; q < n && _fireParticles.Count < MaxFireParticles; q++)
        {
            float r1 = (float)_fireRandom.NextDouble() - 0.5f, r2 = (float)_fireRandom.NextDouble() - 0.5f;
            _fireParticles.Add(new FireParticle
            {
                Pos = jet.Start + side * (r1 * width * 0.15f) + new SN.Vector3(0, 0, r2 * width * 0.1f),
                Vel = (dir + side * r1 * 0.12f + new SN.Vector3(0, 0, r2 * 0.08f)) * speed * (0.9f + 0.2f * (float)_fireRandom.NextDouble()),
                Age = 0,
                Life = life * (0.95f + 0.1f * (float)_fireRandom.NextDouble()),
                Size = startSize,
                SizeEnd = endSize * (0.85f + 0.3f * (float)_fireRandom.NextDouble()),
                Heat = 1,
                Frame = (float)_fireRandom.NextDouble() * FlameCols * FlameRows,
                Wobble = (float)_fireRandom.NextDouble() * 100,
                Type = 'A',
                Mirror = _fireRandom.NextDouble() < 0.5,
                Model = DefaultFlameModel,
                Jet = true,
            });
        }
    }

    /// <summary>Temps écoulé depuis l'image précédente pour les flammèches (0 en pause ; au plus 0,1 s).</summary>
    private float FireParticlesDt(float time)
    {
        float dt = _fireParticlesTime < 0 ? 0 : Math.Clamp(time - _fireParticlesTime, 0, 0.1f);
        _fireParticlesTime = time;
        return dt;
    }

    /// <summary>Nouvelle mission (ou replay qui recule) : plus aucune flammèche.</summary>
    private void ClearFireParticles()
    {
        _fireParticles.Clear();
        _fireEmitDebt.Clear();
        _fireParticlesTime = -1;
    }

    /// <summary>
    /// Essai FD3_VOIR_FEU=secondes[,images|particules[,vehicule|jet]] : le feu grandit pendant ce temps (sans affichage), puis la caméra regarde le plus
    /// gros foyer ; « images » : flammes en images (pour comparer), sinon en particules.
    /// </summary>
    private void FireViewTest(string spec)
    {
        string[] pr = spec.Split(',');
        float secs = float.Parse(pr[0], System.Globalization.CultureInfo.InvariantCulture);
        _settings.FireParticles = !(pr.Length > 1 && pr[1] == "images");
        SkipCinematic();
        for (int i = 0; i < (int)(secs / OpenFD.Game.Session.Dt); i++)
            _session.Step();
        // « jet » : un jet de flammes de 6 m posé devant le premier véhicule (essai du dessin seulement)
        if (pr.Length > 2 && pr[2] == "jet" && _session.Units.Active.FirstOrDefault(u => u.IsVehicle) is { } at)
        {
            SN.Vector3 s0 = at.Position + new SN.Vector3(0, 400, 120);
            FlameJet test = new FlameJet { Id = 999999, Name = "essai", Start = s0, End = s0 + new SN.Vector3(600, 0, 0), Width = 120 };
            test.Zone.Active = true;
            _session.Units.FlameJets.Add(test);
            _target = s0 + new SN.Vector3(300, 0, 0);
            _dist = 1400;
            _pitch = 0.55f;
            SnapshotPoses();
            Console.WriteLine("VOIR FEU : jet d'essai");
            return;
        }
        // « vehicule » : un véhicule abîmé (15 % de vie), regardé par la caméra
        if (pr.Length > 2 && pr[2] == "vehicule" && _session.Units.Active.FirstOrDefault(u => u.IsVehicle && u.LifeMax > 0 && !u.IsBoat) is { } car)
        {
            car.Life = car.LifeMax * 0.15f;
            _target = car.Position;
            _dist = 1500;
            _pitch = 0.6f;
            SnapshotPoses();
            Console.WriteLine($"VOIR FEU : véhicule {car.Name}");
            return;
        }
        HotPoint? best = _session.Fire.HotPoints.Where(h => h.OpenFlames)
            .OrderByDescending(h => _session.Fire.HotPoints.Count(o => o.OpenFlames && SN.Vector3.Distance(o.Position, h.Position) < 900)).FirstOrDefault();
        if (best == null)
            return;
        _target = best.Position;
        _dist = 1900;
        _pitch = 0.75f;
        SnapshotPoses();
        Console.WriteLine($"VOIR FEU : {best.Name} {best.Position}, {_session.Fire.HotPoints.Count(h => h.OpenFlames)} foyers en flammes");
    }
}
