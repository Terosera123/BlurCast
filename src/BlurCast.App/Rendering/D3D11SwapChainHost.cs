using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using BlurCast.Core.Services;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3D11Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using ResourceUsage = SharpDX.Direct3D11.ResourceUsage;
using ShaderResourceView = SharpDX.Direct3D11.ShaderResourceView;

namespace BlurCast.App.Rendering;

/// <summary>
/// GPU presentation through a DXGI flip/discard swap chain hosted in a child HWND inside WPF.
/// This replaces the D3D9/D3DImage interop path, which showed a stale first frame on this
/// NVIDIA/HDR configuration. HwndHost has airspace limitations, so the Stream Window keeps all
/// WPF status elements outside the video rectangle.
/// </summary>
public sealed class D3D11SwapChainHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CLIPCHILDREN = 0x02000000;

    private readonly GpuContext _gpu;
    private Texture2D? _source;
    private IntPtr _childHwnd;
    private SwapChain? _swapChain;
    private Texture2D? _backBuffer;
    private RenderTargetView? _renderTargetView;
    private VertexShader? _vertexShader;
    private PixelShader? _pixelShader;
    private SamplerState? _sampler;
    private RasterizerState? _rasterizer;
    private ShaderResourceView? _sourceView;
    private IntPtr _sourcePointer;
    private int _bufferWidth;
    private int _bufferHeight;
    private bool _disposed;

    public D3D11SwapChainHost(GpuContext gpu, Texture2D source)
    {
        _gpu = gpu;
        _source = source;
        Focusable = false;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _childHwnd = NativeMethods.CreateWindowEx(
            0,
            "static",
            string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            0, 0, 1, 1,
            hwndParent.Handle,
            IntPtr.Zero,
            NativeMethods.GetModuleHandle(null),
            IntPtr.Zero);
        AppLog.Info($"Swap-chain child HWND created: 0x{_childHwnd:X}.");
        return new HandleRef(this, _childHwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DisposeGraphics();
        if (_childHwnd != IntPtr.Zero)
        {
            NativeMethods.DestroyWindow(_childHwnd);
            _childHwnd = IntPtr.Zero;
        }
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        if (_childHwnd != IntPtr.Zero) ResizeToClient();
    }

    public bool Present(Texture2D? source)
    {
        if (_disposed) return false;
        if (source is not null) _source = source;
        if (_source is null || _childHwnd == IntPtr.Zero) return false;

        try
        {
            EnsureGraphics();
            if (_swapChain is null || _backBuffer is null || _renderTargetView is null) return false;
            if (NativeMethods.GetClientRect(_childHwnd, out var client)) ResizeToClient(client);

            var sourceWidth = _source.Description.Width;
            var sourceHeight = _source.Description.Height;
            if (sourceWidth <= 0 || sourceHeight <= 0) return false;
            if (_sourcePointer != _source.NativePointer)
            {
                _sourceView?.Dispose();
                _sourceView = new ShaderResourceView(_gpu.Device, _source);
                _sourcePointer = _source.NativePointer;
            }

            var ctx = _gpu.Context;
            ctx.ClearRenderTargetView(_renderTargetView, new Color4(0, 0, 0, 1));
            ctx.OutputMerger.SetRenderTargets(_renderTargetView);
            ctx.OutputMerger.SetDepthStencilState(null);
            ctx.Rasterizer.State = _rasterizer;
            ctx.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
            ctx.VertexShader.Set(_vertexShader);
            ctx.PixelShader.Set(_pixelShader!);
            ctx.PixelShader.SetSampler(0, _sampler);
            ctx.PixelShader.SetShaderResource(0, _sourceView);

            // Letterbox the source into the back buffer without distorting its aspect ratio.
            var targetAspect = _bufferWidth / (float)_bufferHeight;
            var sourceAspect = sourceWidth / (float)sourceHeight;
            int destWidth, destHeight;
            if (targetAspect > sourceAspect)
            {
                destHeight = _bufferHeight;
                destWidth = Math.Max(1, (int)MathF.Round(destHeight * sourceAspect));
            }
            else
            {
                destWidth = _bufferWidth;
                destHeight = Math.Max(1, (int)MathF.Round(destWidth / sourceAspect));
            }
            var x = (_bufferWidth - destWidth) / 2;
            var y = (_bufferHeight - destHeight) / 2;
            ctx.Rasterizer.SetViewport(new ViewportF(x, y, destWidth, destHeight, 0f, 1f));
            ctx.Draw(3, 0);
            ctx.PixelShader.SetShaderResource(0, null);
            ctx.Flush();
            _swapChain.Present(1, PresentFlags.None);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Swap-chain presentation failed.", ex);
            return false;
        }
    }

    private void EnsureGraphics()
    {
        if (_swapChain is not null) return;
        if (_childHwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetClientRect(_childHwnd, out var client)) return;
        var width = Math.Max(1, client.Width);
        var height = Math.Max(1, client.Height);

        using var factory = new Factory1();
        var desc = new SwapChainDescription
        {
            BufferCount = 2,
            ModeDescription = new ModeDescription(width, height, new Rational(60, 1), Format.B8G8R8A8_UNorm),
            IsWindowed = true,
            OutputHandle = _childHwnd,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.Discard,
            Usage = Usage.RenderTargetOutput,
            Flags = SwapChainFlags.None
        };
        _swapChain = new SwapChain(factory, _gpu.Device, desc);
        CreateBackBuffer();
        BuildPipeline();
        AppLog.Info($"DXGI swap chain created: {width}x{height}.");
    }

    private void BuildPipeline()
    {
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
            _vertexShader = new VertexShader(_gpu.Device, bc);
        using (var bc = (ShaderBytecode)ShaderBytecode.Compile(shader, "PSPresent", "ps_5_0", ShaderFlags.OptimizationLevel3))
            _pixelShader = new PixelShader(_gpu.Device, bc);
        _sampler = new SamplerState(_gpu.Device, new SamplerStateDescription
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
        _rasterizer = new RasterizerState(_gpu.Device, new RasterizerStateDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            IsDepthClipEnabled = false,
            IsMultisampleEnabled = false,
            IsAntialiasedLineEnabled = false,
            IsScissorEnabled = false
        });
    }

    private void CreateBackBuffer()
    {
        if (_swapChain is null) return;
        using var back = _swapChain.GetBackBuffer<Texture2D>(0);
        _backBuffer = back.QueryInterface<Texture2D>();
        _bufferWidth = _backBuffer.Description.Width;
        _bufferHeight = _backBuffer.Description.Height;
        _renderTargetView?.Dispose();
        _renderTargetView = new RenderTargetView(_gpu.Device, _backBuffer);
    }

    private void ResizeToClient(NativeMethods.RECT? knownClient = null)
    {
        if (_swapChain is null || _childHwnd == IntPtr.Zero) return;
        NativeMethods.RECT client;
        if (knownClient is { } known) client = known;
        else if (!NativeMethods.GetClientRect(_childHwnd, out client)) return;
        var width = Math.Max(1, client.Width);
        var height = Math.Max(1, client.Height);
        if (width == _bufferWidth && height == _bufferHeight) return;
        try
        {
            _renderTargetView?.Dispose();
            _renderTargetView = null;
            _backBuffer?.Dispose();
            _backBuffer = null;
            _swapChain.ResizeBuffers(2, width, height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
            CreateBackBuffer();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Swap chain resize failed: {ex.Message}");
        }
    }

    private void DisposeGraphics()
    {
        _sourceView?.Dispose();
        _sourceView = null;
        _renderTargetView?.Dispose();
        _renderTargetView = null;
        _backBuffer?.Dispose();
        _backBuffer = null;
        _swapChain?.Dispose();
        _swapChain = null;
        _vertexShader?.Dispose();
        _vertexShader = null;
        _pixelShader?.Dispose();
        _pixelShader = null;
        _sampler?.Dispose();
        _sampler = null;
        _rasterizer?.Dispose();
        _rasterizer = null;
    }

    public new void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeGraphics();
        base.Dispose();
    }
}



