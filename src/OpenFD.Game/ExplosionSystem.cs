using System.Numerics;

using OpenFD.Fire;
using OpenFD.Formats;

namespace OpenFD.Game;

public sealed class ExplosionSystem
{
    public List<ExplosiveItem> Items { get; } = [];
    /// <summary>
    /// Grille de la carte : le souffle d'une explosion ne traverse pas les murs (cases fermées entre l'explosion et le foyer
    /// ou l'objet). Fireworks : l'entrepôt principal garde son feu plusieurs minutes au lieu de l'envoyer dans la rue.
    /// </summary>
    public Grid? Walls;
    public Dictionary<uint, ExplosiveItem> ById { get; } = [];
    /// <summary>Explosions survenues (pour l'image et le son) ; le jeu retire celles qu'il a traitées.</summary>
    public List<Explosion> Happened { get; } = [];
    public List<string> Log { get; } = [];
    /// <summary>Unités et civils touchés par le souffle (position, rayon, force) : à appliquer par le gestionnaire d'unités.</summary>
    public List<(Vector3 pos, float radius, float power)> Blasts { get; } = [];

    // dégâts du feu : UnitLifeDamage × (intensité / intensité max) × FireDamageCoef × ce facteur, par seconde et par foyer
    public static float FireDamageFactor = float.TryParse(Environment.GetEnvironmentVariable("FD3_DEGATS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 6f;
    public static float OtherFiresShare = float.TryParse(Environment.GetEnvironmentVariable("FD3_PART"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float p) ? p : 0.25f;
    public const float ItemRadius = 180f;
    /// <summary>
    /// Objet qui ne fait que s'abîmer, suivi par un script (Mriya : le générateur de l'objectif 1) : la formule du jeu ×
    /// WatchedDamageFactor (réglé pour 2 minutes en facile, chronométré sur le jeu d'origine), divisé par
    /// ObjectiveTimeFactor (réglage « Gameplay » du fichier d'options, 2 par défaut : 4 minutes).
    /// </summary>
    public const float WatchedDamageFactor = 2.53f;
    /// <summary>
    /// Objet qui brûle sans exploser, dont la carte nomme une fonction du script à sa destruction (Stadium : l'armoire
    /// électrique en feu au départ lâche vers 10 à 20 s après la cinématique d'ouverture, comme dans le jeu d'origine).
    /// </summary>
    public const float DestroyScriptDamageFactor = 2f;
    public static float ObjectiveTimeFactor = 2f;
    // part du souffle (LP_Explode_Power) reçue par les autres objets explosifs : limite les réactions en chaîne
    public static float BlastOnItems = float.TryParse(Environment.GetEnvironmentVariable("FD3_SOUFFLE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float b) ? b : 0.5f;   // taille d'une voiture autour de son centre

    public static ExplosionSystem Load(Level level, GameFiles files, FireWorld fire, IReadOnlySet<uint>? watched = null, IReadOnlySet<uint>? objectives = null)
    {
        ExplosionSystem sys = new() { _files = files };
        Dictionary<string, ClassFile> cache = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (LevelObject o in level.Objects.Where(o => o.Kind == EntityKind.Placeable && o.HasTransform))
        {
            ClassFile c;
            try { c = ClassFile.Load(files, "Design\\" + o.ClassPath["design\\".Length..] + ".class", cache); } catch { continue; }
            bool can = c.GetBool("EXPLOSION", "CanExplode", false);
            byte[]? expl = Data(o, 0xA029);
            if (expl != null && expl.Length >= 25)
                can = expl[0] != 0;
            // objet qui ne fait que s'abîmer au feu, quand un script suit sa vie (Mriya : le générateur, objectif 1)
            bool watchedOnly = !can && watched != null && watched.Contains(o.Id) && c.GetBool("DAMAGE", "UseDamage", false);
            // objet dont la carte nomme une fonction du script à appeler à sa destruction (Stadium : les armoires électriques)
            // (pas les repères : icônes de hache, de scie… n'ont pas à brûler)
            string? onDestroy = o.GetComponent(0xA024) is { } sc && !o.ClassPath.EndsWith("_symbol", StringComparison.OrdinalIgnoreCase) ? ScriptNameIn(o.ComponentBytes(sc).ToArray()) : null;
            // véhicule civil à conduire ([OPENFD] Drivable : CivilianCars.cs) : suivi pour qu'on puisse le prendre
            bool drivable = c.GetBool("OPENFD", "Drivable");
            if (!can && !watchedOnly && onDestroy == null && !drivable)
                continue;
            ExplosiveItem it = new()
            {
                Id = o.Id,
                Name = o.Name,
                Position = o.Position,
                MaxLife = c.GetFloat("DAMAGE", "MaxLifePoints", 100),
                Life = c.GetFloat("DAMAGE", "LifePoints", 100),
                FireDamageCoef = c.GetFloat("DAMAGE", "FireDamageCoef", 1),
                LpPower = c.GetFloat("EXPLOSION", "LP_Explode_Power", 40),
                LpRadius = c.GetFloat("EXPLOSION", "LP_Explode_Radius", 400),
                HpPower = c.GetFloat("EXPLOSION", "HP_Explode_Power", 20),
                HpRadius = c.GetFloat("EXPLOSION", "HP_Explode_Radius", 800),
                StaminaPower = c.GetFloat("EXPLOSION", "Stamina_Explode_Power", 20),
                StaminaRadius = c.GetFloat("EXPLOSION", "Stamina_Explode_Radius", 1100),
                Sound = c.Get("SOUND_EXPLOSION", "Label")?.Trim('"', ' '),
                CanExplode = can,
                OnDestroy = can ? null : onDestroy,
                LifeIsObjective = objectives != null && objectives.Contains(o.Id),
                Quake = (c.Get("DISPLAY", "Model") ?? "").Trim('"', ' ').EndsWith("invisible_item", StringComparison.OrdinalIgnoreCase),
            };
            int n = c.GetInt("DAMAGE", "NbDamageSteps", 0);
            it.Thresholds = [.. Enumerable.Range(0, Math.Max(n, 0)).Select(i => c.GetFloat("DAMAGE", $"DamageTresholdStep{i}", 0))];
            // valeurs propres à cet objet dans la carte
            if (o.GetComponent(0xA024) is { } dc && o.ComponentBytes(dc) is ReadOnlySpan<byte> db && db.Length >= 21 && db[4] == 0x0C)
            {
                it.Life = BitConverter.ToSingle(db.Slice(5, 4));
                it.MaxLife = BitConverter.ToSingle(db.Slice(9, 4));
                it.FireDamageCoef = BitConverter.ToSingle(db.Slice(17, 4));
            }
            if (expl != null && expl.Length >= 25)
            {
                float F(int k) => BitConverter.ToSingle(expl, 1 + 4 * k);
                it.LpPower = F(0);
                it.LpRadius = F(1);
                it.HpPower = F(2);
                it.HpRadius = F(3);
                it.StaminaPower = F(4);
                it.StaminaRadius = F(5);
            }
            if (Data(o, 0xD007) is { Length: > 8 } sd)
            {
                int len = BitConverter.ToInt32(sd, 0);
                if (len > 1 && 4 + len <= sd.Length)
                    it.Sound = System.Text.Encoding.ASCII.GetString(sd, 4, len - 1);
            }
            if (!float.IsFinite(it.Life) || it.MaxLife <= 0)
                continue;
            // déjà détruit dans la carte (épave, effet d'explosion inerte « explo_multi ») : pas d'explosion au départ
            if (it.Life <= 0)
            {
                it.Life = 0;
                it.Exploded = true;
                it.DestroyRun = true;
            }
            // le feu ne l'abîme pas (Stadium : les éboulis et les tuyaux à découper, FireDamageCoef 0) : rien à suivre
            if (!can && !watchedOnly && !drivable && it.FireDamageCoef <= 0)
                continue;
            foreach (HotPoint h in fire.HotPoints)
                if (Vector3.Distance(h.Position, it.Position) < ItemRadius + h.Class.HeatRangeMax + 100)
                    it.NearFires.Add(h);
            sys.Items.Add(it);
            sys.ById[it.Id] = it;
        }
        return sys;
    }

    /// <summary>Premier texte du composant précédé de sa longueur (entier) : nom d'une fonction du script.</summary>
    private static string? ScriptNameIn(byte[] b)
    {
        for (int i = 0; i + 4 < b.Length; i++)
        {
            int n = BitConverter.ToInt32(b, i);
            if (n < 3 || n > 64 || i + 4 + n > b.Length || b[i + 4 + n - 1] != 0)
                continue;
            bool ok = true;
            for (int k = 0; k < n - 1 && ok; k++)
                ok = b[i + 4 + k] is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'_';
            if (ok)
                return System.Text.Encoding.ASCII.GetString(b, i + 4, n - 1);
        }
        return null;
    }

    // données d'un composant après son en-tête (« … CC CC BB BB »)
    private static byte[]? Data(LevelObject o, ushort id)
    {
        if (o.GetComponent(id) is not { } c)
            return null;
        ReadOnlySpan<byte> b = o.ComponentBytes(c);
        int k = b.IndexOf(new byte[] { 0xCC, 0xCC, 0xBB, 0xBB });
        return k < 0 ? null : b[(k + 4)..].ToArray();
    }

    private static readonly bool Disabled = Environment.GetEnvironmentVariable("FD3_SANS_EXPLOSIONS") == "1";

    public void Step(FireWorld fire, float time, float dt)
    {
        if (Disabled)
            return;
        foreach (ExplosiveItem it in Items)
        {
            if (it.Exploded || (!it.CanExplode && it.Life <= 0))
                continue;
            // le foyer le plus fort compte en entier, les autres un peu (sinon un objet au milieu d'un grand feu fond en 2 s)
            float sum = 0, max = 0;
            foreach (HotPoint h in it.NearFires)
                if (h.OpenFlames && Vector3.Distance(h.Position, it.Position) <= h.Class.LifeDamageRange + ItemRadius)
                {
                    float d = h.Class.UnitLifeDamage * Math.Min(1, h.Intensity / Math.Max(1, h.Class.IntensityMax));
                    sum += d;
                    max = MathF.Max(max, d);
                }
            // (objet qui ne fait que s'abîmer, suivi par un script : voir WatchedDamageFactor et ObjectiveTimeFactor)
            // (sa vie est la barre d'un objectif : comme le générateur de Mriya, même s'il a aussi une fonction de destruction
            // — Eurotunnel : la radio, à atteindre à travers les tunnels)
            float factor = it.CanExplode ? FireDamageFactor
                : it.OnDestroy != null && !it.LifeIsObjective ? DestroyScriptDamageFactor
                : WatchedDamageFactor / MathF.Max(0.1f, ObjectiveTimeFactor);
            // (difficulté de la mission : [DIFFICULTY_*] FireDamage, 0,5 en facile)
            float dmg = (max + OtherFiresShare * (sum - max)) * factor * fire.Settings.FireDamage;
            if (dmg > 0)
                it.Life -= dmg * it.FireDamageCoef * dt;
            if (!it.CanExplode)
                it.Life = MathF.Max(0, it.Life);   // détruit sans explosion
        }
        // explosions (en chaîne : une explosion abîme les objets voisins, qui peuvent exploser au pas suivant)
        foreach (ExplosiveItem it in Items.Where(i => i.CanExplode && !i.Exploded && i.Life <= 0).ToList())
            Explode(it, fire, time);
    }

    /// <summary>Explosion : souffle sur les objets (points de vie), les foyers (le feu prend ou grandit) et les personnes.</summary>
    public void Explode(ExplosiveItem it, FireWorld fire, float time)
    {
        if (it.Exploded)
            return;
        it.Exploded = true;
        it.Life = 0;
        Happened.Add(new Explosion(it.Position, time, Math.Clamp(it.HpRadius * 0.9f, 500, 1200), it.Sound, it.Name, it.Quake));
        Log.Add($"{time,6:0} s : explosion de {it.Name}");
        int lit = 0;
        foreach (HotPoint h in fire.HotPoints)
        {
            float d = Vector3.Distance(h.Position, it.Position);
            if (d > it.HpRadius || !h.Enabled || Shielded(it.Position, h.Position))
                continue;
            float k = 1 - d / it.HpRadius;   // décroît jusqu'au bord du souffle
            if (!h.Lit)
                lit++;
            fire.AddIntensity(h, it.HpPower * k);
        }
        foreach (ExplosiveItem o in Items)
        {
            if (o == it || o.Exploded)
                continue;
            float d = Vector3.Distance(o.Position, it.Position);
            if (d <= it.LpRadius && !Shielded(it.Position, o.Position))
                o.Life -= it.LpPower * BlastOnItems * (1 - d / it.LpRadius);
        }
        Blasts.Add((it.Position, it.StaminaRadius, it.StaminaPower));
        if (lit > 0)
            Log.Add($"{time,6:0} s : {lit} nouveau(x) foyer(s) allumé(s) par l'explosion");
    }

    /// <summary>
    /// Un mur entre l'explosion et la cible : une case fermée de la grille sur la ligne qui les relie, hors des deux cases
    /// les plus proches de chaque bout (l'objet qui explose et la cible occupent souvent leur propre case).
    /// </summary>
    private bool Shielded(Vector3 a, Vector3 b)
    {
        if (Walls is not { } g)
            return false;
        (int ax, int ay) = g.CellOf(a);
        (int bx, int by) = g.CellOf(b);
        int n = Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay));
        float top = MathF.Max(a.Z, b.Z) + WallRise;
        for (int i = ShieldSkip; i <= n - ShieldSkip; i++)
        {
            int cx = ax + (int)MathF.Round((bx - ax) * i / (float)n), cy = ay + (int)MathF.Round((by - ay) * i / (float)n);
            if (!g.Inside(cx, cy))
                continue;
            int k = g.Index(cx, cy);
            // case fermée, ou mur dont la grille garde le dessus comme sol (Fireworks : les murs de l'entrepôt, 4 à 8 m)
            if (g.ZoneA[k] == 0 || g.GroundHeight[k] > top)
                return true;
        }
        return false;
    }

    private const int ShieldSkip = 2;
    /// <summary>Hauteur au-dessus de l'explosion et de la cible à partir de laquelle une case de la grille fait mur.</summary>
    private const float WallRise = 250f;

    /// <summary>Points de vie (scripts : ENT_GetDamage) ; null si l'objet n'est pas un objet explosif.</summary>
    public void SetFireCoef(uint id, float coef)
    {
        if (ById.TryGetValue(id, out ExplosiveItem? it))
            it.FireDamageCoef = coef;
    }

    /// <summary>
    /// Vie de l'objet pour les scripts. Réparé et à peine léché par un reste de feu (moins d'un point) : sa vie pleine (Lab :
    /// le script attend ENT_GetDamage(générateur) == 100 pour valider l'objectif).
    /// </summary>
    public float? LifeOf(uint id)
    {
        if (!ById.TryGetValue(id, out ExplosiveItem? it))
            return null;
        if (it.Repaired && it.Life > it.MaxLife - 1)
            return it.MaxLife;
        it.Repaired = false;
        return it.Life;
    }

    private GameFiles? _files;
    private uint _nextSpawned = 0x70000000;   // numéros des objets créés par les scripts (loin de ceux de la carte)

    /// <summary>
    /// ENT_CreatePath(classe, nom, x, y, z) : objet explosif créé par le script à cet endroit, selon sa classe (FD2 :
    /// Urban, Military, missions en réseau, posent « explo_multi » sur des foyers tirés au hasard puis le font sauter
    /// avec ENT_AddDamage : c'est ce qui allume leurs feux). Son numéro, ou 0 si la classe n'est pas un explosif.
    /// </summary>
    public uint Spawn(string classPath, string name, Vector3 position, FireWorld fire)
    {
        if (_files == null)
            return 0;
        ClassFile c;
        try { c = ClassFile.Load(_files, classPath); } catch { return 0; }
        if (!c.GetBool("EXPLOSION", "CanExplode", false))
            return 0;
        uint id = _nextSpawned++;
        ExplosiveItem it = new()
        {
            Id = id,
            Name = string.IsNullOrEmpty(name) ? $"{Path.GetFileNameWithoutExtension(classPath)}#{id - 0x70000000}" : name,
            Position = position,
            MaxLife = c.GetFloat("DAMAGE", "MaxLifePoints", 100),
            Life = c.GetFloat("DAMAGE", "LifePoints", 100),
            FireDamageCoef = c.GetFloat("DAMAGE", "FireDamageCoef", 1),
            LpPower = c.GetFloat("EXPLOSION", "LP_Explode_Power", 40),
            LpRadius = c.GetFloat("EXPLOSION", "LP_Explode_Radius", 400),
            HpPower = c.GetFloat("EXPLOSION", "HP_Explode_Power", 20),
            HpRadius = c.GetFloat("EXPLOSION", "HP_Explode_Radius", 800),
            StaminaPower = c.GetFloat("EXPLOSION", "Stamina_Explode_Power", 20),
            StaminaRadius = c.GetFloat("EXPLOSION", "Stamina_Explode_Radius", 1100),
            Sound = c.Get("SOUND_EXPLOSION", "Label")?.Trim('"', ' ') is { Length: > 0 } snd ? snd : null,
            CanExplode = true,
        };
        foreach (HotPoint h in fire.HotPoints)
            if (Vector3.Distance(h.Position, it.Position) < ItemRadius + h.Class.HeatRangeMax + 100)
                it.NearFires.Add(h);
        Items.Add(it);
        ById[id] = it;
        Log.Add($"créé par le script : {it.Name} en ({position.X:0}, {position.Y:0}, {position.Z:0})");
        return id;
    }

    /// <summary>Scripts : ENT_SetDamage(id, points de vie) ; 0 fait exploser.</summary>
    public bool SetLife(uint id, float life, FireWorld fire, float time)
    {
        if (!ById.TryGetValue(id, out ExplosiveItem? it))
            return false;
        it.Life = MathF.Max(0, life);
        // secousse remise en état par le script (SecoussesUpdate) : prête à sauter de nouveau
        if (life > 0 && it.Quake && it.Exploded)
            it.Exploded = false;
        if (life <= 0 && it.CanExplode)
            Explode(it, fire, time);
        return true;
    }
}
