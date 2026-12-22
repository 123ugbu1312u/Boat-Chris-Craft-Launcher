using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using BCCL.Core.App.Localization;
using Microsoft.Win32;

namespace BCCL;

internal static class CaptureFiles
{
    public static string Temporary(string folder, string extension) => Path.Combine(folder, $".bccl-{Guid.NewGuid():N}{extension}");

    public static string Commit(string temporary, string folder, string extension)
    {
        var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var destination = Path.Combine(folder, name + extension);
        for (var i = 2; ; i++)
        {
            try { File.Move(temporary, destination); return destination; }
            catch (IOException) when (File.Exists(destination))
            {
                destination = Path.Combine(folder, $"{name}_{i.ToString(CultureInfo.InvariantCulture)}{extension}");
            }
        }
    }

    public static void NotifySaved(string path, ScreenRecording? recording = null) => HintService.HintWithActions(
        recording?.MissedRate is { } rate ? Path.GetFileName(path) + "\n" +
            Lang.Text("Tools.Capture.ExactRateUnavailable", rate.Second, rate.Fps) :
        recording is null ? Lang.Text("Tools.Capture.Saved", Path.GetFileName(path)) :
            Lang.Text("Tools.Capture.VideoSaved", Path.GetFileName(path), recording.Width, recording.Height,
                Lang.Number(recording.ActualFrameRate, "0.#")), recording?.MissedRate is null ? HintType.Success : HintType.Warning,
        new("Tools.Capture.SaveAs", () => SaveAs(path)),
        new("Tools.Capture.ShareQQ", () => Share(path, false)),
        new("Tools.Capture.ShareWeChat", () => Share(path, true)));

    private static async void SaveAs(string source)
    {
        var temporary = (string?)null;
        try
        {
            var extension = Path.GetExtension(source);
            var dialog = new SaveFileDialog
            {
                Title = Lang.Text("Tools.Capture.SaveAs"), FileName = Path.GetFileName(source),
                DefaultExt = extension, Filter = extension == ".mp4" ? "MP4 (*.mp4)|*.mp4" : "PNG (*.png)|*.png"
            };
            if (dialog.ShowDialog(ModMain.frmMain) != true || string.Equals(source, dialog.FileName, StringComparison.OrdinalIgnoreCase)) return;
            var destination = dialog.FileName;
            temporary = Temporary(Path.GetDirectoryName(destination)!, extension);
            await Task.Run(() =>
            {
                File.Copy(source, temporary);
                File.Move(temporary, destination, overwrite: true);
            });
            HintService.Hint(Lang.Text("Tools.Capture.SavedCopy", Path.GetFileName(destination)), HintType.Success);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ModBase.Log(error, "[Capture] Save As failed", ModBase.LogLevel.Debug);
            HintService.Hint(Lang.Text("Tools.Capture.Failed"), HintType.Error);
        }
        finally { RemoveTemporary(temporary); }
    }

    private static void Share(string path, bool weChat)
    {
        if (!File.Exists(path))
        {
            HintService.Hint(Lang.Text("Tools.Capture.FileMissing"), HintType.Error);
            return;
        }
        try { Clipboard.SetFileDropList(new StringCollection { path }); }
        catch (ExternalException)
        {
            HintService.Hint(Lang.Text("Tools.Capture.CopyFailed"), HintType.Error);
            return;
        }

        var app = weChat ? Lang.Text("Tools.Capture.WeChat") : "QQ";
        try
        {
            OpenChat(weChat);
            HintService.Hint(Lang.Text("Tools.Capture.Copied", app), HintType.Success);
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            ModBase.Log(error, "[Capture] Chat application could not be opened", ModBase.LogLevel.Debug);
            HintService.Hint(Lang.Text("Tools.Capture.ChatUnavailable", app), HintType.Warning);
        }
    }

    private static void OpenChat(bool weChat)
    {
        string[] names = weChat ? ["Weixin", "WeChat"] : ["QQ"];
        foreach (var name in names)
        {
            var running = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in running)
                {
                    if (process.MainWindowHandle == 0) continue;
                    DesktopCapture.RestoreIfMinimized(process.MainWindowHandle);
                    if (SetForegroundWindow(process.MainWindowHandle)) return;
                }
            }
            finally { foreach (var process in running) process.Dispose(); }

            var key = $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{name}.exe";
            foreach (var registry in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var registered = registry.OpenSubKey(key);
                if (registered?.GetValue(null) is string executable && Launch(executable.Trim('"'))) return;
            }
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                         Environment.SpecialFolder.LocalApplicationData })
            {
                var folder = Environment.GetFolderPath(root);
                if (string.IsNullOrEmpty(folder)) continue;
                var tencent = Path.Combine(folder, "Tencent");
                if (Launch(Path.Combine(tencent, name, name + ".exe")) ||
                    Launch(Path.Combine(tencent, name, "Bin", name + ".exe")) ||
                    (!weChat && Launch(Path.Combine(tencent, "QQNT", "QQ.exe")))) return;
            }
        }
        using var protocol = Process.Start(new ProcessStartInfo(weChat ? "weixin://" : "tencent://") { UseShellExecute = true });

        static bool Launch(string executable)
        {
            if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) return false;
            using var app = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            return true;
        }
    }

    public static void RemoveTemporary(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(error, "[Capture] Temporary file cleanup failed", ModBase.LogLevel.Debug);
        }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
}
