using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Sync;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.E2E.Scenarios;

/// <summary>Gộp riêng hình dạng và thuộc tính qua server thật.</summary>
[Collection("e2e")]
[Trait("Category", "E2E")]
public class ContentMergeScenarios
{
    private readonly E2EFixture _fx;

    public ContentMergeScenarios(E2EFixture fx)
    {
        _fx = fx;
    }

    /// <summary>
    /// S29: A đổi màu, B dời cùng một đường. B push trước; A bị từ chối push, pull không xung đột rồi
    /// push được. Người thứ ba clone thấy cả màu lẫn hình mới, ở đúng một object.
    /// </summary>
    [Theory]
    [InlineData("json")]
    [InlineData("dxf")]
    public async Task S29_DoiMauVaDoiHinhCungObject_PullKhongXungDot_CloneThayCaHai(string wtKind)
    {
        JObject Line(double x2, string color)
        {
            var line = VirtualUser.LineEntity("101", "A", VirtualUser.Oid1, x2);
            line["props"]!["color"] = color;
            return line;
        }

        using var a = await _fx.CreateVirtualUserAsync("s29a", "s29", wtKind);
        await a.CreateRepoAsync("s29");
        a.EnsureLayerTracked("A");
        a.WriteEntities(VirtualUser.LayerDoc(), Line(5.0, "bylayer"));
        await a.CommitAllAsync("goc");
        await a.PushAsync();
        using var b = await _fx.CreateVirtualUserAsync("s29b", "s29", wtKind);
        await _fx.AdminCallAsync(HttpMethod.Put, $"repos/{a.Login}/s29/collaborators/{b.Login}", new { permission = "write" });
        await b.CloneAsync(a.Login, "s29");

        b.WriteEntities(VirtualUser.LayerDoc(), Line(50.0, "bylayer"));
        await b.CommitAllAsync("B doi duong");
        Assert.True((await b.PushAsync()).Pushed);
        a.WriteEntities(VirtualUser.LayerDoc(), Line(5.0, "aci:1"));
        await a.CommitAllAsync("A doi mau");
        await Assert.ThrowsAsync<NonFastForwardException>(() => a.PushAsync());

        var pulled = await a.PullAsync();

        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        Assert.Equal(2, a.Repo.ReadCommit(pulled.Head).Parents.Count);
        Assert.Empty(a.Status().Items);
        Assert.True((await a.PushAsync()).Pushed);

        using var c = await _fx.CreateVirtualUserAsync("s29c", "s29", wtKind);
        await _fx.AdminCallAsync(HttpMethod.Put, $"repos/{a.Login}/s29/collaborators/{c.Login}", new { permission = "read" });
        Assert.Equal(pulled.Head, await c.CloneAsync(a.Login, "s29"));
        var drawn = Assert.Single(c.Wt.ListEntities(new[] { "A" }));
        Assert.Equal(VirtualUser.Oid1, drawn.Oid);
        var entity = drawn.ToWorkingTreeObject();
        Assert.Equal("aci:1", (string?)entity["props"]!["color"]);
        Assert.Equal(new[] { 50.0, 2.0, 0.0 }, entity["geom"]!["end"]!.Select(v => (double)v));
        Assert.Empty(c.Status().Items);
    }
}
