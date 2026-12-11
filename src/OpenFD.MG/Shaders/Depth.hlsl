// DepthEffect (carte d'ombres), version DirectX : voir DepthEffect.cs
cbuffer VsConst : register(b0) { float4 vs_uniforms_vec4[4]; };
cbuffer PsConst : register(b0) { float4 ps_uniforms_vec4[1]; };
Texture2D Tex : register(t0);
SamplerState TexS : register(s0);

struct VsIn
{
    float4 v0 : POSITION0;
    float4 v1 : TEXCOORD0;
};

struct VsOut
{
    float4 pos : SV_Position;
    float4 vD : TEXCOORD0;
};

VsOut VSMain(VsIn i)
{
    VsOut o;
    float4 p = float4(i.v0.xyz, 1.0);
    o.pos = float4(dot(p, vs_uniforms_vec4[0]), dot(p, vs_uniforms_vec4[1]), dot(p, vs_uniforms_vec4[2]), dot(p, vs_uniforms_vec4[3]));
    o.vD = float4(o.pos.z / o.pos.w, i.v1.xy, 0.0);
    return o;
}

float4 PSMain(VsOut i) : SV_Target0
{
    float a = Tex.Sample(TexS, i.vD.yz).a;
    if (ps_uniforms_vec4[0].x > 0.0 && a < ps_uniforms_vec4[0].x)
        discard;
    return float4(i.vD.x, i.vD.x, i.vD.x, 1.0);
}
