using System.Collections.Generic;
using System.Linq;
using System.Net;
using CadGit.Core.Net;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Net
{
    /// <summary>Danh sách repo (`GET /repos`) cho hộp chọn CG_INIT.</summary>
    public sealed class ListMyReposTests
    {
        [Fact]
        public async System.Threading.Tasks.Task TraVeDanhSach()
        {
            var handler = new FakeHandler();
            handler.EnqueueJson(HttpStatusCode.OK, JArray.Parse(
                "[{\"owner\":{\"login\":\"mo-than-a\",\"kind\":\"org\"},\"name\":\"hien-trang\",\"units\":\"m\",\"myPermission\":\"write\",\"empty\":false}," +
                "{\"owner\":{\"login\":\"a\",\"kind\":\"user\"},\"name\":\"rieng\",\"units\":\"mm\",\"empty\":true}]"));
            using (var client = new CadGitClient("http://x", "tok", handler))
            {
                var repos = await client.ListMyReposAsync();
                Assert.Equal(2, repos.Count);
                Assert.Equal("mo-than-a/hien-trang", repos[0].FullName);
                Assert.Equal("write", repos[0].MyPermission);
                Assert.False(repos[0].Empty);
                Assert.Equal("mm", repos[1].Units);
                Assert.Null(repos[1].MyPermission);
            }
            Assert.Contains("repos?limit=200", handler.Requests[0].RequestUri!.ToString());
        }

        /// <summary>hơn 200 kho thì vẫn lấy đủ, kể cả khi một phần còn đầy trang.</summary>
        [Fact]
        public async System.Threading.Tasks.Task HonHaiTramKho_LayDu()
        {
            var names = new List<string>();
            for (int i = 0; i < 260; i++) names.Add("an/ve-" + i.ToString("000"));
            for (int i = 0; i < 230; i++) names.Add("nhom-b/" + "abcdefghij"[i % 10] + i);
            names.Add("Zoe9/x");
            var handler = new FakeHandler();
            for (int i = 0; i < 2000; i++)
            {
                handler.Enqueue((request, _) =>
                {
                    // Như server: lọc theo chuỗi con, xếp theo tên, rồi mới cắt 200.
                    string query = System.Uri.UnescapeDataString(request.RequestUri!.Query);
                    int at = query.IndexOf("&q=", System.StringComparison.Ordinal);
                    string needle = at < 0 ? string.Empty : query.Substring(at + 3);
                    var page = names.Where(n => n.ToLowerInvariant().Contains(needle)).OrderBy(n => n, System.StringComparer.Ordinal).Take(200)
                        .Select(n => new JObject { ["owner"] = new JObject { ["login"] = n.Split('/')[0] }, ["name"] = n.Split('/')[1], ["units"] = "m" });
                    return System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StringContent(new JArray(page).ToString()),
                    });
                });
            }
            using (var client = new CadGitClient("http://x", "tok", handler))
            {
                var repos = await client.ListMyReposAsync();
                Assert.Equal(names.OrderBy(n => n, System.StringComparer.OrdinalIgnoreCase), repos.Select(r => r.FullName));
            }
        }
    }
}
