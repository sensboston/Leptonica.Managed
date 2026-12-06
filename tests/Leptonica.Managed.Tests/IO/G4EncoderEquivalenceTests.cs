using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using BitMiracle.LibTiff.Classic.Internal;
using Leptonica;

namespace Leptonica.Managed.Tests.IO;

/// <summary>
/// The G4 encoder output must stay byte-identical. The expected digests (first 8 bytes of SHA-256)
/// are hashes of the whole TIFF file written for the images of <see cref="G4TestImages"/>; the file layout
/// and the strips match the native library (see <see cref="TiffFileAndCIDataMatchNative"/>).
/// </summary>
public class G4EncoderEquivalenceTests
{
    private const string Expected =
        "1,0,ADEA0E8062C4B3FA;1,1,1D232D114C964E45;1,2,6F146C01DBF16889;1,3,0A3CE30BC6A107C7;1,4,30D86E1BC6A3E48B;1,5,507A1126529A7240;1,6,D0B42C40A0A24465;1,7,975EEF9A5A85994A;" +
        "2,0,306CD76718E06D99;2,1,1A3F7D95BAE7E729;2,2,E1064BF23E1E7D9B;2,3,F16715F68F90A510;2,4,F5FBA7BC19C4910F;2,5,029E22E7603DF91B;2,6,3258285E18178F10;2,7,BFCD8FD53B61382B;" +
        "7,0,9E9EA0C79B28E4E3;7,1,C06E3B00952644D1;7,2,CB82336A33A4AD13;7,3,F7E0BC0F209E655E;7,4,7620D7689FBABD67;7,5,B64626E4B8C29E4B;7,6,7BC81D37D9248153;7,7,3646B95587B0CC63;" +
        "31,0,E202CA6456E65CAF;31,1,73DBA15E9B16A106;31,2,1773C51D2C35981C;31,3,916F515FFCC7FADB;31,4,DC66731EB0EF51D6;31,5,BE92022640A19BD7;31,6,E5C562DC91325F07;31,7,3AD5742140D2E92C;" +
        "32,0,61FC92A183F8A06F;32,1,425B38AD91A6F142;32,2,5029D143D8BB7B41;32,3,9E6FAEB497FC9545;32,4,5AF7F1D8D0E01351;32,5,55346EC5AB187066;32,6,E2B9AAEC7FAF4DA3;32,7,792BC99819FF85A7;" +
        "33,0,58AE2D78C2E8DFA2;33,1,0F8F3BFD9DF04218;33,2,9BE940A5C2B22CAC;33,3,F14FA8E56AECBAF2;33,4,C062CB7B144D659C;33,5,47B65EC64244404E;33,6,7BF4BDE43CD945D5;33,7,6DAA073406CCA3BD;" +
        "63,0,E2453917E9109BAA;63,1,313768AE49931C06;63,2,85B56290EA1AA989;63,3,BE2C2BD1E60BD968;63,4,594CAAF8305BF3A6;63,5,5BBCF47D02DD9815;63,6,F36BA9513E8D1787;63,7,2ACB5A1FD0437A7B;" +
        "64,0,9761B2D6CD0B5006;64,1,B40D03853A99E6C6;64,2,504DF25B8D41AC73;64,3,07C926C9060D5CB1;64,4,D891F7E8899C3B77;64,5,2B6DC60EC2FEF87E;64,6,3AE488F9A16A96F3;64,7,1A8D61C73BC8DE43;" +
        "65,0,5D55596AFBF9D990;65,1,7031477E46D11FD7;65,2,62F72097F9C226C2;65,3,9C9B9FF3DDA09154;65,4,3A5ADA90C650BA55;65,5,ED919733EEE36B28;65,6,4E4996B2AA0D3F8B;65,7,F630CE2C771A025C;" +
        "100,0,15D659B22772A6B1;100,1,8418E54D2693A7A8;100,2,EA811084E6C5F3E8;100,3,F165602B7FBB1A4E;100,4,A408D557A9B87277;100,5,3958F0D383B05EED;100,6,3F2384B957D07514;100,7,06DFF1F1B2C042E9;" +
        "257,0,B9DE2C7888E769A2;257,1,836D8438D75CE06A;257,2,EC084083F6CDAAE4;257,3,38011AEAEB4F54B9;257,4,13BA527470F76765;257,5,DC0E2A6AA3D52998;257,6,FBD262DCD8CE0F7A;257,7,131F99B30398B136;" +
        "1000,0,597CA957BF3CC1CA;1000,1,FE70051A4219BE86;1000,2,EF365E42803A8ADA;1000,3,FF29B7E01B4A76A9;1000,4,506017EAF8752F96;1000,5,048A9D73E41758E8;1000,6,00BA43F126B921DE;1000,7,EF7F00F5A3500647;" +
        "2528,0,39966DB12E700E98;2528,1,5421A49BF1CECC45;2528,2,2E4DAAD7BE7F6B55;2528,3,B6C74D0246716F08;2528,4,6877985C8024DF00;2528,5,73BAD41E7439E30C;2528,6,5A8E7EEF649EE5E0;2528,7,90F2AFD99AE490BC";

    [Fact]
    public void EncodedBytesAreUnchanged()
    {
        var expected = new Dictionary<(int, int), string>();
        foreach (string e in Expected.Split(';'))
        {
            string[] f = e.Split(',');
            expected[(int.Parse(f[0]), int.Parse(f[1]))] = f[2];
        }

        foreach (int w in G4TestImages.Widths)
            for (int seed = 0; seed < 8; seed++)
            {
                Pix p = G4TestImages.Make(w, 5 + seed * 3, seed);
                byte[] g4 = Pix.WriteMem(p, L.IFF_TIFF_G4);
                string actual = Convert.ToHexString(SHA256.HashData(g4))[..16];
                Assert.True(expected[(w, seed)] == actual, $"width {w} seed {seed}");
            }
    }

    /// <summary>
    /// Digests (first 8 bytes of SHA-256) of the G4 TIFF file and of the PDF image data
    /// (pixGenerateCIData with L_G4_ENCODE) written by the native Leptonica 1.87.0 with libtiff 4.7.1.
    /// The CIData is the file content between the 8-byte header and the directory, so it includes the
    /// padding byte after a strip of odd length.
    /// </summary>
    private const string NativeG4 =
        "7,0,9E9EA0C79B28E4E3,47C8D0CF4AA53CA7;7,1,C06E3B00952644D1,D83FAD28C615191B;7,2,CB82336A33A4AD13,8121B960189B0BC4;7,3,F7E0BC0F209E655E,6FB26E43F9BFD16B;7,4,7620D7689FBABD67,90E123FBB4A619BA;7,5,B64626E4B8C29E4B,051C7E367505A6E9;7,6,7BC81D37D9248153,D10E229FFFC1C290;7,7,3646B95587B0CC63,44DFAB010B5BC522;" +
        "33,0,58AE2D78C2E8DFA2,648F53E8B1362EE9;33,1,0F8F3BFD9DF04218,B1A8F5CA81BE0052;33,2,9BE940A5C2B22CAC,375E7250586F72A1;33,3,F14FA8E56AECBAF2,C4D87080BD6958B1;33,4,C062CB7B144D659C,2EA0448979A3DFA3;33,5,47B65EC64244404E,AA8D62BCCDEFE184;33,6,7BF4BDE43CD945D5,C0901F9075EC5EF0;33,7,6DAA073406CCA3BD,703FA8313F2F4FA2;" +
        "65,0,5D55596AFBF9D990,F2D816FE31F1ECD2;65,1,7031477E46D11FD7,AD0FF5A7DCE12964;65,2,62F72097F9C226C2,CABD1E434AAA3E67;65,3,9C9B9FF3DDA09154,7EB7465AA77D79F1;65,4,3A5ADA90C650BA55,AD850ED2A0F715A2;65,5,ED919733EEE36B28,701C2570ADF87052;65,6,4E4996B2AA0D3F8B,421296CF2AB2E5A2;65,7,F630CE2C771A025C,CD012A10BCB603EA;" +
        "257,0,B9DE2C7888E769A2,-;257,1,836D8438D75CE06A,8FB5214470FDDDA3;257,2,EC084083F6CDAAE4,83C78042CC999428;257,3,38011AEAEB4F54B9,EE4E61A4CBDCBDF1;257,4,13BA527470F76765,B0DB5A56C9D0792A;257,5,DC0E2A6AA3D52998,AEC843627FDC09AB;257,6,FBD262DCD8CE0F7A,FB30B73CC9D00780;257,7,131F99B30398B136,5D3F95B9A9C87FFC;" +
        "1000,0,597CA957BF3CC1CA,-;1000,1,FE70051A4219BE86,-;1000,2,EF365E42803A8ADA,-;1000,3,FF29B7E01B4A76A9,-;1000,4,506017EAF8752F96,-;1000,5,048A9D73E41758E8,DBB25D0A786B7E7D;1000,6,00BA43F126B921DE,88CCDD8D49838E3C;1000,7,EF7F00F5A3500647,860162757EAF0759";

    [Fact]
    public void TiffFileAndCIDataMatchNative()
    {
        foreach (string e in NativeG4.Split(';'))
        {
            string[] f = e.Split(',');
            int w = int.Parse(f[0]);
            int seed = int.Parse(f[1]);
            Pix p = G4TestImages.Make(w, 5 + seed * 3, seed);

            byte[] tiff = Pix.WriteMem(p, L.IFF_TIFF_G4);
            Assert.True(f[2] == Convert.ToHexString(SHA256.HashData(tiff))[..16], $"tiff, width {w} seed {seed}");

            if (f[3] == "-")
                continue;

            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllBytes(path, tiff);
                byte[] cid = Pix.ExtractG4DataFromFile(path, out _, out _, out _);
                Assert.True(f[3] == Convert.ToHexString(SHA256.HashData(cid))[..16], $"extract, width {w} seed {seed}");
            }
            finally
            {
                System.IO.File.Delete(path);
            }

            byte[] data = p.GenerateCIData(L.L_G4_ENCODE, 0, 0).DataComp!;
            Assert.True(f[3] == Convert.ToHexString(SHA256.HashData(data))[..16], $"cidata, width {w} seed {seed}");
        }
    }

    [Fact]
    public void EncodedImagesDecodeToTheSource()
    {
        foreach (int w in G4TestImages.Widths)
            for (int seed = 0; seed < 8; seed++)
            {
                Pix p = G4TestImages.Make(w, 5 + seed * 3, seed);
                Pix back = Pix.ReadMem(Pix.WriteMem(p, L.IFF_TIFF_G4));
                Assert.True(Pix.Equal(p, back), $"width {w} seed {seed}");
            }
    }

    [Fact]
    public void FillRunsMatchesBitReference()
    {
        var rng = new Random(9);
        foreach (int width in G4TestImages.Widths)
        {
            for (int iter = 0; iter < 40; iter++)
            {
                // random alternating white/black runs summing to the width
                var runs = new List<int>();
                int x = 0;
                while (x < width)
                {
                    int r = Math.Min(width - x, rng.Next(iter % 2 == 0 ? 6 : 700));
                    runs.Add(r);
                    x += r;
                }
                if (runs.Count % 2 == 1) runs.Add(0);
                int[] arr = new int[runs.Count + 4];
                runs.CopyTo(arr);

                int rowBytes = (width + 7) / 8;
                var buf = new byte[rowBytes + 3];
                rng.NextBytes(buf);
                var expected = new byte[buf.Length];
                Array.Copy(buf, expected, buf.Length);
                int pos = 0;
                for (int k = 0; k < runs.Count; k++)
                {
                    bool black = (k & 1) == 1;
                    for (int i = 0; i < runs[k]; i++, pos++)
                    {
                        int mask = 0x80 >> (pos & 7);
                        if (black) expected[pos >> 3] |= (byte)mask;
                        else expected[pos >> 3] &= (byte)~mask;
                    }
                }

                CCITTCodec.fax3FillRuns(buf, 0, arr, 0, runs.Count, width);
                Assert.Equal(expected, buf);
            }
        }
    }

    [Fact]
    public void FindSpanMatchesScalarVersion()
    {
        var rng = new Random(3);
        foreach (int len in new[] { 1, 3, 8, 9, 15, 16, 17, 40, 64, 65, 200 })
        {
            for (int iter = 0; iter < 300; iter++)
            {
                var buf = new byte[len];
                int kind = iter % 3;
                for (int i = 0; i < len; i++)
                    buf[i] = kind == 0 ? (byte)rng.Next(256) : kind == 1 ? (byte)0 : (byte)255;
                if (kind != 0)
                    for (int k = rng.Next(3); k > 0; k--)
                        buf[rng.Next(len)] ^= (byte)(1 << rng.Next(8));
                int off = len > 8 ? rng.Next(3) : 0;
                int maxBits = 8 * (len - off);
                int be = rng.Next(maxBits + 1);
                int bs = rng.Next(be + 1);
                Assert.Equal(CCITTCodec.find0spanScalar(buf, off, bs, be), CCITTCodec.find0span(buf, off, bs, be));
                Assert.Equal(CCITTCodec.find1spanScalar(buf, off, bs, be), CCITTCodec.find1span(buf, off, bs, be));
            }
        }
    }
}
