using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

// Aperçu : petite vue 3D en bas à droite, centrée sur l'unité choisie (la première de la sélection), qui la suit quand
// elle bouge. Suivi caméra : la touche Alt fait suivre l'unité choisie par la vue normale (plein écran) ; Alt à nouveau,
// les flèches, le glissé du bouton droit ou un clic sur la mini-carte l'arrêtent
public sealed partial class OpenFDGame
{
    private RenderTarget2D? _previewRt;
    private Unit? _follow;          // unité suivie par la vue normale (touche Alt), ou null
    private string? _bottomNote;     // court message en bas au milieu (« Partie sauvegardée »), à la place de « Suivi caméra »
    private long _bottomNoteUntil;   // fin de son affichage (horloge réelle, ms : il reste affiché même en pause)
    private bool _altAlone;         // Alt enfoncé sans autre touche (Alt + Entrée : plein écran, pas de suivi)

    /// <summary>Unité montrée par l'aperçu : la première de la sélection encore en état ; à bord, son véhicule.</summary>
    private Unit? PreviewUnit()
    {
        Unit? u = _sel.FirstOrDefault(s => !s.Destroyed);
        if (u?.InVehicle is { } v)
            return v;
        return u;
    }

    /// <summary>Cadre de l'aperçu (pixels de l'image) : en bas à droite, un quart de la largeur, en 4/3 (× la taille du HUD).</summary>
    private (float x, float y, float w, float h) PreviewRect()
    {
        float w = MathF.Round(Math.Clamp(_fbW * 0.22f, 160, 520) * HudFactor);
        float h = MathF.Round(w * 0.75f);
        float m = 12 * _scale;
        return (_fbW - w - m, _fbH - h - m, w, h);
    }

    private bool PreviewShown => _settings.Preview && _fps == null && !_map && !_cineOn && _session != null && PreviewUnit() != null;

    /// <summary>Point regardé : l'unité telle qu'elle est affichée (position adoucie entre deux pas de simulation).</summary>
    private SN.Vector3 FollowPoint(Unit u) => PoseOf(u, u.Position, u.Heading).p;

    /// <summary>Touche Alt : démarre ou arrête le suivi de l'unité choisie ; à chaque image, la vue va vers elle.</summary>
    private void UpdateFollow(KeyboardState k, float dt)
    {
        // le suivi change quand on relâche Alt, s'il n'a servi à rien d'autre (Alt + Entrée, Alt + Tab…)
        bool alt = k.IsKeyDown(Keys.LeftAlt) || k.IsKeyDown(Keys.RightAlt);
        bool altBefore = _kPrev.IsKeyDown(Keys.LeftAlt) || _kPrev.IsKeyDown(Keys.RightAlt);
        if (alt && !altBefore)
            _altAlone = true;
        if (alt && k.GetPressedKeys().Any(key => key != Keys.LeftAlt && key != Keys.RightAlt))
            _altAlone = false;
        if (!alt && altBefore && _altAlone && IsActive && !_map && !_cineOn)
        {
            _follow = _follow != null ? null : PreviewUnit();
            _bottomNote = null;   // le suivi caméra prend la place du message
        }
        if (!alt)
            _altAlone = false;
        if (_follow == null)
            return;
        // l'unité monte dans un véhicule : la vue suit le véhicule ; détruite ou retirée de la partie : le suivi s'arrête
        if (_follow.InVehicle is { } v)
            _follow = v;
        if (_follow.Destroyed || !_session.Units.Active.Contains(_follow))
        {
            _follow = null;
            return;
        }
        SN.Vector3 p = FollowPoint(_follow);
        float a = 1 - MathF.Exp(-8 * dt);   // glisse vers elle en une fraction de seconde, puis colle à ses pas
        _target.X += (p.X - _target.X) * a;
        _target.Y += (p.Y - _target.Y) * a;
        _target.Z += (p.Z - _target.Z) * a;
    }

    private void StopFollow() => _follow = null;

    /// <summary>Message en bas au milieu pendant 3 secondes, sauf si un autre le remplace (suivi caméra, nouveau message).</summary>
    private void BottomNote(string text)
    {
        _bottomNote = text;
        _bottomNoteUntil = Environment.TickCount64 + 3000;
    }

    /// <summary>Clic sur l'aperçu : pris par lui (pas d'ordre dans le décor derrière) ; clic gauche : la vue va sur l'unité.</summary>
    private bool PreviewPress(int mx, int my, bool left)
    {
        if (!PreviewShown)
            return false;
        (float sx, float sy) = Fb(mx, my);
        (float x, float y, float w, float h) = PreviewRect();
        if (sx < x || sy < y || sx > x + w || sy > y + h)
            return false;
        if (left && PreviewUnit() is { } u)
        {
            SN.Vector3 p = FollowPoint(u);
            _target = new SN.Vector3(p.X, p.Y, p.Z);
        }
        return true;
    }

    /// <summary>Dessine la scène vue de près autour de l'unité dans une image à part (avant la vue normale).</summary>
    private void RenderPreview(float time)
    {
        if (!PreviewShown || PreviewUnit() is not { } u)
            return;
        (_, _, float pw, float ph) = PreviewRect();
        int w = (int)pw, h = (int)ph;
        GraphicsDevice gd = GraphicsDevice;
        if (_previewRt == null || _previewRt.Width != w || _previewRt.Height != h)
        {
            _previewRt?.Dispose();
            _previewRt = new RenderTarget2D(gd, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, RenderTargetSamples(Math.Min(_settings.Antialiasing, 4)), RenderTargetUsage.DiscardContents);
        }
        // caméra de l'aperçu : même direction que la vue normale, plus près et un peu plus plongeante
        SN.Vector3 target = _target, eye = _eye;
        float dist = _dist, pitch = _pitch;
        int fbW = _fbW, fbH = _fbH;
        SN.Matrix4x4 view = _view, proj = _proj, viewProj = _viewProj;
        bool shadows = _shadowsOn;
        try
        {
            SN.Vector3 p = FollowPoint(u);
            _target = new SN.Vector3(p.X, p.Y, p.Z + (u.IsVehicle ? 120 : 80));
            _dist = u.IsVehicle ? 1700 : 1000;
            _pitch = 0.7f;
            _fbW = w;
            _fbH = h;
            _shadowsOn = false;   // pas d'ombres : la carte d'ombres couvre les alentours de la vue normale
            gd.SetRenderTarget(_previewRt);
            Render3D(time);
        }
        finally
        {
            gd.SetRenderTarget(null);
            _target = target;
            _eye = eye;
            _dist = dist;
            _pitch = pitch;
            _fbW = fbW;
            _fbH = fbH;
            _view = view;
            _proj = proj;
            _viewProj = viewProj;
            _shadowsOn = shadows;
        }
    }

    /// <summary>Interface : l'image de l'aperçu dans son cadre, et « Suivi caméra » en bas au milieu pendant le suivi.</summary>
    private void RenderPreviewHud()
    {
        _ui.Begin();
        if (PreviewShown && _previewRt != null)
        {
            (float x, float y, float w, float h) = PreviewRect();
            float b = MathF.Max(1, 2 * _scale);
            _ui.Rect(x - b, y - b, w + 2 * b, h + 2 * b, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.9f));
            _ui.Image(_previewRt, x, y, w, h, SN.Vector4.One);
            _ui.Frame(x - b, y - b, w + 2 * b, h + 2 * b, _follow != null ? new SN.Vector4(1f, 0.48f, 0.18f, 1) : new SN.Vector4(0.6f, 0.59f, 0.56f, 1), b);
        }
        if (_bottomNote != null && Environment.TickCount64 > _bottomNoteUntil)
            _bottomNote = null;
        if ((_bottomNote != null || _follow != null || _fps != null) && !_map && !_cineOn)
        {
            string s = _bottomNote ?? (_fps != null ? Hud(FpsThird && !FpsAnim ? "FpsThirdView" : "FpsView") : O("CameraFollow"));
            float pad = 10 * _scale, tw = _ui.Measure(s) + 2 * pad, th = _ui.LineHeight + pad;
            float tx = (_fbW - tw) / 2, ty = _fbH - th - 150 * _scale;   // au-dessus de la barre des unités
            _ui.Rect(tx, ty, tw, th, new SN.Vector4(0.09f, 0.09f, 0.11f, 0.8f));
            _ui.Text(tx + pad, ty + pad / 2, s, new SN.Vector4(1f, 0.48f, 0.18f, 1));
        }
        _ui.End();
    }
}
