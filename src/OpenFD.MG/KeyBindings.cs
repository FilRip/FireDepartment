using Microsoft.Xna.Framework.Input;
using static OpenFD.MG.InputBinding;

namespace OpenFD.MG;

/// <summary>
/// Touches de chaque commande (GameCommand) : une au clavier, une à la souris, une à la manette (colonnes de l'écran
/// « Redéfinir les touches »). Gardées dans le fichier d'options (Settings.Controls : nom de la commande → trois textes,
/// InputBinding.Format) ; une commande absente du fichier a ses touches par défaut. Une même touche ne sert qu'à une
/// commande de la même vue (normale ou FPS) : donnée à une autre, elle est enlevée de la première (Assign).
/// </summary>
public sealed class KeyBindings
{
    public const int Columns = 3;   // 0 clavier, 1 souris, 2 manette

    private readonly InputBinding[,] _b = new InputBinding[Enum.GetValues<GameCommand>().Length, Columns];

    public static readonly GameCommand[] All = Enum.GetValues<GameCommand>();

    /// <summary>Commandes tenues (la caméra bouge tant que la touche est enfoncée) ; les autres agissent une fois par appui.</summary>
    public static bool Held(GameCommand c) => c is GameCommand.CamLeft or GameCommand.CamRight or GameCommand.CamForward or GameCommand.CamBack
        or GameCommand.RotLeft or GameCommand.RotRight or GameCommand.RotUp or GameCommand.RotDown
        or GameCommand.ZoomIn or GameCommand.ZoomOut or GameCommand.CamUp or GameCommand.CamDown
        or (>= GameCommand.FpsForward and <= GameCommand.FpsSpray);

    public static Source ColumnSource(int col) => col switch { 0 => Source.Key, 1 => Source.Mouse, _ => Source.Pad };

    /// <summary>Commande de la vue FPS seulement.</summary>
    public static bool FpsOnly(GameCommand c) => c >= GameCommand.FpsForward;

    /// <summary>Commande des deux vues (normale et FPS) : changer de vue, pause, sauvegarde et chargement rapides.</summary>
    public static bool BothViews(GameCommand c) => c is GameCommand.FpsView or GameCommand.Pause or GameCommand.QuickSave or GameCommand.QuickLoad;

    /// <summary>La commande sert dans cette vue (fps : vue FPS ; sinon vue normale).</summary>
    public static bool InView(GameCommand c, bool fps) => BothViews(c) || FpsOnly(c) == fps;

    /// <summary>Les deux commandes peuvent servir en même temps (même vue) : elles ne peuvent pas avoir la même touche.</summary>
    public static bool SameView(GameCommand a, GameCommand b) => BothViews(a) || BothViews(b) || FpsOnly(a) == FpsOnly(b);

    /// <summary>
    /// Vue FPS : Z Q S D sur un clavier français (AZERTY), W A S D sinon (la langue de l'ordinateur sert à le deviner).
    /// </summary>
    private static readonly bool Azerty = System.Globalization.CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "fr";

    public InputBinding Get(GameCommand c, int col) => _b[(int)c, col];

    /// <summary>Touches par défaut : celles du jeu avant cet écran.</summary>
    public static InputBinding Default(GameCommand c, int col) => (c, col) switch
    {
        (GameCommand.CamLeft, 0) => OfKey(Keys.Left),
        (GameCommand.CamRight, 0) => OfKey(Keys.Right),
        (GameCommand.CamForward, 0) => OfKey(Keys.Up),
        (GameCommand.CamBack, 0) => OfKey(Keys.Down),
        (GameCommand.RotLeft, 0) => OfKey(Keys.Left, Mods.Ctrl),
        (GameCommand.RotRight, 0) => OfKey(Keys.Right, Mods.Ctrl),
        (GameCommand.RotUp, 0) => OfKey(Keys.Up, Mods.Ctrl),
        (GameCommand.RotDown, 0) => OfKey(Keys.Down, Mods.Ctrl),
        (GameCommand.Defense, 0) => OfKey(Keys.D),
        (GameCommand.Attack, 0) => OfKey(Keys.A),
        (GameCommand.Mute, 0) => OfKey(Keys.S),
        (GameCommand.Minimap, 0) => OfKey(Keys.M),
        (GameCommand.Objectives, 0) => OfKey(Keys.I),
        (GameCommand.CamUp, 0) => OfKey(Keys.PageUp),
        (GameCommand.CamDown, 0) => OfKey(Keys.PageDown),
        (GameCommand.TopView, 0) => OfKey(Keys.Tab),
        (GameCommand.FpsView, 0) => OfKey(Keys.F),
        (GameCommand.Preview, 0) => OfKey(Keys.P),
        (GameCommand.Follow, 0) => OfModifier(Mods.Alt),
        (GameCommand.SelectAllOnFoot, 0) => OfKey(Keys.A, Mods.Ctrl),
        (GameCommand.WindSock, 0) => OfKey(Keys.V),
        (GameCommand.Help, 0) => OfKey(Keys.H),
        (GameCommand.Pause, 0) => OfKey(Keys.Space),
        (GameCommand.QuickSave, 0) => OfKey(Keys.F5),
        (GameCommand.QuickLoad, 0) => OfKey(Keys.F9),
        (GameCommand.Pause, 2) => OfPad(PadInput.Start),
        (GameCommand.Select, 1) => OfMouse(MouseButton.Left),
        (GameCommand.Action, 1) => OfMouse(MouseButton.Right),
        (GameCommand.ZoomIn, 1) => OfMouse(MouseButton.WheelUp),
        (GameCommand.ZoomOut, 1) => OfMouse(MouseButton.WheelDown),
        (GameCommand.PutDown, 1) => OfMouse(MouseButton.Left, true),
        (GameCommand.CamLeft, 2) => OfPad(PadInput.LSLeft),
        (GameCommand.CamRight, 2) => OfPad(PadInput.LSRight),
        (GameCommand.CamForward, 2) => OfPad(PadInput.LSUp),
        (GameCommand.CamBack, 2) => OfPad(PadInput.LSDown),
        (GameCommand.RotLeft, 2) => OfPad(PadInput.RSLeft),
        (GameCommand.RotRight, 2) => OfPad(PadInput.RSRight),
        (GameCommand.RotUp, 2) => OfPad(PadInput.RSUp),
        (GameCommand.RotDown, 2) => OfPad(PadInput.RSDown),
        (GameCommand.Select, 2) => OfPad(PadInput.A),
        (GameCommand.Deselect, 2) => OfPad(PadInput.B),
        (GameCommand.ZoomIn, 2) => OfPad(PadInput.RT),
        (GameCommand.ZoomOut, 2) => OfPad(PadInput.LT),
        (GameCommand.PrevUnit, 2) => OfPad(PadInput.LB),
        (GameCommand.NextUnit, 2) => OfPad(PadInput.RB),
        (GameCommand.Objectives, 2) => OfPad(PadInput.Back),
        (GameCommand.SelectAllOnFoot, 2) => OfPad(PadInput.Y),
        (GameCommand.SelectAll, 2) => OfPad(PadInput.Y, true),
        (GameCommand.PutDown, 2) => OfPad(PadInput.B, true),
        (GameCommand.Refill, 2) => OfPad(PadInput.X),
        (GameCommand.HomeView, 2) => OfPad(PadInput.L3),
        (GameCommand.FpsView, 2) => OfPad(PadInput.Back, true),
        // vue FPS : avancer, reculer, de côté (Maj : courir) ; regarder (la souris, ou le stick droit) ; arroser ; agir
        (GameCommand.FpsForward, 0) => OfKey(Azerty ? Keys.Z : Keys.W),
        (GameCommand.FpsBack, 0) => OfKey(Keys.S),
        (GameCommand.FpsLeft, 0) => OfKey(Azerty ? Keys.Q : Keys.A),
        (GameCommand.FpsRight, 0) => OfKey(Keys.D),
        (GameCommand.FpsSpray, 1) => OfMouse(MouseButton.Left),
        (GameCommand.FpsAction, 1) => OfMouse(MouseButton.Right),
        (GameCommand.FpsForward, 2) => OfPad(PadInput.LSUp),
        (GameCommand.FpsBack, 2) => OfPad(PadInput.LSDown),
        (GameCommand.FpsLeft, 2) => OfPad(PadInput.LSLeft),
        (GameCommand.FpsRight, 2) => OfPad(PadInput.LSRight),
        (GameCommand.FpsLookLeft, 2) => OfPad(PadInput.RSLeft),
        (GameCommand.FpsLookRight, 2) => OfPad(PadInput.RSRight),
        (GameCommand.FpsLookUp, 2) => OfPad(PadInput.RSUp),
        (GameCommand.FpsLookDown, 2) => OfPad(PadInput.RSDown),
        (GameCommand.FpsSpray, 2) => OfPad(PadInput.RT),
        (GameCommand.FpsAction, 2) => OfPad(PadInput.A),
        _ => Empty,
    };

    public static KeyBindings Defaults()
    {
        KeyBindings k = new KeyBindings();
        k.Reset();
        return k;
    }

    public void Reset()
    {
        foreach (GameCommand c in All)
            for (int col = 0; col < Columns; col++)
                _b[(int)c, col] = Default(c, col);
    }

    /// <summary>Lues dans le fichier d'options ; les commandes absentes (ou illisibles) gardent leurs touches par défaut.</summary>
    public static KeyBindings Load(Dictionary<string, string[]>? saved)
    {
        KeyBindings k = Defaults();
        if (saved == null)
            return k;
        foreach (GameCommand c in All)
        {
            if (!saved.TryGetValue(c.ToString(), out string[]? cols) || cols == null)
                continue;
            for (int col = 0; col < Columns && col < cols.Length; col++)
                k._b[(int)c, col] = Parse(cols[col], ColumnSource(col));
        }
        // une touche en double (fichier modifié à la main) : gardée seulement pour la première commande
        for (int col = 0; col < Columns; col++)
            foreach (GameCommand c in All)
                if (!k._b[(int)c, col].IsEmpty)
                    foreach (GameCommand o in All.Where(o => o > c && SameView(o, c) && k._b[(int)o, col] == k._b[(int)c, col]))
                        k._b[(int)o, col] = Empty;
        return k;
    }

    /// <summary>Pour le fichier d'options : toutes les commandes, chacune avec ses trois touches (texte vide : aucune).</summary>
    public Dictionary<string, string[]> Save()
    {
        Dictionary<string, string[]> d = new Dictionary<string, string[]>();
        foreach (GameCommand c in All)
        {
            string[] cols = new string[Columns];
            for (int col = 0; col < Columns; col++)
                cols[col] = _b[(int)c, col].Format();
            d[c.ToString()] = cols;
        }
        return d;
    }

    /// <summary>
    /// Donne la touche à la commande (dans sa colonne) ; la commande de la même vue qui l'avait la perd. Rend cette
    /// commande, ou null.
    /// </summary>
    public GameCommand? Assign(GameCommand c, int col, InputBinding b)
    {
        GameCommand? taken = null;
        if (!b.IsEmpty)
            foreach (GameCommand o in All)
                if (o != c && SameView(o, c) && _b[(int)o, col] == b)
                {
                    _b[(int)o, col] = Empty;
                    taken = o;
                }
        _b[(int)c, col] = b;
        return taken;
    }

    /// <summary>La commande de cette vue (fps : vue FPS) qui a cette touche (dans sa colonne), ou null.</summary>
    public GameCommand? Owner(InputBinding b, bool fps = false)
    {
        int col = b.Kind switch { Source.Key => 0, Source.Mouse => 1, Source.Pad => 2, _ => -1 };
        if (col < 0)
            return null;
        foreach (GameCommand c in All)
            if (InView(c, fps) && _b[(int)c, col] == b)
                return c;
        return null;
    }

    /// <summary>
    /// Les touches du clavier des commandes de cette vue (pour savoir si une autre, plus précise, l'emporte).
    /// </summary>
    public IEnumerable<(GameCommand cmd, InputBinding b)> KeyBound(bool fps)
    {
        foreach (GameCommand c in All)
            if (InView(c, fps) && _b[(int)c, 0] is { IsEmpty: false } b)
                yield return (c, b);
    }

    /// <summary>
    /// Une commande de cette vue a cette entrée de la manette en appui long (l'appui simple attend alors qu'on la relâche).
    /// </summary>
    public bool PadHasLong(PadInput p, bool fps)
    {
        foreach (GameCommand c in All)
            if (InView(c, fps) && _b[(int)c, 2] is { Kind: Source.Pad, Long: true } b && b.Pad == p)
                return true;
        return false;
    }

    /// <summary>Une commande a ce bouton de la souris en double clic.</summary>
    public bool MouseHasDouble(MouseButton m)
    {
        foreach (GameCommand c in All)
            if (_b[(int)c, 1] is { Kind: Source.Mouse, Double: true } b && b.Button == m)
                return true;
        return false;
    }
}
