using OpenFD.Formats;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

// menu de démarrage (choix de la mission et de la difficulté), objectifs de la mission, écran de victoire ou de défaite
public sealed partial class OpenFDGame
{
    public bool StartMenu;
    private bool _menu, _ended;
    private sealed record MissionEntry(string Dir, string Title, bool Playable);
    /// <summary>Missions du menu affiché : « Autres missions », ou celles de Fire Department 1 (_fd1Menu).</summary>
    private List<MissionEntry> _missions = new();
    /// <summary>Toutes les missions hors campagne (FD1_ comprises), dans l'ordre du menu.</summary>
    private List<MissionEntry> _allMissions = new();
    /// <summary>Le menu montre les missions de Fire Department 1 (dossiers « FD1_… », converties) : choisies par leur logo.</summary>
    private bool _fd1Menu;
    private static bool IsFd1Mission(string dir) => dir.StartsWith("FD1_", StringComparison.OrdinalIgnoreCase);
    private int _menuIndex, _menuDiff;
    private Texture2D? _menuBack;
    private Texture2D? _iconExit;
    private bool _endSoundPlayed;
    private static readonly string[] Diffs = { "EASY", "NORMAL", "HARD" };
    /// <summary>Facile, Normal, Difficile : dans la langue choisie (languages\&lt;langue&gt;.ini).</summary>
    private string[] DiffNames => new[] { O("DiffEasy"), O("DiffNormal"), O("DiffHard") };

    // ---------------------------------------------------------------- menu
    private void OpenMenu()
    {
        ReplayStop();   // retour au menu principal : le replay est fini
        _menu = true;
        _ended = false;
        _screen = 0;
        _audio?.StopAll();
        EnsureMissionList();
        _menuIndex = Math.Max(0, _missions.FindIndex(m => m.Dir.Equals(_mission, StringComparison.OrdinalIgnoreCase)));
        _menuDiff = Math.Max(0, Array.IndexOf(Diffs, _difficulty));
        if (_menuBack == null)
        {
            // fond : une des images du jeu (Data\back1.bmp … back8.bmp)
            string path = CasePath.Combine(_files.DataDir, $"back{1 + Random.Shared.Next(8)}.bmp");
            if (File.Exists(path) && DecodeBmp(File.ReadAllBytes(path)) is { } img)
                _menuBack = Tex.FromColors(GraphicsDevice, img.w, img.h, img.px, false);
        }
        Window.Title = "Open Fire Department";
    }

    /// <summary>Liste des missions (titres dans la langue choisie) ; refaite après un changement de langue.</summary>
    private void EnsureMissionList()
    {
        _loc ??= Localization.Load(_files.DataDir);
        EnsureCampaign();
        if (_allMissions.Count == 0)
        {
            _missions = new List<MissionEntry>();
            foreach (string lv in _files.List("Design\\Mission\\").Where(p => p.EndsWith(".level", StringComparison.OrdinalIgnoreCase)))
            {
                string[] parts = lv.Split('\\');
                if (parts.Length < 4)
                    continue;
                string dir = parts[2];
                if (_missions.Any(m => m.Dir.Equals(dir, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (InCampaign(dir))
                    continue;   // missions de la campagne : écran « Campagne »
                bool gfx = _files.List("Gfx\\Mission\\" + dir + "\\").Any();
                string title = dir;
                try
                {
                    string? mis = _files.List("Design\\Mission\\" + dir + "\\").FirstOrDefault(p => p.EndsWith(".mis", StringComparison.OrdinalIgnoreCase));
                    if (mis != null)
                    {
                        ClassFile c = ClassFile.Load(_files, mis);
                        gfx |= c.GetBool("OPENFD", "Terrain");   // mission de l'éditeur sans décor : sol tiré de la grille
                        string? key = c.Get("BRIEFING", "StoryTitleKey")?.Trim('"', ' ');
                        string? t = !string.IsNullOrEmpty(key) ? _loc.Get(key) : null;
                        // « JOURNAL DE MICHAEL » puis le lieu : on garde le lieu
                        string? place = t?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).LastOrDefault(x => x.Length > 0);
                        if (!string.IsNullOrEmpty(place) && !place.Equals(key!.TrimStart('&'), StringComparison.OrdinalIgnoreCase))
                            title = $"{place.TrimEnd('.')}  ({dir})";
                    }
                }
                catch { }
                _missions.Add(new MissionEntry(dir, title, gfx));
            }
            _allMissions = _missions.OrderBy(m => m.Playable ? 0 : 1).ThenBy(m => m.Dir).ToList();
        }
        // « Autres missions » sans celles de Fire Department 1 (elles ont leur logo dans le choix du jeu de « Campagne »)
        _missions = _allMissions.Where(m => IsFd1Mission(m.Dir) == _fd1Menu).ToList();
        _menuIndex = Math.Clamp(_menuIndex, 0, Math.Max(0, _missions.Count - 1));
    }

    private static (int w, int h, Color[] px)? DecodeBmp(byte[] d)
    {
        if (d.Length < 54 || d[0] != 'B' || d[1] != 'M')
            return null;
        int off = BitConverter.ToInt32(d, 10), w = BitConverter.ToInt32(d, 18), h = BitConverter.ToInt32(d, 22), bpp = BitConverter.ToInt16(d, 28);
        if (bpp != 24 && bpp != 32)
            return null;
        bool bottomUp = h > 0;
        h = Math.Abs(h);
        int stride = (w * bpp / 8 + 3) & ~3;
        Color[] px = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = off + (bottomUp ? h - 1 - y : y) * stride;
            for (int x = 0; x < w; x++)
            {
                int o = row + x * bpp / 8;
                if (o + 2 >= d.Length)
                    break;
                px[y * w + x] = new Color(d[o + 2], d[o + 1], d[o], (byte)255);
            }
        }
        return (w, h, px);
    }

    // rectangles des lignes du menu (pixels de l'image)
    private (float x, float y, float w, float lh) MenuLayout()
    {
        float lh = _ui.LineHeight * 1.5f + 6 * _scale, w = MathF.Min(_fbW * 0.6f, 900 * _scale);
        return ((_fbW - w) / 2, _fbH * 0.2f, w, lh);
    }

    private void MenuInput(KeyboardState k, MouseState m)
    {
        if (MenuBack(k, m))
        {
            _screen = 0;
            return;
        }
        if (Pressed(k, Keys.Down))
            _menuIndex = Math.Min(_missions.Count - 1, _menuIndex + 1);
        if (Pressed(k, Keys.Up))
            _menuIndex = Math.Max(0, _menuIndex - 1);
        if (Pressed(k, Keys.Left))
            _menuDiff = Math.Max(0, _menuDiff - 1);
        if (Pressed(k, Keys.Right))
            _menuDiff = Math.Min(2, _menuDiff + 1);
        NightChoiceInput(k, m);   // « Normal / Nuit », en bas à gauche
        bool go = Pressed(k, Keys.Enter);
        (float lx, float ly, float lw, float lh) = MenuLayout();
        (float mx, float my) = Fb(m.X, m.Y);
        // difficulté : trois boutons sous le titre
        float bw = 180 * _scale, by = ly - lh * 1.4f;
        for (int i = 0; i < 3; i++)
        {
            float bx = _fbW / 2f + (i - 1.5f) * (bw + 12 * _scale) + 6 * _scale;
            if (m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released && mx >= bx && mx <= bx + bw && my >= by && my <= by + lh)
                _menuDiff = i;
        }
        for (int i = 0; i < _missions.Count; i++)
        {
            float y = ly + i * lh;
            if (mx < lx || mx > lx + lw || my < y || my > y + lh)
                continue;
            bool clickL = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
            // la souris qui bouge (ou clique) choisit la ligne : immobile, elle laisse le clavier et la manette choisir
            if (m.X != _mPrev.X || m.Y != _mPrev.Y || clickL)
                _menuIndex = i;
            if (clickL)
                go = true;
        }
        if (go && _missions.Count > 0)
        {
            MissionEntry e = _missions[_menuIndex];
            if (!e.Playable)
            {
                _menuNote = $"{e.Dir} : graphismes absents (Data\\Gfx\\Mission\\{e.Dir}.pak)";
                return;
            }
            _menuNote = null;
            StartBriefing(e.Dir, Diffs[_menuDiff], null);
        }
    }
    private string? _menuNote;

    private void RenderMenu()
    {
        GraphicsDevice gd = GraphicsDevice;
        gd.Clear(new Color(0.05f, 0.05f, 0.06f));
        _ui.Begin();
        DrawMenuBack();
        (float lx, float ly, float lw, float lh) = MenuLayout();
        SN.Vector4 accent = new SN.Vector4(1f, 0.48f, 0.18f, 1);
        SN.Vector4 txt = new SN.Vector4(0.93f, 0.92f, 0.9f, 1);
        SN.Vector4 muted = new SN.Vector4(0.6f, 0.6f, 0.6f, 1);
        string title = _fd1Menu ? "Fire Department" : O("OtherMissions");
        float ts = _scale * 1.6f;
        _ui.Rect(0, ly - lh * 3.5f, _fbW, _font.LineHeight * ts + 16 * _scale, new SN.Vector4(0, 0, 0, 0.55f));
        _ui.Text((_fbW - _font.Measure(title) * ts) / 2, ly - lh * 3.5f + 8 * _scale, title, accent, ts);
        // difficulté
        float bw = 180 * _scale, by = ly - lh * 1.4f;
        for (int i = 0; i < 3; i++)
        {
            float bx = _fbW / 2f + (i - 1.5f) * (bw + 12 * _scale) + 6 * _scale;
            _ui.Rect(bx, by, bw, lh, i == _menuDiff ? new SN.Vector4(0.85f, 0.35f, 0.1f, 0.95f) : new SN.Vector4(0.1f, 0.1f, 0.12f, 0.85f));
            _ui.Text(bx + (bw - _ui.Measure(DiffNames[i])) / 2, by + (lh - _ui.LineHeight) / 2, DiffNames[i], txt);
        }
        _ui.Rect(lx - 12 * _scale, ly - 8 * _scale, lw + 24 * _scale, _missions.Count * lh + 16 * _scale, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.85f));
        for (int i = 0; i < _missions.Count; i++)
        {
            MissionEntry e = _missions[i];
            float y = ly + i * lh;
            if (i == _menuIndex)
                _ui.Rect(lx, y, lw, lh - 4 * _scale, new SN.Vector4(0.85f, 0.35f, 0.1f, 0.55f));
            _ui.Text(lx + 14 * _scale, y + (lh - _ui.LineHeight) / 2 - 2 * _scale, e.Title, e.Playable ? txt : muted);
            if (!e.Playable)
            {
                const string na = "non installée";
                _ui.Text(lx + lw - _ui.Measure(na) - 14 * _scale, y + (lh - _ui.LineHeight) / 2 - 2 * _scale, na, muted);
            }
        }
        string help = _menuNote ?? O("HelpMissions");
        _ui.Text((_fbW - _ui.Measure(help)) / 2, ly + _missions.Count * lh + 24 * _scale, help, _menuNote != null ? accent : muted);
        DrawNightChoice();
        _ui.End();
    }

    // ---------------------------------------------------------------- objectifs, fin de mission
    /// <summary>À chaque image : nouveaux objectifs, objectifs atteints ou manqués, victoire ou défaite.</summary>
    // [INTERFACE_SCRIPT] OnCameraMove / OnCameraRotate / OnCameraZoom du fichier .mis : le didacticiel attend que le joueur
    // déplace, tourne et approche la caméra
    private (SN.Vector3 t, float yaw, float pitch, float dist)? _camPrev;
    private float _camCbWait;
    /// <summary>
    /// Caméra déplacée par le script (saut vers un repère, glissement, retour après une cinématique) : pendant ce temps, et
    /// un court instant après, ses changements ne comptent pas comme des gestes du joueur (le didacticiel validait seul ses
    /// objectifs « déplacer, tourner, approcher la caméra » au saut de caméra qui les accompagne).
    /// </summary>
    private float _camScriptQuiet;
    private void CameraCallbacks(float dt)
    {
        if (_session?.Scripts is not { } sc || _cineOn || _paused || _cineMoving || _camScriptQuiet > 0)
        {
            _camScriptQuiet = MathF.Max(0, _camScriptQuiet - dt);
            _camPrev = null;
            return;
        }
        (SN.Vector3 _target, float _yaw, float _pitch, float _dist) cur = (_target, _yaw, _pitch, _dist);
        if (_camPrev is { } p && (_camCbWait -= dt) <= 0)
        {
            ClassFile cfg = _session.MissionConfig;
            string? Cb(string k) => cfg.Get("INTERFACE_SCRIPT", k)?.Trim('"', ' ') is { Length: > 0 } v ? v : null;
            bool fired = false;
            if (SN.Vector2.Distance(new(p.t.X, p.t.Y), new(cur._target.X, cur._target.Y)) > 30 && Cb("OnCameraMove") is { } mv)
            {
                DoScript(sc, mv);
                fired = true;
            }
            if ((MathF.Abs(p.yaw - cur._yaw) > 0.02f || MathF.Abs(p.pitch - cur._pitch) > 0.02f) && Cb("OnCameraRotate") is { } rt)
            {
                DoScript(sc, rt);
                fired = true;
            }
            if (MathF.Abs(p.dist - cur._dist) > 20 && Cb("OnCameraZoom") is { } zm)
            {
                DoScript(sc, zm);
                fired = true;
            }
            if (fired)
                _camCbWait = 0.3f;
        }
        _camPrev = cur;
    }

    private void UpdateMission()
    {
        if (Host is not { } h)
            return;
        _loc ??= Localization.Load(_files.DataDir);
        foreach ((string? key, bool ok) in h.ObjectiveEvents)
        {
            MissionHost.Objective? o = h.Objectives.LastOrDefault(x => x.Text == key);
            if (o == null)
                continue;
            if (o.Status == 1)
            {
                _showObjectives = true;
                Log("Nouvel objectif : " + _loc.Get(key));
                _audio?.Play("VOCAL_NEW_OBJECTIVE");
            }
            else if (o.Status == 2)
            {
                Log("Objectif atteint : " + _loc.Get(key));
                _audio?.Play("VOCAL_OBJECTIVE_COMPLETED");
            }
            else
            {
                Log("Objectif manqué : " + _loc.Get(key));
                _audio?.Play("VOCAL_OBJECTIVE_FAILED");
            }
        }
        h.ObjectiveEvents.Clear();
        if (h.Outcome != null && !_ended && _replay == null)   // replay : sa fin est celle de la partie revue (pas d'écran de fin)
        {
            SaveReplay(h.Outcome == true);
            _ended = true;
            _paused = true;
            _sel.Clear();
            _endShownAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _medalsShown = 0;
            _endScroll = 0;
            if (!_endSoundPlayed)
            {
                _audio?.Play(h.Outcome == true ? "VOCAL_MISSION_SUCCESS" : "VOCAL_MISSION_FAILURE");
                _endSoundPlayed = true;
            }
        }
    }

    private void EndInput(KeyboardState k, MouseState m)
    {
        // compte rendu plus long que son cadre : la molette (ou les flèches, Page préc./suiv.) le fait défiler
        int wheel = m.ScrollWheelValue - _mPrev.ScrollWheelValue;
        float step = _ui.LineHeight * 3;
        if (wheel != 0)
            _endScroll -= wheel / 120f * step;
        if (Pressed(k, Keys.Down))
            _endScroll += step / 3;
        if (Pressed(k, Keys.Up))
            _endScroll -= step / 3;
        if (Pressed(k, Keys.PageDown))
            _endScroll += step * 3;
        if (Pressed(k, Keys.PageUp))
            _endScroll -= step * 3;
        _endScroll = MathF.Max(0, _endScroll);   // (le bas est borné au dessin, qui connaît la hauteur du texte)
        if (_netGame)
        {
            // en réseau : Échap ramène au salon (le serveur y ramène tout le monde)
            if (Pressed(k, Keys.Escape))
                LeaveNetGame();
            return;
        }
        if (Pressed(k, Keys.Enter))
            LoadMission(_mission, _difficulty);
        else if (Pressed(k, Keys.Escape))
            OpenMenu();
    }

    // panneau des objectifs (en haut à gauche) : une case devant chaque objectif (currentaction.png), remplacée par une
    // croix verte quand il est atteint (WID_CHECK_SUCCESS.png) ou rouge quand il est manqué (WID_CHECK_FAIL.png)
    private void RenderObjectives()
    {
        if (Host is not { } h || h.Objectives.Count == 0 || _loc == null || !_showObjectives)
            return;
        float m = 12 * _scale, pad = 12 * _scale, lh = _ui.LineHeight + 4 * _scale, maxW = MathF.Min(520 * _scale, _fbW * 0.36f);
        float box = _ui.LineHeight * 1.05f;
        // objectif chiffré en cours (chrono de Fireworks, vie du générateur de Mriya, victimes à sauver…) : une barre
        // rouge dans un cadre bleu à la place de la case, au lieu du nombre entre parenthèses
        bool anyBar = h.Objectives.Any(o => o.Progress && o.Status == 1);
        float barW = box * 2.4f, gap = (anyBar ? barW : box) + 8 * _scale;
        List<(string s, SN.Vector4 c, int status, bool first, float? frac)> rows = new List<(string s, SN.Vector4 c, int status, bool first, float? frac)>();
        List<MissionHost.Objective> owners = new List<MissionHost.Objective>();   // objectif de chaque ligne (clic : la caméra y va)
        foreach (MissionHost.Objective o in h.Objectives)
        {
            SN.Vector4 col = o.Status == 2 ? new SN.Vector4(0.45f, 0.95f, 0.45f, 1) : o.Status == 3 ? new SN.Vector4(1f, 0.4f, 0.35f, 1) : new SN.Vector4(0.98f, 0.92f, 0.45f, 1);
            float? frac = o.Progress && o.Status == 1 ? Math.Clamp((o.Value - o.Min) / MathF.Max(1e-3f, o.Max - o.Min), 0, 1) : null;
            List<string> lines = Wrap(_loc.Get(o.Text), maxW - 2 * pad - gap, _scale);
            for (int k = 0; k < lines.Count; k++)
            {
                rows.Add((lines[k], col, o.Status, k == 0, frac));
                owners.Add(o);
            }
        }
        float w = MathF.Min(maxW, rows.Max(r => _ui.Measure(r.s)) + 2 * pad + gap), hgt = rows.Count * lh + 16 * _scale + lh;
        float x = m;
        _ui.Rect(x, m, w, hgt, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.88f));
        _ui.Text(x + pad, m + 6 * _scale, L("&Objectives", "Objectifs"), new SN.Vector4(1f, 0.48f, 0.18f, 1));
        float y = m + 6 * _scale + lh;
        _objectiveRows.Clear();
        for (int ri = 0; ri < rows.Count; ri++)
        {
            (string? s, SN.Vector4 c, int st, bool first, float? frac) = rows[ri];
            _objectiveRows.Add((x, y, w, lh, owners[ri]));
            if (first && frac is { } f)
            {
                float bh = box * 0.72f, by = y + (_ui.LineHeight - bh) / 2, t = MathF.Max(1, 1.5f * _scale);
                _ui.Rect(x + pad, by, barW, bh, new SN.Vector4(0.05f, 0.05f, 0.08f, 1));                               // fond
                _ui.Rect(x + pad + t, by + t, (barW - 2 * t) * f, bh - 2 * t, new SN.Vector4(0.72f, 0.1f, 0.08f, 1));   // rouge
                _ui.Frame(x + pad, by, barW, bh, new SN.Vector4(0.3f, 0.5f, 1f, 1), t);                                 // cadre bleu
            }
            else if (first)
            {
                Texture2D? icon = st == 1 ? OverlayTexture("currentaction.png") : OverlayTexture(st == 2 ? "WID_CHECK_SUCCESS.png" : "WID_CHECK_FAIL.png", cropFrame: true);
                float by = y + (_ui.LineHeight - box) / 2;
                if (icon != null)
                    _ui.Image(icon, x + pad, by, box, box, SN.Vector4.One);
                else
                    _ui.Frame(x + pad, by, box, box, c, MathF.Max(1, 2 * _scale));   // texture absente : simple case
            }
            _ui.Text(x + pad + gap, y, s, c);
            y += lh;
        }
    }

    // lignes du panneau des objectifs, à l'écran (dernière image dessinée)
    private readonly List<(float x, float y, float w, float h, MissionHost.Objective o)> _objectiveRows = new();

    /// <summary>
    /// Clic sur un objectif : la caméra va sur son repère (LEV_SetObjectivePos, celui de la mini-carte). Sans repère, rien.
    /// true si le clic est sur le panneau des objectifs.
    /// </summary>
    private bool ObjectivePress(double winX, double winY)
    {
        if (!_showObjectives || _cineOn || _map || Host is not { } host || host.Objectives.Count == 0)
            return false;
        (float mx, float my) = Fb(winX, winY);
        foreach ((float x, float y, float w, float h, MissionHost.Objective o) in _objectiveRows)
        {
            if (mx < x || mx > x + w || my < y || my > y + h)
                continue;
            if (o.Positions.Count > 0)
                MiniLook(new SN.Vector2(o.Positions[0].x, o.Positions[0].y));
            return true;
        }
        return false;
    }

    // ---- écran de fin de mission : fond noir, image du jeu (BACKGROUND_VICTORY_800 / BACKGROUND_DEFEAT_800) et ses cadres ----
    // cadres de ces images (800 × 600) : en haut le titre, dessous le compte rendu
    private static readonly (float x, float y, float w, float h) EndTitleBox = (140, 91, 518, 97);
    private static readonly (float x, float y, float w, float h) EndTextBox = (140, 196, 518, 314);
    private const float EndBigBoxBottom = 521;
    private const int MedalW = 13, MedalH = 24;   // WID_MEDAL.png : 4 médailles côte à côte ; la 1re gagnée, la 2e (sombre) pas gagnée
    private const double MedalDelay = 0.5;        // victoire : une médaille gagnée de plus chaque demi-seconde, avec le son UI_MEDAL
    private long _endShownAt;                     // moment où l'écran de fin s'est ouvert (horloge réelle : le jeu est en pause)
    private int _medalsShown;                     // médailles gagnées déjà montrées (et leur son joué)
    private float _endScroll;                     // défilement du compte rendu (pixels), quand il dépasse son cadre

    private void RenderEndScreen()
    {
        if (!_ended || Host is not { } h || _loc == null)
            return;
        bool win = h.Outcome == true;
        // l'écran du jeu est fermé : fond noir, image au centre (proportions gardées)
        _ui.Rect(0, 0, _fbW, _fbH, new SN.Vector4(0, 0, 0, 1));
        float s = MathF.Min(_fbW / 800f, _fbH / 600f), ox = (_fbW - 800 * s) / 2, oy = (_fbH - 600 * s) / 2;
        if (OverlayTexture(win ? "BACKGROUND_VICTORY_800.png" : "BACKGROUND_DEFEAT_800.png") is { } back)
            _ui.Image(back, ox, oy, 800 * s, 600 * s, SN.Vector4.One);
        // titre : VICTOIRE / DEFAITE, grand (plus de la moitié de la hauteur du cadre), centré dans le petit cadre
        string title = L(win ? "&ScoringVictory" : "&ScoringDefeat", win ? "Victoire" : "Défaite").ToUpperInvariant();
        float bw = EndTitleBox.w * s, bh = EndTitleBox.h * s;
        float ts = MathF.Min(bh * 0.6f / _font.LineHeight, bw * 0.9f / MathF.Max(1, _font.Measure(title)));
        float tx = ox + EndTitleBox.x * s + (bw - _font.Measure(title) * ts) / 2;
        float ty = oy + EndTitleBox.y * s + (bh - _font.LineHeight * ts) / 2;
        _ui.Text(tx, ty, title, win ? new SN.Vector4(1f, 0.88f, 0.3f, 1) : new SN.Vector4(1f, 0.4f, 0.35f, 1), ts);
        // compte rendu, en taille normale, aligné à gauche dans le grand cadre ; scores avec 5 médailles chacun. Rien ne
        // déborde du cadre : plus long que lui, il défile (molette, flèches) et une barre le montre à droite
        float pad = 14 * s, lh = _ui.LineHeight + 6 * _scale;
        float boxX = ox + EndTextBox.x * s, boxY = oy + EndTextBox.y * s, boxW = EndTextBox.w * s, boxH = EndTextBox.h * s;
        float x = boxX + pad, w = boxW - 2 * pad, viewTop = boxY + pad, viewH = boxH - 2 * pad;
        float mh = _ui.LineHeight * 1.7f, mw = mh * MedalW / MedalH, gap = 4 * _scale;
        float row = MathF.Max(lh, mh + 4 * _scale);
        float barW = 4 * _scale, barGap = 8 * _scale;
        List<string> debrief = !string.IsNullOrEmpty(h.DebriefText) ? Wrap(_loc.Get(h.DebriefText!), w, _scale) : new List<string>();
        float content = debrief.Count * lh + (h.Scoring.Count > 0 ? lh / 2 + h.Scoring.Count * row : 0);
        if (content > viewH)
        {
            // place pour la barre : le texte et les médailles se resserrent un peu à gauche
            w -= barW + barGap;
            debrief = !string.IsNullOrEmpty(h.DebriefText) ? Wrap(_loc.Get(h.DebriefText!), w, _scale) : new List<string>();
            content = debrief.Count * lh + (h.Scoring.Count > 0 ? lh / 2 + h.Scoring.Count * row : 0);
        }
        float maxScroll = MathF.Max(0, content - viewH);
        _endScroll = Math.Clamp(_endScroll, 0, maxScroll);
        _ui.End();
        _ui.BeginClipped(new Rectangle((int)boxX, (int)viewTop, (int)MathF.Ceiling(boxW), (int)MathF.Ceiling(viewH)));
        float y = viewTop - _endScroll;
        foreach (string l in debrief)
        {
            _ui.Text(x, y, l, new SN.Vector4(0.95f, 0.95f, 0.92f, 1));
            y += lh;
        }
        if (h.Scoring.Count > 0)
            y += lh / 2;
        Texture2D? medal = OverlayTexture("WID_MEDAL.png");
        // victoire : les médailles gagnées s'allument une par une, une seconde d'écart, chacune avec son son
        int reveal = int.MaxValue;
        if (win)
        {
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _endShownAt) / (double)System.Diagnostics.Stopwatch.Frequency;
            int total = h.Scoring.Sum(sc => Math.Clamp(sc.medals, 0, 5));
            reveal = Math.Min(total, (int)(elapsed / MedalDelay));
            while (_medalsShown < reveal)
            {
                _audio?.Play("UI_MEDAL");
                _medalsShown++;
            }
        }
        int lit = 0;
        foreach ((string? label, double value, int medals) in h.Scoring)
        {
            _ui.Text(x, y + (row - _ui.LineHeight) / 2, $"{_loc.Get(label)} : {value:0}", new SN.Vector4(0.98f, 0.85f, 0.4f, 1));
            int won = Math.Clamp(medals, 0, 5);
            if (medal != null)
                for (int m = 0; m < 5; m++)
                {
                    float mx = x + w - (5 - m) * (mw + gap);
                    bool on = m < won && lit < reveal;
                    if (m < won)
                        lit++;
                    Rectangle src = new Rectangle((on ? 0 : 1) * MedalW, 0, MedalW, MedalH);
                    _ui.Image(medal, mx, y + (row - mh) / 2, mw, mh, src, SN.Vector4.One);
                }
            y += row;
        }
        _ui.End();
        _ui.Begin();
        if (maxScroll > 0)
        {
            // barre de défilement, au bord droit du cadre : le rail, et la partie visible
            float bx = boxX + boxW - pad - barW;
            _ui.Rect(bx, viewTop, barW, viewH, new SN.Vector4(0, 0, 0, 0.35f));
            float thumb = MathF.Max(20 * _scale, viewH * viewH / content);
            _ui.Rect(bx, viewTop + (viewH - thumb) * _endScroll / maxScroll, barW, thumb, new SN.Vector4(0.98f, 0.85f, 0.4f, 0.9f));
        }
        // en bas, sous le grand cadre, centré
        string help = O("HelpEnd");
        _ui.Text((_fbW - _ui.Measure(help)) / 2, oy + EndBigBoxBottom * s + 14 * s, help, new SN.Vector4(0.75f, 0.75f, 0.75f, 1));
    }

    // ---------------------------------------------------------------- icône « faire descendre » au-dessus du véhicule choisi
    private (Unit v, float x, float y, float s)? ExitIcon()
    {
        if (_map || _cineOn || !MiniVisible)
            return null;
        Unit? v = _sel.FirstOrDefault(u => u.IsVehicle && u.Passengers.Count > 0);
        if (v == null)
            return null;
        // juste à droite de la mini-carte, en haut
        (float x, float y, float w, float h) r = MiniRect();
        float s = 44 * _scale;
        return (v, r.x + r.w + 12 * _scale, r.y + 4 * _scale, s);
    }

    private bool ExitIconHit(double x, double y)
    {
        if (ExitIcon() is not { } ic)
            return false;
        (float sx, float sy) = Fb(x, y);
        if (sx < ic.x || sx > ic.x + ic.s || sy < ic.y || sy > ic.y + ic.s)
            return false;
        int n = DoUnload(ic.v);
        Log(n > 0 ? $"{n} pompier(s) descendent du véhicule" : "Le véhicule doit être arrêté pour faire descendre");
        return true;
    }

    private void RenderExitIcon()
    {
        if (ExitIcon() is not { } ic)
            return;
        // icône du jeu : [ICON_ACTION_UNLOAD] (Overlay\GameGraphicDB2.Ini) : ActionIcons, case 64,32 (un carré ouvert à gauche,
        // une flèche qui en sort) ; à défaut, l'ancienne (curseur « entrer »)
        Texture2D? icons = OverlayTexture("ActionIcons.png");
        Rectangle? src = icons != null ? new Rectangle(64, 32, 32, 32) : null;
        if (icons == null && _iconExit == null)
        {
            // icône « entrer » du jeu (curseurs : case 14, un carré ouvert à droite traversé par une flèche), sans la petite flèche du pointeur
            (int w, int h, byte[] rgba)? img = _files.TryRead("Gfx\\Textures\\_cache\\MouseCursors.dds") is { } d ? Tex.DecodeDdsRgba(d) : null;
            if (img is not { } im)
                return;
            Color[] px = CursorCell(im, 14, 32);   // ramenée à 32 × 32, quelle que soit la taille des cases de la texture
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                    if (x + y < 15)
                        px[y * 32 + x] = Color.Transparent;
            _iconExit = new Texture2D(GraphicsDevice, 32, 32);
            _iconExit.SetData(px);
        }
        (float sx, float sy) = Fb(PointerState().X, PointerState().Y);
        bool over = sx >= ic.x && sx <= ic.x + ic.s && sy >= ic.y && sy <= ic.y + ic.s;
        _ui.Rect(ic.x - 4 * _scale, ic.y - 4 * _scale, ic.s + 8 * _scale, ic.s + 8 * _scale, over ? new SN.Vector4(0.85f, 0.35f, 0.1f, 0.9f) : new SN.Vector4(0.08f, 0.08f, 0.1f, 0.8f));
        if (icons != null)
            _ui.Image(icons, ic.x, ic.y, ic.s, ic.s, src!.Value, SN.Vector4.One);
        else if (_iconExit != null)
            _ui.Image(_iconExit, ic.x, ic.y, ic.s, ic.s, SN.Vector4.One);
        string t = $"{ic.v.Passengers.Count}";
        _ui.Text(ic.x + ic.s + 6 * _scale, ic.y + (ic.s - _ui.LineHeight) / 2, t, new SN.Vector4(1, 1, 1, 1));
        if (over)
            DrawExitTip(ic.x, ic.y);
    }

    /// <summary>
    /// Bulle de l'icône « faire descendre » : le texte du jeu (Interface : « &amp;DebarkPassenger », deux lignes : le nom de
    /// l'action, puis ce qu'elle fait), au-dessus de l'icône.
    /// </summary>
    private void DrawExitTip(float x, float y)
    {
        string[] lines = L("&DebarkPassenger", "Débarquer passager\nFait sortir du véhicule le passager sélectionné")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            return;
        float pad = 5 * _scale;
        float w = lines.Max(l => _ui.Measure(l)) + 2 * pad;
        float h = lines.Length * _ui.LineHeight + 2 * pad;
        float tx = Math.Clamp(x, 0, MathF.Max(0, _fbW - w));
        float ty = Math.Clamp(y - h - 8 * _scale, 0, MathF.Max(0, _fbH - h));
        _ui.Rect(tx, ty, w, h, new SN.Vector4(0.05f, 0.05f, 0.06f, 0.92f));
        for (int i = 0; i < lines.Length; i++)
            _ui.Text(tx + pad, ty + pad + i * _ui.LineHeight, lines[i], i == 0 ? new SN.Vector4(1f, 0.88f, 0.2f, 1) : SN.Vector4.One);
    }
}
