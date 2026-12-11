// SceneEffect (decor : sol, batiments), version DirectX : voir SceneEffect.cs
#include "Common.hlsli"

cbuffer VsConst : register(b0) { float4 vs_uniforms_vec4[14]; };
cbuffer PsConst : register(b0) { float4 ps_uniforms_vec4[8]; };
Texture2D DiffTex : register(t0);
Texture2D DirtTex : register(t1);
Texture2D LightTex : register(t2);
Texture2D ShadowMap : register(t3);
Texture2D RoofMaskTex : register(t4);
TextureCube ReflCube : register(t5);
Texture2D NormalTex : register(t6);
Texture2D ShadowMapObj : register(t7);
Texture2D NightTex : register(t8);
Texture2D NightInTex : register(t9);
Texture2D NightMaskTex : register(t10);
SamplerState DiffS : register(s0);
SamplerState DirtS : register(s1);
SamplerState LightS : register(s2);
SamplerState ShadowS : register(s3);
SamplerState RoofMaskS : register(s4);
SamplerState ReflS : register(s5);
SamplerState NormalS : register(s6);
SamplerState ShadowObjS : register(s7);
SamplerState NightS : register(s8);
SamplerState NightInS : register(s9);
SamplerState NightMaskS : register(s10);

struct VsIn
{
    float4 v0 : POSITION0;
    float4 v1 : TEXCOORD0;
    float4 v2 : TEXCOORD1;
    float4 v3 : TEXCOORD2;
    float4 v4 : NORMAL0;
};

struct VsOut
{
    float4 pos : SV_Position;
    float4 vTex0 : TEXCOORD0;
    float4 vTex1 : TEXCOORD1;
    float4 vShadow : TEXCOORD2;
    float4 vNormal : TEXCOORD3;
    float4 vWorld : TEXCOORD4;
    float4 vRefl : TEXCOORD5;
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
    o.vTex0 = float4(i.v1.xy, i.v2.xy);
    o.vTex1 = float4(i.v3.xy, fog, 0.0);
    o.vWorld = w;
    o.vNormal = float4(dot(i.v4.xyz, vs_uniforms_vec4[4].xyz), dot(i.v4.xyz, vs_uniforms_vec4[5].xyz), dot(i.v4.xyz, vs_uniforms_vec4[6].xyz), 0.0);
    o.vRefl = float4(reflect(normalize(w.xyz - vs_uniforms_vec4[8].xyz), normalize(o.vNormal.xyz + float3(0.0, 0.0, 1e-5))), 0.0);
    return o;
}

float4 PSMain(VsOut i) : SV_Target0
{
    // toit par piece : la carte des pieces decouvertes efface le toit au-dessus
    float4 rm = ps_uniforms_vec4[5];
    float roof = RoofMaskTex.SampleLevel(RoofMaskS, i.vWorld.xy * rm.xy, 0).r;
    if (rm.z > 0.5 && roof > 0.5)
        discard;
    float4 diff = DiffTex.Sample(DiffS, i.vTex0.xy);
    if (diff.a < ps_uniforms_vec4[0].y)
        discard;
    float3 c = diff.rgb;
    float mode = ps_uniforms_vec4[0].z;
    float3 dirt = DirtTex.Sample(DirtS, i.vTex0.zw).rgb;
    if (mode > 0.5)
        c = mode < 1.5 ? lerp(dirt, diff.rgb, 0.5) : diff.rgb * dirt;
    // reflet du decor en 6 faces (lu hors branche ; decor noir quand il n'y en a pas)
    float3 refl = ReflCube.Sample(ReflS, i.vRefl.xyz).rgb;
    if (ps_uniforms_vec4[6].x > 0.5)
        c += refl * diff.a * ps_uniforms_vec4[6].y;
    float3 light = float3(1.0, 1.0, 1.0);
    float3 baked = LightTex.Sample(LightS, i.vTex1.xy).rgb;
    if (ps_uniforms_vec4[0].w > 0.0)
        light = baked * ps_uniforms_vec4[0].w;
    // carte de normales : relief (calcule hors branche : derivees d'ecran)
    float3 n0 = normalize(i.vNormal.xyz + float3(0.0, 0.0, 1e-5));
    float3 n1 = PerturbNormal(n0, i.vWorld.xyz, i.vTex0.xy, NormalTex.Sample(NormalS, i.vTex0.xy).xyz);
    if (ps_uniforms_vec4[6].z > 0.5)
    {
        float3 sd = ps_uniforms_vec4[3].xyz;
        light *= (0.62 + 0.55 * abs(dot(n1, sd))) / (0.62 + 0.55 * abs(dot(n0, sd)));
    }
    // ombres portees : 4 echantillons, deux cartes (decor, objets et unites)
    float shade = 0.0;
    float4 sh = ps_uniforms_vec4[2];
    float ndl = dot(n0, -ps_uniforms_vec4[3].xyz);
    float facing = (ps_uniforms_vec4[3].w > 0.5) ? smoothstep(0.02, 0.2, ndl) : 1.0;
    if (sh.w > 0.5 && facing > 0.0)
    {
        float3 s = i.vShadow.xyz / i.vShadow.w;
        float2 uv = float2(s.x * 0.5 + 0.5, 0.5 - s.y * 0.5);
        if (uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0 && s.z < 1.0)
        {
            float t = sh.z;
            float z = s.z - sh.x;
            shade += (z > min(ShadowMap.SampleLevel(ShadowS, uv + float2(-t, -t), 0).r, ShadowMapObj.SampleLevel(ShadowObjS, uv + float2(-t, -t), 0).r)) ? 0.25 : 0.0;
            shade += (z > min(ShadowMap.SampleLevel(ShadowS, uv + float2( t, -t), 0).r, ShadowMapObj.SampleLevel(ShadowObjS, uv + float2( t, -t), 0).r)) ? 0.25 : 0.0;
            shade += (z > min(ShadowMap.SampleLevel(ShadowS, uv + float2(-t,  t), 0).r, ShadowMapObj.SampleLevel(ShadowObjS, uv + float2(-t,  t), 0).r)) ? 0.25 : 0.0;
            shade += (z > min(ShadowMap.SampleLevel(ShadowS, uv + float2( t,  t), 0).r, ShadowMapObj.SampleLevel(ShadowObjS, uv + float2( t,  t), 0).r)) ? 0.25 : 0.0;
        }
    }
    float3 keep = (1.0 - sh.y).xxx;
    if (ps_uniforms_vec4[0].w > 0.0)
        keep = saturate(1.0 - light / ps_uniforms_vec4[0].w);
    float4 nt = ps_uniforms_vec4[7];
    float3 tint = nt.x > 1.5 ? float3(1.0, 1.0, 1.0) : ps_uniforms_vec4[4].rgb;
    float3 col = c * light * ps_uniforms_vec4[0].x * tint * lerp(float3(1.0, 1.0, 1.0), keep, shade * facing);
    if (nt.x > 0.5 && nt.x < 1.5)
        col += c * NightAt(NightTex, NightInTex, NightMaskTex, NightS, NightInS, NightMaskS, nt, i.vWorld.xyz, n0);
    return float4(lerp(col, ps_uniforms_vec4[1].rgb, i.vTex1.z), 1.0);
}
