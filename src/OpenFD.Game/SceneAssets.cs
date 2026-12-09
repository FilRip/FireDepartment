using System.Collections.Concurrent;
using System.Numerics;
using System.Text.RegularExpressions;
using OpenFD.Formats;

namespace OpenFD.Game;

/// <summary>
/// Tout ce qu'il faut pour dessiner une mission en 3D : décor, objets posés, véhicules, civils, arbres,
/// maillages, matériaux et textures. Partagé par le visualiseur web et l'application de bureau.
/// Les chemins de modèles sont relatifs à Gfx et sans extension : « Placeable\bank_chair_01 »,
/// « Unit\CivilianVehicle\veh_c_ford4 ».
/// </summary>
public sealed class SceneAssets
{
    private readonly GameFiles _files;
    private readonly Dictionary<string, ClassFile> _classCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _texIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MeshAsset> _meshes = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Pièces des modèles déjà cherchées (ModelParts, WreckParts, BeaconParts) : la recherche relit le fichier .sg et
    /// chaque .mesh ; certaines sont demandées à chaque image (portes animées, nuit) : très lent sur un téléphone.
    /// </summary>
    private readonly ConcurrentDictionary<string, List<Node>> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pièces gardées pour cette clé, sinon cherchées une fois (une erreur n'est pas gardée : redonnée à chaque appel).</summary>
    private List<Node> CachedParts(string key, Func<List<Node>> find) => new List<Node>(_parts.GetOrAdd(key, _ => find()));
    private static readonly ConcurrentDictionary<string, byte> _missing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Fichier du jeu introuvable (classe, modèle, matériau, texture…) : écrit une fois dans le journal (OpenFD.log),
    /// avec ce qui le demandait. Pratique pour une mission copiée à la main à qui il manque un dossier.
    /// </summary>
    public void ReportMissing(string what, string path, string? forWhat = null)
    {
        if (_missing.TryAdd(what + "|" + path, 0))
            Console.WriteLine($"Fichier manquant ({what}) : Data\\{path}" + (forWhat != null ? $"  — pour {forWhat}" : ""));
    }

    public SceneAssets(GameFiles files) => _files = files;
    public GameFiles Files => _files;

    /// <summary>Oublie ce qui a été lu (l'éditeur de missions vient d'écrire des fichiers).</summary>
    public void ClearCaches()
    {
        lock (_classCache)
            _classCache.Clear();
        _texIndex.Clear();
        _lightmapNames.Clear();
        _meshes.Clear();
        _missions = null;
        _cubes = null;
        lock (_sceneNames)
            _sceneNames.Clear();
    }

    public sealed record Node(string Mesh, Matrix4x4 World);
    public sealed record Placed(string Model, string Name, bool Civilian, Matrix4x4 World);
    public sealed record TreeInfo(string Model, string Name, float Height, int Seed, string? Bark, string? Leaves, Matrix4x4 World);
    /// <summary>Groupe de faces : matériau, texture de couleur, texture de saleté (seconde texture des shaders sol / bâtiment), détourage.</summary>
    /// <param name="Env">image de reflet simple (voitures garées : veh_c_envmap1), selon l'orientation face à la caméra</param>
    /// <param name="Cube">décor de reflet en 6 faces (chemin dans Gfx\Textures : vitres, carrosseries de nos véhicules)</param>
    public sealed record Group(int Start, int Count, string Material, string? Diffuse, bool Alpha, string? Dirt = null, string? Env = null, string? Cube = null);
    public sealed class MeshAsset
    {
        public required Mesh Mesh { get; init; }
        public required List<Group> Groups { get; init; }
        public required float[] Uv0 { get; init; }
        public float[]? Uv1 { get; init; }
        public string? Lightmap { get; init; }
    }

    /// <summary>Dossier des graphismes de la mission (son nom tel qu'il est écrit) ; la mission elle-même s'il n'y en a pas
    /// (mission créée par l'éditeur : pas de décor, le sol est tiré de la grille).</summary>
    public string GfxDir(string mission) =>
        _files.List("Gfx\\Mission\\").Select(p => p.Split('\\')[2]).FirstOrDefault(m => m.Equals(mission, StringComparison.OrdinalIgnoreCase)) ?? mission;

    /// <summary>
    /// Noms du décor d'une mission : « &lt;nom&gt;.sg » (bâtiments) et « FGD_&lt;nom&gt;.sg » (sol), et le préfixe de son éclairage
    /// précalculé (« FLM_&lt;nom&gt;_… »). D'habitude le nom de la mission (London) ou « level_&lt;mission&gt; » (Institute) ;
    /// sinon celui que porte le sol du dossier (MonteCristo : « Circus » ; Residental : « GROUND »).
    /// </summary>
    public IReadOnlyList<string> SceneNames(string mission)
    {
        lock (_sceneNames)
            if (_sceneNames.TryGetValue(mission, out List<string>? known))
                return known;
        List<string> names = new List<string> { mission, "level_" + mission };
        string prefix = $"Gfx\\Mission\\{GfxDir(mission)}\\";
        List<string> files = _files.List(prefix).Select(p => p[(p.LastIndexOf('\\') + 1)..]).ToList();
        bool found = names.Any(n => files.Any(f => f.Equals(n + ".sg", StringComparison.OrdinalIgnoreCase) || f.Equals("FGD_" + n + ".sg", StringComparison.OrdinalIgnoreCase)));
        if (!found)
            foreach (string f in files)
                if (f.StartsWith("FGD_", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".sg", StringComparison.OrdinalIgnoreCase))
                    names.Add(f[4..^3]);
        lock (_sceneNames)
            _sceneNames[mission] = names;
        return names;
    }

    private readonly Dictionary<string, List<string>> _sceneNames = new(StringComparer.OrdinalIgnoreCase);

    public bool HasGfx(string mission) => _files.List("Gfx\\Mission\\" + mission + "\\").Any();

    private ClassFile? Class(LevelObject o)
    {
        string path = "Design\\" + (o.ClassPath.StartsWith("design\\", StringComparison.OrdinalIgnoreCase) ? o.ClassPath["design\\".Length..] : o.ClassPath) + ".class";
        try { lock (_classCache) return ClassFile.Load(_files, path, _classCache); }
        catch
        {
            ReportMissing("classe", path, o.Name);
            return null;
        }
    }

    /// <summary>Décor de la mission : bâtiments (&lt;mission&gt;.sg) et sol (FGD_&lt;mission&gt;.sg).</summary>
    /// <summary>Couvercles noirs des pièces (« Bank_ROOM3_MASK ») : posés sur les pièces que l'on n'a pas encore ouvertes.</summary>
    public List<Node> Masks(string mission) => Scenery(mission, true);

    public List<Node> Scenery(string mission, bool onlyMasks = false)
    {
        string prefix = $"Gfx\\Mission\\{GfxDir(mission)}\\";
        List<Node> list = new List<Node>();
        bool masks = onlyMasks;
        foreach (string sg in _files.List(prefix).Where(p =>
                 {
                     // décor « London.sg » et sol « FGD_London.sg » ; certaines missions (Institute) : « level_institute.sg »
                     string f = p[(p.LastIndexOf('\\') + 1)..];
                     foreach (string n in SceneNames(mission))
                         if (f.Equals(n + ".sg", StringComparison.OrdinalIgnoreCase) || f.Equals("FGD_" + n + ".sg", StringComparison.OrdinalIgnoreCase))
                             return true;
                     return false;
                 }))
        {
            Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(_files.Read(sg));
            foreach (string k in nodes.Keys)
            {
                string up = k.ToUpperInvariant();
                // les nœuds « …_ROOM » sont de vrais maillages (sol et cloisons de la pièce, éclairage précalculé) : affichés ;
                // les « …_MASK » (couvercles noirs des pièces) sont à part : voir Masks
                if (up.Contains("_COLL") || up.Contains("MASK") != masks)
                    continue;
                if (_files.TryRead(prefix + k + ".mesh") == null)
                    continue;
                list.Add(new Node(k, Rooms.World(nodes, k)));
            }
        }
        if (!onlyMasks && list.Count == 0)
            ReportMissing("décor", prefix + mission + ".sg", "la mission " + mission);
        return list;
    }

    public static string GfxPath(string baseDir, string model)
    {
        List<string> parts = new List<string>(baseDir.Split('\\'));
        foreach (string seg in model.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries))
            if (seg == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
            }
            else if (seg != ".")
                parts.Add(seg);
        return string.Join("\\", parts);
    }

    /// <summary>Objets posés et civils : classe → [DISPLAY] Model → Gfx\&lt;dossier&gt;\&lt;modèle&gt;.sg.</summary>
    public List<Placed> Placeables(Level level)
    {
        List<Placed> res = new List<Placed>();
        Dictionary<string, string?> models = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (LevelObject o in level.Objects.Where(o => (o.Kind == EntityKind.Placeable || o.Kind == EntityKind.Civilian) && o.HasTransform))
        {
            if (!models.TryGetValue(o.ClassPath, out string? model))
            {
                string? m = Class(o)?.Get("DISPLAY", "Model")?.Trim('"', ' ');
                model = string.IsNullOrEmpty(m) || m.Equals("noitem", StringComparison.OrdinalIgnoreCase) ? null
                    : GfxPath(o.Kind == EntityKind.Civilian ? "Unit\\Civilian" : "Placeable", m);
                if (model != null && _files.TryRead("Gfx\\" + model + ".sg") == null)
                {
                    ReportMissing("modèle 3D", "Gfx\\" + model + ".sg", o.ClassPath);
                    model = null;
                }
                models[o.ClassPath] = model;
            }
            if (model != null)
                res.Add(new Placed(model, o.Name, o.Kind == EntityKind.Civilian, o.Matrix));
        }
        return res;
    }

    /// <summary>Arbres SpeedTree : modèle, hauteur, graine et textures d'écorce et de feuillage.</summary>
    public List<TreeInfo> Trees(Level level)
    {
        List<TreeInfo> res = new List<TreeInfo>();
        foreach (LevelObject o in level.Objects.Where(o => o.Kind == EntityKind.Placeable && o.HasTransform))
        {
            ClassFile? c = Class(o);
            string? model = c?.Get("SPEEDTREE", "TreeModel")?.Trim('"', ' ');
            if (c == null || string.IsNullOrEmpty(model))
                continue;
            byte[]? spt = _files.TryRead("Gfx\\Speedtree\\" + model + ".spt");
            if (spt == null)
                ReportMissing("arbre", "Gfx\\Speedtree\\" + model + ".spt", o.ClassPath);
            List<string> tex = new List<string>();
            if (spt != null)
                foreach (Match mt in Regex.Matches(System.Text.Encoding.Latin1.GetString(spt), @"([A-Za-z0-9_]+)\.tga"))
                    tex.Add(mt.Groups[1].Value);
            string? Have(string n) => _files.TryRead("Gfx\\Speedtree\\General\\" + n + ".tga") != null ? n : null;
            string? bark = tex.Select(Have).FirstOrDefault(t => t != null && t.Contains("Bark", StringComparison.OrdinalIgnoreCase));
            string? leaves = tex.Select(Have).FirstOrDefault(t => t != null && (t.Contains("Frond", StringComparison.OrdinalIgnoreCase) || t.Contains("Needles", StringComparison.OrdinalIgnoreCase)))
                         ?? (model.Contains("palm", StringComparison.OrdinalIgnoreCase) ? null : "AmurCorkFrondBranches");
            res.Add(new TreeInfo(model, o.Name, c.GetFloat("SPEEDTREE", "TreeHeight", 1000), c.GetInt("SPEEDTREE", "TreeSeed", 1), bark, leaves, o.Matrix));
        }
        return res;
    }

    public byte[]? TreeTexture(string name) =>
        Regex.IsMatch(name, "^[A-Za-z0-9_]+$") ? _files.TryRead("Gfx\\Speedtree\\General\\" + name + ".tga") : null;

    // états d'endommagement : « _e1 », « _e2 »… ou « _e01 », « _e02 »… (Pult d'Eurotunnel : Pult_e1 intact, Pult_e02 brûlé)
    private static readonly Regex StateRx = new(@"_e(\d{1,2})$", RegexOptions.IgnoreCase);

    /// <summary>Numéro de l'état d'endommagement d'une pièce (« _e1 », « _e02 »…), ou -1 si elle n'en a pas.</summary>
    private static int StateNumber(string node)
    {
        Match m = StateRx.Match(node);
        return m.Success ? int.Parse(m.Groups[1].Value) : -1;
    }

    /// <summary>
    /// Toutes les pièces d'un modèle qui ont un maillage, sans rien écarter (collisions, couvercles, épave, lumières…) :
    /// pour l'export vers un logiciel 3D, où chaque pièce garde son nom.
    /// </summary>
    public List<Node> AllParts(string model)
    {
        string dir = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
        if (!model.Contains('\\'))
            model = "Placeable\\" + model;
        if (_files.TryRead("Gfx\\" + model + ".sg") is not { } sg)
            return new List<Node>();
        Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(sg);
        return nodes.Keys.Where(k => _files.TryRead("Gfx\\" + dir + "\\" + k + ".mesh") != null)
            .Select(k => new Node(dir + "\\" + k, PartWorld(nodes, k))).ToList();
    }

    private static readonly Regex WreckRootRx = new(@"(_e0?2|_dead(_e0?2)?)$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Épave d'un véhicule : le nœud « …_e2 » (ou « …_dead ») du modèle et toutes les pièces accrochées dessous
    /// (Veh_P_FR_pumper.sg : Veh_P_FR_pumper_e2 porte Veh_P_FR_pumper_dead et les débris Veh_P_FR_pumper_Debr00…),
    /// avec leur propre texture d'épave (veh_p_fr_pumper_dead.tga). Liste vide : le modèle n'a pas d'épave.
    /// </summary>
    public List<Node> WreckParts(string model) => CachedParts("wreck|" + model, () => FindWreckParts(model));

    private List<Node> FindWreckParts(string model)
    {
        string dir = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
        if (!model.Contains('\\'))
            model = "Placeable\\" + model;
        if (_files.TryRead("Gfx\\" + model + ".sg") is not { } sg)
            return new List<Node>();
        Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(sg);
        HashSet<string> roots = nodes.Keys.Where(k => WreckRootRx.IsMatch(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Node> parts = new List<Node>();
        foreach (string k in nodes.Keys)
        {
            if (!UnderAny(nodes, k, roots))
                continue;
            if (k.ToUpperInvariant().Contains("_COLL") || k.ToUpperInvariant().Contains("MASK") || LightPartRx.IsMatch(k) || LodRx.IsMatch(k))
                continue;
            if (_files.TryRead("Gfx\\" + dir + "\\" + k + ".mesh") == null)
                continue;
            parts.Add(new Node(dir + "\\" + k, PartWorld(nodes, k)));
        }
        return parts;
    }

    private static readonly Regex LodRx = new(@"_LOD[1-9]$", RegexOptions.IgnoreCase);

    // le nœud lui-même ou l'un de ses parents fait partie de « roots »
    private static bool UnderAny(Dictionary<string, (string parent, Matrix4x4 m)> nodes, string k, HashSet<string> roots)
    {
        string cur = k;
        for (int depth = 0; depth < 64; depth++)
        {
            if (roots.Contains(cur))
                return true;
            if (!nodes.TryGetValue(cur, out (string parent, Matrix4x4 m) e))
                return false;
            cur = e.parent;
        }
        return false;
    }

    /// <summary>
    /// Couvercles noirs d'un modèle d'objet (« …_ROOM1_MASK », comme Gfx\Placeable\ROOF\Roof.sg du hangar de Mriya) :
    /// les pièces que <see cref="ModelParts(string)"/> laisse de côté.
    /// </summary>
    public List<Node> ModelMasks(string model)
    {
        string dir = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
        if (!model.Contains('\\'))
            model = "Placeable\\" + model;
        if (_files.TryRead("Gfx\\" + model + ".sg") is not { } sg)
            return new List<Node>();
        Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(sg);
        return nodes.Keys.Where(k => k.ToUpperInvariant().Contains("_MASK") && _files.TryRead("Gfx\\" + dir + "\\" + k + ".mesh") != null)
            .Select(k => new Node(dir + "\\" + k, PartWorld(nodes, k))).ToList();
    }

    /// <summary>
    /// Matrice d'une pièce de modèle. Quand les états d'endommagement sont rangés côte à côte dans le fichier
    /// (scierie « les_demage » : _e1 à x −4871, _e2 à 79, _e3 à 4691), le jeu les montre tous à l'emplacement de l'objet :
    /// on retire alors le décalage du nœud d'état.
    /// </summary>
    private static Matrix4x4 PartWorld(Dictionary<string, (string parent, Matrix4x4 m)> nodes, string k)
    {
        Matrix4x4 w = Rooms.World(nodes, k);
        List<Vector3> stateOffsets = nodes.Where(kv => StateRx.IsMatch(kv.Key) && !nodes.ContainsKey(kv.Value.parent))
            .Select(kv => kv.Value.m.Translation).Distinct().ToList();
        if (stateOffsets.Count < 2)
            return w;
        // nœud d'état (au sommet) qui porte cette pièce
        string cur = k;
        for (int depth = 0; depth < 64 && nodes.TryGetValue(cur, out (string parent, Matrix4x4 m) e); depth++)
        {
            if (!nodes.ContainsKey(e.parent))
                break;
            cur = e.parent;
        }
        if (!StateRx.IsMatch(cur))
            return w;
        w.Translation -= nodes[cur].m.Translation;
        return w;
    }

    private static readonly Regex SkipRx = new(@"(_LOD[1-9]|_de?br\d+|_deb_\d+|_debris|_dead)$|^gun$|^Phare|Glow|giro", RegexOptions.IgnoreCase);

    private static readonly Regex LightPartRx = new(@"giro|^Phare|Glow", RegexOptions.IgnoreCase);
    private static readonly Regex BeaconSkipRx = new(@"(_LOD[1-9]|_de?br\d+|_deb_\d+|_debris|_dead)$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Gyrophares d'un modèle de véhicule : pièces « giro… » (« vech_P_UA_giro_z_pump01 », « GB_giro_rouge_pumper02 »).
    /// Chacune est un éventail de rayons lumineux autour de son centre, coloré par sa texture (giro_rouge, giro_bleu,
    /// giro_blanc), que le jeu fait tourner. Aussi les phares avant (« Phare_GB_pumper » : cône de lumière blanche) et les
    /// halos (« Gb_pump_Glow_01 »), qui ne tournent pas. Écartées de ModelParts (SkipRx), dessinées à part.
    /// </summary>
    public List<Node> BeaconParts(string model) => CachedParts("beacon|" + model, () => FindBeaconParts(model));

    private List<Node> FindBeaconParts(string model)
    {
        string dir = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
        string path = model.Contains('\\') ? model : "Placeable\\" + model;
        byte[]? sg = _files.TryRead("Gfx\\" + path + ".sg");
        if (sg == null)
            return new List<Node>();
        Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(sg);
        return nodes.Keys
            .Where(k => LightPartRx.IsMatch(k) && !BeaconSkipRx.IsMatch(k) && StateNumber(k) is -1 or 1
                        && _files.TryRead("Gfx\\" + dir + "\\" + k + ".mesh") != null)
            .Select(k => new Node(dir + "\\" + k, PartWorld(nodes, k)))
            .ToList();
    }

    /// <summary>Pièces d'un modèle (état intact _e1, niveau de détail maximal, sans débris).</summary>
    public List<Node> ModelParts(string model) => ModelParts(model, "e1");

    /// <summary>
    /// Pièces d'un modèle dans un état d'endommagement : « e1 » intact, « e2 », « e3 » abîmé, « dead » détruit
    /// (véhicules : veh_c_classic1_e1 … _e3, veh_c_classic1_dead). État absent : l'état intact.
    /// </summary>
    public List<Node> ModelParts(string model, string state) => CachedParts(state + "|" + model, () => FindModelParts(model, state));

    private List<Node> FindModelParts(string model, string state)
    {
        if (!state.Equals("e1", StringComparison.OrdinalIgnoreCase))
        {
            string dir0 = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
            string m0 = model.Contains('\\') ? model : "Placeable\\" + model;
            Dictionary<string, (string parent, Matrix4x4 m)> nodes0 = Rooms.SceneNodes(_files.Read("Gfx\\" + m0 + ".sg"));
            string suffix = "_" + state;
            int wanted = state.Length > 1 && (state[0] == 'e' || state[0] == 'E') && int.TryParse(state[1..], out int n) ? n : -1;
            List<string> hit = nodes0.Keys.Where(k => (wanted > 0 ? StateNumber(k) == wanted : k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) && _files.TryRead("Gfx\\" + dir0 + "\\" + k + ".mesh") != null).ToList();
            if (hit.Count > 0)
            {
                // pièces de cet état, plus celles qui n'ont pas d'état (roues…)
                IEnumerable<string> plain = nodes0.Keys.Where(k => !StateRx.IsMatch(k) && !k.EndsWith("_dead", StringComparison.OrdinalIgnoreCase)
                    && _files.TryRead("Gfx\\" + dir0 + "\\" + k + ".mesh") != null
                    && !k.ToUpperInvariant().Contains("_COLL") && !k.ToUpperInvariant().Contains("MASK") && !SkipRx.IsMatch(k));
                return hit.Concat(state == "dead" ? Enumerable.Empty<string>() : plain).Distinct()
                    .Select(k => new Node(dir0 + "\\" + k, PartWorld(nodes0, k))).ToList();
            }
        }
        string dir = model.Contains('\\') ? model[..model.LastIndexOf('\\')] : "Placeable";
        if (!model.Contains('\\'))
            model = "Placeable\\" + model;
        Dictionary<string, (string parent, Matrix4x4 m)> nodes = Rooms.SceneNodes(_files.Read("Gfx\\" + model + ".sg"));
        List<string> withMesh = nodes.Keys.Where(k => _files.TryRead("Gfx\\" + dir + "\\" + k + ".mesh") != null).ToList();
        // (un modèle sans pièce intacte, comme Mall_Big_shopwindow_2_e02 seul : tout est dessiné)
        bool hasStates = withMesh.Any(k => StateNumber(k) == 1);
        return withMesh
            .Where(k => !hasStates || StateNumber(k) is -1 or 1)
            .Where(k => !k.ToUpperInvariant().Contains("_COLL") && !k.ToUpperInvariant().Contains("MASK") && !SkipRx.IsMatch(k))
            .Select(k => new Node(dir + "\\" + k, PartWorld(nodes, k)))
            // pièces de l'état brûlé (texture « …_brul ») : seulement après destruction
            .Where(n => { try { return !LoadMesh("", n.Mesh, "gfx").Groups.All(g => g.Diffuse != null && g.Diffuse.Contains("_brul", StringComparison.OrdinalIgnoreCase)); } catch { return true; } })
            .ToList();
    }

    /// <summary>
    /// Maillage prêt à dessiner. <paramref name="name"/> : nom du décor de la mission (src null),
    /// ou chemin Gfx complet (src « gfx »).
    /// </summary>
    public MeshAsset LoadMesh(string mission, string name, string? src) =>
        _meshes.GetOrAdd((src ?? mission) + "/" + name, _ =>
        {
            string prefix, baseName = name;
            if (src == "gfx")
            {
                int cut = name.LastIndexOf('\\');
                prefix = "Gfx\\" + name[..(cut + 1)];
                baseName = name[(cut + 1)..];
            }
            else
                prefix = src == "placeable" ? "Gfx\\Placeable\\" : $"Gfx\\Mission\\{GfxDir(mission)}\\";
            byte[]? meshBytes = _files.TryRead(prefix + baseName + ".mesh");
            byte[]? dataBytes = _files.TryRead(prefix + baseName + ".meshdata");
            if (meshBytes == null || dataBytes == null)
            {
                ReportMissing("modèle 3D", prefix + baseName + (meshBytes == null ? ".mesh" : ".meshdata"));
                throw new FileNotFoundException(prefix + baseName + (meshBytes == null ? ".mesh" : ".meshdata"));
            }
            Mesh m = Mesh.Load(meshBytes, dataBytes, baseName);
            // objets posés : triangles exactement superposés écartés (sinon morceaux qui changent avec la caméra). Pas les
            // modèles animés (pompiers, civils…) : leur peau (os de chaque sommet) suit les sommets d'origine, un sommet
            // ajouté la rendrait illisible et le personnage resterait figé, bras écartés, avec toutes ses pièces
            if (src != null && Skin.Parse(meshBytes, m.VertexCount) == null)
                CoplanarFix.Separate(m);
            List<Group> groups = m.Groups.Select(gr =>
            {
                byte[]? matBytes = _files.TryRead(prefix + "Shaders\\" + gr.material);
                Material? mat = matBytes != null ? Material.Load(matBytes, gr.material) : null;
                if (matBytes == null && !string.IsNullOrEmpty(gr.material))
                    ReportMissing("matériau", prefix + "Shaders\\" + gr.material, prefix + baseName + ".mesh");
                else if (mat?.Diffuse is { Length: > 0 } diffuse && !diffuse.Contains("dummy", StringComparison.OrdinalIgnoreCase) && ResolveTex(mission, diffuse) == null)
                    ReportMissing("texture", "Gfx\\Textures\\…\\" + diffuse, prefix + "Shaders\\" + gr.material);
                // saleté : première texture après la couleur qui n'est ni brûlure, ni éclairage, ni reflet, ni brillance
                string? dirt = mat?.Textures.Skip(1).FirstOrDefault(t => !Regex.IsMatch(t, "burn|light|refl|_spe|_opa|dummy", RegexOptions.IgnoreCase));
                (string? env, string? cube) = Reflection(mission, mat);
                return new Group(gr.start, gr.count, gr.material, mat?.Diffuse, CutOut(mission, mat?.Diffuse), dirt, env, cube);
            }).ToList();
            // uv0 = couleur (premier emplacement) ; uv1 = éclairage précalculé (dernier emplacement présent)
            int uvA = Array.FindIndex(m.Uv, u => u != null), uvB = Array.FindLastIndex(m.Uv, u => u != null);
            if (uvB == uvA)
                uvB = -1;
            string? lightmap = src != null ? null : SceneNames(mission).Select(n => $"FLM_{n}_{baseName}_0").FirstOrDefault(l => ResolveTex(mission, l) != null) ?? $"FLM_{mission}_{baseName}_0";
            // sol : maillage « GROUND » ou tuiles « FGD_Subway_tile_1_2 », un seul éclairage précalculé pour tout le sol,
            // « FLM_Subway_GROUND » (lampadaires, ombres des bâtiments ; la nuit de Subway en dépend)
            Match tile = GroundTileRx.Match(baseName);
            if (src == null && GroundLightmaps && ResolveTex(mission, lightmap!) == null)
            {
                if (tile.Success)
                    lightmap = $"FLM_{tile.Groups[1].Value}_GROUND";
                else if (baseName.Equals("GROUND", StringComparison.OrdinalIgnoreCase))
                    // Institute : « FLM_level_institute_GROUND » (sans lui, ce sol et les tuiles posées dessus s'éclairent
                    // différemment et clignotent quand la caméra bouge)
                    lightmap = SceneNames(mission).Select(n => $"FLM_{n}_GROUND").FirstOrDefault(l => ResolveTex(mission, l) != null) ?? $"FLM_{mission}_GROUND";
            }
            if (lightmap != null && ResolveTex(mission, lightmap) == null)
                lightmap = null;
            return new MeshAsset
            {
                Mesh = m, Groups = groups,
                Uv0 = uvA >= 0 ? m.Uv[uvA]! : new float[2 * m.VertexCount],
                Uv1 = uvB >= 0 ? m.Uv[uvB] : null,
                Lightmap = uvB >= 0 ? lightmap : null,
            };
        });

    /// <summary>
    /// Sol éclairé par « FLM_&lt;mission&gt;_GROUND » : seulement quand la nuit est dans l'éclairage précalculé (soleil noir,
    /// Subway). De jour (London), le sol est déjà bien éclairé autrement, et cet éclairage le rendrait presque blanc.
    /// À régler avant de charger le décor de la mission.
    /// </summary>
    public bool GroundLightmaps;

    /// <summary>Tuile du sol : « FGD_&lt;nom&gt;_tile_&lt;x&gt;_&lt;y&gt; ».</summary>
    private static readonly Regex GroundTileRx = new Regex(@"^FGD_(.+)_tile_\d+_\d+$", RegexOptions.IgnoreCase);

    /// <summary>Chemin de la texture (DDS) dans les banques ; cherche aussi dans celles des autres missions.</summary>
    public string? ResolveTex(string mission, string name, bool fallback = true)
    {
        Dictionary<string, string> idx = _texIndex.GetOrAdd(mission, mi =>
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in _files.List("Gfx\\Textures\\"))
            {
                string[] parts = p.Split('\\');
                if (!parts[2].Equals(mi, StringComparison.OrdinalIgnoreCase))
                    continue;
                string b = parts[^1];
                if (b.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                    b = b[..^4];
                int at = b.IndexOf('@');
                if (at >= 0)
                    b = b[..at];
                dict.TryAdd(b.Trim(), p);
            }
            return dict;
        });
        string n = Path.GetFileNameWithoutExtension(name.Replace('\\', '/')).Trim();
        // les entrées combinent parfois deux images : « bank_06bank_06_opa » = bank_06 + son masque d'opacité
        string? found = idx.TryGetValue(n, out string? exact) ? exact
            : idx.Where(kv => kv.Key.Length > n.Length && kv.Key.StartsWith(n, StringComparison.OrdinalIgnoreCase) && IsSecondMap(n, kv.Key[n.Length..]))
                 .Select(kv => kv.Value).FirstOrDefault();
        if (found != null || !fallback)
            return found;
        _missions ??= _files.List("Gfx\\Textures\\").Select(p => p.Split('\\')[2]).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m == "_cache" ? 1 : 0).ToList();
        foreach (string other in _missions)
            if (!other.Equals(mission, StringComparison.OrdinalIgnoreCase) && ResolveTex(other, name, false) is { } f)
                return f;
        return null;
    }

    private List<string>? _missions;

    /// <summary>
    /// Ciel d'une eau (cubemap « Set1_RTSet1_LF…_cube ») : l'entrée de la banque de textures qui commence par la première
    /// face nommée dans le matériau et finit par « _cube ». Ses premières données sont la première face (lue comme une image).
    /// </summary>
    public byte[]? CubeTexture(string mission, string firstFace)
    {
        string n = Path.GetFileNameWithoutExtension(firstFace.Replace('\\', '/')).Trim();
        string dir = "Gfx\\Textures\\" + mission + "\\";
        string? p = _files.List("Gfx\\Textures\\").FirstOrDefault(f => f.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
            && f[dir.Length..].StartsWith(n, StringComparison.OrdinalIgnoreCase) && f.EndsWith("_cube", StringComparison.OrdinalIgnoreCase));
        return p != null ? _files.Read(p) : null;
    }

    public byte[]? Texture(string mission, string name) => ResolveTex(mission, name) is { } p ? _files.Read(p) : LooseLightmap(mission, name);

    /// <summary>
    /// Noms des éclairages précalculés (« FLM_… ») qui existent : dans les banques de textures (toutes missions) et dans
    /// le dossier Lightmaps de la mission. Fait une fois par mission : chaque objet posé en cherche un à son nom, et
    /// presque aucun n'en a ; sans cette liste, chaque recherche ratée parcourait toutes les banques et essayait un fichier.
    /// </summary>
    public bool MayHaveLightmap(string mission, string name) =>
        _lightmapNames.GetOrAdd(mission, mi =>
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in _files.List("Gfx\\Textures\\"))
            {
                string b = p[(p.LastIndexOf('\\') + 1)..];
                if (!b.StartsWith("FLM_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (b.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                    b = b[..^4];
                int at = b.IndexOf('@');
                set.Add((at >= 0 ? b[..at] : b).Trim());
            }
            foreach (string p in _files.List($"Gfx\\Mission\\{GfxDir(mi)}\\Lightmaps\\"))
                set.Add(Path.GetFileNameWithoutExtension(p[(p.LastIndexOf('\\') + 1)..]));
            return set;
        }).Contains(name.Trim());

    private readonly ConcurrentDictionary<string, HashSet<string>> _lightmapNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>La texture existe : dans les banques, ou parmi les éclairages précalculés de la mission (voir LooseLightmap).</summary>
    public bool HasTexture(string mission, string name) => ResolveTex(mission, name) != null || LooseLightmap(mission, name) != null;

    /// <summary>
    /// Éclairage précalculé rangé seulement dans le dossier de la mission, pas dans les banques de textures
    /// (Subway : « Gfx\Mission\subway\Lightmaps\FLM_Subway_military_bonbonne_e1_5005397.dds », celui des citernes).
    /// </summary>
    private byte[]? LooseLightmap(string mission, string name) =>
        name.StartsWith("FLM_", StringComparison.OrdinalIgnoreCase)
            ? _files.TryRead($"Gfx\\Mission\\{GfxDir(mission)}\\Lightmaps\\{name}.dds")
            : null;

    // le masque d'opacité est aussi nommé « opa_<nom> » (fx_trash_6opa_fx_trash_6), « <nom>opa_1 », voire « 0pa_<nom> »
    // avec un zéro (fx_trash_50pa_fx_trash_5)
    private static bool IsSecondMap(string n, string rest) =>
        rest.StartsWith(n, StringComparison.OrdinalIgnoreCase) ||
        rest.StartsWith("0pa_", StringComparison.OrdinalIgnoreCase) ||
        (rest.Length > 3 && char.IsLetter(rest[0]) && (Regex.IsMatch(rest, @"(_spec?|_opa| chb|_ch)$", RegexOptions.IgnoreCase) || rest.Contains("opa", StringComparison.OrdinalIgnoreCase)));

    // faces d'un décor de reflet : reflection_buildings01, VH_refl_SKY, Set1_RT, cub1_UP, env_toxic, noir_ref…
    private static readonly Regex CubeFaceRx = new(@"refl|^sky\.|^set1|^cub1|env_toxic|noir_ref|_ref\.|_cub1", RegexOptions.IgnoreCase);
    private static readonly Regex SphereRx = new(@"envmap|reflec_casque", RegexOptions.IgnoreCase);

    /// <summary>
    /// Reflet d'un matériau, comme dans les shaders du jeu (FD2Item, FD2Vehicle, FD2ReflectionBuilding) : il s'ajoute à la
    /// couleur, dosé par l'alpha de la texture de couleur, qui est alors un masque de brillance (texture combinée à son
    /// « _spe »). Décor en 6 faces si le matériau en cite les faces, sinon image simple (envmap).
    /// </summary>
    private (string? env, string? cube) Reflection(string mission, Material? mat)
    {
        if (mat?.Diffuse is not { } diff || ResolveTex(mission, diff) is not { } dp || !Leaf(dp).Contains("spe", StringComparison.OrdinalIgnoreCase))
            return (null, null);
        List<string> faces = mat.Textures.Skip(1).Where(t => CubeFaceRx.IsMatch(Leaf(t)) && !SphereRx.IsMatch(t)).ToList();
        if (faces.Count >= 2)
            return (null, ResolveCube(mission, Path.GetFileNameWithoutExtension(Leaf(faces[0])).Trim()));
        string? sphere = mat.Textures.Skip(1).FirstOrDefault(t => SphereRx.IsMatch(t));
        return (sphere != null && ResolveTex(mission, sphere) != null ? sphere : null, null);
    }

    /// <summary>Décor de reflet (« …_cube ») qui commence par cette face : celui de la mission, sinon d'une autre.</summary>
    public string? ResolveCube(string mission, string face)
    {
        _cubes ??= _files.List("Gfx\\Textures\\").Where(p => Regex.IsMatch(p, @"_cube(\.dds)?$", RegexOptions.IgnoreCase)).ToList();
        List<string> match = _cubes.Where(p => Leaf(p).StartsWith(face, StringComparison.OrdinalIgnoreCase)).ToList();
        return match.FirstOrDefault(p => p.Split('\\')[2].Equals(mission, StringComparison.OrdinalIgnoreCase)) ?? match.FirstOrDefault();
    }
    private List<string>? _cubes;

    private static string Leaf(string p) => p[(Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/')) + 1)..];

    /// <summary>Transparence par découpe seulement si la texture est combinée à un masque.</summary>
    private bool CutOut(string mission, string? name)
    {
        if (name == null || ResolveTex(mission, name) is not { } p)
            return false;
        string e = p[(p.LastIndexOf('\\') + 1)..].ToLowerInvariant();
        return e.Contains("opa") || e.Contains("0pa_") || e.Contains(" chb") || e.EndsWith("_ch");
    }
}
