using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using BCCL.Core.Utils.Codecs;

namespace BCCL.Core.Test;
[TestClass]
public class EncodingDetectorTest
{
    [TestMethod]
    public void TestEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var utf8 = Encoding.UTF8.GetBytes("Hi, There!");
        Assert.AreEqual(EncodingDetector.DetectEncoding(utf8), Encoding.UTF8);
        utf8 = Encoding.UTF8.GetBytes("棍斤拷烫烫烫");
        Assert.AreEqual(EncodingDetector.DetectEncoding(utf8), Encoding.UTF8);
        var gb = Encoding.GetEncoding("gb2312").GetBytes("你好世界");
        Assert.AreEqual(EncodingDetector.DetectEncoding(gb), Encoding.GetEncoding("gb2312"));
        // var gbnew = Encoding.GetEncoding("GB18030").GetBytes("你好世界");
        // Assert.AreEqual(EncodingDetector.DetectEncoding(gbnew), Encoding.GetEncoding("GB18030"));
        byte[] nonEncode = [0xfe, 0x5f, 0xa1];
        Assert.AreEqual(Encoding.Default, EncodingDetector.DetectEncoding(nonEncode));
    }

    [TestMethod]
    public void DetectsBomAndRestoresStreamPosition()
    {
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode,
                     Encoding.UTF32, Encoding.GetEncoding("utf-32BE") })
        {
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("启动器")];
            Assert.AreEqual("启动器", EncodingUtils.DecodeBytes(bytes));
            using var stream = new System.IO.MemoryStream(bytes) { Position = 1 };
            Assert.AreEqual(encoding, EncodingDetector.DetectEncoding(stream, true));
            Assert.AreEqual(1L, stream.Position);
        }
        using var split = new System.IO.MemoryStream(Encoding.UTF8.GetBytes(new string('a', 1023) + "中"));
        Assert.AreEqual(Encoding.UTF8, EncodingDetector.DetectEncoding(split));
    }
}
