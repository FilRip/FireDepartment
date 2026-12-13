using System.Text.Json;
using OpenFD.Formats;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

// Replay : la partie entière est enregistrée à la fin de la mission (Save\FD3_CSharp_replays\*.json, même format que les
// sauvegardes : la mission et les ordres du joueur, avec le moment où il les a donnés). Revoir une partie : la mission est
// rejouée à l'écran, les ordres redonnés au même pas ; le joueur ne commande rien, mais regarde où il veut (caméra libre,
// suivi Alt, choix des unités, aperçu). Reculer : la simulation repart du début, sans affichage, jusqu'au moment voulu
// (le décor déjà chargé est gardé) ; avancer : elle avance de même.
public sealed partial class OpenFDGame
{
    private SavedGame? _replay;                    // partie revue, ou null
    private List<JournalEntry> _replayTodo = new();
    private int _replayNext;                       // prochain ordre à redonner
    private bool _listReplays;                     // l'écran 4 montre les replays (et non les sauvegardes)
    private bool _replayGameplay;                  // réglages de jeu du replay ou de la partie rechargée en place (ceux du joueur reviennent après)

    private const int ReplayJump = 300;            // ±30 s (pas de 0,1 s)
    private static readonly float[] ReplaySpeeds = { 1, 2, 4, 8 };

    private static string ReplaysDir => Path.Combine(Settings.SaveDir, "FD3_CSharp_replays");

    /// <summary>
    /// Fin de mission : la partie entière est gardée comme replay (pas pour une mission de l'éditeur). En réseau, chaque
    /// joueur garde le sien : le journal y a les ordres de tous les joueurs, et les réglages de jeu sont ceux du serveur.
    /// </summary>
    private void SaveReplay(bool won)
    {
        if (_replay != null || EditorMode || TestMission != null || _session == null)
            return;
        bool net = _netGame && _net != null;
        SavedGame g = new SavedGame
        {
            Mission = _mission, Difficulty = _difficulty, Nationality = _gameNationality, Date = DateTime.Now,
            Steps = _session.Steps, Journal = _journal.ToList(), Won = won,
            Gameplay = net && !string.IsNullOrEmpty(_net!.Settings) ? _net.Settings : _activeGameplay,
            Players = net ? _net!.Players.Count + 1 : 0,   // les autres joueurs, et soi-même
            Night = _night,   // revu de nuit si la partie était jouée de nuit
            Build = BuildNumber,   // build d'OpenFD qui l'a écrit (test et débogage)
        };
        try
        {
            Directory.CreateDirectory(ReplaysDir);
            string path = Path.Combine(ReplaysDir, $"{_mission}_{g.Date:yyyy-MM-dd_HH-mm-ss}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(g, new JsonSerializerOptions { WriteIndented = false }));
            Console.WriteLine($"Replay enregistré : {path}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Replay : " + ex.Message);
        }
    }

    /// <summary>Liste des replays (les plus récents d'abord).</summary>
    private List<(string path, SavedGame game)> Replays()
    {
        List<(string path, SavedGame game)> list = new();
        try
        {
            if (Directory.Exists(ReplaysDir))
                foreach (string f in Directory.EnumerateFiles(ReplaysDir, "*.json", CasePath.NoCase))
                    try
                    {
                        if (JsonSerializer.Deserialize<SavedGame>(File.ReadAllText(f)) is { Mission.Length: > 0 } g)
                            list.Add((f, g));
                    }
                    catch { }
        }
        catch { }
        list.Sort((a, b) => b.game.Date.CompareTo(a.game.Date));
        return list;
    }

    /// <summary>Menu principal → « Revoir une partie » : la liste des replays (écran 4).</summary>
    private void OpenReplayScreen()
    {
        _listReplays = true;
        OpenLoadScreen(0);
    }

    /// <summary>Lance la lecture d'un replay : la mission est chargée, puis jouée à l'écran avec les ordres enregistrés.</summary>
    private void StartReplay(SavedGame g)
    {
        _inGame = false;
        _audio?.PauseAll(false);
        Console.WriteLine($"Replay lancé : {g.Mission}, écrit par la build {g.Build ?? "?"} (jeu : build {BuildNumber})");
        _loadNat = g.Nationality;   // les unités de la partie enregistrée, même si l'option a changé depuis
        _loadNight = g.Night;       // de nuit ou de jour comme la partie enregistrée (anciens fichiers : le choix actuel)
        try { LoadMission(g.Mission, g.Difficulty); } finally { _loadNat = null; _loadNight = null; }
        _replay = g;
        // réglages de jeu de la partie revue (ils changent la simulation : endurance, mort, feu…), même si les options du
        // joueur ont changé depuis ; ils restent en place jusqu'à la fin du replay (ReplayStop), et la simulation repart
        // avec eux (le décor est gardé)
        try
        {
            if (!string.IsNullOrEmpty(g.Gameplay) && JsonSerializer.Deserialize<GameplaySettings>(g.Gameplay) is { } gp)
            {
                ApplyGameplay(gp);
                _replayGameplay = true;
                ReplayRestart();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Replay, réglages de jeu : " + ex.Message);
        }
        _replayTodo = g.Journal.OrderBy(e => e.Step).ToList();
        _replayNext = 0;
        _speed = 1;
        _paused = false;
        _owed = 0;
        _menu = false;
        _listReplays = false;
        Log($"Replay : {g.Mission} ({ReplayClock(g.Steps)})");
    }

    /// <summary>Fin du replay ou de la partie rechargée (autre partie, menu principal) : les réglages de jeu du joueur reviennent.</summary>
    private void ReplayStop()
    {
        _replay = null;
        if (!_replayGameplay)
            return;
        _replayGameplay = false;
        ApplyGameplay(_settings.Gameplay ?? new GameplaySettings());
    }

    /// <summary>Temps de jeu (pas de 0,1 s) écrit m:ss.</summary>
    private static string ReplayClock(int steps) => $"{steps / 600}:{steps / 10 % 60:00}";

    /// <summary>Ordres du replay dus à ce pas : redonnés tels quels. Faux quand le replay est fini (plus de pas à jouer).</summary>
    private bool ReplayBeforeStep()
    {
        if (_replay is not { } g)
            return true;
        ReplayFeed();
        if (_session.Steps < g.Steps)
            return true;
        _paused = true;   // fin du replay : l'image s'arrête sur la fin de la partie
        return false;
    }

    private void ReplayFeed()
    {
        while (_replayNext < _replayTodo.Count && _replayTodo[_replayNext].Step <= _session.Steps)
            Replay(_replayTodo[_replayNext++]);
    }

    private bool ReplayAtEnd => _replay is { } g && _session != null && _session.Steps >= g.Steps;

    /// <summary>
    /// Va au pas voulu du replay : en arrière, la simulation repart du début (décor gardé) ; puis elle avance sans affichage
    /// jusqu'au pas voulu. La pause, la caméra, la sélection et le suivi restent comme ils étaient.
    /// </summary>
    private void ReplaySeek(int step)
    {
        if (_replay is not { } g || _session == null)
            return;
        step = Math.Clamp(step, 0, g.Steps);
        bool paused = _paused && !ReplayAtEnd;
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        (SN.Vector3 target, float yaw, float pitch, float dist) view = (_target, _yaw, _pitch, _dist);
        if (step < _session.Steps)
            ReplayRestart();
        _replaying = true;
        try
        {
            while (true)
            {
                ReplayFeed();
                if (_session.Steps >= step)
                    break;
                _session.Step();
            }
        }
        finally
        {
            _replaying = false;
        }
        ForgetSilentRun();
        if (!_cineOn)
            (_target, _yaw, _pitch, _dist) = view;   // pendant une cinématique, c'est elle qui tient la caméra
        _paused = paused || ReplayAtEnd;
        _owed = 0;
        SnapshotPoses();
        Console.WriteLine($"Replay : {ReplayClock(step)} en {sw.Elapsed.TotalSeconds:0.00} s");
    }

    /// <summary>
    /// Ce qui s'est passé pendant une simulation sans affichage (chargement, replay qui saute) n'est ni rejoué à l'écran ni
    /// annoncé.
    /// </summary>
    private void ForgetSilentRun()
    {
        if (Host is { } h)
        {
            h.Sounds2D.Clear();
            h.Messages.Clear();
            h.ObjectiveEvents.Clear();
            h.CameraOrders.Clear();
        }
        _session.Units.Sounds.Clear();
        _session.Units.Notices.Clear();
        _session.Explosions.Happened.Clear();
        _unitLogSeen = _session.Units.Log.Count;
        _scriptLogSeen = _session.Scripts?.Log.Count ?? 0;
        _audio?.StopAll();
        _cineOn = Host?.Cinematic ?? false;
    }

    /// <summary>
    /// La partie revue repart du début sans recharger le décor : une simulation neuve de la même mission, et l'affichage
    /// qui dépend d'elle (repères de hache, d'escalier, de mécanisme, objets explosifs, portes, unités) reprend ses objets.
    /// </summary>
    private void ReplayRestart()
    {
        List<int> selIds = _sel.Select(u => u.Id).ToList();
        int? followId = _follow?.Id;
        _audio?.StopAll();
        foreach (CharAnim c in _chars.Values)
            foreach ((MeshGpu mesh, float[] pos, float[] nrm) s in c.Skinned.Values)
                s.mesh.Dispose();
        _chars.Clear();
        _prevPose.Clear();
        _shownHeading.Clear();
        ClearFireParticles();
        _glide.Clear();
        _fallStart.Clear();
        _doorAnim.Clear();
        _blastFx.Clear();
        _clickMarks.Clear();
        _revealedWindows.Clear();
        _shake = 0;
        _sel.Clear();
        _follow = null;
        UnitManager.Nationality = _replay!.Nationality.Length > 0 ? _replay.Nationality : _gameNationality;
        _session = new Session(_files, _mission, _difficulty, !EditorMode);
        _replayNext = 0;
        _unitLogSeen = 0;
        _scriptLogSeen = 0;
        _owed = 0;
        _cineOn = false;
        _cineMoving = false;
        _cineBars = 0;
        _subtitle = null;
        StopMissionVideo();
        _messages.Clear();
        _ended = false;
        _endSoundPlayed = false;
        // l'affichage qui tient des objets de la simulation : les mêmes, par leur numéro, dans la nouvelle
        UnitManager um = _session.Units;
        for (int i = 0; i < _axeMarks.Count; i++)
            if (um.Openings.FirstOrDefault(o => o.Id == _axeMarks[i].obstacle.Id) is { } o1)
                _axeMarks[i] = _axeMarks[i] with { obstacle = o1 };
        for (int i = 0; i < _brokenParts.Count; i++)
            if (um.Openings.FirstOrDefault(o => o.Id == _brokenParts[i].obstacle.Id) is { } o2)
                _brokenParts[i] = _brokenParts[i] with { obstacle = o2 };
        for (int i = 0; i < _stairMarks.Count; i++)
            if (um.Teleports.FirstOrDefault(t => t.Id == _stairMarks[i].stairs.Id) is { } t1)
                _stairMarks[i] = _stairMarks[i] with { stairs = t1 };
        foreach (uint id in _mechanismMarks.Keys.ToList())
            if (um.Usables.FirstOrDefault(u => u.Id == _mechanismMarks[id].Id) is { } u1)
                _mechanismMarks[id] = u1;
        for (int i = 0; i < _explosives.Count; i++)
            if (_session.Explosions.Items.FirstOrDefault(x => x.Id == _explosives[i].item.Id) is { } x1)
                _explosives[i] = _explosives[i] with { item = x1 };
        foreach (uint id in _scriptHiddenAtStart)
            Host?.Visibility.TryAdd(id, false);
        foreach (int id in selIds)
            if (um.ById(id) is { } su)
                _sel.Add(su);
        if (followId is int fid)
            _follow = um.ById(fid);
    }

    // ---- commandes : Espace pause, 1 à 4 vitesse, flèches gauche / droite −30 s / +30 s, boutons et barre en bas ----

    /// <summary>Touches et souris du replay. Vrai si la souris agit sur le panneau du replay (le reste ne la voit pas).</summary>
    private bool ReplayInput(KeyboardState k, MouseState m)
    {
        if (_replay is not { } g)
            return false;
        bool ctrl = k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
        if (Pressed(k, Keys.Space))
            ReplayPlayPause();
        for (int i = 0; i < ReplaySpeeds.Length; i++)
            if (Pressed(k, Keys.D1 + i) || Pressed(k, Keys.NumPad1 + i))
                ReplaySetSpeed(ReplaySpeeds[i]);
        if (!ctrl && Pressed(k, Keys.Left))
            ReplaySeek(_session.Steps - ReplayJump);
        if (!ctrl && Pressed(k, Keys.Right))
            ReplaySeek(_session.Steps + ReplayJump);
        (float mx, float my) = Fb(m.X, m.Y);
        ReplayLayout l = ReplayPanel();
        if (mx < l.X || mx > l.X + l.W || my < l.Y || my > l.Y + l.H)
            return false;
        bool click = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        if (!click)
            return true;
        if (Inside(mx, my, l.Bar))
            ReplaySeek((int)MathF.Round(Math.Clamp((mx - l.Bar.X) / l.Bar.W, 0, 1) * g.Steps));
        else if (Inside(mx, my, l.Back))
            ReplaySeek(_session.Steps - ReplayJump);
        else if (Inside(mx, my, l.Play))
            ReplayPlayPause();
        else if (Inside(mx, my, l.Forward))
            ReplaySeek(_session.Steps + ReplayJump);
        else if (Inside(mx, my, l.Speed))
            ReplaySetSpeed(ReplaySpeeds[(Array.IndexOf(ReplaySpeeds, _speed) + 1) % ReplaySpeeds.Length]);
        return true;
    }

    private static bool Inside(float x, float y, (float X, float Y, float W, float H) r) => x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H;

    /// <summary>Pause ou lecture ; à la fin du replay, la lecture repart du début.</summary>
    private void ReplayPlayPause()
    {
        if (ReplayAtEnd)
        {
            ReplaySeek(0);
            _paused = false;
            return;
        }
        _paused = !_paused;
        _owed = 0;
    }

    private void ReplaySetSpeed(float s)
    {
        _speed = s;
        if (!ReplayAtEnd)
            _paused = false;
    }

    private readonly record struct ReplayLayout(float X, float Y, float W, float H,
        (float X, float Y, float W, float H) Bar, (float X, float Y, float W, float H) Back, (float X, float Y, float W, float H) Play,
        (float X, float Y, float W, float H) Forward, (float X, float Y, float W, float H) Speed);

    /// <summary>
    /// Panneau du replay : en haut au centre (entre les objectifs et l'état de la partie ; en bas, il y a déjà les unités,
    /// les messages et l'aperçu) ; la barre de progression, puis les boutons.
    /// </summary>
    private ReplayLayout ReplayPanel()
    {
        float w = MathF.Min(_fbW * 0.34f, 600 * _scale), pad = 12 * _scale, bh = 34 * _scale, barH = 10 * _scale;
        float h = pad + barH + 10 * _scale + bh + pad;
        float x = (_fbW - w) / 2, y = 12 * _scale;
        float by = y + pad + barH + 10 * _scale, bw = bh * 1.3f, gap = 8 * _scale, cx = x + w / 2;
        return new ReplayLayout(x, y, w, h,
            (x + pad, y + pad, w - 2 * pad, barH),
            (cx - bw * 1.5f - gap, by, bw, bh),
            (cx - bw / 2, by, bw, bh),
            (cx + bw / 2 + gap, by, bw, bh),
            (cx + bw * 1.5f + 2 * gap, by, bw, bh));
    }

    private void RenderReplayBar()
    {
        if (_replay is not { } g || _menu || _session == null)
            return;
        ReplayLayout l = ReplayPanel();
        SN.Vector4 accent = new SN.Vector4(1f, 0.48f, 0.18f, 1);
        SN.Vector4 txt = new SN.Vector4(0.93f, 0.92f, 0.9f, 1);
        SN.Vector4 muted = new SN.Vector4(0.62f, 0.62f, 0.62f, 1);
        (float mx, float my) = Fb(PointerState().X, PointerState().Y);
        _ui.Begin();
        _ui.Rect(l.X, l.Y, l.W, l.H, new SN.Vector4(0.07f, 0.07f, 0.09f, 0.82f));
        // barre de progression
        float f = g.Steps > 0 ? Math.Clamp((float)_session.Steps / g.Steps, 0, 1) : 1;
        _ui.Rect(l.Bar.X, l.Bar.Y, l.Bar.W, l.Bar.H, new SN.Vector4(0.25f, 0.25f, 0.28f, 1));
        _ui.Rect(l.Bar.X, l.Bar.Y, l.Bar.W * f, l.Bar.H, accent);
        float knob = l.Bar.H * 1.6f;
        _ui.Rect(l.Bar.X + l.Bar.W * f - knob / 2, l.Bar.Y + (l.Bar.H - knob) / 2, knob, knob, txt);
        if (Inside(mx, my, (l.Bar.X, l.Bar.Y - 6 * _scale, l.Bar.W, l.Bar.H + 12 * _scale)))
        {
            // temps sous la souris
            float at = Math.Clamp((mx - l.Bar.X) / l.Bar.W, 0, 1);
            string hover = ReplayClock((int)(at * g.Steps));
            float hw = _ui.Measure(hover) + 10 * _scale;
            _ui.Rect(mx - hw / 2, l.Bar.Y - _ui.LineHeight - 10 * _scale, hw, _ui.LineHeight + 4 * _scale, new SN.Vector4(0, 0, 0, 0.8f));
            _ui.Text(mx - hw / 2 + 5 * _scale, l.Bar.Y - _ui.LineHeight - 8 * _scale, hover, txt);
        }
        // boutons
        void Button((float X, float Y, float W, float H) r)
        {
            bool over = Inside(mx, my, r);
            _ui.Rect(r.X, r.Y, r.W, r.H, over ? new SN.Vector4(0.85f, 0.35f, 0.1f, 0.75f) : new SN.Vector4(0.2f, 0.2f, 0.23f, 0.95f));
            _ui.Frame(r.X, r.Y, r.W, r.H, new SN.Vector4(0.45f, 0.45f, 0.48f, 1), MathF.Max(1, _scale));
        }
        Button(l.Back);
        Button(l.Play);
        Button(l.Forward);
        Button(l.Speed);
        float ih = l.Play.H * 0.46f;
        DrawTriangles(l.Back, ih, false);
        if (_paused || ReplayAtEnd)
            Triangle(l.Play.X + (l.Play.W - ih * 0.85f) / 2, l.Play.Y + (l.Play.H - ih) / 2, ih * 0.85f, ih, true, txt);
        else
        {
            float bw = ih * 0.28f;
            _ui.Rect(l.Play.X + l.Play.W / 2 - bw * 1.35f, l.Play.Y + (l.Play.H - ih) / 2, bw, ih, txt);
            _ui.Rect(l.Play.X + l.Play.W / 2 + bw * 0.35f, l.Play.Y + (l.Play.H - ih) / 2, bw, ih, txt);
        }
        DrawTriangles(l.Forward, ih, true);
        string sp = $"x{_speed:0}";
        _ui.Text(l.Speed.X + (l.Speed.W - _ui.Measure(sp)) / 2, l.Speed.Y + (l.Speed.H - _ui.LineHeight) / 2, sp, txt);
        // temps écoulé / durée, à gauche ; « Replay » (ou « Fin du replay ») à droite
        string clock = $"{ReplayClock(_session.Steps)} / {ReplayClock(g.Steps)}";
        float ty = l.Play.Y + (l.Play.H - _ui.LineHeight) / 2;
        _ui.Text(l.Bar.X, ty, clock, txt);
        string label = ReplayAtEnd ? Hud("ReplayEnd") : Hud("ReplayLabel");
        _ui.Text(l.Bar.X + l.Bar.W - _ui.Measure(label), ty, label, ReplayAtEnd ? accent : muted);
        _ui.End();
    }

    /// <summary>Deux triangles accolés (reculer : vers la gauche ; avancer : vers la droite), centrés dans le bouton.</summary>
    private void DrawTriangles((float X, float Y, float W, float H) r, float ih, bool right)
    {
        SN.Vector4 c = new SN.Vector4(0.93f, 0.92f, 0.9f, 1);
        float tw = ih * 0.62f, x0 = r.X + (r.W - 2 * tw) / 2, y0 = r.Y + (r.H - ih) / 2;
        Triangle(x0, y0, tw, ih, right, c);
        Triangle(x0 + tw, y0, tw, ih, right, c);
    }

    /// <summary>Triangle plein (pointe à droite ou à gauche), tracé en fines bandes verticales.</summary>
    private void Triangle(float x, float y, float w, float h, bool right, SN.Vector4 c)
    {
        int n = Math.Max(2, (int)MathF.Ceiling(w));
        for (int i = 0; i < n; i++)
        {
            float t = (i + 0.5f) / n;
            float hh = h * (right ? 1 - t : t);
            _ui.Rect(x + w * i / n, y + (h - hh) / 2, MathF.Max(1, w / n + 0.5f), hh, c);
        }
    }

    /// <summary>
    /// Essai FD3_REPLAY_TEST : une partie avec des ordres, l'état noté à quelques moments ; puis le replay va à ces moments,
    /// en avant et en arrière (la simulation repart du début sans recharger le décor) : l'état doit être le même.
    /// </summary>
    private void ReplaySelfTest()
    {
        UnitManager um = _session.Units;
        Dictionary<int, string> marks = new Dictionary<int, string>();
        void RunTo(int step)
        {
            while (_session.Steps < step)
                _session.Step();
            marks[step] = StateHash();
        }
        SkipCinematic();
        RunTo(_session.Steps + 50);
        int s0 = _session.Steps;
        List<Unit> men = um.Active.Where(u => !u.IsVehicle).ToList();
        if (_session.Fire.HotPoints.FirstOrDefault(h => h.IsBurning) is { } fire && men.Count > 0)
            DoAttack(men[0], fire);
        if (men.Count > 1)
            DoOrder(men[1], new SN.Vector2(men[1].Position.X + 600, men[1].Position.Y + 300));
        RunTo(s0 + 300);
        foreach (Opening d in um.Openings.Where(o => !o.IsWindow).Take(2))
            if (men.Count > 2)
                DoOpening(men[2], d);
        if (um.Civilians.FirstOrDefault(c => !c.Hidden) is { } civ && men.Count > 3)
            DoFetch(men[3], civ);
        RunTo(s0 + 900);
        RunTo(s0 + 1500);
        SavedGame g = new SavedGame { Mission = _mission, Difficulty = _difficulty, Nationality = _gameNationality, Date = DateTime.Now, Steps = _session.Steps, Journal = _journal.ToList(), Won = true };
        // FD3_REPLAY_TEST=liste : le replay est enregistré comme à la fin d'une mission, puis la liste des replays s'ouvre
        if (Environment.GetEnvironmentVariable("FD3_REPLAY_TEST") == "liste")
        {
            SaveReplay(true);
            OpenMenu();
            OpenReplayScreen();
            return;
        }
        StartReplay(g);
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (int step in new[] { s0 + 900, s0 + 300, s0 + 1500, s0 + 300, s0 + 900 })
        {
            sw.Restart();
            ReplaySeek(step);
            string h = StateHash();
            Console.WriteLine($"REPLAY {ReplayClock(step)} ({sw.Elapsed.TotalSeconds:0.00} s) : {(h == marks[step] ? "identique" : "DIFFERENT")}");
            if (h != marks[step])
                Console.WriteLine($"   attendu {marks[step]}\n   obtenu  {h}");
        }
        // FD3_REPLAY_TEST=voir : la lecture continue à l'écran (vitesse 2, une unité choisie) pour une capture
        if (Environment.GetEnvironmentVariable("FD3_REPLAY_TEST") == "voir")
        {
            ReplaySeek(s0 + 300);
            _paused = false;
            _speed = 2;
            if (_session.Units.Active.FirstOrDefault(u => !u.IsVehicle && !u.Unconscious) is { } su)
            {
                _sel.Add(su);
                _target = su.Position;
                _dist = 1400;
            }
        }
    }

    /// <summary>Essai FD3_REPLAY_FICHIER=chemin : ce replay va à sa fin ; l'empreinte de l'état est écrite (à comparer à la partie jouée).</summary>
    private void ReplayFileTest(string path)
    {
        SavedGame g = JsonSerializer.Deserialize<SavedGame>(File.ReadAllText(path))!;
        StartReplay(g);
        ReplaySeek(g.Steps);
        Console.WriteLine($"REPLAY FICHIER pas {_session.Steps} : {StateHash()} ; réglages {(_replayGameplay ? "du replay" : "du joueur")}, {g.Players} joueur(s)");
    }
}
