using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static BCCL.Multiplayer.Original.MCTierEmbeddedSession;

namespace BCCL.Multiplayer.Original;

/// <summary>Hosts MCTier's own WebView window; no launcher recreation of its UI or protocols.</summary>
internal sealed class MCTierWindowHost : HwndHost
{
    private static readonly TimeSpan InitialPaintTime = TimeSpan.FromMilliseconds(240);
    private const uint WorkspaceVisibilityChanged = 0x8000 + 0x4D;
    private const uint WallpaperClock = 0x8000 + 0x4E;
    private readonly DispatcherTimer timer;
    private readonly MCTierWindowHost? coordinator;
    private MCTierWindowHost? detachedSurface;
    private nint container;
    private nint attached;
    private DateTime started;
    private long paintStarted;
    private (int X, int Y, int Width, int Height) lastContainerPosition;
    private (int Width, int Height) lastPosition;
    private Rect bounds;
    private bool workspaceActive;
    private bool frameReady;
    private bool canAttachBeforeReady = true;
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public event Action<string?>? StatusChanged;
    internal event Action<bool>? DetachRequested;
    internal bool HasPreparedFrame => frameReady && attached != 0 && Native.IsWindow(attached);
    internal bool IsSharing => attached != 0 && Native.GetProp(attached, "BCCL_WORKSPACE_SHARING") == 1;

    public MCTierWindowHost(MCTierWindowHost? coordinator = null)
    {
        this.coordinator = coordinator;
        Focusable = true;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Background,
            (_, _) => Attach(), Dispatcher);
        timer.Stop();
        IsVisibleChanged += (_, _) => UpdateWorkspaceVisibility();
    }

    internal void RestoreInputFocus() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => FocusWebView()));

    private bool FocusWebView()
    {
        var owner = coordinator ?? this;
        var webView = owner.attached;
        if (!owner.frameReady || !(owner.detachedSurface is not null || owner.workspaceActive) ||
            (owner.detachedSurface ?? owner) != this || container == 0 || webView == 0 ||
            Native.GetAncestor(webView, 1) != container ||
            Native.GetAncestor(container, 2) != Native.GetForegroundWindow())
            return false;

        // The Tauri HWND handles WM_SETFOCUS by giving focus to its WebView2 controller.
        // Focusing the controller through its host also preserves normal IME processing.
        if (!Native.IsChild(webView, Native.GetFocus()))
            Native.SetFocus(webView);
        var focus = Native.GetFocus();
        return focus == webView || Native.IsChild(webView, focus);
    }

    protected override bool TabIntoCore(TraversalRequest request) => FocusWebView();

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // STATIC paints its caption before MCTier attaches; diagnostic text here
        // otherwise flashes as visible English text on the first page opening.
        container = Native.CreateWindowEx(0, "static", string.Empty,
            0x50000000 | 0x02000000, -32000, -32000, 1, 1, parent.Handle, 0, 0, 0);
        if (container == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        started = DateTime.UtcNow;
        try
        {
            if (coordinator is null)
            {
                timer.Start();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Attach));
            }
        }
        catch (Exception error) { StatusChanged?.Invoke(error.Message); }
        return new HandleRef(this, container);
    }

    private void Attach()
    {
        if (container == 0) return;
        var window = Current.FindWindow();
        if (window == 0)
        {
            if (attached != 0 && !Current.Running)
            {
                frameReady = false;
                PositionContainer();
                StatusChanged?.Invoke("联机组件已关闭，点击重新打开即可继续使用。");
                timer.Stop();
            }
            else if (Current.Running && (DateTime.UtcNow - started).TotalSeconds > 40)
                StatusChanged?.Invoke("联机组件仍在启动，请稍候。日志位于 LocalAppData/com.bccl.mctier.embedded/mctier.log。");
            return;
        }
        var rendererReady = Native.GetProp(window, "BCCL_WORKSPACE_READY") == 1;
        if (attached != window)
        {
            if (bounds.Width < 2 || bounds.Height < 2 ||
                (!rendererReady && (!canAttachBeforeReady || !HasBrowserWindow(window)))) return;
            frameReady = false;
            timer.Interval = TimeSpan.FromMilliseconds(30);
            Native.ShowWindow(window, 0);
            var style = Native.GetWindowLong(window, -16).ToInt64();
            Native.SetWindowLong(window, -16, (nint)((style & ~0x80CF0000L) | 0x40000000L));
            var extendedStyle = Native.GetWindowLong(window, -20).ToInt64();
            Native.SetWindowLong(window, -20, (nint)(extendedStyle & ~0x00040308L));
            Marshal.SetLastPInvokeError(0);
            Native.SetParent(window, container);
            var error = Marshal.GetLastWin32Error();
            if (error != 0)
            {
                Native.SetWindowLong(window, -16, (nint)style);
                Native.SetWindowLong(window, -20, (nint)extendedStyle);
                if (!rendererReady)
                {
                    canAttachBeforeReady = false;
                    return;
                }
                var failure = new System.ComponentModel.Win32Exception(error);
                firstFrame.TrySetException(new InvalidOperationException($"无法内嵌联机窗口：{failure.Message}", failure));
                timer.Stop();
                return;
            }
            attached = window;
            // The embedded surface has no independent non-client frame or DWM outline.
            var disabled = 1;
            Native.DwmSetWindowAttribute(window, 2, ref disabled, sizeof(int));
            Native.DwmSetWindowAttribute(window, 33, ref disabled, sizeof(int));
            var noBorder = unchecked((int)0xFFFFFFFE);
            Native.DwmSetWindowAttribute(window, 34, ref noBorder, sizeof(int));
            PositionContainer();
            // Paint at the final size outside the viewport while React finishes loading.
            Fit(frameChanged: true, show: true);
            paintStarted = Stopwatch.GetTimestamp();
        }
        if (!frameReady || detachedSurface is not null || (workspaceActive && IsVisible)) Fit();
        if (!frameReady && rendererReady && Stopwatch.GetElapsedTime(paintStarted) >= InitialPaintTime)
            FinishFirstFrame();
        if (frameReady)
        {
            // Reuse the host's 200 ms maintenance tick. No file writes or frame capture.
            if ((detachedSurface is not null || (workspaceActive && IsVisible)) && LiquidGlassTheme.IsEnabled &&
                LiquidGlassTheme.EffectiveTransparency > 0 && ModMain.frmMain?.VideoBack is { Source: not null })
            {
                var timestamp = ModVideoBack.IsPlaying ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0;
                Native.PostMessage(window, WallpaperClock, (nint)ModVideoBack.Position.TotalMilliseconds, (nint)timestamp);
            }
            var request = Native.RemoveProp(window, "BCCL_WORKSPACE_DETACH_REQUEST");
            if (request != 0) DetachRequested?.Invoke(request == 1);
        }
    }

    private static bool HasBrowserWindow(nint window)
    {
        var webView = Native.FindWindowEx(window, 0, "WRY_WEBVIEW", null);
        return webView != 0 && Native.FindWindowEx(webView, 0, "Chrome_WidgetWin_0", null) != 0;
    }

    internal Task PrepareFrameAsync()
    {
        // Startup has already observed the readiness flag, so don't wait for the maintenance timer.
        Attach();
        return firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    internal void StopPreparing() => timer.Stop();

    private void FinishFirstFrame()
    {
        frameReady = true;
        timer.Interval = TimeSpan.FromMilliseconds(200);
        ModBase.Log($"[Multiplayer] 原生界面已预绘制：{bounds.Width:0}x{bounds.Height:0}", ModBase.LogLevel.Debug);
        UpdateWorkspaceVisibility();
        firstFrame.TrySetResult();
        StatusChanged?.Invoke(null);
    }

    internal void SetWorkspaceActive(bool value)
    {
        if (workspaceActive == value) return;
        workspaceActive = value;
        UpdateWorkspaceVisibility();
    }

    internal bool SetDetachedSurface(MCTierWindowHost? surface)
    {
        var destination = surface?.container ?? container;
        if (surface is not null && (attached == 0 || destination == 0)) return false;
        var frameChanged = false;
        if (attached != 0 && Native.IsWindow(attached))
        {
            Marshal.SetLastPInvokeError(0);
            Native.SetParent(attached, destination);
            var error = Marshal.GetLastPInvokeError();
            // WebView's window library can change WS_CHILD while handling a resize.
            // Verify the actual parent when changing hosts, even if Win32 reports an error.
            if (destination == 0 ? error != 0 : Native.GetAncestor(attached, 1) != destination)
            {
                ModBase.Log($"[Multiplayer] 无法切换联机窗口（Win32 {error}）", ModBase.LogLevel.Debug);
                return false;
            }
            if (destination != 0)
            {
                var style = Native.GetWindowLong(attached, -16).ToInt64();
                var childStyle = (style & ~0x80CF0000L) | 0x40000000L;
                frameChanged = childStyle != style;
                if (frameChanged) Native.SetWindowLong(attached, -16, (nint)childStyle);
            }
            if (surface is null) Native.RemoveProp(attached, "BCCL_WORKSPACE_DETACHED");
            else Native.SetProp(attached, "BCCL_WORKSPACE_DETACHED", 1);
        }
        detachedSurface = surface;
        lastPosition = default;
        surface?.PositionContainer();
        if (frameChanged) Fit(frameChanged: true);
        UpdateWorkspaceVisibility();
        return true;
    }

    private void PositionContainer()
    {
        if (container == 0) return;
        var width = Math.Max(1, (int)Math.Ceiling(bounds.Width));
        var height = Math.Max(1, (int)Math.Ceiling(bounds.Height));
        var visible = IsVisible && (coordinator is not null ||
            (detachedSurface is null && workspaceActive && frameReady));
        var position = (X: visible ? (int)bounds.X : -width - 16,
            Y: visible ? (int)bounds.Y : -height - 16, Width: width, Height: height);
        if (position == lastContainerPosition) return;
        var flags = 0x14u;
        // Revealing a prepainted surface moves it into view at the same size.
        if (width == lastContainerPosition.Width && height == lastContainerPosition.Height) flags |= 0x01u;
        if (Native.SetWindowPos(container, 0, position.X, position.Y, width, height, flags))
            lastContainerPosition = position;
    }

    private void Fit(bool frameChanged = false, bool show = false)
    {
        var parent = detachedSurface?.container ?? container;
        if (attached == 0 || parent == 0 || !Native.GetClientRect(parent, out var rect)) return;
        var position = (Width: Math.Max(1, rect.Right), Height: Math.Max(1, rect.Bottom));
        // Mini-window commands can resize the child without changing the WPF
        // viewport. The cached target alone cannot prove that it still fits.
        if (!frameChanged && !show && position == lastPosition && Native.GetWindowRect(attached, out var actual))
        {
            Native.MapWindowPoints(0, parent, ref actual, 2);
            if (actual.Left == 0 && actual.Top == 0 &&
                actual.Right == position.Width && actual.Bottom == position.Height) return;
        }
        var flags = 0x14u;
        if (frameChanged) flags |= 0x20u;
        if (show) flags |= 0x40u;
        if (Native.SetWindowPos(attached, 0, 0, 0, position.Width, position.Height, flags))
            lastPosition = position;
    }

    private void UpdateWorkspaceVisibility()
    {
        var visible = frameReady && (detachedSurface is not null || (workspaceActive && IsVisible));
        var revealing = visible && attached != 0 && Native.GetProp(attached, "BCCL_WORKSPACE_ACTIVE") != 1;
        // The parked child is already shown. Leave its WebView surface alone when only the container moves.
        Fit(show: revealing && !Native.IsWindowVisible(attached));
        PositionContainer();
        if (attached == 0) return;
        if (!visible)
        {
            if (Native.RemoveProp(attached, "BCCL_WORKSPACE_ACTIVE") != 0)
                Native.PostMessage(attached, WorkspaceVisibilityChanged, 0, 0);
            return;
        }
        if (!revealing) return;
        Native.SetProp(attached, "BCCL_WORKSPACE_ACTIVE", 1);
        Native.PostMessage(attached, WorkspaceVisibilityChanged, 0, 0);
        ModBase.Log($"[Multiplayer] 显示联机界面：({bounds.X:0},{bounds.Y:0}) {bounds.Width:0}x{bounds.Height:0}", ModBase.LogLevel.Debug);
    }

    protected override void OnWindowPositionChanged(Rect bounds)
    {
        // This surface never follows the animated page's margins/transforms.
        // Its permanent parent is the full workspace viewport.
        this.bounds = bounds;
        PositionContainer();
        (coordinator ?? this).Fit();
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x07)
        {
            // Wait for WPF to finish activation, and don't take focus back from a title bar button.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (hwnd == container && Native.GetFocus() == hwnd) FocusWebView();
            }));
        }
        // HwndHost's default WM_WINDOWPOSCHANGING rewrites every SetWindowPos
        // back to its WPF layout slot. Our permanent host explicitly owns both
        // its parked and active rectangles in PositionContainer instead.
        if (msg == 0x46) { handled = true; return 0; }
        // The native container must never paint the system's stock white/black surface.
        if (msg == 0x14) { PaintBackground(wParam); handled = true; return 1; }
        if (msg == 0xF)
        {
            var dc = Native.BeginPaint(hwnd, out var paint);
            try { PaintBackground(dc); }
            finally { Native.EndPaint(hwnd, ref paint); }
            handled = true;
            return 0;
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    private void PaintBackground(nint dc)
    {
        if (dc == 0 || container == 0 || !Native.GetClientRect(container, out var rect)) return;
        var color = MCTierAppearance.BackgroundColor;
        var brush = Native.CreateSolidBrush((uint)(color.R | color.G << 8 | color.B << 16));
        try { Native.FillRect(dc, ref rect, brush); }
        finally { Native.DeleteObject(brush); }
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        lastContainerPosition = default;
        lastPosition = default;
        timer.Stop();
        firstFrame.TrySetCanceled();
        if (attached != 0 && Native.IsWindow(attached))
        {
            // Never let destruction of the WPF page destroy the room process's main window.
            Native.ShowWindow(attached, 0);
            Native.RemoveProp(attached, "BCCL_WORKSPACE_ACTIVE");
            Native.SetParent(attached, 0);
            var style = Native.GetWindowLong(attached, -16).ToInt64();
            Native.SetWindowLong(attached, -16, (nint)((style & ~0x40000000L) | 0x80000000L));
        }
        attached = 0;
        Native.DestroyWindow(window.Handle);
        container = 0;
    }
}
