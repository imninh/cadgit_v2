using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace CadGit.Core.Tests;

/// <summary>Số lần nạp commit, lịch sử dài và đối chiếu kết quả của <see cref="CommitGraph"/>.</summary>
public class CommitGraphTests
{
    /// <summary>Lịch sử thẳng c0 → c1 → …, đếm số lần gọi hàm nạp cha.</summary>
    private sealed class Linear
    {
        public int Loads;

        public IReadOnlyList<string> Parents(string hash)
        {
            Loads++;
            int index = int.Parse(hash.Substring(1));
            return index == 0 ? Array.Empty<string>() : new[] { "c" + (index - 1) };
        }
    }

    [Fact]
    public void LoadMergeBaseNapMoiCommitDungMotLan()
    {
        var history = new Linear();
        Assert.Equal("c1998", CommitGraph.MergeBase("c1999", "c1998", history.Parents));
        Assert.Equal(2000, history.Loads);
    }

    [Fact]
    public void LoadIsAncestorNapMoiCommitToiDaMotLan()
    {
        var history = new Linear();
        Assert.True(CommitGraph.IsAncestor("c0", "c1999", history.Parents));
        Assert.Equal(1999, history.Loads);
    }

    [Fact]
    public void LoadGenerationNapMoiCommitDungMotLan()
    {
        var history = new Linear();
        Assert.Equal(1999, CommitGraph.Generation("c1999", history.Parents));
        Assert.Equal(2000, history.Loads);
    }

    [Fact]
    public void LichSu10000CommitKhongTranNganXep()
    {
        var history = new Linear();
        Assert.Equal(9999, CommitGraph.Generation("c9999", history.Parents));
        Assert.True(CommitGraph.IsAncestor("c0", "c9999", history.Parents));
        Assert.False(CommitGraph.IsAncestor("c9999", "c0", history.Parents));
        Assert.Equal("c9998", CommitGraph.MergeBase("c9999", "c9998", history.Parents));
    }

    /// <summary>
    /// Đồ thị ngẫu nhiên có nhánh và merge (hạt giống cố định). Cha luôn đứng trước
    /// con; hash ngẫu nhiên để luật hòa theo byte được dùng.
    /// </summary>
    [Fact]
    public void KetQuaKhongDoiTrenDoThiNgauNhien()
    {
        for (int seed = 1; seed <= 200; seed++)
        {
            var random = new Random(seed);
            var hashes = new List<string>();
            var parents = new Dictionary<string, List<string>>();
            var generations = new Dictionary<string, int>();
            int size = 2 + random.Next(40);
            for (int index = 0; index < size; index++)
            {
                var hash = random.Next(1 << 20).ToString("x5") + "-" + index;
                var chosen = new List<string>();
                // Thỉnh thoảng thêm commit gốc mới để có lịch sử không liên quan.
                if (index > 0 && random.Next(10) != 0)
                {
                    int wanted = random.Next(4) == 0 ? 2 : 1;
                    for (int i = 0; i < wanted; i++)
                    {
                        var parent = hashes[index - 1 - random.Next(Math.Min(index, 6))];
                        if (!chosen.Contains(parent)) chosen.Add(parent);
                    }
                }
                hashes.Add(hash);
                parents[hash] = chosen;
                generations[hash] = chosen.Count == 0 ? 0 : chosen.Max(p => generations[p]) + 1;
            }

            Func<string, IReadOnlyList<string>> graph = h => parents[h];
            foreach (var a in hashes)
            {
                var ancestorsA = CommitGraph.Ancestors(a, graph);
                Assert.Equal(generations[a], CommitGraph.Generation(a, graph));
                foreach (var b in hashes)
                {
                    var ancestorsB = CommitGraph.Ancestors(b, graph);
                    var expected = ancestorsA.Where(ancestorsB.Contains)
                        .OrderByDescending(h => generations[h])
                        .ThenBy(h => h, StringComparer.Ordinal)
                        .FirstOrDefault();
                    Assert.Equal(expected, CommitGraph.MergeBase(a, b, graph));
                    Assert.Equal(ancestorsB.Contains(a), CommitGraph.IsAncestor(a, b, graph));
                }
            }
        }
    }
}
