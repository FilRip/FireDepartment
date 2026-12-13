using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

using static OpenFD.MG.InputBinding;

using SN = System.Numerics;

namespace OpenFD.MG;

// Écran 10 : « Redéfinir les touches » (onglet « Commandes » des options). Une ligne par commande (GameCommand), sa
// touche au clavier, à la souris et à la manette ; puis « Touches par défaut » et « Retour ».
//  • changer une touche : clic sur la case (ou Entrée, A), « Presser la nouvelle touche », puis :
//    – clavier : la touche, avec les Ctrl / Maj / Alt tenus ; Ctrl, Maj ou Alt seul : le tenir 1 seconde ;
//    – souris : le bouton (ou un cran de molette) ; appuyé de nouveau dans la seconde : un double clic ;
//    – manette : le bouton, la gâchette ou la direction d'un stick ; tenu 1 seconde : un appui long ;
//    Échap annule (Start à la manette) ; une touche déjà prise par une autre commande lui est enlevée ;
//  • enlever une touche : Suppr (X à la manette) sur la case ;
//  • clavier : flèches pour aller de case en case ; manette : croix ou stick gauche.
public sealed partial class OpenFDGame
{
    private int _kbRow, _kbCol, _kbScroll;
    private bool _kbCapture;          // « Presser la nouvelle touche » est affiché
    private bool _kbArmed;            // tout a été relâché depuis l'ouverture : la prochaine touche compte
    private double _kbCapAt;          // ouverture (au bout de 10 s sans rien : annulé)
    private MouseButton _kbMouse;     // souris : premier appui, en attente d'un second (double clic)
    private double _kbMouseAt;
    private PadInput _kbPad;          // manette : entrée tenue, en attente (appui long au bout d'1 seconde)
    private double _kbPadAt;
    private Mods _kbMods;             // clavier : Ctrl / Maj / Alt tenus seuls, depuis _kbModsAt
    private double _kbModsAt;
    private KeyboardState _kbKeysPrev;
    private MouseState _kbMousePrev;
    private (string text, double until)? _kbNote;   // message sous la liste (touche enlevée d'une autre commande…)

    private int KeysRowCount => KeyBindings.All.Length + 2;   // les commandes, « Touches par défaut », « Retour »

    private void OpenKeysScreen()
    {
        _screen = 10;
        _kbRow = 0;
        _kbCol = 0;
        _kbScroll = 0;
        _kbCapture = false;
        _kbNote = null;
    }

    private void CloseKeysScreen()
    {
        _kbCapture = false;
        SaveBindings();
        _screen = 2;
    }

    // ---- disposition ----

    private float KbRowH => _ui.LineHeight * 1.7f + 4 * _scale;

    /// <summary>Tableau : x, y du haut des lignes (sous l'en-tête), largeur, colonnes (x de chacune), lignes visibles.</summary>
    private (float x, float y, float w, float[] cols, int vis) KeysLayout()
    {
        float w = MathF.Min(_fbW * 0.95f, 1000 * _scale);
        float x = (_fbW - w) / 2;
        float title = _font.LineHeight * _scale * 2f + 16 * _scale;
        float top = 16 * _scale + title + 12 * _scale + KbRowH;   // titre, puis l'en-tête des colonnes
        float bottom = _fbH - 16 * _scale - _ui.LineHeight * 3.4f;
        int vis = Math.Max(3, (int)((bottom - top) / KbRowH));
        vis = Math.Min(vis, KeysRowCount);
        float first = w * 0.40f, col = (w - first) / 3;
        return (x, top, w, new[] { x + first, x + first + col, x + first + 2 * col, x + w }, vis);
    }

    // ---- entrées ----

    private void KeysScreenInput(KeyboardState k, MouseState m)
    {
        KeyboardState raw = Keyboard.GetState();
        MouseState rawM = Mouse.GetState();
        if (_kbCapture)
        {
            CaptureInput(raw, rawM);
            _kbKeysPrev = raw;
            _kbMousePrev = rawM;
            return;
        }
        _kbKeysPrev = raw;
        _kbMousePrev = rawM;
        if (MenuBack(k, m))
        {
            CloseKeysScreen();
            return;
        }
        (float lx, float ly, float lw, float[] cols, int vis) = KeysLayout();
        int rows = KeysRowCount;
        if (Pressed(k, Keys.Down))
            _kbRow = Math.Min(rows - 1, _kbRow + 1);
        if (Pressed(k, Keys.Up))
            _kbRow = Math.Max(0, _kbRow - 1);
        if (Pressed(k, Keys.Right))
            _kbCol = Math.Min(KeyBindings.Columns - 1, _kbCol + 1);
        if (Pressed(k, Keys.Left))
            _kbCol = Math.Max(0, _kbCol - 1);
        if (Pressed(k, Keys.Down) || Pressed(k, Keys.Up))
        {
            if (_kbRow < _kbScroll)
                _kbScroll = _kbRow;
            else if (_kbRow >= _kbScroll + vis)
                _kbScroll = _kbRow - vis + 1;
        }
        int wheel = m.ScrollWheelValue - _mPrev.ScrollWheelValue;
        if (wheel != 0)
            _kbScroll -= Math.Sign(wheel) * 2;
        _kbScroll = Math.Clamp(_kbScroll, 0, Math.Max(0, rows - vis));
        bool go = Pressed(k, Keys.Enter);
        (float mx, float my) = Fb(m.X, m.Y);
        bool click = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        bool moved = m.X != _mPrev.X || m.Y != _mPrev.Y;
        float rh = KbRowH;
        for (int i = 0; i < vis && _kbScroll + i < rows; i++)
        {
            int r = _kbScroll + i;
            float y = ly + i * rh;
            if (mx < lx || mx > lx + lw || my < y || my > y + rh)
                continue;
            if (!moved && !click)
                break;
            _kbRow = r;
            if (r < KeyBindings.All.Length)
                for (int c = 0; c < KeyBindings.Columns; c++)
                    if (mx >= cols[c] && mx < cols[c + 1])
                        _kbCol = c;
            if (click && (r >= KeyBindings.All.Length || mx >= cols[0]))
                go = true;
        }
        if (_kbRow >= KeyBindings.All.Length)
        {
            if (!go)
                return;
            if (_kbRow == KeyBindings.All.Length)
            {
                _binds.Reset();
                SaveBindings();
                _kbNote = (O("KeysDefaultsDone"), _padClock + 3);
            }
            else
                CloseKeysScreen();
            return;
        }
        GameCommand cmd = KeyBindings.All[_kbRow];
        if (Pressed(k, Keys.Delete))
        {
            _binds.Assign(cmd, _kbCol, Empty);
            SaveBindings();
            return;
        }
        if (go)
        {
            _kbCapture = true;
            _kbArmed = false;
            _kbCapAt = _padClock;
            _kbMouse = MouseButton.None;
            _kbPad = PadInput.None;
            _kbMods = Mods.None;
            _kbNote = null;
        }
    }

    /// <summary>Rien n'est tenu (clavier, souris, manette) : la saisie peut commencer.</summary>
    private bool AllReleased(KeyboardState k, MouseState m)
    {
        if (k.GetPressedKeys().Any(key => !PadVirtualKey(key)))
            return false;
        if (m.LeftButton == ButtonState.Pressed || m.RightButton == ButtonState.Pressed || m.MiddleButton == ButtonState.Pressed
            || m.XButton1 == ButtonState.Pressed || m.XButton2 == ButtonState.Pressed)
            return false;
        for (int i = 1; i < PadInputs; i++)
            if (PadValue((PadInput)i) > 0.3f)
                return false;
        return true;
    }

    private void CaptureInput(KeyboardState k, MouseState m)
    {
        GameCommand cmd = KeyBindings.All[_kbRow];
        if (_padClock - _kbCapAt > 10)
        {
            _kbCapture = false;   // rien en 10 secondes : annulé
            return;
        }
        if (!_kbArmed)
        {
            _kbArmed = AllReleased(k, m);
            return;
        }
        bool escape = k.IsKeyDown(Keys.Escape) && !_kbKeysPrev.IsKeyDown(Keys.Escape);
        if (escape)
        {
            _kbCapture = false;
            return;
        }
        if (_kbCol == 0)
            CaptureKey(cmd, k);
        else if (_kbCol == 1)
            CaptureMouse(cmd, m);
        else
            CapturePad(cmd);
    }

    /// <summary>Touches gardées par le jeu : Échap (pause, menus), Ctrl + D (débogage), Alt + Entrée (plein écran).</summary>
    private static bool ReservedKey(Keys key, Mods mods) =>
        key == Keys.Escape || (key == Keys.D && (mods & Mods.Ctrl) != 0) || (key == Keys.Enter && (mods & Mods.Alt) != 0);

    private void CaptureKey(GameCommand cmd, KeyboardState k)
    {
        Mods mods = ModsOf(k);
        foreach (Keys key in k.GetPressedKeys())
        {
            if (IsModifierKey(key) || PadVirtualKey(key) || _kbKeysPrev.IsKeyDown(key))
                continue;
            if (ReservedKey(key, mods))
            {
                _kbNote = (O("KeysReserved"), _padClock + 3);
                return;
            }
            Captured(cmd, OfKey(key, mods));
            return;
        }
        // Ctrl, Maj ou Alt seul, tenu 1 seconde
        if (mods != _kbMods)
        {
            _kbMods = mods;
            _kbModsAt = _padClock;
        }
        if (mods is Mods.Ctrl or Mods.Shift or Mods.Alt && _padClock - _kbModsAt >= 1)
            Captured(cmd, OfModifier(mods));
    }

    private void CaptureMouse(GameCommand cmd, MouseState m)
    {
        // Choisir et Actions : un simple clic, sans molette ; une commande tenue (caméra) : pas de double clic, la molette
        // seulement pour le zoom
        bool selectLike = cmd is GameCommand.Select or GameCommand.Action;
        bool held = KeyBindings.Held(cmd);
        int wheel = m.ScrollWheelValue - _kbMousePrev.ScrollWheelValue;
        if (wheel != 0 && _kbMouse == MouseButton.None)
        {
            if (selectLike || (held && cmd is not (GameCommand.ZoomIn or GameCommand.ZoomOut)))
            {
                _kbNote = (O("KeysNotHere"), _padClock + 3);
                return;
            }
            Captured(cmd, OfMouse(wheel > 0 ? MouseButton.WheelUp : MouseButton.WheelDown));
            return;
        }
        for (MouseButton b = MouseButton.Left; b <= MouseButton.X2; b++)
        {
            if (!MouseDown(m, b) || MouseDown(_kbMousePrev, b))
                continue;
            if (_kbMouse == b)
            {
                Captured(cmd, OfMouse(b, true));   // second appui dans la seconde : double clic
                return;
            }
            if (selectLike || held)
            {
                Captured(cmd, OfMouse(b));
                return;
            }
            _kbMouse = b;
            _kbMouseAt = _padClock;
            return;
        }
        if (_kbMouse != MouseButton.None && _padClock - _kbMouseAt >= 1)
            Captured(cmd, OfMouse(_kbMouse));
    }

    private void CapturePad(GameCommand cmd)
    {
        // Start : annuler (il reste la pause)
        if (PadHit(PadB.Start))
        {
            _kbCapture = false;
            return;
        }
        if (_kbPad == PadInput.None)
        {
            for (int i = 1; i < PadInputs; i++)
            {
                PadInput p = (PadInput)i;
                if (p == PadInput.Start || PadValue(p) <= 0.6f)
                    continue;
                // une commande tenue (caméra, zoom) n'a pas d'appui long : prise tout de suite
                if (KeyBindings.Held(cmd))
                {
                    Captured(cmd, OfPad(p));
                    return;
                }
                _kbPad = p;
                _kbPadAt = _padClock;
                return;
            }
            return;
        }
        if (PadValue(_kbPad) <= 0.3f)
            Captured(cmd, OfPad(_kbPad));
        else if (_padClock - _kbPadAt >= 1)
            Captured(cmd, OfPad(_kbPad, true));
    }

    private void Captured(GameCommand cmd, InputBinding b)
    {
        _kbCapture = false;
        GameCommand? taken = _binds.Assign(cmd, _kbCol, b);
        if (taken is { } t)
            _kbNote = (string.Format(O("KeysTaken"), CommandName(t)), _padClock + 4);
        SaveBindings();
        // la manette ne doit pas revalider la case avec le bouton qu'on vient de donner (A…)
        _padKeys.Clear();
    }

    // ---- textes ----

    private string CommandName(GameCommand c) => O("Cmd" + c);

    /// <summary>Nom d'une touche du clavier (sans Ctrl / Maj / Alt).</summary>
    private string KeyName(Keys key)
    {
        string? own = key switch
        {
            Keys.Space => O("KeySpace"),
            Keys.Tab => "Tab",
            Keys.Enter => O("KeyEnter"),
            Keys.PageUp => O("KeyPageUp"),
            Keys.PageDown => O("KeyPageDown"),
            Keys.Home => O("KeyHome"),
            Keys.End => O("KeyEnd"),
            Keys.Insert => O("KeyInsert"),
            Keys.Delete => O("KeyDelete"),
            Keys.Back => O("KeyBackspace"),
            Keys.LeftControl or Keys.RightControl => O("KeyCtrl"),
            Keys.LeftShift or Keys.RightShift => O("KeyShift"),
            Keys.LeftAlt or Keys.RightAlt => "Alt",
            Keys.Add => "+",
            Keys.Subtract => "-",
            Keys.Multiply => "*",
            Keys.Divide => "/",
            Keys.OemPlus => "=",
            Keys.OemMinus => "-",
            Keys.OemComma => ",",
            Keys.OemPeriod => ".",
            _ => null,
        };
        if (own != null)
            return own;
        if (key is >= Keys.D0 and <= Keys.D9)
            return ((int)(key - Keys.D0)).ToString();
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9)
            return string.Format(O("KeyNumPad"), (int)(key - Keys.NumPad0));
        string name = key.ToString();
        return name.StartsWith("Oem", StringComparison.Ordinal) ? name[3..] : name;
    }

    private string ModName(Mods m) => m switch { Mods.Ctrl => O("KeyCtrl"), Mods.Shift => O("KeyShift"), _ => "Alt" };

    /// <summary>Touche du clavier en texte (aide en jeu) : « Ctrl + A », « Alt », « Flèche gauche ».</summary>
    private string KeyText(InputBinding b)
    {
        List<string> parts = [];
        foreach (Mods m in ModOrder)
            if ((b.Modifiers & m) != 0)
                parts.Add(ModName(m));
        if (!b.ModifierOnly)
            parts.Add(b.Key switch
            {
                Keys.Left => O("KeyLeft"),
                Keys.Right => O("KeyRight"),
                Keys.Up => O("KeyUp"),
                Keys.Down => O("KeyDown"),
                _ => KeyName(b.Key),
            });
        return string.Join(" + ", parts);
    }

    private (float right, float top) _helpAt;   // coin haut-droit de l'aide : sous le cadre des infos (RenderHudPanels)

    /// <summary>
    /// Aide en jeu (touche « Aide ») : les touches choisies, dans son propre cadre presque opaque, sous celui des infos,
    /// dessiné après tout le reste (les barres de vie des feux et des civils, les autres cadres ne passent pas dessus).
    /// </summary>
    private void RenderHelpPanel()
    {
        if (!_help || _session == null || _cineOn || _ended)
            return;
        List<string> lines = KeyHelpLines();
        lines.Add(O("HelpKeysFixed"));
        float pad = 14 * _scale, lh = _ui.LineHeight + 4 * _scale;
        float w = lines.Max(l => _ui.Measure(l)) + 2 * pad, h = lines.Count * lh + 20 * _scale;
        float x = MathF.Max(0, _helpAt.right - w), y = _helpAt.top;
        _ui.Begin();
        _ui.Rect(x, y, w, h, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.97f));
        _ui.Frame(x, y, w, h, new SN.Vector4(1f, 0.48f, 0.18f, 0.6f), MathF.Max(1, _scale));
        float ty = y + 10 * _scale;
        foreach (string l in lines)
        {
            _ui.Text(x + pad, ty, l, new SN.Vector4(0.78f, 0.77f, 0.74f, 1));
            ty += lh;
        }
        _ui.End();
    }

    /// <summary>
    /// Vue FPS, message du bas (« Vue FPS (F : 3e personne) ») : le « F » des textes remplacé par la touche de « Changer de
    /// vue » choisie (celle de la manette quand elle a la main : « Back long »).
    /// </summary>
    private string FpsViewNote(string text)
    {
        InputBinding kb = _binds.Get(GameCommand.FpsView, 0), pb = _binds.Get(GameCommand.FpsView, 2);
        string key = _padActive && PadOn && !pb.IsEmpty ? pb.Pad + (pb.Long ? " " + O("KeysLong") : "") : !kb.IsEmpty ? KeyText(kb) : "F";
        return text.Replace("(F", "(" + key);
    }

    /// <summary>
    /// Aide en jeu (touche « Aide ») : les commandes à un coup qui ont une touche au clavier, trois par ligne
    /// (« M : Voir la mini-carte · I : Voir les objectifs… »).
    /// </summary>
    private List<string> KeyHelpLines()
    {
        List<string> items = [];
        foreach (GameCommand c in KeyBindings.All)
            if (!KeyBindings.Held(c) && _binds.Get(c, 0) is { IsEmpty: false } b)
                items.Add(string.Format(O("KeysPair"), KeyText(b), CommandName(c)));
        List<string> lines = [];
        for (int i = 0; i < items.Count; i += 3)
            lines.Add(string.Join(" · ", items.Skip(i).Take(3)));
        return lines;
    }

    // ---- dessin ----

    private bool _kbTestDone;

    private void RenderKeysScreen()
    {
        // essais : FD3_TOUCHES_LIGNE (ligne choisie, la liste défile jusqu'à elle), FD3_TOUCHES_SAISIE (colonne : la
        // fenêtre « Presser la nouvelle touche » ouverte)
        if (!_kbTestDone)
        {
            _kbTestDone = true;
            if (int.TryParse(Environment.GetEnvironmentVariable("FD3_TOUCHES_LIGNE"), out int tr))
            {
                _kbRow = Math.Clamp(tr, 0, KeysRowCount - 1);
                _kbScroll = Math.Max(0, _kbRow - 3);
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("FD3_TOUCHES_SAISIE"), out int tc))
            {
                _kbCol = Math.Clamp(tc, 0, KeyBindings.Columns - 1);
                _kbCapture = true;
                _kbCapAt = _padClock + 1000;
            }
        }
        GraphicsDevice gd = GraphicsDevice;
        if (!_inGame)
            gd.Clear(new Color(0.05f, 0.05f, 0.06f));
        _ui.Begin();
        if (_inGame)
            _ui.Rect(0, 0, _fbW, _fbH, new SN.Vector4(0, 0, 0, 0.22f));
        else
            DrawMenuBack();
        SN.Vector4 accent = new(1f, 0.48f, 0.18f, 1);
        SN.Vector4 txt = new(0.93f, 0.92f, 0.9f, 1);
        SN.Vector4 muted = new(0.62f, 0.62f, 0.62f, 1);
        (float lx, float ly, float lw, float[] cols, int vis) = KeysLayout();
        float rh = KbRowH, ts = _scale * 2f;
        // titre
        string title = O("KeysTitle");
        float ty = 16 * _scale;
        _ui.Rect(0, ty, _fbW, _font.LineHeight * ts + 16 * _scale, new SN.Vector4(0, 0, 0, 0.55f));
        _ui.Text((_fbW - _font.Measure(title) * ts) / 2, ty + 8 * _scale, title, accent, ts);
        // fond du tableau, en-tête des colonnes
        float head = ly - rh;
        _ui.Rect(lx - 10 * _scale, head - 6 * _scale, lw + 20 * _scale, rh * (vis + 1) + 12 * _scale, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.82f));
        string[] heads = [O("KeysColCommand"), O("KeysColKeyboard"), O("KeysColMouse"), O("KeysColPad")];
        for (int c = 0; c < 4; c++)
        {
            float x0 = c == 0 ? lx + 8 * _scale : cols[c - 1], x1 = c == 0 ? cols[0] : cols[c];
            float hx = c == 0 ? x0 : x0 + (x1 - x0 - _ui.Measure(heads[c])) / 2;
            _ui.Text(hx, head + (rh - _ui.LineHeight) / 2, heads[c], accent);
        }
        _ui.Rect(lx, ly - 2 * _scale, lw, MathF.Max(1, _scale), new SN.Vector4(1f, 0.48f, 0.18f, 0.6f));
        for (int i = 0; i < vis && _kbScroll + i < KeysRowCount; i++)
        {
            int r = _kbScroll + i;
            float y = ly + i * rh;
            bool rowOn = r == _kbRow;
            if (r >= KeyBindings.All.Length)
            {
                // boutons du bas
                string label = r == KeyBindings.All.Length ? O("KeysDefaults") : L("&Back", "Retour");
                if (rowOn)
                    _ui.Rect(lx, y + 2 * _scale, lw, rh - 4 * _scale, new SN.Vector4(0.85f, 0.35f, 0.1f, 0.55f));
                _ui.Text(lx + (lw - _ui.Measure(label)) / 2, y + (rh - _ui.LineHeight) / 2, label, txt);
                continue;
            }
            GameCommand cmd = KeyBindings.All[r];
            if (i % 2 == 1)
                _ui.Rect(lx, y, lw, rh, new SN.Vector4(1, 1, 1, 0.03f));
            if (rowOn)
                _ui.Rect(lx, y, cols[0] - lx, rh, new SN.Vector4(0.85f, 0.35f, 0.1f, 0.25f));
            _ui.Text(lx + 8 * _scale, y + (rh - _ui.LineHeight) / 2, CommandName(cmd), rowOn ? new SN.Vector4(1, 1, 1, 1) : txt);
            for (int c = 0; c < KeyBindings.Columns; c++)
            {
                float x0 = cols[c], x1 = cols[c + 1];
                bool on = rowOn && c == _kbCol;
                if (on)
                    _ui.Rect(x0 + 2 * _scale, y + 2 * _scale, x1 - x0 - 4 * _scale, rh - 4 * _scale, _kbCapture ? new SN.Vector4(1f, 0.55f, 0.2f, 0.9f) : new SN.Vector4(0.85f, 0.35f, 0.1f, 0.55f));
                InputBinding b = _binds.Get(cmd, c);
                float iconH = rh * 0.78f;
                float bw = BindingWidth(b, iconH);
                DrawBinding(b, x0 + (x1 - x0 - bw) / 2, y + (rh - iconH) / 2, iconH, txt, muted);
            }
        }
        // barre de défilement
        if (vis < KeysRowCount)
        {
            float tx = lx + lw + 4 * _scale, th = rh * vis, tw = 6 * _scale;
            float bh = MathF.Max(20 * _scale, th * vis / KeysRowCount), by = ly + (th - bh) * _kbScroll / Math.Max(1, KeysRowCount - vis);
            _ui.Rect(tx, ly, tw, th, new SN.Vector4(0.12f, 0.12f, 0.15f, 0.95f));
            _ui.Rect(tx, by, tw, bh, new SN.Vector4(0.85f, 0.35f, 0.1f, 0.9f));
        }
        // aide, message
        float hy = ly + vis * rh + 14 * _scale;
        string help = _padActive ? O("KeysHelpPad") : O("KeysHelp");
        float hw = MathF.Max(_ui.Measure(help), _kbNote is { } nn ? _ui.Measure(nn.text) : 0) + 32 * _scale;
        _ui.Rect((_fbW - hw) / 2, hy, hw, _ui.LineHeight * 2.9f, new SN.Vector4(0, 0, 0, 0.7f));
        _ui.Text((_fbW - _ui.Measure(help)) / 2, hy + 6 * _scale, help, muted);
        if (_kbNote is { } note && note.until > _padClock)
            _ui.Text((_fbW - _ui.Measure(note.text)) / 2, hy + 6 * _scale + _ui.LineHeight * 1.3f, note.text, new SN.Vector4(1f, 0.7f, 0.35f, 1));
        if (_kbCapture)
            DrawCapture(accent, txt, muted);
        _ui.End();
    }

    /// <summary>« Presser la nouvelle touche » : au milieu de l'écran, avec ce qui est possible et le temps restant.</summary>
    private void DrawCapture(SN.Vector4 accent, SN.Vector4 txt, SN.Vector4 muted)
    {
        GameCommand cmd = KeyBindings.All[_kbRow];
        // souris : pas de double clic pour Choisir, Actions et les commandes tenues ; manette : pas d'appui long pour ces dernières
        bool single = KeyBindings.Held(cmd) || (_kbCol == 1 && cmd is GameCommand.Select or GameCommand.Action);
        string a = O("KeysPress"), b = O(_kbCol == 0 ? "KeysPressKey" : _kbCol == 1 ? single ? "KeysCancel" : "KeysPressMouse" : single ? "KeysCancelPad" : "KeysPressPad");
        string c = CommandName(cmd);
        float w = MathF.Max(_ui.Measure(a) * 1.4f, MathF.Max(_ui.Measure(b), _ui.Measure(c))) + 48 * _scale;
        float h = _ui.LineHeight * 5.2f;
        float x = (_fbW - w) / 2, y = (_fbH - h) / 2;
        _ui.Rect(0, 0, _fbW, _fbH, new SN.Vector4(0, 0, 0, 0.45f));
        _ui.Rect(x, y, w, h, new SN.Vector4(0.08f, 0.08f, 0.1f, 0.97f));
        _ui.Frame(x, y, w, h, accent, MathF.Max(1, 2 * _scale));
        _ui.Text(x + (w - _ui.Measure(c)) / 2, y + _ui.LineHeight * 0.5f, c, muted);
        _ui.Text(x + (w - _ui.Measure(a) * 1.4f) / 2, y + _ui.LineHeight * 1.6f, a, accent, _scale * 1.4f);
        _ui.Text(x + (w - _ui.Measure(b)) / 2, y + _ui.LineHeight * 3.3f, b, txt);
        // appui en cours de mesure (double clic, appui long, Ctrl / Maj / Alt seul) : barre qui se remplit en 1 seconde
        double since = _kbCol == 1 && _kbMouse != MouseButton.None ? _kbMouseAt : _kbCol == 2 && _kbPad != PadInput.None ? _kbPadAt
            : _kbCol == 0 && _kbMods is Mods.Ctrl or Mods.Shift or Mods.Alt ? _kbModsAt : -1;
        if (since >= 0)
        {
            float f = (float)Math.Clamp(_padClock - since, 0, 1);
            _ui.Rect(x + 24 * _scale, y + h - 12 * _scale, (w - 48 * _scale) * f, 4 * _scale, accent);
        }
    }

    // ---- une touche : texte et icônes ----

    private float BindingWidth(InputBinding b, float h) => DrawBinding(b, 0, 0, h, default, default, false);

    /// <summary>Dessine la touche (draw : sinon, mesure seulement) ; rend sa largeur.</summary>
    private float DrawBinding(InputBinding b, float x, float y, float h, SN.Vector4 txt, SN.Vector4 muted, bool draw = true)
    {
        float gap = 4 * _scale;
        float ty = y + (h - _ui.LineHeight) / 2;
        switch (b.Kind)
        {
            case Source.Key:
                {
                    float w = 0;
                    if (b.ModifierOnly)
                        return KeyCap(ModName(b.Modifiers), x, y, h, txt, draw);
                    foreach (Mods m in ModOrder)
                    {
                        if ((b.Modifiers & m) == 0)
                            continue;
                        w += KeyCap(ModName(m), x + w, y, h, txt, draw);
                        if (draw)
                            _ui.Text(x + w + gap, ty, "+", muted);
                        w += _ui.Measure("+") + 2 * gap;
                    }
                    if (b.Key is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
                        return w + ArrowCap(b.Key, x + w, y, h, txt, draw);
                    return w + KeyCap(KeyName(b.Key), x + w, y, h, txt, draw);
                }
            case Source.Mouse:
                {
                    float w = MouseIcon(b.Button, x, y, h, draw);
                    if (b.Double)
                        w += gap + MouseIcon(b.Button, x + w + gap, y, h, draw);
                    // boutons 4 et suivants : leur numéro à côté ; molette : une petite flèche
                    if (b.Button is MouseButton.X1 or MouseButton.X2)
                    {
                        string n = b.Button == MouseButton.X1 ? "4" : "5";
                        if (draw)
                            _ui.Text(x + w + gap, ty, n, txt);
                        w += gap + _ui.Measure(n);
                    }
                    else if (b.Button is MouseButton.WheelUp or MouseButton.WheelDown)
                    {
                        float s = h * 0.45f;
                        if (draw)
                            Arrow(x + w + gap + s / 2, y + h / 2, s, b.Button == MouseButton.WheelUp ? 0 : MathF.PI, txt);
                        w += gap + s;
                    }
                    return w;
                }
            case Source.Pad:
                {
                    float w = PadIcon(b.Pad, x, y, h, txt, draw);
                    if (b.Long)
                    {
                        string l = O("KeysLong");
                        if (draw)
                            _ui.Text(x + w + gap, ty, l, txt);
                        w += gap + _ui.Measure(l);
                    }
                    return w;
                }
            default:
                {
                    string none = O("KeysNone");
                    if (draw)
                        _ui.Text(x, ty, none, muted);
                    return _ui.Measure(none);
                }
        }
    }

    /// <summary>Touche du clavier : son nom dans un petit cadre.</summary>
    private float KeyCap(string name, float x, float y, float h, SN.Vector4 txt, bool draw)
    {
        float w = MathF.Max(h, _ui.Measure(name) + 12 * _scale);
        if (draw)
        {
            _ui.Rect(x, y, w, h, new SN.Vector4(0.2f, 0.2f, 0.24f, 0.95f));
            _ui.Frame(x, y, w, h, new SN.Vector4(0.6f, 0.6f, 0.65f, 1), MathF.Max(1, _scale));
            _ui.Text(x + (w - _ui.Measure(name)) / 2, y + (h - _ui.LineHeight) / 2, name, txt);
        }
        return w;
    }

    /// <summary>Flèche du clavier : un cadre de touche avec la flèche dedans.</summary>
    private float ArrowCap(Keys key, float x, float y, float h, SN.Vector4 txt, bool draw)
    {
        if (draw)
        {
            _ui.Rect(x, y, h, h, new SN.Vector4(0.2f, 0.2f, 0.24f, 0.95f));
            _ui.Frame(x, y, h, h, new SN.Vector4(0.6f, 0.6f, 0.65f, 1), MathF.Max(1, _scale));
            Arrow(x + h / 2, y + h / 2, h * 0.55f, ArrowAngle(key == Keys.Up ? 0 : key == Keys.Right ? 1 : key == Keys.Down ? 2 : 3), txt);
        }
        return h;
    }

    /// <summary>Angle d'une flèche : 0 haut, 1 droite, 2 bas, 3 gauche.</summary>
    private static float ArrowAngle(int dir) => dir * MathF.PI / 2;

    /// <summary>Flèche pleine (triangle) centrée en (cx, cy), de taille s, tournée de rot (0 : vers le haut).</summary>
    private void Arrow(float cx, float cy, float s, float rot, SN.Vector4 c) =>
        _ui.ImageRotated(BindingIcons.Triangle, cx, cy, s, s, new Rectangle(0, 0, 32, 32), c, rot);

    /// <summary>Souris : le corps clair, le bouton donné en noir (rien de noir pour les boutons 4 et 5).</summary>
    private float MouseIcon(MouseButton b, float x, float y, float h, bool draw)
    {
        float w = h * BindingIcons.MouseW / BindingIcons.MouseH;
        if (!draw)
            return w;
        SN.Vector4 body = new(0.88f, 0.88f, 0.9f, 1), black = new(0.02f, 0.02f, 0.02f, 1);
        _ui.Image(BindingIcons.MouseBody, x, y, w, h, body);
        if (b == MouseButton.Left)
            _ui.Image(BindingIcons.MouseLeft, x, y, w, h, black);
        if (b == MouseButton.Right)
            _ui.Image(BindingIcons.MouseRight, x, y, w, h, black);
        bool wheel = b is MouseButton.Middle or MouseButton.WheelUp or MouseButton.WheelDown;
        _ui.Image(BindingIcons.MouseWheel, x, y, w, h, wheel ? black : new SN.Vector4(0.55f, 0.55f, 0.58f, 1));
        _ui.Image(BindingIcons.MouseOutline, x, y, w, h, new SN.Vector4(0.25f, 0.25f, 0.28f, 1));
        return w;
    }

    /// <summary>
    /// Manette : A, B, X, Y dans un rond (couleurs Xbox) ; stick : un rond avec L ou R, et une petite flèche vers la
    /// direction ; clic du stick : L3, R3 ; gâchettes : LT, LB, RB, RT dans un carré ; Back et Start : un cadre en flèche
    /// (à gauche, à droite) ; croix : une flèche.
    /// </summary>
    private float PadIcon(PadInput p, float x, float y, float h, SN.Vector4 txt, bool draw)
    {
        SN.Vector4 dark = new(0.22f, 0.22f, 0.26f, 1), white = new(1, 1, 1, 1);
        float small = _scale * 0.8f;
        void Centered(string s, float cx, float scale, SN.Vector4 col)
        {
            float tw = _font.Measure(s) * scale;
            _ui.Text(cx - tw / 2, y + (h - _font.LineHeight * scale) / 2, s, col, scale);
        }
        switch (p)
        {
            case PadInput.A:
            case PadInput.B:
            case PadInput.X:
            case PadInput.Y:
                {
                    if (draw)
                    {
                        SN.Vector4 col = p switch
                        {
                            PadInput.A => new SN.Vector4(0.25f, 0.68f, 0.25f, 1),
                            PadInput.B => new SN.Vector4(0.82f, 0.22f, 0.2f, 1),
                            PadInput.X => new SN.Vector4(0.2f, 0.42f, 0.85f, 1),
                            _ => new SN.Vector4(0.9f, 0.72f, 0.1f, 1),
                        };
                        _ui.Disc(x + h / 2, y + h / 2, h / 2, col);
                        Centered(p.ToString(), x + h / 2, _scale, white);
                    }
                    return h;
                }
            case PadInput.L3:
            case PadInput.R3:
                {
                    if (draw)
                    {
                        _ui.Disc(x + h / 2, y + h / 2, h / 2, new SN.Vector4(0.55f, 0.55f, 0.6f, 1));
                        _ui.Disc(x + h / 2, y + h / 2, h * 0.4f, dark);
                        Centered(p.ToString(), x + h / 2, small, white);
                    }
                    return h;
                }
            case >= PadInput.LSUp and <= PadInput.RSRight:
                {
                    bool left = p <= PadInput.LSRight;
                    int dir = p switch
                    {
                        PadInput.LSUp or PadInput.RSUp => 0,
                        PadInput.LSRight or PadInput.RSRight => 1,
                        PadInput.LSDown or PadInput.RSDown => 2,
                        _ => 3,
                    };
                    float a = h * 0.42f;   // petite flèche à droite du rond, tournée vers la direction
                    if (draw)
                    {
                        float cx = x + h / 2, cy = y + h / 2;
                        _ui.Disc(cx, cy, h / 2, new SN.Vector4(0.55f, 0.55f, 0.6f, 1));
                        _ui.Disc(cx, cy, h * 0.4f, dark);
                        Centered(left ? "L" : "R", cx, _scale, white);
                        Arrow(x + h + 2 * _scale + a / 2, cy, a, ArrowAngle(dir), txt);
                    }
                    return h + 2 * _scale + a;
                }
            case PadInput.LB:
            case PadInput.RB:
            case PadInput.LT:
            case PadInput.RT:
                {
                    float w = h * 1.25f;
                    if (draw)
                    {
                        _ui.Rect(x, y, w, h, dark);
                        _ui.Frame(x, y, w, h, new SN.Vector4(0.6f, 0.6f, 0.65f, 1), MathF.Max(1, _scale));
                        Centered(p.ToString(), x + w / 2, small, white);
                    }
                    return w;
                }
            case PadInput.Back:
            case PadInput.Start:
                {
                    // un carré avec « Back » ou « Start » écrit dedans
                    string name = p.ToString();
                    float w = MathF.Max(h * 1.25f, _font.Measure(name) * small + 10 * _scale);
                    if (draw)
                    {
                        _ui.Rect(x, y, w, h, dark);
                        _ui.Frame(x, y, w, h, new SN.Vector4(0.6f, 0.6f, 0.65f, 1), MathF.Max(1, _scale));
                        Centered(name, x + w / 2, small, white);
                    }
                    return w;
                }
            default:
                {
                    // croix : une flèche
                    int dir = p switch { PadInput.DUp => 0, PadInput.DRight => 1, PadInput.DDown => 2, _ => 3 };
                    if (draw)
                        Arrow(x + h / 2, y + h / 2, h * 0.8f, ArrowAngle(dir), txt);
                    return h;
                }
        }
    }
}
