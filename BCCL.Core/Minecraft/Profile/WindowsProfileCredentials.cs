using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BCCL.Core.Minecraft.Profile;

internal sealed partial class WindowsProfileCredentials(string target)
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;
    private const int BlobLimit = 2560;
    private const int MaxParts = 256;
    private const byte PartsMarker = 1;

    internal string? Read()
    {
        var header = ReadBlob(target);
        if (header is null) return null;
        try
        {
            if (GetParts(header) is not { } parts)
                return Encoding.UTF8.GetString(header);

            var combined = new byte[parts.Count * BlobLimit];
            var length = 0;
            try
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    var piece = ReadBlob(PartTarget(parts.Generation, i)) ??
                        throw new InvalidDataException("A Windows profile credential is incomplete.");
                    try
                    {
                        if (piece.Length == 0 || (i < parts.Count - 1 && piece.Length != BlobLimit))
                            throw new InvalidDataException("A Windows profile credential has an invalid size.");
                        piece.CopyTo(combined, length);
                        length += piece.Length;
                    }
                    finally { CryptographicOperations.ZeroMemory(piece); }
                }
                return Encoding.UTF8.GetString(combined, 0, length);
            }
            finally { CryptographicOperations.ZeroMemory(combined); }
        }
        finally { CryptographicOperations.ZeroMemory(header); }
    }

    internal void Write(string json)
    {
        var oldHeader = ReadBlob(target);
        (Guid Generation, int Count)? previous;
        try { previous = oldHeader is null ? null : GetParts(oldHeader); }
        catch (InvalidDataException) { previous = null; }
        finally { if (oldHeader is not null) CryptographicOperations.ZeroMemory(oldHeader); }

        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            if (bytes.Length <= BlobLimit)
                WriteBlob(target, bytes);
            else
                WriteParts(bytes);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }

        if (previous is { } old)
            DeleteParts(old.Generation, old.Count);
    }

    private void WriteParts(ReadOnlySpan<byte> data)
    {
        if (data.Length > BlobLimit * MaxParts)
            throw new InvalidDataException("The Windows profile credential is too large.");
        var generation = Guid.NewGuid();
        var count = (data.Length + BlobLimit - 1) / BlobLimit;
        var written = 0;
        try
        {
            for (; written < count; written++)
            {
                var offset = written * BlobLimit;
                WriteBlob(PartTarget(generation, written), data.Slice(offset, Math.Min(BlobLimit, data.Length - offset)));
            }

            // The index switches generations only after all parts are present.
            Span<byte> header = stackalloc byte[21];
            header[0] = PartsMarker;
            generation.TryWriteBytes(header[1..17]);
            BinaryPrimitives.WriteInt32LittleEndian(header[17..], count);
            WriteBlob(target, header);
        }
        catch
        {
            DeleteParts(generation, written);
            throw;
        }
    }

    private static (Guid Generation, int Count)? GetParts(ReadOnlySpan<byte> header)
    {
        if (header.Length == 0 || header[0] != PartsMarker) return null;
        if (header.Length != 21) throw new InvalidDataException("The Windows profile credential index is invalid.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(header[17..]);
        if (count is < 2 or > MaxParts) throw new InvalidDataException("The Windows profile credential index is invalid.");
        return (new Guid(header[1..17]), count);
    }

    private string PartTarget(Guid generation, int part) => $"{target}/{generation:N}/{part}";

    private void DeleteParts(Guid generation, int count)
    {
        for (var i = 0; i < count; i++)
            CredDelete(PartTarget(generation, i), Generic, 0);
    }

    private static unsafe byte[]? ReadBlob(string name)
    {
        if (!CredRead(name, Generic, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }

        try
        {
            var credential = *(Credential*)pointer;
            if (credential.BlobSize > BlobLimit)
                throw new InvalidDataException("A Windows profile credential has an invalid size.");
            var data = new byte[credential.BlobSize];
            if (data.Length != 0)
                Marshal.Copy(credential.Blob, data, 0, data.Length);
            return data;
        }
        finally { CredFree(pointer); }
    }

    private static unsafe void WriteBlob(string name, ReadOnlySpan<byte> data)
    {
        fixed (byte* blob = data)
        fixed (char* target = name)
        {
            var credential = new Credential
            {
                Type = Generic,
                Target = (nint)target,
                BlobSize = (uint)data.Length,
                Blob = (nint)blob,
                Persist = LocalMachine
            };
            if (!CredWrite(ref credential, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public nint Target, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes;
        public nint TargetAlias, UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(nint credential);
}
