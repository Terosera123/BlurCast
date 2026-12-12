using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BlurCast.App.Rendering;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.Views;

public partial class StreamWindow : Window
{
    private readonly PowerManager _power;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _renderTimer;
    private D3D11SwapChainHost? _swapChainHost;
    private OutputInfo? _pendingOutput;
    private bool _subscribed;
    private bool _presentDirty;
    private long _renderTicks;
    private int _presentFailures;

    public StreamWindow(PowerManager power, SettingsService settings)
    {
        _power = power;
        _settings = settings;
        InitializeComponent();
        _renderTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(15) };
        _renderTimer.Tick += OnRenderTick;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => _presentDirty = true;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public bool AllowClose { get; set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribePower();
        if (_pendingOutput is { } output)
        {
            _pendingOutput = null;
            AttachOutput(output);
        }
    }

    private void SubscribePower()
    {
        if (_subscribed) return;
        _power.OutputReady += OnOutputReady;
        _power.OutputReleased += OnOutputReleased;
        _subscribed = true;
    }

    private void UnsubscribePower()
    {
        if (!_subscribed) return;
        _power.OutputReady -= OnOutputReady;
        _power.OutputReleased -= OnOutputReleased;
        _subscribed = false;
    }

    private void OnOutputReady(object? sender, OutputInfo output)
    {
        if (!IsLoaded)
        {
            _pendingOutput = output;
            return;
        }
        AttachOutput(output);
    }

    private void AttachOutput(OutputInfo output)
    {
        DetachOutput();
        var gpu = _power.PresentationGpu;
        var texture = _power.OutputTexture;
        if (gpu is null || texture is null)
        {
            _power.HandlePresentationFailure("The GPU output is not available for presentation.");
            return;
        }

        try
        {
            // Match the window aspect to the captured content so Discord sees no letterbox.
            var sourceAspect = output.Width / (double)output.Height;
            var width = 1280d;
            var height = Math.Round(width / sourceAspect);
            if (height < 360) height = 360;
            if (height > 900) height = 900;
            Width = width;
            Height = height;

            _swapChainHost = new D3D11SwapChainHost(gpu, texture);
            VideoArea.Children.Add(_swapChainHost);
            _presentDirty = true;
            _presentFailures = 0;
            _power.RequestRender();
            _renderTimer.Start();
            AppLog.Info($"Render timer started: enabled={_renderTimer.IsEnabled}, interval={_renderTimer.Interval.TotalMilliseconds}.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not create the swap-chain host.", ex);
            _power.HandlePresentationFailure("Could not initialize GPU presentation.");
        }
    }

    private void DetachOutput()
    {
        _renderTimer.Stop();
        _presentDirty = false;
        if (_swapChainHost is not null)
        {
            VideoArea.Children.Remove(_swapChainHost);
            _swapChainHost.Dispose();
            _swapChainHost = null;
        }
    }

    private void OnOutputReleased(object? sender, EventArgs e) => DetachOutput();

    private void OnRenderTick(object? sender, EventArgs e)
    {
        if (_swapChainHost is null) return;
        try
        {
            var rendered = _power.RenderFrame();
            if (++_renderTicks % 60 == 0)
                AppLog.Info($"Render tick {_renderTicks}: result={rendered}, state={_power.State}, effective={_power.GetMetrics().BlurPercent}%.");
            if (rendered) _presentDirty = true;
            if (!_presentDirty) return;

            var texture = _power.OutputTexture;
            if (texture is null) return;
            if (_swapChainHost.Present(texture))
            {
                _presentDirty = false;
                _presentFailures = 0;
            }
            else
            {
                _presentFailures++;
                if (_presentFailures >= 10)
                {
                    _presentFailures = 0;
                    _power.HandlePresentationFailure("GPU presentation failed repeatedly.");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Swap-chain render tick failed.", ex);
            _power.HandlePresentationFailure("GPU presentation failed.");
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (AllowClose) return;
        e.Cancel = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        UnsubscribePower();
        DetachOutput();
    }

    public void Shutdown()
    {
        AllowClose = true;
        UnsubscribePower();
        DetachOutput();
        Close();
    }
}





