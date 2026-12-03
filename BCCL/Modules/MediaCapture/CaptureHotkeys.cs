using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using BCCL.Core.App;
using BCCL.Core.App.Localization;

namespace BCCL;

internal sealed class CaptureHotkeys : IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource source;
    private readonly Action<bool> capture;
    private readonly int[] activeIds = new int[2];
    private int nextId = 0x5000;
    private bool editing, disposed;

    public CaptureHotkeys(HwndSource source, Action<bool> capture)
    {
        this.source = source;
        this.capture = capture;
        source.AddHook(HandleMessage);
        Restore();
    }

    public static KeyGesture? Read(bool recording)
    {
        var text = recording ? Config.Preference.CaptureVideoHotkey : Config.Preference.CaptureImageHotkey;
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return new KeyGestureConverter().ConvertFromInvariantString(text) is KeyGesture key
                ? CreateGesture(key.Key, key.Modifiers) : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or FormatException) { return null; }
    }

    public static KeyGesture? CreateGesture(Key key, ModifierKeys modifiers)
    {
        if (key is Key.F12 or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift ||
            (modifiers & ModifierKeys.Windows) != 0 || KeyInterop.VirtualKeyFromKey(key) == 0) return null;
        var functionKey = key is >= Key.F1 and <= Key.F24;
        if (!functionKey && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) return null;
        if (modifiers == ModifierKeys.Alt && key is Key.Tab or Key.F4 or Key.Escape) return null;
        try { return new KeyGesture(key, modifiers); }
        catch (ArgumentException) { return null; }
    }

    public static string Format(KeyGesture? gesture) => gesture?.GetDisplayStringForCulture(CultureInfo.CurrentUICulture)
        ?? Lang.Text("Tools.Capture.Hotkey.Unset");

    public bool IsRegistered(bool recording) => activeIds[recording ? 1 : 0] != 0;

    public void BeginEdit()
    {
        editing = true;
        Unregister(0);
        Unregister(1);
    }

    public void EndEdit()
    {
        editing = false;
        if (!disposed) Restore();
    }

    public string? Save(bool recording, KeyGesture? gesture)
    {
        if (gesture is not null && Read(!recording) is { } other && other.Key == gesture.Key && other.Modifiers == gesture.Modifiers)
            return Lang.Text("Tools.Capture.Hotkey.Conflict");
        var slot = recording ? 1 : 0;
        if (gesture is not null && !Register(slot, gesture)) return Lang.Text("Tools.Capture.Hotkey.Conflict");
        if (gesture is null) Unregister(slot);
        var value = gesture is null ? "" : new KeyGestureConverter().ConvertToInvariantString(gesture) ?? "";
        if (recording) Config.Preference.CaptureVideoHotkey = value;
        else Config.Preference.CaptureImageHotkey = value;
        return null;
    }

    private void Restore()
    {
        for (var slot = 0; slot < activeIds.Length; slot++)
        {
            if (activeIds[slot] != 0 || Read(slot == 1) is not { } gesture || Register(slot, gesture)) continue;
            HintService.Hint(Lang.Text("Tools.Capture.Hotkey.Unavailable", Format(gesture)), HintType.Warning);
        }
    }

    private bool Register(int slot, KeyGesture gesture)
    {
        if (disposed) return false;
        do { nextId = nextId == 0xBFFF ? 0x5001 : nextId + 1; }
        while (activeIds.Contains(nextId));
        var id = nextId;
        if (!RegisterHotKey(source.Handle, id, (uint)gesture.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key))) return false;
        Unregister(slot);
        activeIds[slot] = id;
        return true;
    }

    private void Unregister(int slot)
    {
        if (activeIds[slot] == 0) return;
        if (!source.IsDisposed) UnregisterHotKey(source.Handle, activeIds[slot]);
        activeIds[slot] = 0;
    }

    private nint HandleMessage(nint hwnd, int message, nint id, nint data, ref bool handled)
    {
        if (message != HotkeyMessage) return 0;
        var slot = Array.IndexOf(activeIds, (int)id);
        if (slot < 0 || id == 0) return 0;
        handled = true;
        if (editing || !IsWindowEnabled(hwnd)) return 0;
        source.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!disposed && !editing && activeIds[slot] == (int)id && IsWindowEnabled(hwnd)) capture(slot == 1);
        }));
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Unregister(0);
        Unregister(1);
        if (!source.IsDisposed) source.RemoveHook(HandleMessage);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
}
