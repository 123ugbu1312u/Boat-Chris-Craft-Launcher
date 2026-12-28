using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BCCL.Multiplayer.Original;

internal static class MCTierEmojiPack
{
    // Match the cloud pack pinned in MCTier's builtin_emoji.rs.
    internal const long PackLength = 103010483;
    private const string PackHash = "2F538E09F787AB7DFAC69120BE1A7DDF42FF38C4D8521A62AA445A5DD91882F6";

    internal static void Install(string path, string profile)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != PackLength || Convert.ToHexString(SHA256.HashData(file)) != PackHash)
            throw new InvalidDataException();

        file.Position = 0;
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(gzip);
        ReadOnlySpan<byte> magic = "MCTIER_EMOJI_PACK_V3\0"u8;
        if (!reader.ReadBytes(magic.Length).AsSpan().SequenceEqual(magic) || reader.ReadUInt32() != 566)
            throw new InvalidDataException();

        var cache = Path.Combine(profile, "emoji-builtin-v3");
        var staging = Directory.CreateDirectory(Path.Combine(cache, Path.GetRandomFileName())).FullName;
        try
        {
            var ids = new string[566];
            var buffer = new byte[4 * 1024 * 1024];
            for (var i = 0; i < ids.Length; i++)
            {
                int length = reader.ReadUInt16();
                int size = reader.ReadInt32();
                if (length is < 1 or > 128 || size < 6 || size > buffer.Length)
                    throw new InvalidDataException();
                var id = Encoding.ASCII.GetString(reader.ReadBytes(length));
                if (id.Length != length || id.Any(c => !char.IsAsciiHexDigit(c) && c != '-'))
                    throw new InvalidDataException();
                ids[i] = id;
                gzip.ReadExactly(buffer, 0, size);
                using var gif = File.Create(Path.Combine(staging, id + ".gif"));
                gif.Write(buffer, 0, size);
            }

            // Publish the index last, just like the embedded downloader.
            const string index = "complete-v3.txt";
            File.WriteAllText(Path.Combine(staging, index), string.Join("\n", ids));
            foreach (var id in ids)
                File.Move(Path.Combine(staging, id + ".gif"), Path.Combine(cache, id + ".gif"), true);
            File.Move(Path.Combine(staging, index), Path.Combine(cache, index), true);
        }
        finally
        {
            Directory.Delete(staging, true);
        }
    }
}
