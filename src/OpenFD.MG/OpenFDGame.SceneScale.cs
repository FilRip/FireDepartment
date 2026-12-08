using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace OpenFD.MG;

// Résolution de la scène 3D : elle peut être calculée plus petite que l'écran, puis agrandie à sa taille (les téléphones
// ont des écrans très fins pour leur carte graphique). L'interface (menus, HUD, mini-carte) reste dessinée à la taille
// de l'écran, nette. Le jeu reste en plein écran.
//  • option « Résolution de rendu » (onglet « Jeu ») : 25 à 100 % ;
//  • Android : option « Résolution de l'écran » (onglet « Graphiques ») : celle de l'écran, ou une plus petite aux mêmes
//    proportions (1080, 900, 720… lignes) ; les deux se combinent.
public sealed partial class OpenFDGame
{
    private RenderTarget2D? _sceneRt;
    private SpriteBatch? _sceneBatch;
    private bool _sceneRtFailed;

    /// <summary>Hauteurs proposées sous Android (en lignes), sous celle de l'écran.</summary>
    private static readonly int[] MobileHeights = { 1440, 1200, 1080, 900, 720, 600, 540, 480, 360 };

    /// <summary>Android : résolutions proposées (hauteurs en lignes ; 0 : celle de l'écran).</summary>
    private List<int> MobileResolutions()
    {
        List<int> l = new List<int> { 0 };
        foreach (int h in MobileHeights)
            if (h < _fbH)
                l.Add(h);
        if (_settings.MobileResolution > 0 && !l.Contains(_settings.MobileResolution))
            l.Add(_settings.MobileResolution);
        return l;
    }

    /// <summary>Largeur à cette hauteur, aux proportions de l'écran (nombre pair).</summary>
    private int MobileWidth(int h) => Math.Max(2, (int)MathF.Round(h * (float)_fbW / Math.Max(1, _fbH) / 2) * 2);

    /// <summary>Android : la résolution choisie, en texte (« 1600 × 720 », ou « Automatique (2400 × 1080) »).</summary>
    private string MobileResolutionName()
    {
        int h = _settings.MobileResolution;
        if (h <= 0 || h >= _fbH)
            return $"{O("Auto").Split('(')[0].Trim()} ({_fbW} × {_fbH})";
        return $"{MobileWidth(h)} × {h}";
    }

    /// <summary>Taille de la scène 3D : l'écran, réduit par la résolution choisie (Android) et la résolution de rendu.</summary>
    private (int w, int h) SceneSize()
    {
        float f = Math.Clamp(_settings.RenderScale, 25, 100) / 100f;
        int w = _fbW, h = _fbH;
        if (OperatingSystem.IsAndroid() && _settings.MobileResolution > 0 && _settings.MobileResolution < _fbH)
        {
            h = _settings.MobileResolution;
            w = MobileWidth(h);
        }
        return (Math.Clamp((int)MathF.Round(w * f), 16, _fbW), Math.Clamp((int)MathF.Round(h * f), 16, _fbH));
    }

    /// <summary>Les ombres, puis la scène 3D : à la taille de l'écran, ou plus petite puis agrandie.</summary>
    private void RenderScene(float time)
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        RenderShadowMap();
        PerfPart(ref _perfShadow, t);
        t = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            (int w, int h) = SceneSize();
            if ((w >= _fbW && h >= _fbH) || _sceneRtFailed)
            {
                DisposeSceneTarget();
                Render3D(time);
                return;
            }
            GraphicsDevice gd = GraphicsDevice;
            if (_sceneRt == null || _sceneRt.Width != w || _sceneRt.Height != h)
            {
                DisposeSceneTarget();
                try
                {
                    _sceneRt = new RenderTarget2D(gd, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, RenderTargetSamples(_msaaStart), RenderTargetUsage.DiscardContents);
                }
                catch (Exception e)
                {
                    Console.WriteLine("Résolution de rendu : " + e.Message);
                    _sceneRtFailed = true;
                    Render3D(time);
                    return;
                }
            }
            gd.SetRenderTarget(_sceneRt);
            try
            {
                Render3D(time);
            }
            finally
            {
                gd.SetRenderTarget(null);
            }
            gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, 1, 0);
            _sceneBatch ??= new SpriteBatch(gd);
            _sceneBatch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            _sceneBatch.Draw(_sceneRt, new Rectangle(0, 0, _fbW, _fbH), Color.White);
            _sceneBatch.End();
        }
        finally
        {
            PerfPart(ref _perfScene, t);
        }
    }

    /// <summary>
    /// Anticrénelage d'une image dessinée à part (aperçu, scène réduite) : aucun sous Android, où MonoGame ne sait pas
    /// ramener une telle image à sa taille (glDrawBuffer n'existe pas en OpenGL ES : plantage au choix d'une unité).
    /// </summary>
    private static int RenderTargetSamples(int wanted) => OperatingSystem.IsAndroid() ? 0 : wanted;

    /// <summary>
    /// Android : l'image du jeu prend tout l'écran. MonoGame garde les proportions de la taille demandée (1400 × 860) et
    /// laisse des bandes noires de chaque côté, décalées à gauche dès qu'une image est dessinée à part (ombres) : la
    /// taille demandée devient celle de l'écran (connue une fois la vue affichée).
    /// </summary>
    private void FitAndroidScreen()
    {
        if (!OperatingSystem.IsAndroid())
            return;
        DisplayMode dm = GraphicsDevice.DisplayMode;
        if (dm.Width <= 0 || dm.Height <= 0)
            return;
        int w = Math.Max(dm.Width, dm.Height), h = Math.Min(dm.Width, dm.Height);
        if (_gdm.PreferredBackBufferWidth == w && _gdm.PreferredBackBufferHeight == h)
            return;
        _gdm.PreferredBackBufferWidth = w;
        _gdm.PreferredBackBufferHeight = h;
        _gdm.ApplyChanges();
        Console.WriteLine($"Écran : image du jeu en {w}×{h}");
    }

    private void DisposeSceneTarget()
    {
        _sceneRt?.Dispose();
        _sceneRt = null;
    }
}
