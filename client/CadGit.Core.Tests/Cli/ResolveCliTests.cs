using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Cli
{
    /// <summary>
    /// Các cờ của `cadgit resolve`. Mỗi test tự dựng hai nhánh trên bản vẽ JSON (fixture):
    /// X, Y đổi hình ở cả hai bên; Z đổi màu một bên, đổi hình bên kia (tự gộp); layer A đổi màu cả hai bên.
    /// </summary>
    [Collection("cli-env")]
    public class ResolveCliTests : IDisposable
    {
        private const string LayerA = "layer:A";
        private static readonly string[] Variables = { "CADGIT_HOME", "CADGIT_WT", "CADGIT_TOKEN", "CADGIT_SERVER" };
        private readonly string?[] _old = Variables.Select(Environment.GetEnvironmentVariable).ToArray();
        private readonly string _workDir = Path.Combine(Path.GetTempPath(), "cadgit cli", "giai xung dot " + Guid.NewGuid().ToString("N"));
        private string _x = string.Empty;
        private string _y = string.Empty;
        private string _z = string.Empty;

        public ResolveCliTests()
        {
            Directory.CreateDirectory(_workDir);
            Environment.SetEnvironmentVariable("CADGIT_HOME", Path.Combine(_workDir, "home"));
            Environment.SetEnvironmentVariable("CADGIT_WT", "json:" + WtPath);
            Environment.SetEnvironmentVariable("CADGIT_TOKEN", null);
            Environment.SetEnvironmentVariable("CADGIT_SERVER", null);
        }

        public void Dispose()
        {
            for (int i = 0; i < Variables.Length; i++) Environment.SetEnvironmentVariable(Variables[i], _old[i]);
            try
            {
                Directory.Delete(_workDir, true);
            }
            catch (IOException)
            {
            }
        }

        private string WtPath => Path.Combine(_workDir, "drawing.json");

        private static (int Code, string Out, string Err) Run(params string[] args)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            int code = CadGit.Cli.CliApp.Run(args, stdout, stderr);
            return (code, stdout.ToString(), stderr.ToString());
        }

        private static void Ok(params string[] args)
        {
            var (code, _, err) = Run(args);
            Assert.True(code == 0, string.Join(" ", args) + ": " + err);
        }

        private JObject Doc() => JObject.Parse(File.ReadAllText(WtPath));

        private void Edit(Action<JObject> edit)
        {
            var doc = Doc();
            edit(doc);
            File.WriteAllText(WtPath, doc.ToString(Formatting.None) + "\n");
        }

        private static JToken Entity(JObject doc, string oid) =>
            doc["entities"]!.Single(e => (string?)e["xdata"]?["oid"] == oid);

        private static void SetEnd(JObject doc, string oid, double x2) => Entity(doc, oid)["geom"]!["end"]![0] = x2;

        private static void SetLayerColor(JObject doc, string color) => doc["layers"]!["A"]!["props"]!["color"] = color;

        private double End(string oid) => (double)Entity(Doc(), oid)["geom"]!["end"]![0]!;

        private string LayerColor() => (string)Doc()["layers"]!["A"]!["props"]!["color"]!;

        private static JObject Line(string handle, double x2) => new JObject
        {
            ["handle"] = handle,
            ["layer"] = "A",
            ["type"] = "Line",
            ["geom"] = new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) },
            ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
        };

        /// <summary>Nhánh `phu` (họ): X=50, Y=60, Z màu đỏ, layer A aci:1. `main` (mình): X=51, Y=61, Z=71, layer A aci:2.</summary>
        private void TwoBranches()
        {
            Ok("init");
            Edit(doc =>
            {
                doc["layers"] = new JObject
                {
                    ["A"] = new JObject
                    {
                        ["name"] = "A",
                        ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
                    },
                };
                doc["entities"] = new JArray(Line("101", 5), Line("102", 6), Line("103", 7));
            });
            new CadGit.Cli.CliConfig { Server = "http://x", AuthorId = 12, AuthorName = "a" }.Save();
            Ok("add", "A");
            Ok("commit", "-m", "goc");
            string OidOf(string handle) => (string)Doc()["entities"]!.Single(e => (string)e["handle"]! == handle)["xdata"]!["oid"]!;
            (_x, _y, _z) = (OidOf("101"), OidOf("102"), OidOf("103"));
            Ok("branch", "phu");
            Ok("switch", "phu");
            Edit(doc =>
            {
                SetEnd(doc, _x, 50);
                SetEnd(doc, _y, 60);
                Entity(doc, _z)["props"]!["color"] = "aci:1";
                SetLayerColor(doc, "aci:1");
            });
            Ok("commit", "-m", "ho sua");
            Ok("switch", "main");
            Edit(doc =>
            {
                SetEnd(doc, _x, 51);
                SetEnd(doc, _y, 61);
                SetEnd(doc, _z, 71);
                SetLayerColor(doc, "aci:2");
            });
            Ok("commit", "-m", "minh sua");
        }

        private void Merging()
        {
            TwoBranches();
            Assert.Equal(2, Run("merge", "phu").Code);
        }

        private Dictionary<string, string> Disk() =>
            Directory.GetFiles(_workDir, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

        /// <summary>Lệnh phải thất bại, nêu `expected`, và không đổi tệp nào.</summary>
        private void Refused(string expected, params string[] args)
        {
            var before = Disk();
            var (code, _, err) = Run(args);
            Assert.Equal(1, code);
            Assert.Contains(expected, err);
            Assert.Equal(before, Disk());
        }

        private void RequireFinished()
        {
            Assert.Equal(string.Empty, Run("status").Out);
            Assert.False(File.Exists(Path.Combine(WtPath + ".cadgit", "MERGE_HEAD")));
            Assert.Equal(71, End(_z));
            Assert.Equal("aci:1", (string?)Entity(Doc(), _z)["props"]!["color"]);
        }

        [Fact]
        public void Merge_CoXungDot_GoiYDuCacCo()
        {
            TwoBranches();

            var (code, _, err) = Run("merge", "phu");

            Assert.Equal(2, code);
            Assert.Contains("có 3 xung đột", err);
            foreach (var flag in new[] { "--list", "--keep-ours", "--take-theirs", "--keep-both", "--all-ours", "--all-theirs", "--abort" })
            {
                Assert.Contains(flag, err);
                Assert.Contains(flag, Run("help").Out);
            }
        }

        [Fact]
        public void List_InTungXungDot_KhongDoiGi()
        {
            Merging();
            var before = Disk();

            var (code, text, _) = Run("resolve", "--list");
            var (jsonCode, json, _) = Run("resolve", "--list", "--json");

            Assert.Equal(0, code);
            Assert.Equal(0, jsonCode);
            Assert.Equal(before, Disk());
            var line = Assert.Single(text.Split('\n'), l => l.StartsWith(_x, StringComparison.Ordinal));
            foreach (var part in new[] { "edit-edit", "layer A", "Line", "geom" }) Assert.Contains(part, line);
            line = Assert.Single(text.Split('\n'), l => l.StartsWith(LayerA, StringComparison.Ordinal));
            Assert.Contains("color (mình aci:2, họ aci:1)", line);
            Assert.DoesNotContain(_z, text);

            var items = JArray.Parse(json);
            Assert.Equal(3, items.Count);
            var x = items.Single(i => (string?)i["key"] == _x);
            Assert.Equal("edit-edit", (string?)x["kind"]);
            Assert.Equal("A", (string?)x["layer"]);
            Assert.Equal("Line", (string?)x["type"]);
            Assert.Equal("geom", (string?)Assert.Single((JArray)x["differences"]!)["part"]);
            var layer = items.Single(i => (string?)i["key"] == LayerA);
            Assert.Equal("layer-props", (string?)layer["kind"]);
            var difference = Assert.Single((JArray)layer["differences"]!);
            Assert.Equal(new[] { "color", "aci:2", "aci:1" }, new[] { "part", "ours", "theirs" }.Select(k => (string)difference[k]!));
        }

        [Fact]
        public void CachGoiCu_NeuTungKhoa_VanChay()
        {
            Merging();

            Ok("resolve", "--keep-ours", _x, "--take-theirs", _y, "--take-theirs", LayerA, "-m", "gop");

            Assert.Equal(51, End(_x));
            Assert.Equal(60, End(_y));
            Assert.Equal("aci:1", LayerColor());
            Assert.Contains("gop", Run("log", "--limit", "1").Out);
            RequireFinished();
        }

        [Theory]
        [InlineData("--all-ours", 51, 61, "aci:2")]
        [InlineData("--all-theirs", 50, 60, "aci:1")]
        public void All_ApChoMoiXungDot(string flag, double x, double y, string layerColor)
        {
            Merging();

            Ok("resolve", flag, "-m", "gop");

            Assert.Equal(x, End(_x));
            Assert.Equal(y, End(_y));
            Assert.Equal(layerColor, LayerColor());
            RequireFinished();
        }

        [Fact]
        public void All_KhoaNeuRiengDuocUuTien_DuDungTruocHaySau()
        {
            Merging();

            Ok("resolve", "--keep-ours", _x, "--all-theirs", "--keep-ours", LayerA, "-m", "gop");

            Assert.Equal(51, End(_x));
            Assert.Equal(60, End(_y));
            Assert.Equal("aci:2", LayerColor());
            RequireFinished();
        }

        [Fact]
        public void All_KhongDoiLuaChonDaCo_VaDoiYTungKhoaDuoc()
        {
            Merging();
            var (code, _, err) = Run("resolve", "--take-theirs", _x, "-m", "chua du");
            Assert.Equal(1, code);
            Assert.Contains("còn 2 xung đột", err);
            Assert.Equal(2, JArray.Parse(Run("resolve", "--list", "--json").Out).Count);
            (code, _, _) = Run("resolve", "--take-theirs", _y, "-m", "van chua du");
            Assert.Equal(1, code);

            Ok("resolve", "--all-ours", "--keep-ours", _y, "-m", "gop");

            Assert.Equal(50, End(_x)); // đã chọn ở lần trước, --all-ours không đụng tới
            Assert.Equal(61, End(_y)); // nêu đích danh nên đổi được
            Assert.Equal("aci:2", LayerColor());
            RequireFinished();
        }

        [Fact]
        public void KeepBoth_ThemMotObject()
        {
            Merging();

            Ok("resolve", "--keep-both", _x, "--all-ours", "-m", "gop");

            Assert.Equal(new[] { 50.0, 51, 61, 71 },
                Doc()["entities"]!.Select(e => (double)e["geom"]!["end"]![0]!).OrderBy(v => v));
            RequireFinished();
        }

        [Fact]
        public void Abort_VeHead_KhongCanLoiNhan()
        {
            Merging();
            Assert.Equal(1, Run("resolve", "--take-theirs", _x, "-m", "chua du").Code);
            var log = Run("log", "--limit", "1").Out;

            Ok("resolve", "--abort");

            Assert.Equal(log, Run("log", "--limit", "1").Out);
            Assert.Equal(new[] { 51.0, 61, 71 }, new[] { End(_x), End(_y), End(_z) });
            Assert.Equal("bylayer", (string?)Entity(Doc(), _z)["props"]!["color"]);
            Assert.Equal("aci:2", LayerColor());
            Assert.Equal(string.Empty, Run("status").Out);
            Refused("không có merge đang dở", "resolve", "--abort");
            Assert.Equal(2, Run("merge", "phu").Code);
        }

        [Fact]
        public void GoiSai_BaoLoiRo_KhongDoiGi()
        {
            TwoBranches();
            foreach (var args in new[] { new[] { "--list" }, new[] { "--abort" }, new[] { "--all-ours", "-m", "x" } })
                Refused("không có merge đang dở", new[] { "resolve" }.Concat(args).ToArray());
            Assert.Equal(2, Run("merge", "phu").Code);

            Refused("--all-ours, --all-theirs", "resolve", "--all-ours", "--all-theirs", "-m", "x");
            Refused("-m", "resolve", "--all-ours");
            Refused("--abort", "resolve", "--abort", "-m", "x");
            Refused("--abort", "resolve", "--all-ours", "--abort");
            Refused("--list", "resolve", "--list", "--abort");
            Refused("--list", "resolve", "--list", "--keep-ours", _x);
            Refused("--keep-ours", "resolve", "-m", "x", "--keep-ours");
            // Khóa lạ, object đã tự gộp, layer viết thiếu tiền tố: đều không phải xung đột đang mở.
            foreach (var key in new[] { "khong-co", _z, "A", "layer:B" })
                Refused("không phải xung đột đang mở: " + key, "resolve", "--all-ours", "--take-theirs", key, "-m", "x");
            Refused(LayerA, "resolve", "--keep-both", LayerA, "--all-ours", "-m", "x");
            Assert.Equal(3, JArray.Parse(Run("resolve", "--list", "--json").Out).Count);
        }
    }
}
