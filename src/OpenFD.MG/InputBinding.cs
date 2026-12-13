using Microsoft.Xna.Framework.Input;

namespace OpenFD.MG;

/// <summary>
/// Une touche donnée à une commande (écran « Redéfinir les touches », KeyBindings) : une touche du clavier (avec Ctrl,
/// Maj, Alt), ou Ctrl, Maj ou Alt seul ; un bouton de la souris (ou la molette), en simple ou double clic ; un bouton,
/// une gâchette ou une direction d'un stick de la manette, en appui simple ou long (1 seconde).
/// Écrite dans le fichier d'options comme du texte : « Ctrl+Left », « Alt », « Left », « Left x2 », « WheelUp », « A »,
/// « B long », « LSLeft » ; vide : aucune.
/// </summary>
public readonly record struct InputBinding(InputBinding.Source Kind, int Code, InputBinding.Mods Modifiers, bool Double, bool Long)
{
    public enum Source
    {
        None,
        Key,
        Mouse,
        Pad,
    }

    [Flags]
    public enum Mods
    {
        None = 0,
        Ctrl = 1,
        Shift = 2,
        Alt = 4,
    }

    public enum MouseButton
    {
        None,
        Left,
        Right,
        Middle,
        X1,
        X2,
        WheelUp,
        WheelDown,
    }

    /// <summary>Entrées de la manette : boutons, gâchettes, et les quatre directions de chaque stick.</summary>
    public enum PadInput
    {
        None,
        A, B, X, Y,
        LB, RB, LT, RT,
        Back, Start,
        L3, R3,
        DUp, DDown, DLeft, DRight,
        LSUp, LSDown, LSLeft, LSRight,
        RSUp, RSDown, RSLeft, RSRight,
    }

    public static readonly InputBinding Empty = new(Source.None, 0, Mods.None, false, false);

    public bool IsEmpty => Kind == Source.None;

    /// <summary>Clavier : Ctrl, Maj ou Alt seul (Code 0, Modifiers : la touche).</summary>
    public bool ModifierOnly => Kind == Source.Key && Code == 0;

    public Keys Key => (Keys)Code;
    public MouseButton Button => (MouseButton)Code;
    public PadInput Pad => (PadInput)Code;

    public static InputBinding OfKey(Keys key, Mods mods = Mods.None) => new(Source.Key, (int)key, mods, false, false);
    public static InputBinding OfModifier(Mods mod) => new(Source.Key, 0, mod, false, false);
    public static InputBinding OfMouse(MouseButton b, bool twice = false) => new(Source.Mouse, (int)b, Mods.None, twice, false);
    public static InputBinding OfPad(PadInput p, bool held = false) => new(Source.Pad, (int)p, Mods.None, false, held);

    /// <summary>Texte du fichier d'options.</summary>
    public string Format()
    {
        switch (Kind)
        {
            case Source.Key:
                {
                    List<string> parts = [];
                    if ((Modifiers & Mods.Ctrl) != 0)
                        parts.Add("Ctrl");
                    if ((Modifiers & Mods.Shift) != 0)
                        parts.Add("Shift");
                    if ((Modifiers & Mods.Alt) != 0)
                        parts.Add("Alt");
                    if (Code != 0)
                        parts.Add(Key.ToString());
                    return string.Join("+", parts);
                }
            case Source.Mouse:
                return Button + (Double ? " x2" : "");
            case Source.Pad:
                return Pad + (Long ? " long" : "");
            default:
                return "";
        }
    }

    /// <summary>Lit le texte du fichier d'options pour cette colonne (clavier, souris ou manette) ; illisible : aucune.</summary>
    public static InputBinding Parse(string? text, Source column)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Empty;
        string t = text.Trim();
        switch (column)
        {
            case Source.Key:
                {
                    Mods mods = Mods.None;
                    Keys key = Keys.None;
                    foreach (string part in t.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase))
                            mods |= Mods.Ctrl;
                        else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                            mods |= Mods.Shift;
                        else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                            mods |= Mods.Alt;
                        else if (Enum.TryParse(part, true, out Keys k) && k != Keys.None)
                            key = k;
                        else
                            return Empty;
                    }
                    if (key == Keys.None)
                        return mods is Mods.Ctrl or Mods.Shift or Mods.Alt ? OfModifier(mods) : Empty;
                    return OfKey(key, mods);
                }
            case Source.Mouse:
                {
                    bool twice = t.EndsWith(" x2", StringComparison.OrdinalIgnoreCase);
                    string name = twice ? t[..^3].Trim() : t;
                    if (!Enum.TryParse(name, true, out MouseButton b) || b == MouseButton.None)
                        return Empty;
                    return OfMouse(b, twice && b is not (MouseButton.WheelUp or MouseButton.WheelDown));
                }
            case Source.Pad:
                {
                    bool held = t.EndsWith(" long", StringComparison.OrdinalIgnoreCase);
                    string name = held ? t[..^5].Trim() : t;
                    if (!Enum.TryParse(name, true, out PadInput p) || p == PadInput.None)
                        return Empty;
                    return OfPad(p, held);
                }
            default:
                return Empty;
        }
    }
}
