using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace BCCL.Build.Multiplayer;

/// <summary>Checks and removes the staged emoji resource without running the component.</summary>
public static class EmbeddedEmojiVerifier
{
    private const string Name = "MCTIER_BUILTIN_EMOJI_PACK";
    private static readonly IntPtr Type = new(11);

    public static void RemoveStagedPack(string executable)
    {
        var module = LoadLibraryEx(executable, IntPtr.Zero, 0x2 | 0x20);
        if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        ushort language = 0;
        int count = 0;
        try
        {
            if (!EnumResourceLanguages(module, Type, Name, (_, _, _, lang, _) =>
                { language = lang; count++; return true; }, IntPtr.Zero) || count != 1)
                throw new InvalidDataException("Expected a single built-in emoji resource.");
        }
        finally { FreeLibrary(module); }

        var update = BeginUpdateResource(executable, false);
        if (update == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!UpdateResource(update, Type, Name, language, IntPtr.Zero, 0))
        {
            var error = Marshal.GetLastWin32Error();
            EndUpdateResource(update, true);
            throw new Win32Exception(error);
        }
        if (!EndUpdateResource(update, false)) throw new Win32Exception(Marshal.GetLastWin32Error());
        module = LoadLibraryEx(executable, IntPtr.Zero, 0x2 | 0x20);
        if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (FindResource(module, Name, Type) != IntPtr.Zero)
                throw new InvalidDataException("The staged file still contains the emoji pack.");
        }
        finally { FreeLibrary(module); }
    }

    public static string Verify(string executable, string standalonePack)
    {
        // Map resources only: do not execute the image, resolve imports, or initialize a process.
        var module = LoadLibraryEx(executable, IntPtr.Zero, 0x2 | 0x20);
        if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var resource = FindResource(module, Name, Type);
            if (resource == IntPtr.Zero) throw new InvalidDataException("Component has no embedded emoji pack.");
            var size = SizeofResource(module, resource);
            var expectedFile = new FileInfo(standalonePack);
            if (size == 0 || size > int.MaxValue || size != expectedFile.Length)
                throw new InvalidDataException("Embedded emoji pack size does not match the original.");
            var loaded = LoadResource(module, resource);
            var pointer = LockResource(loaded);
            if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var bytes = new byte[(int)size];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            var actual = Convert.ToHexString(SHA256.HashData(bytes));
            using var original = File.OpenRead(standalonePack);
            var expected = Convert.ToHexString(SHA256.HashData(original));
            if (actual != expected) throw new InvalidDataException("Embedded emoji pack checksum mismatch.");
            return actual;
        }
        finally { FreeLibrary(module); }
    }

    private delegate bool LanguageCallback(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, string name, LanguageCallback callback, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BeginUpdateResource(string file, bool deleteExisting);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateResource(IntPtr handle, IntPtr type, string name, ushort language, IntPtr data, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EndUpdateResource(IntPtr handle, bool discard);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindResource(IntPtr module, string name, IntPtr type);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LockResource(IntPtr resource);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);
}
