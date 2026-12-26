using System;
using System.IO;
using System.Linq;
using CadGit.Cli;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Cli;

/// <summary>
/// tệp cấu hình của CLI không được chứa token dạng thường khi có bộ mã hóa. Dùng bộ mã hóa giả
/// để kiểm được cả trong container; DPAPI thật kiểm ở `CliTests.CauHinh_KhongLuuTokenTho_Windows`.
/// </summary>
[Collection("cli-env")]
public sealed class CliConfigTests : IDisposable
{
    private const string Secret = "token-gia-cho-test-1234567890";

    private sealed class FakeProtector : ITokenProtector
    {
        public string Protect(string token) => "ma-hoa:" + new string(token.Reverse().ToArray());

        public string? Unprotect(string stored) =>
            stored.StartsWith("ma-hoa:", StringComparison.Ordinal) ? new string(stored.Substring(7).Reverse().ToArray()) : null;
    }

    private readonly string _home = Path.Combine(Path.GetTempPath(), "cadgit cfg " + Guid.NewGuid().ToString("N"));
    private readonly string? _oldHome = Environment.GetEnvironmentVariable("CADGIT_HOME");

    public CliConfigTests()
    {
        Directory.CreateDirectory(_home);
        Environment.SetEnvironmentVariable("CADGIT_HOME", _home);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CADGIT_HOME", _oldHome);
        Directory.Delete(_home, true);
    }

    private static void WriteOldFile(string? protectedToken) =>
        File.WriteAllText(CliConfig.ConfigPath(), new JObject
        {
            ["Server"] = "http://x", ["TokenProtected"] = protectedToken, ["AuthorId"] = 7, ["AuthorName"] = "a", ["Token"] = Secret,
        }.ToString());

    [Fact]
    public void Ghi_KhongChuaTokenThuong_DocLaiDung()
    {
        var config = new CliConfig(new FakeProtector()) { Server = "http://x", AuthorId = 7, AuthorName = "a", Token = Secret };
        Assert.DoesNotContain(Secret, config.Serialize());
        Assert.Null(JObject.Parse(config.Serialize())["Token"]);
        config.Save();
        Assert.DoesNotContain(Secret, File.ReadAllText(CliConfig.ConfigPath()));
        Assert.Equal(Secret, CliConfig.Load(new FakeProtector(), null).Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TepCu_CoTokenThuong_DungDuoc_VaGhiLaiNgay(bool alsoProtected)
    {
        WriteOldFile(alsoProtected ? new FakeProtector().Protect(Secret) : null);
        var warn = new StringWriter();
        var config = CliConfig.Load(new FakeProtector(), warn);
        Assert.Equal(Secret, config.Token);
        Assert.Equal(7, config.AuthorId);
        Assert.Equal(string.Empty, warn.ToString());
        Assert.DoesNotContain(Secret, File.ReadAllText(CliConfig.ConfigPath()));
        Assert.Equal(Secret, CliConfig.Load(new FakeProtector(), null).Token);
        Assert.Single(Directory.GetFiles(_home));
    }

    private sealed class BrokenProtector : ITokenProtector
    {
        public string Protect(string token) => throw new IOException("loi gia");

        public string? Unprotect(string stored) => null;
    }

    [Fact]
    public void TepCu_GhiLaiHong_ChiCanhBao_TokenVanDung()
    {
        WriteOldFile(null);
        var warn = new StringWriter();
        Assert.Equal(Secret, CliConfig.Load(new BrokenProtector(), warn).Token);
        Assert.Contains("Cảnh báo", warn.ToString());
        Assert.DoesNotContain(Secret, warn.ToString());
    }
}
