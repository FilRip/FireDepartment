using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace OpenFD.MG;

/// <summary>
/// Effet du décor, à la manière des shaders du jeu d'origine (Data\Shader\FD2Ground.fx et FD2Building.fx) :
///  • sol      : couleur mélangée à moitié avec la texture de saleté, × 2 × éclairage précalculé ;
///  • bâtiment : couleur × saleté × 2 × éclairage précalculé (alpha de la couleur).
/// Carte de normales (« &lt;texture&gt;_normal », NormalMapEffect) : le relief ombre l'éclairage précalculé, dans le
/// rapport de l'éclairage du soleil sur la normale de la carte à celui sur la normale de la face.
/// L'effet est écrit directement en GLSL et assemblé au format MGFX de MonoGame (version OpenGL) au lancement :
/// aucun outil de compilation de shaders n'est nécessaire.
/// </summary>
public sealed class SceneEffect
{
    public const int ModePlain = 0, ModeGround = 1, ModeBuilding = 2;
    public Effect Fx { get; }
    private readonly EffectParameter _wvp, _world, _eye, _fog, _shadowVp, _params, _fogColor, _shadow, _sun, _tint, _diff, _dirt, _light, _shadowMap, _roofMask, _roofMaskTex, _refl, _reflTex, _normal, _shadowObj, _night, _nightTex, _nightIn, _nightMask;
    // nuit (OpenFDGame.Night.cs) : carte des lumières, x = 1 en marche, y z = 1 / taille de la carte ; Bright : sans la nuit (repères)
    private Vector4 _nightOn;
    public bool Bright;

    private const string Vs = @"
uniform vec4 vs_uniforms_vec4[14];
uniform vec4 posFixup;
attribute vec4 vs_v0;
attribute vec4 vs_v1;
attribute vec4 vs_v2;
attribute vec4 vs_v3;
attribute vec4 vs_v4;
varying vec4 vTex0;
varying vec4 vTex1;
varying vec4 vShadow;
varying vec4 vNormal;
varying vec4 vWorld;
varying vec4 vRefl;
void main()
{
    vec4 p = vec4(vs_v0.xyz, 1.0);
    gl_Position = vec4(dot(p, vs_uniforms_vec4[0]), dot(p, vs_uniforms_vec4[1]), dot(p, vs_uniforms_vec4[2]), dot(p, vs_uniforms_vec4[3]));
    vec4 w = vec4(dot(p, vs_uniforms_vec4[4]), dot(p, vs_uniforms_vec4[5]), dot(p, vs_uniforms_vec4[6]), 1.0);
    float d = length(w.xyz - vs_uniforms_vec4[8].xyz);
    float fog = clamp((d - vs_uniforms_vec4[9].x) / max(1.0, vs_uniforms_vec4[9].y - vs_uniforms_vec4[9].x), 0.0, 1.0);
    vShadow = vec4(dot(w, vs_uniforms_vec4[10]), dot(w, vs_uniforms_vec4[11]), dot(w, vs_uniforms_vec4[12]), dot(w, vs_uniforms_vec4[13]));
    vTex0 = vec4(vs_v1.xy, vs_v2.xy);
    vTex1 = vec4(vs_v3.xy, fog, 0.0);
    vWorld = w;
    vNormal = vec4(dot(vs_v4.xyz, vs_uniforms_vec4[4].xyz), dot(vs_v4.xyz, vs_uniforms_vec4[5].xyz), dot(vs_v4.xyz, vs_uniforms_vec4[6].xyz), 0.0);
    // reflet (vitres) : direction du regard réfléchie sur la surface (FD2ReflectionBuilding.fx)
    vRefl = vec4(reflect(normalize(w.xyz - vs_uniforms_vec4[8].xyz), normalize(vNormal.xyz + vec3(0.0, 0.0, 1e-5))), 0.0);" + GlslEffect.PosFixup + @"
}
";

    private const string Ps = @"
uniform vec4 ps_uniforms_vec4[8];
uniform sampler2D ps_s0;
uniform sampler2D ps_s1;
uniform sampler2D ps_s2;
uniform sampler2D ps_s3;
uniform sampler2D ps_s4;
uniform samplerCube ps_s5;
uniform sampler2D ps_s6;
uniform sampler2D ps_s7;
uniform sampler2D ps_s8;
uniform sampler2D ps_s9;
uniform sampler2D ps_s10;
varying vec4 vTex0;
varying vec4 vTex1;
varying vec4 vShadow;
varying vec4 vNormal;
varying vec4 vWorld;
varying vec4 vRefl;
" + NormalMapEffect.Perturb + NightLight + @"
void main()
{
    // toit par pièce : la carte des pièces découvertes (une case de grille par texel) efface le toit au-dessus
    vec4 rm = ps_uniforms_vec4[5];
    if (rm.z > 0.5 && texture2D(ps_s4, vWorld.xy * rm.xy).r > 0.5) discard;
    vec4 diff = texture2D(ps_s0, vTex0.xy);
    if (diff.a < ps_uniforms_vec4[0].y) discard;
    vec3 c = diff.rgb;
    float mode = ps_uniforms_vec4[0].z;
    if (mode > 0.5)
    {
        vec3 dirt = texture2D(ps_s1, vTex0.zw).rgb;
        if (mode < 1.5) c = mix(dirt, diff.rgb, 0.5);
        else c = diff.rgb * dirt;
    }
    // reflet du décor en 6 faces, dosé par l'alpha de la couleur (masque de brillance), avant l'éclairage précalculé
    if (ps_uniforms_vec4[6].x > 0.5) c += textureCube(ps_s5, vRefl.xyz).rgb * diff.a * ps_uniforms_vec4[6].y;
    vec3 light = vec3(1.0);
    if (ps_uniforms_vec4[0].w > 0.0) light = texture2D(ps_s2, vTex1.xy).rgb * ps_uniforms_vec4[0].w;
    // carte de normales : relief (éclairage du jeu 0,62 + 0,55 × |n · soleil|, sur la normale de la carte / sur celle de la face)
    if (ps_uniforms_vec4[6].z > 0.5)
    {
        vec3 n0 = normalize(vNormal.xyz + vec3(0.0, 0.0, 1e-5));
        vec3 n1 = PerturbNormal(n0, vWorld.xyz, vTex0.xy, texture2D(ps_s6, vTex0.xy).xyz);
        vec3 sd = ps_uniforms_vec4[3].xyz;
        light *= (0.62 + 0.55 * abs(dot(n1, sd))) / (0.62 + 0.55 * abs(dot(n0, sd)));
    }
    // ombres portées (carte de profondeur vue du soleil) : 4 échantillons pour adoucir le bord.
    // Les faces tournées vers l'ombre sont déjà sombres dans l'éclairage précalculé : on ne les assombrit pas une seconde fois.
    float shade = 0.0;
    vec4 sh = ps_uniforms_vec4[2];
    float ndl = dot(normalize(vNormal.xyz + vec3(0.0, 0.0, 1e-5)), -ps_uniforms_vec4[3].xyz);
    float facing = (ps_uniforms_vec4[3].w > 0.5) ? smoothstep(0.02, 0.2, ndl) : 1.0;
    if (sh.w > 0.5 && facing > 0.0)
    {
        vec3 s = vShadow.xyz / vShadow.w;
        vec2 uv = vec2(s.x * 0.5 + 0.5, 0.5 - s.y * 0.5);
        if (uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0 && s.z < 1.0)
        {
            // deux cartes : le décor (ps_s3), les objets et les unités (ps_s7) ; la plus proche du soleil fait l'ombre
            float t = sh.z;
            float z = s.z - sh.x;
            shade += (z > min(texture2D(ps_s3, uv + vec2(-t, -t)).r, texture2D(ps_s7, uv + vec2(-t, -t)).r)) ? 0.25 : 0.0;
            shade += (z > min(texture2D(ps_s3, uv + vec2( t, -t)).r, texture2D(ps_s7, uv + vec2( t, -t)).r)) ? 0.25 : 0.0;
            shade += (z > min(texture2D(ps_s3, uv + vec2(-t,  t)).r, texture2D(ps_s7, uv + vec2(-t,  t)).r)) ? 0.25 : 0.0;
            shade += (z > min(texture2D(ps_s3, uv + vec2( t,  t)).r, texture2D(ps_s7, uv + vec2( t,  t)).r)) ? 0.25 : 0.0;
        }
    }
    // comme le shader d'ombre du jeu (FD2Ground.fx) : dans l'ombre, 1 - éclairage précalculé, couleur par couleur
    // (mesuré sur le jeu d'origine, Mriya : l'ombre d'une voiture garde 45 % de la lumière du sol). L'ombre marque
    // surtout les endroits bien éclairés, un peu bleutée (l'éclairage du soleil est un peu jaune) ; là où l'éclairage
    // précalculé est déjà sombre (ombre déjà « cuite »), elle ne s'ajoute presque pas
    vec3 keep = vec3(1.0 - sh.y);
    if (ps_uniforms_vec4[0].w > 0.0)
        keep = clamp(1.0 - light / ps_uniforms_vec4[0].w, 0.0, 1.0);
    // nuit : teinte très sombre, plus la lumière des phares, des feux, des lampes (repères : teinte du jour)
    vec4 nt = ps_uniforms_vec4[7];
    vec3 tint = nt.x > 1.5 ? vec3(1.0) : ps_uniforms_vec4[4].rgb;
    vec3 col = c * light * ps_uniforms_vec4[0].x * tint * mix(vec3(1.0), keep, shade * facing);
    if (nt.x > 0.5 && nt.x < 1.5)
        col += c * NightAt(ps_s8, ps_s9, ps_s10, nt, vWorld.xyz, normalize(vNormal.xyz + vec3(0.0, 0.0, 1e-5)));
    gl_FragColor = vec4(mix(col, ps_uniforms_vec4[1].rgb, vTex1.z), 1.0);
}
";

    public SceneEffect(GraphicsDevice gd)
    {
        Fx = GlslEffect.Create(gd, Vs, Ps, new[]
            {
                new GlslEffect.Param("WorldViewProj", 4, true), new GlslEffect.Param("World", 4, true), new GlslEffect.Param("Eye", 1, true),
                new GlslEffect.Param("Fog", 1, true), new GlslEffect.Param("ShadowViewProj", 4, true),
                new GlslEffect.Param("Params", 1, false), new GlslEffect.Param("FogColor", 1, false), new GlslEffect.Param("Shadow", 1, false), new GlslEffect.Param("SunDir", 1, false), new GlslEffect.Param("Tint", 1, false),
                new GlslEffect.Param("RoofMask", 1, false), new GlslEffect.Param("Refl", 1, false), new GlslEffect.Param("Night", 1, false),
            },
            new[] { "DiffTex", "DirtTex", "LightTex", "ShadowMap", "RoofMaskTex", "ReflCube", "NormalTex", "ShadowMapObj", "NightTex@8", "NightInTex@9", "NightMaskTex@10" },
            new[] { ("vs_v0", VertexElementUsage.Position, 0), ("vs_v1", VertexElementUsage.TextureCoordinate, 0), ("vs_v2", VertexElementUsage.TextureCoordinate, 1), ("vs_v3", VertexElementUsage.TextureCoordinate, 2), ("vs_v4", VertexElementUsage.Normal, 0) }, "Scene");
        EffectParameterCollection p = Fx.Parameters;
        _wvp = p["WorldViewProj"];
        _world = p["World"];
        _eye = p["Eye"];
        _fog = p["Fog"];
        _shadowVp = p["ShadowViewProj"];
        _params = p["Params"];
        _fogColor = p["FogColor"];
        _shadow = p["Shadow"];
        _sun = p["SunDir"];
        _tint = p["Tint"];
        _diff = p["DiffTex"];
        _dirt = p["DirtTex"];
        _light = p["LightTex"];
        _shadowMap = p["ShadowMap"];
        _roofMask = p["RoofMask"];
        _roofMaskTex = p["RoofMaskTex"];
        _refl = p["Refl"];
        _reflTex = p["ReflCube"];
        _normal = p["NormalTex"];
        _shadowObj = p["ShadowMapObj"];
        _night = p["Night"];
        _nightTex = p["NightTex"];
        _nightIn = p["NightInTex"];
        _nightMask = p["NightMaskTex"];
        _nightTex.SetValue(Tex.White);
        _nightIn.SetValue(Tex.White);
        _nightMask.SetValue(Tex.White);
        _shadowObj.SetValue(Tex.White);
        _roofMaskTex.SetValue(Tex.White);
        _normal.SetValue(Tex.White);
    }

    /// <summary>
    /// Carte des pièces découvertes (un texel par case de grille, rouge = toit effacé) appliquée aux toits ;
    /// null : pas de masque. cell : taille d'une case de grille ; w, h : taille de la grille.
    /// </summary>
    public void SetRoofMask(Texture2D? mask, float cell, int w, int h)
    {
        _roofMaskTex.SetValue(mask ?? Tex.White);
        _roofMask.SetValue(mask != null ? new Vector4(1f / (cell * w), 1f / (cell * h), 1, 0) : Vector4.Zero);
    }

    /// <summary>
    /// Lumière de la nuit au point p (normale n) : deux cartes vues de dessus, celle des lumières du dehors (unité 8) et celle
    /// du dedans (unité 9) ; la carte du dedans (unité 10, une case de grille par texel) dit laquelle prendre, lue un peu
    /// devant la surface : la face extérieure d'un mur n'est pas éclairée par les lampes de la pièce derrière, ni le sol d'une
    /// pièce par un lampadaire de la rue. Couleur × 2 (1,4 au plus), éteinte au-dessus de la hauteur écrite dans l'alpha
    /// (de −2000 à 8000) ; nt.yz : 1 / taille de la carte.
    /// </summary>
    public const string NightLight = @"
vec3 NightOne(vec4 l, float z)
{
    float top = l.a * 10000.0 - 2000.0;
    return l.rgb * 2.0 * clamp((top - z) / 150.0, 0.0, 1.0);
}
vec3 NightAt(sampler2D outTex, sampler2D inTex, sampler2D mask, vec4 nt, vec3 p, vec3 n)
{
    vec2 uv = p.xy * nt.yz;
    float inside = step(0.5, texture2D(mask, (p.xy + n.xy * 150.0) * nt.yz).r);
    vec3 l = mix(NightOne(texture2D(outTex, uv), p.z), NightOne(texture2D(inTex, uv), p.z), inside);
    // plusieurs lumières qui se croisent (pompiers groupés) : pas plus claires que le plein jour
    return min(l, vec3(1.4));
}
";

    /// <summary>Nuit : cartes des lumières du dehors et du dedans, carte du dedans (null : le jour), taille du monde couvert.</summary>
    public void SetNight(Texture2D? map, Texture2D? inside, Texture2D? mask, float width, float height)
    {
        _nightIn.SetValue(inside ?? Tex.White);
        _nightMask.SetValue(mask ?? Tex.White);
        _nightTex.SetValue(map ?? Tex.White);
        _nightOn = map != null ? new Vector4(1, 1f / width, 1f / height, 0) : Vector4.Zero;
        _night.SetValue(_nightOn);
    }

    private Matrix _vp;
    /// <param name="tint">teinte de l'éclairage (blanc le jour ; plus sombre et bleutée la nuit)</param>
    public void SetFrame(Matrix viewProj, Vector3 eye, float fogStart, float fogEnd, Vector3 fogColor, Vector3 tint)
    {
        _tint.SetValue(new Vector4(tint, 1));
        _vp = viewProj;
        _eye.SetValue(new Vector4(eye, 1));
        _fog.SetValue(new Vector4(fogStart, fogEnd, 0, 0));
        _fogColor.SetValue(new Vector4(fogColor, 1));
        _shadow.SetValue(Vector4.Zero);
    }

    /// <summary>
    /// Carte d'ombres du soleil (null : pas d'ombres). opacity : part de lumière retirée dans l'ombre, sur les surfaces
    /// sans éclairage précalculé (sur les autres, l'ombre dépend de cet éclairage, comme dans le jeu).
    /// </summary>
    /// <param name="objects">carte d'ombres des objets et des unités (null : tout est dans map)</param>
    public void SetShadow(Texture2D? map, Texture2D? objects, Matrix lightViewProj, float opacity, float bias, Vector3 sunDir)
    {
        _sun.SetValue(new Vector4(sunDir, 1));
        _shadowMap.SetValue(map ?? Tex.White);
        _shadowObj.SetValue(objects ?? Tex.White);
        _shadowVp.SetValue(lightViewProj);
        _shadow.SetValue(map != null ? new Vector4(bias, opacity, 0.7f / map.Width, 1) : Vector4.Zero);
    }

    /// <param name="lightScale">multiplicateur de l'éclairage précalculé (FD2_LIGHT du soleil : 2 le jour à London, 1,1 la nuit à Fireworks)</param>
    /// <param name="cube">décor de reflet (vitres) ; null : pas de reflet. empty : décor noir à lier sinon (OpenGL)</param>
    /// <param name="normal">carte de normales de la couleur (« &lt;texture&gt;_normal ») ; null : aucune</param>
    public void Set(Matrix world, Texture2D? diff, Texture2D? dirt, Texture2D? light, int mode, bool alpha, float bright, float lightScale, TextureCube? cube, TextureCube empty, Texture2D? normal = null)
    {
        _reflTex.SetValue(cube ?? empty);
        _normal.SetValue(normal ?? Tex.White);
        _refl.SetValue(new Vector4(cube != null ? 1 : 0, 1, normal != null ? 1 : 0, 0));
        _wvp.SetValue(world * _vp);
        _world.SetValue(world);
        _diff.SetValue(diff ?? Tex.White);
        _dirt.SetValue(dirt ?? Tex.White);
        _light.SetValue(light ?? Tex.White);
        _params.SetValue(new Vector4(bright, alpha ? 0.4f : -1f, dirt != null ? mode : ModePlain, light != null ? lightScale : 0));
        _night.SetValue(Bright && _nightOn.X > 0 ? new Vector4(2, 0, 0, 0) : _nightOn);
    }
}
