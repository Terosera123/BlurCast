namespace BlurCast.Core.Graphics;

internal static class ShaderSources
{
    /// <summary>
    /// One shader file with three pixel shaders and one full-screen vertex shader:
    /// Downsample (2x box), separable Gaussian Blur, and Composite (sharp/blurred mix).
    /// The vertex shader emits a full-screen triangle from SV_VertexID, so no vertex buffer is needed.
    /// Gaussian weights are compile-time constants (sigma = 2.4, radius = 6) to avoid constant-buffer
    /// packing surprises; only texel size, blur step and mix are supplied per draw.
    /// </summary>
    public const string Hlsl = """
        cbuffer BlurParams : register(b0)
        {
            float2 TexelSize;
            float  Step;
            float  Mix;
        };

        Texture2D Source  : register(t0);
        Texture2D Blurred : register(t1);
        SamplerState LinearClamp : register(s0);

        struct VSOut
        {
            float4 pos : SV_POSITION;
            float2 uv  : TEXCOORD0;
        };

        VSOut VSMain(uint vertexId : SV_VertexID)
        {
            VSOut o;
            float2 p = float2((vertexId << 1) & 2, vertexId & 2);
            o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
            o.uv  = p;
            return o;
        }

        float4 DownsamplePS(VSOut i) : SV_Target
        {
            float2 o = TexelSize * 0.5;
            float4 c = Source.Sample(LinearClamp, i.uv + float2(-o.x, -o.y));
            c += Source.Sample(LinearClamp, i.uv + float2( o.x, -o.y));
            c += Source.Sample(LinearClamp, i.uv + float2(-o.x,  o.y));
            c += Source.Sample(LinearClamp, i.uv + float2( o.x,  o.y));
            return c * 0.25;
        }

        float4 BlurPS(VSOut i) : SV_Target
        {
            float2 direction = TexelSize * Step;
            float4 acc = Source.Sample(LinearClamp, i.uv) * 0.16747;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 1.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 1.0)) * 0.15355;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 2.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 2.0)) * 0.11833;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 3.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 3.0)) * 0.07655;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 4.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 4.0)) * 0.04158;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 5.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 5.0)) * 0.01897;
            acc += (Source.Sample(LinearClamp, i.uv + direction * 6.0) +
                    Source.Sample(LinearClamp, i.uv - direction * 6.0)) * 0.00727;
            return acc;
        }

        float4 CompositePS(VSOut i) : SV_Target
        {
            float4 sharp = Source.Sample(LinearClamp, i.uv);
            float4 blur  = Blurred.Sample(LinearClamp, i.uv);
            float t = saturate(Mix);
            t = t * t * (3.0 - 2.0 * t);
            return float4(lerp(sharp.rgb, blur.rgb, t), 1.0);
        }
        """;
}


