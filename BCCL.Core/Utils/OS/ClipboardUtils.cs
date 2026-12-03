namespace BCCL.Core.Utils.OS;

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

public static partial class ClipboardUtils {
    private const uint UnicodeText = 13;
    private const uint MoveableMemory = 0x0002;
    private const uint ZeroInitializedMemory = 0x0040;

    public static async Task SetTextAsync(nint owner, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (owner == 0) throw new ArgumentException("A clipboard owner window is required.", nameof(owner));
        cancellationToken.ThrowIfCancellationRequested();

        var memory = GlobalAlloc(MoveableMemory | ZeroInitializedMemory, ((nuint)text.Length + 1) * sizeof(char));
        if (memory == 0) throw new Win32Exception();
        try
        {
            var buffer = GlobalLock(memory);
            if (buffer == 0) throw new Win32Exception();
            try { Marshal.Copy(text.ToCharArray(), 0, buffer, text.Length); }
            finally { GlobalUnlock(memory); }

            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (OpenClipboard(owner)) break;
                if (attempt == 20) throw new Win32Exception();
                await Task.Delay(50, cancellationToken);
            }

            // Publish actual text while the clipboard is open, so no second OLE flush is needed.
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == 0) throw new Win32Exception();
                memory = 0; // The clipboard owns the data after SetClipboardData succeeds.
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            if (memory != 0) GlobalFree(memory);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    /// <summary>
    /// 将剪贴板内容设置为用于复制/粘贴操作的文件或文件夹路径列表。
    /// </summary>
    /// <param name="paths">要设置到剪贴板的文件或文件夹路径数组。</param>
    public static void SetClipboardFiles(string[] paths) {
        if (paths is null || paths.Length == 0) {
            throw new ArgumentException("Paths cannot be null or empty.", nameof(paths));
        }

        var dataObject = new DataObject();
        dataObject.SetData(DataFormats.FileDrop, paths);
        Clipboard.SetDataObject(dataObject);
    }
}
