using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BlurCast.App.Rendering;
using BlurCast.App.ViewModels;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.Views;

public partial class StreamWindow : Window
{
    private readonly PowerManager _power;
    private readonly SettingsService _settings;
    private readonly StreamWindowViewModel _viewModel;
    private readonly DispatcherTimer _renderTimer;
    private D3D11SwapChainHost? _swapChainHost;
    private OutputInfo? _pendingOutput;
    private bool _subscribed;
    private bool _presentDirty;
    private int _presentFailures;

    public StreamWindow(PowerManager power, SettingsService settings)
    {
        _power = power;
        _settings = settings;
        InitializeComponent();
        _viewModel = new StreamWindowViewModel(power, settings);
        DataContext = _viewModel;
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _renderTimer.Tick += OnRenderTick;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => _presentDirty = true;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    /// <summary>Set by the app during shutdown so the window can really close.</summary>
    public bool AllowClose { get; set; }

    public event EventHandler? ClosedByUser;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowUtilities.ApplyDarkWindowFrame(hwnd);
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
            _swapChainHost = new D3D11SwapChainHost(gpu, texture);
            VideoArea.Children.Add(_swapChainHost);
            _viewModel.IsAttached = true;
            _presentDirty = true;
            _presentFailures = 0;
            _power.RequestRender();
            _renderTimer.Start();
            AppLog.Info("Stream Window attached to D3D11 swap chain.");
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
        _viewModel.IsAttached = false;
    }

    private void OnOutputReleased(object? sender, EventArgs e)
    {
        DetachOutput();
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        if (_swapChainHost is null) return;
        try
        {
            var rendered = _power.RenderFrame();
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

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (AllowClose) return;

        // Closing the stream window must never leave an invisible capture running.
        e.Cancel = true;
        Hide();
        DetachOutput();
        _power.Stop("Stream Window closed; capture stopped and resources released.");
        ClosedByUser?.Invoke(this, EventArgs.Empty);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        UnsubscribePower();
        DetachOutput();
        _viewModel.Shutdown();
    }

    public void Shutdown()
    {
        AllowClose = true;
        UnsubscribePower();
        DetachOutput();
        _viewModel.Shutdown();
        Close();
    }
}

