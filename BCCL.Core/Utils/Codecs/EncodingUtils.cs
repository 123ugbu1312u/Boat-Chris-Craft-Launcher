namespace BCCL.Core.Utils.Codecs;

using System;
using System.Text;

public static class EncodingUtils {
    public static bool IsDefaultEncodingUtf8() => Encoding.Default.CodePage == 65001;
    
    public static bool IsDefaultEncodingGbk() => Encoding.Default.CodePage == 936;

    /// <summary>
    /// 解码字节数组为字符串，自动检测 BOM（UTF-8、UTF-16 LE/BE、UTF-32 LE/BE）或回退到 GB18030。
    /// </summary>
    /// <param name="bytes">要解码的字节数组。</param>
    /// <returns>解码后的字符串，失败时返回空字符串。</returns>
    public static string DecodeBytes(byte[] bytes) {
        if (bytes.Length == 0) return "";

        var encoding = EncodingDetector.TryDetect(bytes, true) ?? Encodings.GB18030;
        var span = bytes.AsSpan();
        if (!encoding.Preamble.IsEmpty && span.StartsWith(encoding.Preamble))
            return encoding.GetString(span[encoding.Preamble.Length..]);
        return encoding.GetString(span);
    }
}
