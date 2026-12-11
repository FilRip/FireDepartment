// ReflectionEffect (reflets), version DirectX : voir ReflectionEffect.cs
cbuffer VsConst : register(b0) { float4 vs_uniforms_vec4[13]; };
cbuffer PsConst : register(b0) { float4 ps_uniforms_vec4[1]; };
Texture2D DiffTex : register(t0);
Texture2D EnvTex : register(t1);
TextureCube CubeTex : register(t2);
SamplerState DiffS : register(s0);
SamplerState EnvS : register(s1);
SamplerState CubeS : register(s2);

struct VsIn
{
    float4 v0 : POSITION0;
    float4 v1 : NORMAL0;
    float4 v2 : TEXCOORD0;
};

struct VsOut
{
    float4 pos : SV_Position;
    float4 vTex : TEXCOORD0;
    float4 vRefl : TEXCOORD1;
    float4 vViewNormal : TEXCOORD2;
};

VsOut VSMain(VsIn i)
{
    VsOut o;
    float4 p = float4(i.v0.xyz, 1.0);
    o.pos = float4(dot(p, vs_uniforms_vec4[0]), dot(p, vs_uniforms_vec4[1]), dot(p, vs_uniforms_vec4[2]), dot(p, vs_uniforms_vec4[3]));
    float3 w = float3(dot(p, vs_uniforms_vec4[4]), dot(p, vs_uniforms_vec4[5]), dot(p, vs_uniforms_vec4[6]));
    float3 n = normalize(float3(dot(i.v1.xyz, vs_uniforms_vec4[4].xyz), dot(i.v1.xyz, vs_uniforms_vec4[5].xyz), dot(i.v1.xyz, vs_uniforms_vec4[6].xyz)) + float3(0.0, 0.0, 1e-5));
    o.vRefl = float4(reflect(normalize(w - vs_uniforms_vec4[12].xyz), n), 0.0);
    o.vViewNormal = float4(dot(n, vs_uniforms_vec4[8].xyz), dot(n, vs_uniforms_vec4[9].xyz), dot(n, vs_uniforms_vec4[10].xyz), 0.0);
    o.vTex = float4(i.v2.xy, 0.0, 0.0);
    return o;
}

float4 PSMain(VsOut i) : SV_Target0
{
    float mask = DiffTex.Sample(DiffS, i.vTex.xy).a;
    // les deux lus, puis le bon garde (pas de lecture de texture dans une branche)
    float3 cube = CubeTex.Sample(CubeS, i.vRefl.xyz).rgb;
    float3 env = EnvTex.Sample(EnvS, normalize(i.vViewNormal.xyz).xy * 0.5 + 0.5).rgb;
    float3 r = ps_uniforms_vec4[0].x > 0.5 ? cube : env;
    return float4(r * mask * ps_uniforms_vec4[0].y, 1.0);
}
