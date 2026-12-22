using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using BCCL.Core.App;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageToolsCapture
{
    private CancellationTokenSource? imageDelay, videoDelay;
    private Task? imageTask, videoTask;
    private ScreenRecording? recording;
    private bool paused, selectingTarget;

    public PageToolsCapture()
    {
        InitializeComponent();
        ImageSettings.Initialize(false);
        VideoSettings.Initialize(true);
        CaptureSettings.EnableKeyboardClick(Screenshot, BeginScreenshot);
        CaptureSettings.EnableKeyboardClick(Start, BeginRecording);
        CaptureSettings.EnableKeyboardClick(Stop, StopRecording);
        CaptureSettings.EnableKeyboardClick(Pause, TogglePause);
        Stop.LabText.TextWrapping = Pause.LabText.TextWrapping = TextWrapping.Wrap;
        Stop.LabText.TextAlignment = Pause.LabText.TextAlignment = TextAlignment.Center;
    }

    private void ScreenshotClick(object sender, MouseButtonEventArgs e) => BeginScreenshot();

    private void BeginScreenshot() => BeginScreenshot(Window.GetWindow(this), false);

    private void BeginScreenshot(Window owner, bool fromHotkey)
    {
        if (!selectingTarget && imageTask is not { IsCompleted: false }) imageTask = TakeScreenshot(owner, fromHotkey);
    }

    private async Task TakeScreenshot(Window owner, bool fromHotkey)
    {
        Screenshot.IsEnabled = ImageSettings.IsEnabled = false;
        var restoreWindow = (WindowState?)null;
        var temporary = (string?)null;
        using var delay = new CancellationTokenSource();
        imageDelay = delay;
        try
        {
            if (!TryRead(ImageSettings, out var folder, out var wait)) return;
            var hideLauncher = ImageSettings.HideLauncherWindow;
            var showPointer = ImageSettings.ShowPointer;
            var excludedWindow = hideLauncher ? new WindowInteropHelper(owner).Handle : 0;
            var target = SelectTarget(owner, ImageSettings.Mode, fromHotkey, excludedWindow);
            if (target is null) return;
            var (width, height) = ImageSettings.OutputSize;
            await Task.Delay(wait, delay.Token);
            if (hideLauncher && owner.WindowState != WindowState.Minimized)
            {
                restoreWindow = owner.WindowState;
                owner.WindowState = WindowState.Minimized;
            }
            await Task.Delay(120, delay.Token);
            Directory.CreateDirectory(folder);
            temporary = CaptureFiles.Temporary(folder, ".png");
            await Task.Run(() =>
            {
                using var capture = new DesktopCapture(target, width, height, showPointer);
                capture.SavePng(temporary);
            });
            CaptureFiles.NotifySaved(CaptureFiles.Commit(temporary, folder, ".png"));
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        catch (Exception error) { ShowError(error); }
        finally
        {
            if (restoreWindow is { } state && owner.WindowState == WindowState.Minimized) owner.WindowState = state;
            imageDelay = null;
            Screenshot.IsEnabled = ImageSettings.IsEnabled = true;
            CaptureFiles.RemoveTemporary(temporary);
        }
    }

    private void StartClick(object sender, MouseButtonEventArgs e) => BeginRecording();

    private void BeginRecording() => BeginRecording(Window.GetWindow(this), false);

    private void BeginRecording(Window owner, bool fromHotkey)
    {
        if (!selectingTarget && videoTask is not { IsCompleted: false }) videoTask = RecordScreen(owner, fromHotkey);
    }

    internal void HandleHotkey(Window owner, bool isRecording)
    {
        if (selectingTarget) return;
        if (!isRecording) BeginScreenshot(owner, true);
        else if (videoTask is not { IsCompleted: false }) BeginRecording(owner, true);
        else if (Stop.IsEnabled) StopRecording();
    }

    private CaptureTarget? SelectTarget(Window owner, CaptureMode mode, bool fromHotkey, nint excludedWindow = 0)
    {
        selectingTarget = true;
        try { return CapturePicker.Select(owner, mode, fromHotkey, excludedWindow); }
        finally { selectingTarget = false; }
    }

    private async Task RecordScreen(Window owner, bool fromHotkey)
    {
        VideoSettings.IsEnabled = false;
        var temporary = (string?)null;
        WindowState? restoreWindow = null;
        using var delay = new CancellationTokenSource();
        videoDelay = delay;
        try
        {
            if (!TryRead(VideoSettings, out var folder, out var wait)) return;
            var hideLauncher = VideoSettings.HideLauncherWindow;
            var excludedWindow = hideLauncher ? new WindowInteropHelper(owner).Handle : 0;
            var target = SelectTarget(owner, VideoSettings.Mode, fromHotkey, excludedWindow);
            if (target is null) return;
            var (width, height) = VideoSettings.OutputSize;
            var rate = VideoSettings.Fps;
            ShowRecordingButtons("Tools.Capture.Waiting", canPause: false);
            await Task.Delay(wait, delay.Token);
            if (hideLauncher && owner.WindowState != WindowState.Minimized)
            {
                restoreWindow = owner.WindowState;
                owner.WindowState = WindowState.Minimized;
            }
            await Task.Delay(110, delay.Token);
            Directory.CreateDirectory(folder);
            temporary = CaptureFiles.Temporary(folder, ".mp4");
            recording = new ScreenRecording(target, width, height, rate, temporary,
                VideoSettings.ShowPointer, VideoSettings.RecordMicrophone);
            if (await recording.Started && Stop.IsEnabled) ShowRecordingButtons("Tools.Capture.Recording", canPause: true);
            if (await recording.Completion) CaptureFiles.NotifySaved(CaptureFiles.Commit(temporary, folder, ".mp4"), recording);
            if (recording.MicrophoneFailure is { } audioError) ShowError(audioError);
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        catch (Exception error) { ShowError(error); }
        finally
        {
            if (restoreWindow is { } state && owner.WindowState == WindowState.Minimized) owner.WindowState = state;
            recording = null;
            videoDelay = null;
            paused = false;
            VideoSettings.IsEnabled = true;
            ActiveButtons.Visibility = RecordingStatus.Visibility = Visibility.Collapsed;
            Start.Visibility = Visibility.Visible;
            Animate(Start);
            CaptureFiles.RemoveTemporary(temporary);
        }
    }

    private void ShowRecordingButtons(string status, bool canPause)
    {
        Stop.IsEnabled = true;
        Pause.IsEnabled = canPause;
        Pause.SetResourceReference(MyButton.TextProperty, "Tools.Capture.Pause");
        Start.Visibility = Visibility.Collapsed;
        ActiveButtons.Visibility = RecordingStatus.Visibility = Visibility.Visible;
        RecordingStatus.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, status);
        Animate(ActiveButtons);
    }

    private void PauseClick(object sender, MouseButtonEventArgs e) => TogglePause();

    private void TogglePause()
    {
        if (recording is null) return;
        paused = !paused;
        recording.Pause(paused);
        Pause.SetResourceReference(MyButton.TextProperty, paused ? "Tools.Capture.Start" : "Tools.Capture.Pause");
        RecordingStatus.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
            paused ? "Tools.Capture.Paused" : "Tools.Capture.Recording");
        Animate(Pause);
    }

    private void StopClick(object sender, MouseButtonEventArgs e) => StopRecording();

    private void StopRecording()
    {
        if (recording is null) videoDelay?.Cancel();
        else
        {
            recording.Stop();
            Stop.IsEnabled = Pause.IsEnabled = false;
            RecordingStatus.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Tools.Capture.Finishing");
        }
    }

    internal Task FinishAsync()
    {
        imageDelay?.Cancel();
        StopRecording();
        return Task.WhenAll(imageTask ?? Task.CompletedTask, videoTask ?? Task.CompletedTask);
    }

    private static bool TryRead(CaptureSettings settings, out string folder, out TimeSpan wait)
    {
        folder = "";
        if (!settings.TryGetDelay(out wait))
        {
            HintService.Hint(Lang.Text("Tools.Capture.InvalidDelay"), HintType.Error);
            return false;
        }
        try { folder = settings.GetFolder(); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            HintService.Hint(Lang.Text("Tools.Capture.InvalidFolder"), HintType.Error);
            return false;
        }
        settings.PersistFolder();
        return true;
    }

    private static void ShowError(Exception error)
    {
        ModBase.Log(error, "[Capture] Media capture failed", ModBase.LogLevel.Debug);
        var message = error switch
        {
            CaptureQualityUnavailableException quality => Lang.Text("Tools.Capture.ExactQualityUnavailable", quality.Width, quality.Height),
            CaptureGpuUnavailableException => Lang.Text("Tools.Capture.GpuUnavailable"),
            CaptureEncoderUnavailableException => Lang.Text("Tools.Capture.EncoderUnavailable"),
            CaptureMicrophoneUnavailableException => Lang.Text("Tools.Capture.MicrophoneUnavailable"),
            CaptureUnavailableException => Lang.Text("Tools.Capture.TargetUnavailable"),
            _ => Lang.Text("Tools.Capture.Failed")
        };
        HintService.Hint(message, HintType.Error);
    }

    private static void Animate(UIElement element)
    {
        if (Config.Debug.AnimationSpeed >= 30 || !SystemParameters.ClientAreaAnimation) return;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(150))
        { FillBehavior = FillBehavior.Stop });
    }
}
