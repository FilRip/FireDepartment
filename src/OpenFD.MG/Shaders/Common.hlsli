// Fonctions communes des effets de la scene, version DirectX (HLSL) des chaines GLSL de NormalMapEffect.Perturb et
// SceneEffect.NightLight : memes calculs (voir leurs commentaires). Compile par fxc (projet OpenFD.UWP).

// Normale de la carte (texel rgb) passee dans le repere de la surface (methode " cotangent frame ", derivees d'ecran)
float3 PerturbNormal(float3 n, float3 p, float2 uv, float3 texel)
{
    float3 m = texel * 2.0 - 1.0;
    m.y = -m.y;
    float3 dp1 = ddx(p);
    float3 dp2 = ddy(p);
    float2 duv1 = ddx(uv);
    float2 duv2 = ddy(uv);
    float3 dp2perp = cross(dp2, n);
    float3 dp1perp = cross(n, dp1);
    float3 t = dp2perp * duv1.x + dp1perp * duv2.x;
    float3 b = dp2perp * duv1.y + dp1perp * duv2.y;
    float len = max(dot(t, t), dot(b, b));
    if (len < 1e-20)
        return n;
    float inv = rsqrt(len);
    return normalize(t * inv * m.x + b * inv * m.y + n * m.z);
}

// lumiere de la nuit : voir SceneEffect.NightLight
float3 NightOne(float4 l, float z)
{
    float top = l.a * 10000.0 - 2000.0;
    return l.rgb * 2.0 * saturate((top - z) / 150.0);
}

float3 NightAt(Texture2D outTex, Texture2D inTex, Texture2D maskTex, SamplerState outS, SamplerState inS, SamplerState maskS, float4 nt, float3 p, float3 n)
{
    float2 uv = p.xy * nt.yz;
    float inside = step(0.5, maskTex.SampleLevel(maskS, (p.xy + n.xy * 150.0) * nt.yz, 0).r);
    float3 l = lerp(NightOne(outTex.SampleLevel(outS, uv, 0), p.z), NightOne(inTex.SampleLevel(inS, uv, 0), p.z), inside);
    return min(l, float3(1.4, 1.4, 1.4));
}
