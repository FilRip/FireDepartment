using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace OpenFD.MG;

// Mesure des performances : une ligne dans le journal (OpenFD.log) toutes les 5 secondes de partie, sous Android, iOS et
// sur Xbox (ou sur PC avec FD3_PERF=1). Images par seconde, temps de la mise à jour (simulation, sons…) et du dessin (ombres, scène 3D,
// interface), le reste (attente de la carte graphique, affichage), appels de dessin, exceptions levées (très lentes sous
// Android : chacune coûte des dizaines de millisecondes) avec les premières d'entre elles.
public sealed partial class OpenFDGame
{
    private static readonly bool PerfEnv = Environment.GetEnvironmentVariable("FD3_PERF") != null;
    // propriété (pas un champ) : AppPlatform.Console est connu au démarrage de l'application UWP, après le chargement du type
    private static bool PerfOn => AppPlatform.Mobile || AppPlatform.Console || PerfEnv;
    private const double PerfPeriod = 5;
    private long _perfMark;
    private int _perfFrames;
    private double _perfUpdate, _perfDraw, _perfShadow, _perfScene;
    private long _perfDrawCalls, _perfPrims, _perfTargets;
    private bool _perfGlLogged;
    // détail de la scène 3D : temps et appels de dessin par partie ; une image par période est « sondée » : glFinish à
    // chaque limite, pour que le temps de la carte graphique soit compté dans la partie qui le demande
    private static readonly string[] PerfSecNames = { "préparation", "décor", "eau et couvercles", "objets", "arbres", "unités", "portes", "voitures garées", "silhouettes", "gyrophares", "cercles et tuyaux", "particules (calcul)", "particules (dessin)" };
    private readonly double[] _perfSec = new double[13], _perfProbe = new double[13];
    private readonly long[] _perfSecDraws = new long[13];
    private long _perfSecT;
    private long _perfSecDraw;
    private bool _perfProbeNext, _perfProbing, _perfProbed;
    private int _perfGc0, _perfGc1, _perfGc2;
    private long _perfAlloc;
    private delegate void GlFinishFn();
    private static GlFinishFn? _glFinish;
    private static bool _glFinishTried;
    private static int _perfExceptions;
    private static readonly List<string> PerfExSeen = new();
    private static bool _perfExHooked;
    [ThreadStatic] private static bool _perfInHandler;

    private static double Ms(long from) => (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;

    protected override void Update(GameTime gameTime)
    {
        if (!PerfOn)
        {
            UpdateFrame(gameTime);
            return;
        }
        PerfHook();
        long t = Stopwatch.GetTimestamp();
        UpdateFrame(gameTime);
        _perfUpdate += Ms(t);
    }

    protected override void Draw(GameTime gameTime)
    {
        if (!PerfOn)
        {
            DrawFrame(gameTime);
            return;
        }
        PerfGlInfo();
        _perfProbing = _perfProbeNext && GlFinish() != null;
        _perfProbeNext = false;
        long t = Stopwatch.GetTimestamp();
        GraphicsDevice.Metrics = new GraphicsMetrics();
        DrawFrame(gameTime);
        if (_perfProbing)
            _perfProbed = true;
        _perfProbing = false;
        _perfDraw += Ms(t);
        GraphicsMetrics gm = GraphicsDevice.Metrics;
        _perfDrawCalls += gm.DrawCount;
        _perfPrims += gm.PrimitiveCount;
        _perfTargets += gm.TargetCount;
        _perfFrames++;
        PerfReport();
    }

    /// <summary>Exceptions levées (même attrapées) : comptées, les premières de chaque période notées avec leur origine.</summary>
    private static void PerfHook()
    {
        if (_perfExHooked)
            return;
        _perfExHooked = true;
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            Interlocked.Increment(ref _perfExceptions);
            if (_perfInHandler)
                return;
            _perfInHandler = true;
            try
            {
                PerfNote(e.Exception);
            }
            finally
            {
                _perfInHandler = false;
            }
        };
    }

    private static void PerfNote(Exception ex)
    {
        lock (PerfExSeen)
        {
            if (PerfExSeen.Count >= 3)
                return;
            string where = "";
            try
            {
                StackFrame[] frames = new StackTrace(1, false).GetFrames();
                where = string.Join(" < ", frames.Select(f => f.GetMethod()).Where(m => m?.DeclaringType?.Namespace?.StartsWith("OpenFD") == true)
                    .Take(3).Select(m => m!.DeclaringType!.Name + "." + m.Name));
            }
            catch { }
            string s = ex.GetType().Name + " : " + ex.Message + (where != "" ? " (" + where + ")" : "");
            if (!PerfExSeen.Contains(s))
                PerfExSeen.Add(s);
        }
    }

    /// <summary>glFinish d'OpenGL (attendre que la carte graphique ait tout dessiné), s'il se trouve.</summary>
    private static GlFinishFn? GlFinish()
    {
        if (_glFinishTried)
            return _glFinish;
        _glFinishTried = true;
        foreach (string lib in new[] { "libGLESv2.so", "libGL.so.1", "opengl32.dll" })
            if (NativeLibrary.TryLoad(lib, out IntPtr h) && NativeLibrary.TryGetExport(h, "glFinish", out IntPtr f))
            {
                _glFinish = Marshal.GetDelegateForFunctionPointer<GlFinishFn>(f);
                break;
            }
        return _glFinish;
    }

    /// <summary>Début de la scène 3D : départ du détail par partie.</summary>
    private void PerfSecStart()
    {
        if (!PerfOn)
            return;
        if (_perfProbing)
            _glFinish!();
        _perfSecT = Stopwatch.GetTimestamp();
        _perfSecDraw = GraphicsDevice.Metrics.DrawCount;
    }

    /// <summary>Fin de la partie i de la scène 3D.</summary>
    private void PerfSec(int i)
    {
        if (!PerfOn)
            return;
        if (_perfProbing)
            _glFinish!();
        double ms = Ms(_perfSecT);
        if (_perfProbing)
            _perfProbe[i] = ms;
        else
            _perfSec[i] += ms;
        long dc = GraphicsDevice.Metrics.DrawCount;
        if (!_perfProbing)
            _perfSecDraws[i] += dc - _perfSecDraw;
        _perfSecDraw = dc;
        _perfSecT = Stopwatch.GetTimestamp();
    }

    /// <summary>Temps passé dans une partie du dessin (ombres, scène 3D), si la mesure est en marche.</summary>
    private void PerfPart(ref double total, long from)
    {
        if (PerfOn)
            total += Ms(from);
    }

    private void PerfReport()
    {
        long now = Stopwatch.GetTimestamp();
        if (_perfMark == 0)
        {
            _perfMark = now;
            return;
        }
        double span = (now - _perfMark) / (double)Stopwatch.Frequency;
        if (span < PerfPeriod || _perfFrames == 0)
            return;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long alloc = GC.GetTotalAllocatedBytes();
        // seulement en partie (pas dans les menus ni pendant les vidéos)
        if (_session != null && !_menu && _briefing == null && _intro == null)
        {
            double f = _perfFrames;
            double other = Math.Max(0, span * 1000 / f - (_perfUpdate + _perfDraw) / f);
            string ex;
            lock (PerfExSeen)
                ex = _perfExceptions == 0 ? "aucune exception" : $"{_perfExceptions} exceptions : " + string.Join(" | ", PerfExSeen);
            Console.WriteLine(FormattableString.Invariant(
                $"Perf : {f / span:0.0} img/s ; par image : mise à jour {_perfUpdate / f:0.0} ms, dessin {_perfDraw / f:0.0} ms (ombres {_perfShadow / f:0.0}, scène 3D {_perfScene / f:0.0}, interface {(_perfDraw - _perfShadow - _perfScene) / f:0.0}), reste (carte graphique, affichage) {other:0.0} ms ; {_perfDrawCalls / f:0} appels de dessin, {_perfPrims / f / 1000:0}k triangles, {_perfTargets / f:0} cibles ; écran {_fbW}×{_fbH}, scène {SceneSize().w}×{SceneSize().h} ; {ex}"));
            Console.WriteLine("Perf, scène 3D par partie : " + string.Join(", ", PerfSecNames.Select((n, i) => FormattableString.Invariant($"{n} {_perfSec[i] / f:0.0} ms ({_perfSecDraws[i] / f:0} appels)")))
                + (_perfProbed ? " ; image sondée (en attendant la carte graphique) : " + string.Join(", ", PerfSecNames.Select((n, i) => FormattableString.Invariant($"{n} {_perfProbe[i]:0.0}"))) + " ms" : "")
                + FormattableString.Invariant($" ; mémoire : {GC.GetTotalMemory(false) / 1048576} Mo, {(alloc - _perfAlloc) / f / 1024:0} Ko alloués par image, ramasse-miettes {g0 - _perfGc0}/{g1 - _perfGc1}/{g2 - _perfGc2}"));
        }
        _perfGc0 = g0;
        _perfGc1 = g1;
        _perfGc2 = g2;
        _perfAlloc = alloc;
        _perfProbed = false;
        _perfProbeNext = true;
        Array.Clear(_perfSec);
        Array.Clear(_perfSecDraws);
        Array.Clear(_perfProbe);
        _perfMark = now;
        _perfFrames = 0;
        _perfUpdate = _perfDraw = _perfShadow = _perfScene = 0;
        _perfDrawCalls = _perfPrims = _perfTargets = 0;
        Interlocked.Exchange(ref _perfExceptions, 0);
        lock (PerfExSeen)
            PerfExSeen.Clear();
    }

    [DllImport("libGLESv2.so", EntryPoint = "glGetString")]
    private static extern IntPtr GlesGetString(uint name);

    /// <summary>Android : la carte graphique et ce qu'elle sait faire (une fois, dans le journal). DirectX (Xbox) : son nom.</summary>
    private void PerfGlInfo()
    {
#if DIRECTX
        if (_perfGlLogged)
            return;
        _perfGlLogged = true;
        try
        {
            Console.WriteLine($"Carte graphique : {GraphicsAdapter.DefaultAdapter.Description} ; profil {GraphicsDevice.GraphicsProfile} ; écran {GraphicsDevice.PresentationParameters.BackBufferWidth}×{GraphicsDevice.PresentationParameters.BackBufferHeight}");
        }
        catch (Exception e)
        {
            Console.WriteLine("Carte graphique : " + e.Message);
        }
#else
        if (_perfGlLogged || !OperatingSystem.IsAndroid())
            return;
        _perfGlLogged = true;
        try
        {
            string S(uint n) => Marshal.PtrToStringAnsi(GlesGetString(n)) ?? "?";
            string ext = S(0x1F03);
            string[] wanted = { "GL_EXT_color_buffer_float", "GL_EXT_color_buffer_half_float", "GL_OES_texture_float_linear", "GL_EXT_texture_compression_s3tc", "GL_EXT_texture_filter_anisotropic" };
            Console.WriteLine($"Carte graphique : {S(0x1F00)} {S(0x1F01)} ; {S(0x1F02)} ; écran {GraphicsDevice.PresentationParameters.BackBufferWidth}×{GraphicsDevice.PresentationParameters.BackBufferHeight}, échelle {_dpiScale} ; "
                + string.Join(", ", wanted.Select(w => w + (ext.Contains(w) ? " oui" : " non"))));
        }
        catch (Exception e)
        {
            Console.WriteLine("Carte graphique : " + e.Message);
        }
#endif
    }
}
