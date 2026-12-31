using CadGit.Core.Net;
using Xunit;

namespace CadGit.Core.Tests.Net;

/// <summary>Token theo máy chủ, tệp kiểu cũ, máy chủ của kho. Token ở đây đều là chuỗi giả.</summary>
public class ServerTokensTests
{
    private const string A = "http://127.0.0.1:3400";
    private const string B = "https://cad.example.test";

    [Fact]
    public void TokenCuaMayChuNay_KhongTraRaChoMayChuKhac()
    {
        var tokens = new ServerTokens();
        Assert.True(tokens.Set(A, new ServerLogin("gia-a", 7, "an")));

        Assert.Null(tokens.Find(B));
        Assert.Null(tokens.Find("http://127.0.0.1:3401"));
        Assert.Null(tokens.Find("https://127.0.0.1:3400"));
        Assert.Null(tokens.Find("http://localhost:3400"));
        Assert.Null(tokens.Find(string.Empty));
        Assert.Equal("gia-a", tokens.Find("HTTP://127.0.0.1:3400/")!.Token);
    }

    [Fact]
    public void GhiRoiDocLai_GiuDuTungMayChu()
    {
        var tokens = new ServerTokens();
        tokens.Set(A, new ServerLogin("gia-a", 7, "an"));
        tokens.Set(B, new ServerLogin("gia-b", 9, "binh"));
        tokens.Remove("http://khong-co.example.test");

        var read = ServerTokens.Parse(tokens.Format());

        Assert.Equal("gia-a", read.Find(A)!.Token);
        Assert.Equal(9, read.Find(B)!.AuthorId);
        Assert.Equal("binh", read.Find("https://cad.example.test:443/")!.AuthorName);
        Assert.True(read.Remove(A));
        Assert.Null(read.Find(A));
        Assert.False(read.IsEmpty);
        read.Remove(B);
        Assert.True(read.IsEmpty);
    }

    [Fact]
    public void TepKieuCu_GanVaoMayChuDangCauHinh_KhongPhaiMayChuKhac()
    {
        var tokens = ServerTokens.Parse("gia-cu");
        Assert.Null(tokens.Find(A));
        Assert.False(tokens.BindLegacy(string.Empty)); // chưa cấu hình: chưa gắn, chưa mất
        Assert.Equal("gia-cu", ServerTokens.Parse(tokens.Format()).Legacy);

        Assert.True(tokens.BindLegacy(A));

        Assert.Equal("gia-cu", tokens.Find(A)!.Token);
        Assert.Null(tokens.Find(B));
        Assert.Null(ServerTokens.Parse(tokens.Format()).Legacy);
        Assert.False(tokens.BindLegacy(B));
        Assert.Null(tokens.Find(B));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("{hong")]
    [InlineData("{\"servers\":{\"http://a\":\"x\"}}")]
    public void NoiDungHong_ThanhChuaDangNhap(string? content)
    {
        Assert.True(ServerTokens.Parse(content).IsEmpty);
    }

    [Theory]
    [InlineData("", A, A, false)]
    [InlineData(null, A, A, false)]
    [InlineData("http://127.0.0.1:3400/", A, A, false)]
    [InlineData(B, A, B, true)]
    [InlineData(B, "", B, true)]
    public void MayChuCuaKho(string? repoUrl, string configured, string expected, bool expectedDiffers)
    {
        Assert.Equal(expected, ServerUrl.OfRepo(repoUrl, configured, out var differs));
        Assert.Equal(expectedDiffers, differs);
    }

    [Fact]
    public void ChuTienDo()
    {
        Assert.Equal("Đang gửi: 5/12 object", new SyncProgress("upload", 5, 12).Describe());
        Assert.Equal("Đang tải về: đã nhận 40 object", new SyncProgress("fetch", 40, 40).Describe());
        Assert.DoesNotContain("0", new SyncProgress("fetch", 0, 0).Describe());
    }
}
