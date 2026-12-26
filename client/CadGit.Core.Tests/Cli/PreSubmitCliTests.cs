using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Cli
{
    /// <summary>Test đổi biến môi trường và thư mục hiện tại của cả tiến trình: không chạy cùng lúc với test khác.</summary>
    [CollectionDefinition("cli-env", DisableParallelization = true)]
    public sealed class CliEnvCollection
    {
    }

    /// <summary>`revert` không tham số (7), tham số lạ (7), `--select` trước `-m` và clone hỏng giữa chừng (11).</summary>
    [Collection("cli-env")]
    public class PreSubmitCliTests : IDisposable
    {
        private static readonly string[] Variables = { "CADGIT_HOME", "CADGIT_WT", "CADGIT_TOKEN", "CADGIT_SERVER" };
        private readonly string?[] _old = Variables.Select(Environment.GetEnvironmentVariable).ToArray();
        private readonly string _workDir = Path.Combine(Path.GetTempPath(), "cadgit cli", "truoc khi nop " + Guid.NewGuid().ToString("N"));

        public PreSubmitCliTests()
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

        private JObject Doc() => JObject.Parse(File.ReadAllText(WtPath));

        private void Save(JObject doc) => File.WriteAllText(WtPath, doc.ToString(Formatting.None) + "\n");

        private static JObject Line(string handle, double x2) => new JObject
        {
            ["handle"] = handle,
            ["layer"] = "A",
            ["type"] = "Line",
            ["geom"] = new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) },
            ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
        };

        private void CommittedTwoLines()
        {
            Assert.Equal(0, Run("init").Code);
            var doc = Doc();
            doc["layers"] = new JObject
            {
                ["A"] = new JObject
                {
                    ["name"] = "A",
                    ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
                },
            };
            doc["entities"] = new JArray(Line("101", 5), Line("102", 6));
            Save(doc);
            new CadGit.Cli.CliConfig { Server = "http://x", AuthorId = 12, AuthorName = "a" }.Save();
            Assert.Equal(0, Run("add", "A").Code);
            Assert.Equal(0, Run("commit", "-m", "goc").Code);
        }

        private void MoveBoth()
        {
            var doc = Doc();
            foreach (var entity in (JArray)doc["entities"]!) ((JArray)entity["geom"]!["end"]!)[0] = 70.0;
            Save(doc);
        }

        private string[] StatusIds() =>
            JArray.Parse(Run("status", "--json").Out).Select(i => (string)i["id"]!).ToArray();

        [Fact]
        public void M7_Revert_KhongThamSo_KhongBoGi_ExitKhac0()
        {
            CommittedTwoLines();
            MoveBoth();
            var before = File.ReadAllText(WtPath);
            foreach (var args in new[] { new[] { "revert" }, new[] { "revert", "--select" }, new[] { "revert", "--selct", "x" }, new[] { "revert", "x" } })
            {
                var (code, _, err) = Run(args);
                Assert.NotEqual(0, code);
                Assert.Contains("--all", err);
                Assert.Equal(before, File.ReadAllText(WtPath));
            }
            Assert.NotEqual(0, Run("revert", "--all", "--select", StatusIds()[0]).Code);
            Assert.Equal(before, File.ReadAllText(WtPath));

            Assert.Equal(0, Run("revert", "--select", StatusIds()[0]).Code);
            Assert.Single(StatusIds());
            Assert.Equal(0, Run("revert", "--all").Code);
            Assert.Empty(StatusIds());
        }

        [Theory]
        [InlineData("login")]
        [InlineData("whoami")]
        [InlineData("init")]
        [InlineData("import")]
        [InlineData("remote", "set", "a/b")]
        [InlineData("--version")]
        [InlineData("clone", "a/b")]
        [InlineData("add", "A")]
        [InlineData("status")]
        [InlineData("commit", "-m", "x")]
        [InlineData("log")]
        [InlineData("diff")]
        [InlineData("branch", "moi")]
        [InlineData("switch", "main")]
        [InlineData("fetch")]
        [InlineData("pull")]
        [InlineData("push")]
        [InlineData("merge", "main")]
        [InlineData("resolve", "-m", "x")]
        [InlineData("revert", "--all")]
        [InlineData("license")]
        [InlineData("help")]
        public void M7_ThamSoLa_BiTuChoi_NeuTen(params string[] command)
        {
            CommittedTwoLines();
            MoveBoth();
            var before = File.ReadAllText(WtPath);
            var files = Directory.GetFileSystemEntries(_workDir, "*", SearchOption.AllDirectories).Length;
            foreach (var extra in new[] { "--khong-co", "thua" })
            {
                // `import` nhận một đường dẫn nên tham số thứ hai mới là thừa.
                var args = command.Concat(command[0] == "import" ? new[] { "nguon.dxf", extra } : new[] { extra }).ToArray();
                var (code, _, err) = Run(args);
                Assert.NotEqual(0, code);
                Assert.Contains(extra, err);
            }
            Assert.Equal(before, File.ReadAllText(WtPath));
            Assert.Equal(files, Directory.GetFileSystemEntries(_workDir, "*", SearchOption.AllDirectories).Length);
        }

        [Theory]
        [InlineData("log", "--limit")]
        [InlineData("log", "--limit", "muoi")]
        [InlineData("commit", "--select", "x", "-m")]
        [InlineData("init", "--units")]
        public void M7_ThieuHoacSaiGiaTri_BiTuChoi(params string[] args)
        {
            CommittedTwoLines();
            Assert.NotEqual(0, Run(args).Code);
        }

        [Fact]
        public void M11_Select_TruocM_KhongNuotLoiNhan()
        {
            CommittedTwoLines();
            MoveBoth();
            var ids = StatusIds();
            Assert.Equal(2, ids.Length);

            var (code, _, err) = Run("commit", "--select", ids[0], "-m", "mot duong");

            Assert.True(code == 0, err);
            Assert.Contains("mot duong", Run("log", "--limit", "1").Out);
            Assert.Equal(new[] { ids[1] }, StatusIds());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task M11_CloneHongGiuaChung_KhongDeLaiGi_ChayLaiDuoc(bool directoryMode)
        {
            using var listener = new HttpListener();
            int port = FreePort();
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            // Thông tin kho đúng, tải tiếp thì lỗi: như rớt mạng sau khi đã tạo kho.
            var serving = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await listener.GetContextAsync();
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    bool info = context.Request.Url!.AbsolutePath.EndsWith("/repos/a/b", StringComparison.Ordinal);
                    context.Response.StatusCode = info ? 200 : 404;
                    context.Response.ContentType = "application/json";
                    var body = Encoding.UTF8.GetBytes(info
                        ? "{\"id\":1,\"name\":\"b\",\"visibility\":\"private\",\"defaultBranch\":\"main\",\"units\":\"m\"}"
                        : "{\"error\":{\"code\":\"not_found\",\"message\":\"hong giua chung\"}}");
                    context.Response.OutputStream.Write(body, 0, body.Length);
                    context.Response.Close();
                }
            });
            Environment.SetEnvironmentVariable("CADGIT_SERVER", "http://127.0.0.1:" + port);
            Environment.SetEnvironmentVariable("CADGIT_TOKEN", "token-gia-cho-test");
            var cwd = Directory.GetCurrentDirectory();
            var root = Path.Combine(_workDir, "noi clone");
            Directory.CreateDirectory(root);
            if (directoryMode) Environment.SetEnvironmentVariable("CADGIT_WT", null);
            else Environment.SetEnvironmentVariable("CADGIT_WT", "json:" + Path.Combine(root, "b.json"));
            try
            {
                Directory.SetCurrentDirectory(root);
                for (int i = 0; i < 2; i++)
                {
                    var (code, _, err) = Run("clone", "a/b");
                    Assert.Equal(1, code);
                    Assert.Contains("hong giua chung", err);
                    Assert.Empty(Directory.GetFileSystemEntries(root));
                }
            }
            finally
            {
                Directory.SetCurrentDirectory(cwd);
                listener.Stop();
            }
            await serving;
        }

        private static int FreePort()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
