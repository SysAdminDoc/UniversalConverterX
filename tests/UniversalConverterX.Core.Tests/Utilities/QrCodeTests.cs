using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using UniversalConverterX.Core.Utilities;

namespace UniversalConverterX.Core.Tests.Utilities;

/// <summary>
/// The expected symbols come from two independent encoders, python-qrcode 8.2
/// and Nayuki's qrcodegen 1.8.0, run with the same payload, level M, byte mode
/// and mask. A symbol is used here only where both produced the same modules.
/// They are not this encoder's own output.
/// </summary>
/// <remarks>
/// segno 1.6.6 is not a usable reference for byte mode: it writes a whole zero
/// codeword when the bit stream already ends on a codeword boundary, which
/// ISO/IEC 18004 7.4.10 does not ask for. It agrees only where the data fills
/// the symbol (lengths 14, 26, 122, 180, 213 and 2331 below).
/// </remarks>
public sealed class QrCodeTests
{
    // "https://ucx.test/a" as UTF-8 bytes, version 2, mask 0.
    private static readonly string[] ShortLinkMaskZero =
    [
        "1111111001000011001111111",
        "1000001010000101101000001",
        "1011101000111001001011101",
        "1011101000010100001011101",
        "1011101010001111101011101",
        "1000001001011011001000001",
        "1111111010101010101111111",
        "0000000001101001100000000",
        "1010101001001000000010010",
        "1110000001111100111000001",
        "1001001111101010001110111",
        "1001000110000110001000010",
        "0111101101100010011101011",
        "0111110000010010101001001",
        "1011111010000100000100111",
        "0101010111110001110010010",
        "1001001001101000111111000",
        "0000000011011101100011011",
        "1111111001011011101011011",
        "1000001001101110100011011",
        "1011101011010010111111001",
        "1011101000110011010111100",
        "1011101010000101100010001",
        "1000001000110000101011010",
        "1111111011001001100100011",
    ];

    [Fact]
    public void EncodeBytes_ShortLink_MatchesReferenceSymbolModuleForModule()
    {
        var code = QrCode.EncodeBytes(Encoding.UTF8.GetBytes("https://ucx.test/a"), mask: 0);

        code.Version.Should().Be(2);
        Rows(code).Should().Equal(ShortLinkMaskZero);
    }

    // One row per structural case: every mask, both character-count widths
    // (versions 9 and 10), version information (7 and up), mixed short and
    // long blocks, each alignment-pattern count, the version 32 spacing
    // exception, and the largest symbol.
    [Theory]
    [InlineData(60, 0, 4, "bd31c306dea6b07c40b88c660d098db51e3b53c8707a735bd30d911108604157")]
    [InlineData(60, 1, 4, "58612190797ea51a7c2883a9ad2814086ea395e85bea4bb57a90c14e010a312d")]
    [InlineData(60, 2, 4, "0499ebd7547b158ecc1359de651ee4b6fe07336078176d8639f270584396b10e")]
    [InlineData(60, 3, 4, "a33f34d310e0c7bb7fb32ce25d05b9c65163ea342d1dad5466fba65fc55a3608")]
    [InlineData(60, 4, 4, "178efd6c4fa565f44b472ff1501fe3d51b7408ee8017958961a63e081d934b9d")]
    [InlineData(60, 5, 4, "6bd4989991e933ebf5c1e42bff336ed1ac802b35444f988d2139cc4ab6185950")]
    [InlineData(60, 6, 4, "aabf82968e1f9af4cd18bc2dc05b62e76cea3abe5b77a6efff85f9884f05089c")]
    [InlineData(60, 7, 4, "a6b8ac4cf8461395c30bb7cefd582f4ea091f02f821dff13c50073cc7bd50b8f")]
    [InlineData(1, 0, 1, "1f2f68f7689ad20d36036237d44a28065b24c1425363297757c40c61389e8230")]
    [InlineData(14, 1, 1, "35f23fdf7642b74df4bced4e99a06c4d45b4215ff5d3be774ef559bdf2673fd3")]
    [InlineData(15, 2, 2, "10a3df50cb96f52ba92144a9d21ba147adea4939b47518f057571719584a3a54")]
    [InlineData(26, 3, 2, "dd3ace8653ee799dacf64fec517450dd46e7a7759dccf86f9239fd440b44202c")]
    [InlineData(27, 3, 3, "e670d77dcd6c4d2f1e046a96036e91594501b656587d4120b6cedd116e621770")]
    [InlineData(63, 7, 5, "23ef6cc334608eff3a672d76fca7324e7660cdc20dce4b9402a0ea8ebde3ae3d")]
    [InlineData(100, 4, 6, "833a301914c80aab3a821cf2d0550266d9f3f03ad1b1f54eb1f2f627524b261f")]
    [InlineData(122, 5, 7, "9a2e825a431f2e3a9914d4ee091cbb66d6208b0162996533735f50bfbfaa1739")]
    [InlineData(123, 3, 8, "eba0b586de4e5ac0088f7e6936781a9a6f129ab69078c0db12a4d8a670c7aad4")]
    [InlineData(180, 6, 9, "c794793905e69709c02deae7ffd2a0c22cec9eefcbbee11ae1614b3ec315ea35")]
    [InlineData(213, 7, 10, "411c101321997258b7341818bf1fd7ea6521b3d0c96716e98a57315cebe25dd0")]
    [InlineData(288, 0, 13, "6b0bdd7bc153fbc6aa1f0c3f75aa72e268467d2767c6ce8d96ee5198780d91b9")]
    [InlineData(332, 4, 14, "f8e18228d9829281c544d87bd238c2f764220389dafb9156292a0d528ebd611a")]
    [InlineData(400, 0, 15, "21e8c1b6c3ce065038cc9fe7e961417a44d04a66234925fdfe352a083d4748eb")]
    [InlineData(667, 3, 21, "c52fe3cea5f43bad50f9d38eacd5a1e0e02cf2a94e5f44a77710e022954b5389")]
    [InlineData(800, 1, 23, "75fd2ae18f2fa310a17a33f286f3953e08bae5d1f3d229f3c27d58e226e4794e")]
    [InlineData(1060, 4, 27, "612ba1f696dd45b0e8c4dc33628d35b5c3cf67360911755654ec2a4e7d0ce005")]
    [InlineData(1126, 6, 28, "4f01eacad916e9fa8d7b11f7fd4349cc0a41e6f3ad6ab4876207fd4f7ba364cf")]
    [InlineData(1200, 2, 29, "c413e1dccd2e209a04d4847c734fde5b31cc26f8b76d21d6b57aa95d05707c27")]
    [InlineData(1453, 5, 32, "27aa2cbe5fea6f7b58b25d1ad5712098f977c96aef4c1057fabd406954e78448")]
    [InlineData(1700, 3, 34, "658f9ad40487d49c60630875f3eb0fdb305e933868a5a06ce025ba08d728fc04")]
    [InlineData(1723, 3, 35, "436d14c7e4384370b3848aa93331bbb2956963b3c948105347a47188afd84e98")]
    [InlineData(1810, 2, 36, "3e7ca8abf26de0527ae814e9fed9686f4c4231422c4f761cd16264eb3d4bf150")]
    [InlineData(2000, 4, 38, "61c389a4a07b4aeb1c129b52a03152d17fe46179b4ad5e3439f48855ab59d5cb")]
    [InlineData(2331, 5, 40, "d429140a3e6f531bea64f6595925e59f8b8b4e3357d723288ab1389dc718a069")]
    public void EncodeBytes_MatchesReferenceSymbol(int length, int mask, int expectedVersion, string expectedSha256)
    {
        var code = QrCode.EncodeBytes(Payload(length), mask);

        code.Version.Should().Be(expectedVersion);
        code.Size.Should().Be(expectedVersion * 4 + 17);
        Sha256(string.Join("\n", Rows(code))).Should().Be(expectedSha256);
    }

    [Fact]
    public void EncodeBytes_WithoutAMask_PicksTheLowestPenaltyOfTheEight()
    {
        var payload = Encoding.UTF8.GetBytes("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe");

        var chosen = QrCode.EncodeBytes(payload);

        var penalties = Enumerable.Range(0, 8).Select(mask => QrCode.EncodeBytes(payload, mask).Penalty()).ToArray();
        chosen.Mask.Should().BeInRange(0, 7);
        chosen.Penalty().Should().Be(penalties.Min());
        Rows(chosen).Should().Equal(Rows(QrCode.EncodeBytes(payload, chosen.Mask)));
    }

    // Mask choice is the reference implementation's (qrcodegen), which scores
    // the four penalty rules of ISO/IEC 18004 7.8.3.
    [Theory]
    [InlineData("https://ucx.test/a", 2, 4, "b0a2b1a0c8d57136b8048ba7ad0535a60440635bb6bced042e490a1742a8ef93")]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", 5, 6, "1b5625bb84a08c7ee824fa4845c1578f23505de38a99e2e2f91d8864c3e77f70")]
    [InlineData("https://potrace.sourceforge.net/download/1.16/potrace-1.16.win64.zip", 5, 2, "4c52731ee9885267f5c40b84caf9202ecc4f7b9c4ddeda41ba89e3aca1c2af52")]
    [InlineData("https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip", 6, 2, "1580553bf4511aa14fff99a7bc89488635fea517de6f050f546f9df1db3225a9")]
    public void EncodeText_PicksTheReferenceMask(string text, int expectedVersion, int expectedMask, string expectedSha256)
    {
        var code = QrCode.EncodeText(text);

        code.Version.Should().Be(expectedVersion);
        code.Mask.Should().Be(expectedMask);
        Sha256(string.Join("\n", Rows(code))).Should().Be(expectedSha256);
    }

    [Fact]
    public void EncodeText_UsesUtf8Bytes()
    {
        const string text = "https://example.test/файл";

        Rows(QrCode.EncodeText(text)).Should().Equal(Rows(QrCode.EncodeBytes(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void EncodeBytes_PastTheLargestSymbol_Throws()
    {
        var act = () => QrCode.EncodeBytes(new byte[QrCode.MaxByteLength + 1]);

        act.Should().Throw<ArgumentException>().WithMessage("*2331*");
    }

    [Fact]
    public void DarkRuns_CoverExactlyTheDarkModules()
    {
        var code = QrCode.EncodeText("https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip");
        var painted = new bool[code.Size, code.Size];

        foreach (var (x, y, length) in code.DarkRuns())
        {
            length.Should().BeGreaterThan(0);
            for (var offset = 0; offset < length; offset++)
            {
                painted[y, x + offset].Should().BeFalse("runs must not overlap");
                painted[y, x + offset] = true;
            }
        }

        for (var y = 0; y < code.Size; y++)
        {
            for (var x = 0; x < code.Size; x++)
                painted[y, x].Should().Be(code.IsDark(x, y), $"module {x},{y}");
        }

        code.IsDark(-1, 0).Should().BeFalse();
        code.IsDark(0, code.Size).Should().BeFalse();
    }

    // Same bytes the reference script feeds segno.
    private static byte[] Payload(int length)
    {
        var data = new byte[length];
        for (var index = 0; index < length; index++)
            data[index] = (byte)((index * 37 + 11) % 251);
        return data;
    }

    private static string[] Rows(QrCode code)
    {
        var rows = new string[code.Size];
        var builder = new StringBuilder(code.Size);
        for (var y = 0; y < code.Size; y++)
        {
            builder.Clear();
            for (var x = 0; x < code.Size; x++)
                builder.Append(code.IsDark(x, y) ? '1' : '0');
            rows[y] = builder.ToString();
        }

        return rows;
    }

    private static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text))).ToLowerInvariant();
}
