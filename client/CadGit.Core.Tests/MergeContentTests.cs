using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests;

/// <summary>Gộp nội dung (spec/protocol.md §6.10): vector merge-content/*.json và ca lỗi.</summary>
public class MergeContentTests
{
    private static readonly JArray Cases = (JArray)TestUtil.ParseFile("merge-content/canonical.json");

    private static readonly JArray BlockCases = (JArray)TestUtil.ParseFile("merge-content/block.json");

    public static IEnumerable<object[]> CaseNames() => Cases.Concat(BlockCases).Select(c => new object[] { (string)c["name"]! });

    [Fact]
    public void VectorCoItNhat29Ca_TenKhongTrung()
    {
        Assert.True(Cases.Count >= 29, "merge-content/canonical.json có " + Cases.Count + " ca");
        Assert.True(BlockCases.Count >= 4, "merge-content/block.json có " + BlockCases.Count + " ca");
        Assert.Equal(Cases.Count + BlockCases.Count, CaseNames().Select(c => (string)c[0]).Distinct().Count());
    }

    private static JToken Case(string name) => Cases.Concat(BlockCases).Single(c => (string)c["name"]! == name);

    private static MergeResult MergeOf(JToken testCase) => Merge.MergeSnapshots(
        SnapshotValidator.Validate(testCase["base"]),
        SnapshotValidator.Validate(testCase["ours"]),
        SnapshotValidator.Validate(testCase["theirs"]));

    private static JToken StateToJson(object? state) => state switch
    {
        null => JValue.CreateNull(),
        ObjectState o => new JObject { ["layer"] = o.Layer, ["blob"] = o.Blob },
        _ => TestUtil.LayerInfoToJToken((LayerInfo)state),
    };

    /// <summary>Qua chuỗi rồi đọc lại, để `null` của C# thành null của JSON khi so.</summary>
    private static JToken ResultToJson(MergeResult result) => TestUtil.Parse(new JObject
    {
        ["merged"] = SnapshotValidator.ToJObject(result.Merged),
        ["conflicts"] = new JArray(result.Conflicts.Select(c => new JObject
        {
            ["oid"] = c.Oid,
            ["layer"] = c.Layer,
            ["kind"] = c.Kind,
            ["base"] = StateToJson(c.Base),
            ["ours"] = StateToJson(c.Ours),
            ["theirs"] = StateToJson(c.Theirs),
        })),
        ["blobs"] = new JArray(result.Blobs.Select(b => new JObject { ["hash"] = b.Hash, ["body"] = b.Body })),
    }.ToString());

    /// <summary>So giá trị, không so thứ tự khóa (JSON chuẩn hóa cấm null nên không dùng được cho xung đột).</summary>
    private static void AssertSame(JToken expected, JToken actual) =>
        Assert.True(JToken.DeepEquals(expected, actual), "mong đợi:\n" + expected + "\nđược:\n" + actual);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void MergeContents_DungVector(string name)
    {
        var testCase = Case(name);
        var bodies = (JObject)testCase["bodies"]!;
        var plain = MergeOf(testCase);
        var before = ResultToJson(plain);

        var result = Merge.MergeContents(plain, hash => (string?)bodies[hash]);

        AssertSame(testCase["expected"]!, ResultToJson(result));
        AssertSame(before, ResultToJson(plain)); // hàm thuần
        foreach (var blob in result.Blobs)
        {
            Assert.Equal(blob.Hash, ObjectHash.Hash(ObjectKind.Blob, blob.Body));
            Entities.ValidateBlob((JObject)CanonicalJson.ParseCanonical(blob.Body));
        }
    }

    [Fact]
    public void ThieuBlob_NemLoi_KhongCoiLaXungDot()
    {
        var testCase = Case("ours-color-theirs-geom");
        var bodies = (JObject)testCase["bodies"]!;
        var plain = MergeOf(testCase);
        var state = (ObjectState)plain.Conflicts.Single().Theirs!;

        var error = Assert.Throws<CoreException>(() =>
            Merge.MergeContents(plain, hash => hash == state.Blob ? null : (string?)bodies[hash]));

        Assert.Equal("missing_reference", error.Details["reason"]);
    }
}
