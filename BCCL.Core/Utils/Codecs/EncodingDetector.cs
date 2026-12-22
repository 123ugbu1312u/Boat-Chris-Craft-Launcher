using System;
using System.Buffers;
using System.IO;
using System.Text.Unicode;
using System.Text;

namespace BCCL.Core.Utils.Codecs;

public static class EncodingDetector
{
    /// <summary>
    /// 检测流中的文本编码方式（支持 Seek 的流）
    /// </summary>
    /// <param name="stream">输入流，必须支持 Seek</param>
    /// <param name="readFromBegin">是否将流重置到起始点</param>
    /// <returns>检测到的编码，未识别时返回 UTF-8 或系统默认</returns>
    public static Encoding DetectEncoding(Stream stream, bool readFromBegin = false)
    {
        if (!stream.CanRead)
            throw new ArgumentException("流必须支持读操作");
        if (!stream.CanSeek)
            throw new ArgumentException("流必须支持 Seek 操作");

        var originalPosition = stream.Position;
        try
        {
            if (readFromBegin) stream.Position = 0;
            Span<byte> sample = stackalloc byte[1024];
            var read = stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false);
            return TryDetect(sample[..read], stream.Position >= stream.Length) ?? Encoding.Default;
        }
        finally
        {
            stream.Position = originalPosition;
        }
    }

    public static Encoding DetectEncoding(byte[] bytes) => DetectEncoding(bytes.AsSpan());

    public static Encoding DetectEncoding(ReadOnlySpan<byte> bytes) => TryDetect(bytes, true) ?? Encoding.Default;

    internal static Encoding? TryDetect(ReadOnlySpan<byte> bytes, bool complete)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return Encoding.UTF8;
        if (bytes.StartsWith(Encoding.UTF32.Preamble)) return Encoding.UTF32;
        if (bytes is [0x00, 0x00, 0xfe, 0xff, ..]) return Encoding.GetEncoding("utf-32BE");
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return Encoding.Unicode;
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) return Encoding.BigEndianUnicode;

        // 流采样可能截断最后一个多字节字符。
        if (complete ? Utf8.IsValid(bytes) :
            Utf8.ToUtf16(bytes, stackalloc char[1024], out _, out _, replaceInvalidSequences: false,
                isFinalBlock: false) != OperationStatus.InvalidData)
            return Encoding.UTF8;

        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
        try
        {
            if (complete) gbk.GetCharCount(bytes);
            else gbk.GetDecoder().GetCharCount(bytes, flush: false);
            return CodePagesEncodingProvider.Instance.GetEncoding(936);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}

