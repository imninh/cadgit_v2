using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using Xunit;

namespace CadGit.Core.Tests.Repo;

/// <summary>tên nhánh không lưu được cùng lúc (6), object hỏng được ghi lại (8), đổi tên và khóa (12).</summary>
public class PreSubmitRepoTests : RepoTestBase
{
    private static readonly string H1 = new string('1', 64);
    private static readonly string H2 = new string('2', 64);

    private LocalRepo Opened() => LocalRepo.Init(RepoDir(), DefaultConfig());

    private string ObjectPath(string hash) =>
        Path.Combine(RepoDir(), "objects", hash.Substring(0, 2), hash.Substring(2) + ".json");

    // ---------------------------------------------------------------- mục 6

    [Theory]
    [InlineData("main", "Main")]
    [InlineData("dev", "dev/x")]
    [InlineData("dev/x", "dev")]
    [InlineData("Dev/x", "dev/x/y")]
    [InlineData("Dev/x", "dev/y")]
    public void M6_TenNhanhDungDo_BaoCaHaiTen_KhongGhiDe(string existing, string added)
    {
        var refs = Opened().Refs;
        refs.WriteBranch(existing, H1, "co truoc");
        refs.WriteRemote(existing, H1);

        foreach (var write in new Action[] { () => refs.WriteBranch(added, H2, "them"), () => refs.WriteRemote(added, H2) })
        {
            var error = Assert.Throws<CoreException>(write);
            Assert.Contains("'" + existing + "'", error.Message);
            Assert.Contains("'" + added + "'", error.Message);
        }
        Assert.Equal(H1, refs.ReadBranch(existing));
        Assert.Equal(H1, refs.ReadRemote(existing));
        Assert.Equal(new[] { existing }, refs.ListBranches());
        Assert.Null(refs.ReadBranch(added));
        Assert.Null(refs.ReadRemote(added));
    }

    [Fact]
    public void M6_XoaNhanhTrongThuMuc_RoiTaoNhanhCungTenThuMuc()
    {
        var refs = Opened().Refs;
        refs.WriteBranch("dev/x", H1, "co truoc");
        refs.DeleteBranch("dev/x");
        refs.WriteBranch("dev", H2, "them");
        Assert.Equal(H2, refs.ReadBranch("dev"));

        // Kho cũ còn thư mục rỗng do bản trước để lại.
        Directory.CreateDirectory(Path.Combine(RepoDir(), "refs", "heads", "cu", "con"));
        refs.WriteBranch("cu", H2, "them");
        Assert.Equal(H2, refs.ReadBranch("cu"));
    }

    // ---------------------------------------------------------------- mục 8

    [Theory]
    [InlineData("rong")]
    [InlineData("so khong")]
    [InlineData("cat cut")]
    [InlineData("sai mot ky tu")]
    public void M8_ObjectHong_PutGhiLaiNoiDungDung(string damage)
    {
        const string body = "{\"n\":7,\"t\":\"p\",\"v\":1}";
        var store = Opened().Objects;
        var hash = store.Put(ObjectKind.Blob, body);
        var path = ObjectPath(hash);
        var good = File.ReadAllBytes(path);
        var bad = damage == "rong" ? new byte[0]
            : damage == "so khong" ? new byte[good.Length]
            : damage == "cat cut" ? good.Take(good.Length / 2).ToArray()
            : good.Select((b, i) => i == good.Length - 9 ? (byte)'9' : b).ToArray();
        File.WriteAllBytes(path, bad);
        Assert.Throws<CoreException>(() => store.Get(hash));

        Assert.Equal(hash, store.Put(ObjectKind.Blob, body));

        Assert.Equal(body, store.Get(hash).Body);
        Assert.Equal(good, File.ReadAllBytes(path));
    }

    [Fact]
    public void M8_TepObjectRong_KhongTinhLaDaCo()
    {
        var store = Opened().Objects;
        var hash = store.Put(ObjectKind.Blob, "{\"n\":8,\"t\":\"p\",\"v\":1}");
        File.WriteAllBytes(ObjectPath(hash), new byte[0]);
        Assert.False(store.Has(hash));
    }

    // ---------------------------------------------------------------- mục 12

    [Fact]
    public void M12_DoiTen_ThuLaiKhiBiTuChoiTruyCapTamThoi()
    {
        var retry = typeof(LocalRepo).Assembly.GetType("CadGit.Core.Repo.AtomicFile")!
            .GetMethod("Retry", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(retry != null, "AtomicFile chưa có Retry");
        int calls = 0;
        Action denied = () =>
        {
            calls++;
            if (calls == 1) throw new UnauthorizedAccessException("tam thoi");
            if (calls == 2) throw new IOException("tam thoi");
        };
        retry!.Invoke(null, new object[] { denied });
        Assert.Equal(3, calls);

        Action always = () => throw new UnauthorizedAccessException("mai mai");
        var error = Assert.Throws<TargetInvocationException>(() => retry.Invoke(null, new object[] { always }));
        Assert.IsType<UnauthorizedAccessException>(error.InnerException);
    }

    [Fact]
    public async Task M12_KhoaKho_KhongPhanBietHoaThuongCuaDuongDan()
    {
        var dir = RepoDir("Ban Ve.cadgit");
        using (RepoLock.Acquire(dir, TimeSpan.FromSeconds(5)))
        {
            // Mutex thuộc về luồng, nên phải thử giữ ở luồng khác.
            var taken = await Task.Factory.StartNew(() =>
            {
                try
                {
                    using (RepoLock.Acquire(Path.Combine(WorkDir, "BAN VE.CADGIT") + Path.DirectorySeparatorChar, TimeSpan.FromMilliseconds(200)))
                        return true;
                }
                catch (CoreException)
                {
                    return false;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.False(taken, "hai cách viết hoa thường của cùng một kho giữ được hai khóa cùng lúc");
        }
    }
}
