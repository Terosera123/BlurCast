using System.Runtime.InteropServices;
using BlurCast.Core.Models;
using BlurCast.Core.Services;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device11 = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using ResourceOptionFlags = SharpDX.Direct3D11.ResourceOptionFlags;
using ResourceUsage = SharpDX.Direct3D11.ResourceUsage;
using ShaderResourceView = SharpDX.Direct3D11.ShaderResourceView;

namespace BlurCast.Core.Graphics;

/// <summary>
/// GPU blur pipeline. All image processing happens on the graphics card:
/// 1) downsample the captured BGRA texture to half resolution,
/// 2) run two separable Gaussian blur iterations,
/// 3) composite sharp and blurred images with an animated mix value,
/// 4) write into a shared texture that WPF's D3DImage can present via Direct3D 9Ex.
/// Nothing is encoded, uploaded or sent anywhere.
/// </summary>
public sealed class BlurService : IDisposable
{
    private const int ConstantFloatCount = 4; // float2 texel size + step + mix
    private const int ConstantBufferSize = ConstantFloatCount * sizeof(float);

    private readonly GpuContext _gpu;
    private readonly VertexShader _vertexShader;
    private readonly PixelShader _downsampleShader;
    private readonly PixelShader _blurShader;
    private readonly PixelShader _compositeShader;
    private readonly SamplerState _sampler;
    private readonly RasterizerState _rasterizer;
    private readonly Buffer[] _constantBuffers = new Buffer[6];
    private readonly object _stateLock = new();

    private Texture2D _halfA;
    private Texture2D _halfB;
    private Texture2D _output;
    private RenderTargetView _halfARtv;
    private RenderTargetView _halfBRtv;
    private RenderTargetView _outputRtv;
    private ShaderResourceView _halfASrv;
    private ShaderResourceView _halfBSrv;
    private ShaderResourceView? _sourceSrv;
    private IntPtr _sourcePointer;
    private float _currentMix;
    private float _targetMix;
    private double _lastRenderSeconds;
    private bool _disposed;

    public BlurService(GpuContext gpu, int width, int height)
    {
        _gpu = gpu;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Capture size must be positive.");

        Width = width;
        Height = height;
        HalfWidth = Math.Max(1, (width + 1) / 2);
        HalfHeight = Math.Max(1, (height + 1) / 2);

        var vsResult = ShaderBytecode.Compile(ShaderSources.Hlsl, "VSMain", "vs_5_0", ShaderFlags.OptimizationLevel3);
        using (var bytecode = (ShaderBytecode)vsResult)
            _vertexShader = new VertexShader(Device, bytecode);

        using (var bytecode = (ShaderBytecode)ShaderBytecode.Compile(ShaderSources.Hlsl, "DownsamplePS", "ps_5_0", ShaderFlags.OptimizationLevel3))
            _downsampleShader = new PixelShader(Device, bytecode);
        using (var bytecode = (ShaderBytecode)ShaderBytecode.Compile(ShaderSources.Hlsl, "BlurPS", "ps_5_0", ShaderFlags.OptimizationLevel3))
            _blurShader = new PixelShader(Device, bytecode);
        using (var bytecode = (ShaderBytecode)ShaderBytecode.Compile(ShaderSources.Hlsl, "CompositePS", "ps_5_0", ShaderFlags.OptimizationLevel3))
            _compositeShader = new PixelShader(Device, bytecode);

        _sampler = new SamplerState(Device, new SamplerStateDescription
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

        _rasterizer = new RasterizerState(Device, new RasterizerStateDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            IsDepthClipEnabled = false,
            IsMultisampleEnabled = false,
            IsAntialiasedLineEnabled = false,
            IsScissorEnabled = false
        });

        for (var i = 0; i < _constantBuffers.Length; i++)
        {
            _constantBuffers[i] = new Buffer(Device, new BufferDescription
            {
                SizeInBytes = ConstantBufferSize,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CpuAccessFlags = CpuAccessFlags.Write,
                OptionFlags = ResourceOptionFlags.None,
                StructureByteStride = 0
            });
        }

        var halfDesc = new Texture2DDescription
        {
            Width = HalfWidth,
            Height = HalfHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.None
        };
        _halfA = new Texture2D(Device, halfDesc);
        _halfB = new Texture2D(Device, halfDesc);
        _halfARtv = new RenderTargetView(Device, _halfA);
        _halfBRtv = new RenderTargetView(Device, _halfB);
        _halfASrv = new ShaderResourceView(Device, _halfA);
        _halfBSrv = new ShaderResourceView(Device, _halfB);

        var outputDesc = new Texture2DDescription
        {
            Width = Width,
            Height = Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.Shared
        };
        _output = new Texture2D(Device, outputDesc);
        _outputRtv = new RenderTargetView(Device, _output);
        using (var shared = _output.QueryInterface<SharpDX.DXGI.Resource>())
            SharedHandle = shared.SharedHandle;

        _lastRenderSeconds = 0;
        AppLog.Info($"GPU blur pipeline ready: {Width}x{Height}, half-res {HalfWidth}x{HalfHeight}, shared handle 0x{SharedHandle:X}.");
    }

    public int Width { get; }
    public int Height { get; }
    public int HalfWidth { get; }
    public int HalfHeight { get; }
    public IntPtr SharedHandle { get; }
    public OutputInfo OutputInfo => new(Width, Height, SharedHandle);
    public Texture2D? OutputTexture => _output;

    public float CurrentBlur => Volatile.Read(ref _currentMix);
    public float TargetMix
    {
        get { lock (_stateLock) return _targetMix; }
    }
    public bool IsAnimating => MathF.Abs(TargetMix - CurrentBlur) > 0.0025f;
    public int EffectiveBlurPercent => (int)MathF.Round(CurrentBlur * 100f);

    private Device11 Device => _gpu.Device;
    private DeviceContext Context => _gpu.Context;

    public void SetBlurState(bool enabled, int intensityPercent)
    {
        var target = enabled ? Math.Clamp(intensityPercent, 0, 100) / 100f : 0f;
        lock (_stateLock) _targetMix = target;
    }

    /// <summary>Used by F11: the privacy effect must be instantaneous, not animated.</summary>
    public void SnapToTarget()
    {
        lock (_stateLock)
        {
            _currentMix = _targetMix;
            _lastRenderSeconds = 0;
        }
    }

    public void Render(Texture2D source, double elapsedSeconds)
    {
        if (_disposed) return;
        if (source is null) return;

        double dt;
        lock (_stateLock)
        {
            dt = _lastRenderSeconds <= 0 ? 1.0 / 60.0 : Math.Clamp(elapsedSeconds - _lastRenderSeconds, 0.0, 0.1);
            _lastRenderSeconds = elapsedSeconds;

            var target = _targetMix;
            if (MathF.Abs(target - _currentMix) < 0.0015f)
            {
                _currentMix = target;
            }
            else
            {
                // Critically damped approach: quick, but still a smooth visual transition.
                var factor = 1f - MathF.Exp((float)(-dt * 11.0));
                _currentMix += (target - _currentMix) * factor;
            }
        }

        var mix = _currentMix;
        lock (_gpu.Gate)
        {
            _gpu.ThrowIfDeviceRemoved();
            EnsureSourceView(source);
            var sourceSrv = _sourceSrv!;

            if (mix <= 0.0008f)
            {
                // Sharp output: still use the composite shader so a dynamic capture texture or a
                // shared display surface never has to be a CopyResource destination/source.
                WriteConstants(5, new Vector2(1f / Width, 1f / Height), 1f, 0f);
                DrawComposite(sourceSrv, sourceSrv);
                Context.Flush();
                return;
            }

            var step = 0.8f + 5.0f * mix;
            var sourceW = source.Description.Width;
            var sourceH = source.Description.Height;

            // 1. Downsample full-res source into half-res A.
            WriteConstants(0, new Vector2(1f / sourceW, 1f / sourceH), 1f, mix);
            Draw(_downsampleShader, sourceSrv, _halfARtv, HalfWidth, HalfHeight, 0);

            // 2. Horizontal Gaussian pass into B.
            WriteConstants(1, new Vector2(1f / HalfWidth, 0f), step, mix);
            Draw(_blurShader, _halfASrv, _halfBRtv, HalfWidth, HalfHeight, 1);

            // 3. Vertical Gaussian pass back into A.
            WriteConstants(2, new Vector2(0f, 1f / HalfHeight), step, mix);
            Draw(_blurShader, _halfBSrv, _halfARtv, HalfWidth, HalfHeight, 2);

            // 4/5. A second iteration widens the effective radius for strong privacy.
            WriteConstants(1, new Vector2(1f / HalfWidth, 0f), step, mix);
            Draw(_blurShader, _halfASrv, _halfBRtv, HalfWidth, HalfHeight, 1);
            WriteConstants(2, new Vector2(0f, 1f / HalfHeight), step, mix);
            Draw(_blurShader, _halfBSrv, _halfARtv, HalfWidth, HalfHeight, 2);

            // 6. Composite sharp + blurred into the shared output texture.
            WriteConstants(5, new Vector2(1f / Width, 1f / Height), step, mix);
            DrawComposite(sourceSrv, _halfASrv);
            Context.Flush();
        }
    }

    private void DrawComposite(ShaderResourceView sharp, ShaderResourceView blurred)
    {
        Context.OutputMerger.SetRenderTargets(_outputRtv);
        Context.OutputMerger.SetDepthStencilState(null);
        Context.Rasterizer.State = _rasterizer;
        Context.Rasterizer.SetViewport(new ViewportF(0, 0, Width, Height, 0f, 1f));
        Context.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
        Context.VertexShader.Set(_vertexShader);
        Context.PixelShader.Set(_compositeShader);
        Context.PixelShader.SetConstantBuffer(0, _constantBuffers[5]);
        Context.PixelShader.SetSampler(0, _sampler);
        Context.PixelShader.SetShaderResource(0, sharp);
        Context.PixelShader.SetShaderResource(1, blurred);
        Context.Draw(3, 0);
        Context.PixelShader.SetShaderResource(0, null);
        Context.PixelShader.SetShaderResource(1, null);
    }

    /// <summary>Reads back the latest rendered output. Used by the automated capture/blur self-test.</summary>
    public byte[] ReadOutputBgra()
    {
        lock (_gpu.Gate)
        {
            _gpu.ThrowIfDeviceRemoved();
            using var staging = new Texture2D(Device, new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read,
                OptionFlags = ResourceOptionFlags.None
            });
            Context.CopyResource(_output, staging);
            var box = Context.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                var result = new byte[Width * Height * 4];
                unsafe
                {
                    var src = (byte*)box.DataPointer;
                    for (var y = 0; y < Height; y++)
                    {
                        Marshal.Copy((IntPtr)(src + y * box.RowPitch), result, y * Width * 4, Width * 4);
                    }
                }
                return result;
            }
            finally
            {
                Context.UnmapSubresource(staging, 0);
            }
        }
    }

    /// <summary>Reads back the half-resolution blur chain for diagnostics.</summary>
    public byte[] ReadHalfBgra()
    {
        lock (_gpu.Gate)
        {
            _gpu.ThrowIfDeviceRemoved();
            using var staging = new Texture2D(Device, new Texture2DDescription
            {
                Width = HalfWidth,
                Height = HalfHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read,
                OptionFlags = ResourceOptionFlags.None
            });
            Context.CopyResource(_halfA, staging);
            var box = Context.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                var result = new byte[HalfWidth * HalfHeight * 4];
                unsafe
                {
                    var src = (byte*)box.DataPointer;
                    for (var y = 0; y < HalfHeight; y++)
                        Marshal.Copy((IntPtr)(src + y * box.RowPitch), result, y * HalfWidth * 4, HalfWidth * 4);
                }
                return result;
            }
            finally
            {
                Context.UnmapSubresource(staging, 0);
            }
        }
    }

    private void EnsureSourceView(Texture2D source)
    {
        if (_sourceSrv is not null && _sourcePointer == source.NativePointer) return;
        _sourceSrv?.Dispose();
        _sourcePointer = source.NativePointer;
        _sourceSrv = new ShaderResourceView(Device, source);
    }

    private void Draw(PixelShader shader, ShaderResourceView source, RenderTargetView target, int width, int height, int paramSlot)
    {
        Context.OutputMerger.SetRenderTargets(target);
        Context.OutputMerger.SetDepthStencilState(null);
        Context.Rasterizer.State = _rasterizer;
        Context.Rasterizer.SetViewport(new ViewportF(0, 0, width, height, 0f, 1f));
        Context.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
        Context.VertexShader.Set(_vertexShader);
        Context.PixelShader.Set(shader);
        Context.PixelShader.SetConstantBuffer(0, _constantBuffers[paramSlot]);
        Context.PixelShader.SetSampler(0, _sampler);
        Context.PixelShader.SetShaderResource(0, source);
        Context.Draw(3, 0);
        Context.PixelShader.SetShaderResource(0, null);
    }

    private void WriteConstants(int slot, Vector2 texelSize, float step, float mix)
    {
        var box = Context.MapSubresource(_constantBuffers[slot], 0, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            unsafe
            {
                var ptr = (float*)box.DataPointer;
                ptr[0] = texelSize.X;
                ptr[1] = texelSize.Y;
                ptr[2] = step;
                ptr[3] = mix;
            }
        }
        finally
        {
            Context.UnmapSubresource(_constantBuffers[slot], 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_gpu.Gate)
        {
            try { Context.OutputMerger.SetRenderTargets((RenderTargetView?)null); } catch { /* ignore */ }
            _sourceSrv?.Dispose();
            _halfASrv.Dispose();
            _halfBSrv.Dispose();
            _halfARtv.Dispose();
            _halfBRtv.Dispose();
            _outputRtv.Dispose();
            _halfA.Dispose();
            _halfB.Dispose();
            _output.Dispose();
            foreach (var buffer in _constantBuffers) buffer.Dispose();
            _rasterizer.Dispose();
            _sampler.Dispose();
            _downsampleShader.Dispose();
            _blurShader.Dispose();
            _compositeShader.Dispose();
            _vertexShader.Dispose();
        }
        AppLog.Info("GPU blur pipeline disposed.");
    }
}





