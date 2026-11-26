using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SysMonitor.App.Services;
using SysMonitor.App.ViewModels;
using SysMonitor.Core.Models;

namespace SysMonitor.App.Windows;

public partial class MiniMonitorWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;

    private readonly IMiniMonitorController _controller;
    private readonly MiniMonitorViewModel _viewModel;
    private CancellationTokenSource? _boundsDebounceCts;
    private bool _applyingConfig;
    private bool _allowForceClose;
    private bool _pendingClickThrough;

    public MiniMonitorWindow(MiniMonitorViewModel viewModel, IMiniMonitorController controller)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _controller = controller;
        DataContext = viewModel;

        SourceInitialized += (_, _) => SetNativeClickThrough(_pendingClickThrough);
        LocationChanged += (_, _) => DebouncePersistBounds();
        SizeChanged += (_, _) => DebouncePersistBounds();
    }

    public void AllowForceClose() => _allowForceClose = true;

    public void ApplyConfig(MiniMonitorConfig cfg)
    {
        _applyingConfig = true;
        try
        {
            _pendingClickThrough = cfg.ClickThrough;
            SetNativeClickThrough(cfg.ClickThrough);

            ResizeMode = cfg.CompactMode ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
            Width = cfg.Width;

            if (cfg.CompactMode)
            {
                Height = 40;
                SizeToContent = SizeToContent.Manual;
            }
            else
            {
                SizeToContent = SizeToContent.Height;
            }

            var work = SystemParameters.WorkArea;
            double targetLeft = cfg.Left < 0 ? work.Right - cfg.Width - 18 : cfg.Left;
            double targetTop = cfg.Top < 0 ? work.Top + 18 : cfg.Top;

            double minX = SystemParameters.VirtualScreenLeft;
            double maxX = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Math.Max(80, Width);
            double minY = SystemParameters.VirtualScreenTop;
            double maxY = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

            Left = Math.Clamp(targetLeft, minX, Math.Max(minX, maxX));
            Top = Math.Clamp(targetTop, minY, Math.Max(minY, maxY));
        }
        finally
        {
            _applyingConfig = false;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowForceClose)
        {
            e.Cancel = true;
            _ = _controller.UpdateConfigAsync(_controller.CurrentConfig with { IsEnabled = false });
            return;
        }

        base.OnClosing(e);
    }

    private void OnWindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_controller.CurrentConfig.ClickThrough)
            return;

        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnWindowMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_controller.CurrentConfig.ClickThrough)
            return;

        _viewModel.OpenMainDashboardCommand.Execute(null);
    }

    private void DebouncePersistBounds()
    {
        if (_applyingConfig || !IsVisible)
            return;

        _boundsDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _boundsDebounceCts = cts;

        double left = Left;
        double top = Top;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, cts.Token).ConfigureAwait(false);
                var curr = _controller.CurrentConfig;
                if (Math.Abs(curr.Left - left) < 1 &&
                    Math.Abs(curr.Top - top) < 1 &&
                    Math.Abs(curr.Width - width) < 1)
                {
                    return;
                }

                await _controller.UpdateConfigAsync(curr with
                {
                    Left = left,
                    Top = top,
                    Width = width,
                    Height = curr.CompactMode ? curr.Height : height
                }, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer move/resize event.
            }
        }, cts.Token);
    }

    private void SetNativeClickThrough(bool enabled)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        nint style = GetWindowLongAuto(hwnd, GwlExStyle);
        if (enabled)
            style |= WsExTransparent | WsExLayered;
        else
            style &= ~WsExTransparent;

        SetWindowLongAuto(hwnd, GwlExStyle, style);
    }

    private static nint GetWindowLongAuto(IntPtr hwnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, nIndex) : GetWindowLong32(hwnd, nIndex);

    private static nint SetWindowLongAuto(IntPtr hwnd, int nIndex, nint newValue)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, nIndex, newValue) : SetWindowLong32(hwnd, nIndex, newValue);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr64(IntPtr hWnd, int nIndex, nint dwNewLong);
}
