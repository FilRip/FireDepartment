// NormalMapEffect (objets, vehicules, personnages), version DirectX : voir NormalMapEffect.cs
#include "Common.hlsli"

cbuffer VsConst : register(b0) { float4 vs_uniforms_vec4[14]; };
cbuffer PsConst : register(b0) { float4 ps_uniforms_vec4[9]; };
Texture2D DiffTex : register(t0);
Texture2D NormalTex : register(t1);
Texture2D ShadowMap : register(t2);
Texture2D NightTex : register(t8);
Texture2D NightInTex : register(t9);
Texture2D NightMaskTex : register(t10);
SamplerState DiffS : register(s0);
SamplerState NormalS : register(s1);
SamplerState ShadowS : register(s2);
SamplerState NightS : register(s8);
SamplerState NightInS : register(s9);
SamplerState NightMaskS : register(s10);

struct VsIn
{
    float4 v0 : POSITION0;
    float4 v1 : NORMAL0;
    float4 v2 : TEXCOORD0;
};

struct VsOut
{
    float4 pos : SV_Position;
    float4 vTex0 : TEXCOORD0;
    float4 vNormal : TEXCOORD1;
    float4 vWorld : TEXCOORD2;
    float4 vShadow : TEXCOORD3;
};

VsOut VSMain(VsIn i)
{
    VsOut o;
    float4 p = float4(i.v0.xyz, 1.0);
    o.pos = float4(dot(p, vs_uniforms_vec4[0]), dot(p, vs_uniforms_vec4[1]), dot(p, vs_uniforms_vec4[2]), dot(p, vs_uniforms_vec4[3]));
    float4 w = float4(dot(p, vs_uniforms_vec4[4]), dot(p, vs_uniforms_vec4[5]), dot(p, vs_uniforms_vec4[6]), 1.0);
    float d = length(w.xyz - vs_uniforms_vec4[8].xyz);
    float fog = saturate((d - vs_uniforms_vec4[9].x) / max(1.0, vs_uniforms_vec4[9].y - vs_uniforms_vec4[9].x));
    o.vShadow = float4(dot(w, vs_uniforms_vec4[10]), dot(w, vs_uniforms_vec4[11]), dot(w, vs_uniforms_vec4[12]), dot(w, vs_uniforms_vec4[13]));
    o.vTex0 = float4(i.v2.xy, fog, 0.0);
    o.vWorld = w;
    o.vNormal = float4(dot(i.v1.xyz, vs_uniforms_vec4[4].xyz), dot(i.v1.xyz, vs_uniforms_vec4[5].xyz), dot(i.v1.xyz, vs_uniforms_vec4[6].xyz), 0.0);
    return o;
}

float4 PSMain(VsOut i) : SV_Target0
{
    float4 raw = DiffTex.Sample(DiffS, i.vTex0.xy);
    float4 diff = raw * ps_uniforms_vec4[7];
    float4 prm = ps_uniforms_vec4[6];
    if (diff.a < prm.y)
        discard;
    float3 n0 = normalize(i.vNormal.xyz + float3(0.0, 0.0, 1e-5));
    // relief : calcule hors de toute branche (derivees d'ecran), garde si la carte est la
    float3 pn = PerturbNormal(n0, i.vWorld.xyz, i.vTex0.xy, NormalTex.Sample(NormalS, i.vTex0.xy).xyz);
    float3 n = prm.x > 0.5 ? pn : n0;
    float3 sun = ps_uniforms_vec4[3].xyz;
    float3 light = ps_uniforms_vec4[0].rgb + max(dot(n, -sun), 0.0) * ps_uniforms_vec4[1].rgb + max(dot(n, sun), 0.0) * ps_uniforms_vec4[2].rgb;
    if (prm.z < 0.5)
        light = float3(1.0, 1.0, 1.0);
    float4 sh = ps_uniforms_vec4[5];
    float shade = 0.0;
    if (sh.w > 0.5)
    {
        float3 s = i.vShadow.xyz / i.vShadow.w;
        float2 uv = float2(s.x * 0.5 + 0.5, 0.5 - s.y * 0.5);
        if (uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0 && s.z < 1.0)
        {
            float t = sh.z;
            shade += (s.z - sh.x > ShadowMap.SampleLevel(ShadowS, uv + float2(-t, -t), 0).r) ? 0.25 : 0.0;
            shade += (s.z - sh.x > ShadowMap.SampleLevel(ShadowS, uv + float2( t, -t), 0).r) ? 0.25 : 0.0;
            shade += (s.z - sh.x > ShadowMap.SampleLevel(ShadowS, uv + float2(-t,  t), 0).r) ? 0.25 : 0.0;
            shade += (s.z - sh.x > ShadowMap.SampleLevel(ShadowS, uv + float2( t,  t), 0).r) ? 0.25 : 0.0;
        }
    }
    float3 col = diff.rgb * light * lerp(1.0, 1.0 - sh.y, shade);
    float4 nt = ps_uniforms_vec4[8];
    if (nt.x > 0.5 && nt.x < 1.5)
        col += raw.rgb * NightAt(NightTex, NightInTex, NightMaskTex, NightS, NightInS, NightMaskS, nt, i.vWorld.xyz, n0);
    return float4(lerp(col, ps_uniforms_vec4[4].rgb, i.vTex0.z), 1.0);
}
