using BlurCast.Core.Services;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace BlurCast.Core.Graphics;

/// <summary>
/// Minimal GPU blit used by the Windows Graphics Capture backend. WGC frame textures on the
/// tested NVIDIA/HDR configuration could not be copied with CopyResource/CopySubresourceRegion
/// (GPU TDR), but drawing from them with a shader works. The caller owns the source view and
/// must keep it alive until the command has been submitted.
/// </summary>
public sealed class GpuBlitter : IDisposable
{
    private readonly GpuContext _gpu;
    private readonly VertexShader _vertexShader;
    private readonly PixelShader _pixelShader;
    private readonly SamplerState _sampler;
    private readonly RasterizerState _rasterizer;
    private bool _disposed;

    public GpuBlitter(GpuContext gpu)
    {
        _gpu = gpu;
        const string shader = """
            struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            Texture2D Source : register(t0);
            SamplerState LinearClamp : register(s0);
            VSOut VSMain(uint id : SV_VertexID)
            {
                VSOut o;
                float2 p = float2((id << 1) & 2, id & 2);
                o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
                o.uv = p;
                return o;
            }
            float4 PSPresent(VSOut i) : SV_Target
            {
                return float4(Source.Sample(LinearClamp, i.uv).rgb, 1.0);
            }
            """;
        using (var bc = (ShaderBytecode)ShaderBytecode.Compile(shader, "VSMain", "vs_5_0", ShaderFlags.OptimizationLevel3))
            _vertexShader = new VertexShader(gpu.Device, bc);
        using (var bc = (ShaderBytecode)ShaderBytecode.Compile(shader, "PSPresent", "ps_5_0", ShaderFlags.OptimizationLevel3))
            _pixelShader = new PixelShader(gpu.Device, bc);
        _sampler = new SamplerState(gpu.Device, new SamplerStateDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            BorderColor = Color.Black,
            ComparisonFunction = Comparison.Never,
            MinimumLod = 0,
            MaximumLod = float.MaxValue
        });
        _rasterizer = new RasterizerState(gpu.Device, new RasterizerStateDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            IsDepthClipEnabled = false,
            IsMultisampleEnabled = false,
            IsAntialiasedLineEnabled = false,
            IsScissorEnabled = false
        });
        AppLog.Info("GPU blitter ready for Windows Graphics Capture frames.");
    }

    public void Blit(ShaderResourceView source, Texture2D target)
    {
        if (_disposed) return;
        var ctx = _gpu.Context;
        var width = target.Description.Width;
        var height = target.Description.Height;
        using var rtv = new RenderTargetView(_gpu.Device, target);
        ctx.OutputMerger.SetRenderTargets(rtv);
        ctx.OutputMerger.SetDepthStencilState(null);
        ctx.Rasterizer.State = _rasterizer;
        ctx.Rasterizer.SetViewport(new ViewportF(0, 0, width, height, 0f, 1f));
        ctx.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
        ctx.VertexShader.Set(_vertexShader);
        ctx.PixelShader.Set(_pixelShader);
        ctx.PixelShader.SetSampler(0, _sampler);
        ctx.PixelShader.SetShaderResource(0, source);
        ctx.Draw(3, 0);
        ctx.PixelShader.SetShaderResource(0, null);
        ctx.OutputMerger.SetRenderTargets((RenderTargetView?)null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vertexShader.Dispose();
        _pixelShader.Dispose();
        _sampler.Dispose();
        _rasterizer.Dispose();
    }
}
