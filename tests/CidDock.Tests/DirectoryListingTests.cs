using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class DirectoryListingTests
{
    private const string Cid = "bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi";

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    [Fact]
    public void ParseDirectoryJson_ParsesEntriesWithTypeAndSize()
    {
        const string body = """
        {"Entries":[
          {"Name":"a.txt","Type":0,"Size":5,"Hash":"bafy"},
          {"Name":"sub","Type":1,"Size":0,"Hash":"bafy"}
        ]}
        """;

        var entries = DownloadEngine.ParseDirectoryJson(body);

        Assert.NotNull(entries);
        Assert.Equal(2, entries!.Count);
        Assert.Equal("a.txt", entries[0].Name);
        Assert.False(entries[0].IsDirectory);
        Assert.Equal(5, entries[0].Size);
        Assert.True(entries[1].IsDirectory);
    }

    [Fact]
    public void ParseDirectoryJson_ReturnsNullWhenBodyIsNotADirectoryListing()
    {
        Assert.Null(DownloadEngine.ParseDirectoryJson("not json at all"));
        Assert.Null(DownloadEngine.ParseDirectoryJson("{\"Data\":\"hello\"}"));
        Assert.Null(DownloadEngine.ParseDirectoryJson(""));
    }

    [Fact]
    public void ParseDirectoryHtml_ParsesCurrentLevelLinksOnly()
    {
        var body = """
        <html><body>
          <a href="/ipfs/CID/">..</a>
          <a href="/ipfs/CID/a.txt">a.txt</a>
          <a href="/ipfs/CID/sub/">sub</a>
          <a href="/ipfs/OTHER/x.bin">x.bin</a>
          <a href="https://other.example/ipfs/CID/c.bin">c.bin</a>
        </body></html>
        """.Replace("CID", Cid);

        var entries = DownloadEngine.ParseDirectoryHtml(body, Cid, null);

        Assert.NotNull(entries);
        Assert.Equal(3, entries!.Count);
        Assert.Contains(entries, e => e.Name == "a.txt" && !e.IsDirectory);
        Assert.Contains(entries, e => e.Name == "sub" && e.IsDirectory);
        Assert.Contains(entries, e => e.Name == "c.bin" && !e.IsDirectory);
        Assert.DoesNotContain(entries, e => e.Name == "x.bin");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("a/b", true)]
    [InlineData("a", true)]
    [InlineData("../x", false)]
    [InlineData("a/../b", false)]
    [InlineData("a/..", false)]
    [InlineData("/abs", false)]
    [InlineData("C:\\abs", false)]
    public void IsSafeRelativeDirectory_RejectsTraversal(string? dir, bool expected)
    {
        Assert.Equal(expected, DownloadEngine.IsSafeRelativeDirectory(dir));
    }

    [Fact]
    public async Task DirectoryDownload_ExpandsIntoSeparateTasksPreservingStructure()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-dir-" + Guid.NewGuid().ToString("N"));
        var downloadDir = Path.Combine(root, "downloads");
        Directory.CreateDirectory(downloadDir);
        try
        {
            var store = new SecretStore(Path.Combine(root, "vault.json"));
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw",
                Name = "GW",
                BaseUrl = "https://gw.test",
                AuthMode = "PinataHeader",
                Token = "test-token"
            });
            store.SetActiveGateway("gw");
            store.UpdatePreferences(downloadDir, parallelWorkers: 2, theme: null);

            const string rootJson = "{\"Entries\":[{\"Name\":\"a.txt\",\"Type\":0,\"Size\":5},{\"Name\":\"sub\",\"Type\":1,\"Size\":0}]}";
            const string subJson = "{\"Entries\":[{\"Name\":\"b.bin\",\"Type\":0,\"Size\":3}]}";

            var handler = new StubHttpHandler((req, _) =>
            {
                var uri = req.RequestUri!;
                var path = uri.AbsolutePath;
                var isJson = uri.Query.Contains("format=json", StringComparison.OrdinalIgnoreCase);
                var isHead = req.Method == HttpMethod.Head;

                HttpResponseMessage resp;
                if (isJson && path == "/ipfs/" + Cid)
                    resp = Json(rootJson);
                else if (isJson && path == "/ipfs/" + Cid + "/sub")
                    resp = Json(subJson);
                else if (path == "/ipfs/" + Cid + "/a.txt")
                    resp = FileResponse(Encoding.UTF8.GetBytes("aaaaa"), isHead);
                else if (path == "/ipfs/" + Cid + "/sub/b.bin")
                    resp = FileResponse(Encoding.UTF8.GetBytes("bbb"), isHead);
                else
                    resp = new HttpResponseMessage(HttpStatusCode.NotFound);
                return Task.FromResult(resp);
            });

            using var engine = new DownloadEngine(store, _ => { }, TimeSpan.FromSeconds(30), handler, logger: null, maxConcurrentTasks: 2);

            var item = new ParsedCidItem(Cid, null, null);
            var listing = await engine.TryGetDirectoryListingAsync(item, null);

            Assert.NotNull(listing);
            Assert.Equal(2, listing!.FileCount);
            Assert.Equal(8, listing.TotalBytes);
            Assert.Equal(Cid, listing.RootName);

            var created = engine.EnqueueDirectory(item, listing);
            Assert.Equal(2, created.Count);
            foreach (var t in created)
                await WaitForFinalAsync(engine, t.Id);

            var a = engine.GetAllTasks().Single(t => t.FileName == "a.txt");
            Assert.Equal(DownloadTaskStatus.Completed, a.Status);
            Assert.True(File.Exists(Path.Combine(downloadDir, Cid, "a.txt")));
            Assert.Equal(Cid + "/a.txt", a.RelativePath);

            var b = engine.GetAllTasks().Single(t => t.FileName == "b.bin");
            Assert.Equal(DownloadTaskStatus.Completed, b.Status);
            Assert.True(File.Exists(Path.Combine(downloadDir, Cid, "sub", "b.bin")));
            Assert.Equal(Cid + "/sub/b.bin", b.RelativePath);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ParseDirectoryHtml_SubDirectory_ResolvesAbsoluteAndRelativeLinks()
    {
        var html = $@"
            <a href=""/ipfs/{Cid}/"">..</a>
            <a href=""/ipfs/{Cid}/sub/deep.bin?filename=deep.bin"">deep.bin</a>
            <a href=""/ipfs/{Cid}/sub/nested/"">nested/</a>
            <a href=""relative.txt"">relative.txt</a>
            <a href=""../escape.txt"">escape</a>";

        var entries = DownloadEngine.ParseDirectoryHtml(html, Cid, "/sub");
        Assert.NotNull(entries);
        Assert.Equal(3, entries!.Count);
        Assert.Contains(entries, e => e.Name == "deep.bin" && !e.IsDirectory);
        Assert.Contains(entries, e => e.Name == "nested" && e.IsDirectory);
        Assert.Contains(entries, e => e.Name == "relative.txt" && !e.IsDirectory);
    }

    [Fact]
    public async Task TryGetDirectoryListingAsync_WithSubPathRoot_DoesNotDuplicatePrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-dirsub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new SecretStore(Path.Combine(root, "vault.json"));
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw1",
                Name = "Test",
                BaseUrl = "https://gw.example.com",
                AuthMode = nameof(AuthMode.None)
            });
            store.SetActiveGateway("gw1");
            store.UpdatePreferences(Path.Combine(root, "dl"), 2, null);

            var handler = new StubHttpHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == $"/ipfs/{Cid}/foo/bar")
                    return Task.FromResult(Json("""{"Entries":[{"Name":"hello.txt","Type":0,"Size":5}]}"""));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var engine = new DownloadEngine(store, _ => { }, customHandler: handler);
            var item = new ParsedCidItem(Cid, "/foo/bar", "bar", false);
            var listing = await engine.TryGetDirectoryListingAsync(item, null);

            Assert.NotNull(listing);
            Assert.Equal("bar", listing!.RootName);
            var file = Assert.Single(listing.Files);
            Assert.Equal("hello.txt", file.RelativePath);
            Assert.Equal("/foo/bar/hello.txt", file.SubPath);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage FileResponse(byte[] bytes, bool head)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(head ? Array.Empty<byte>() : bytes)
        };
        resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        resp.Content.Headers.ContentLength = bytes.Length;
        resp.Content.Headers.TryAddWithoutValidation("Accept-Ranges", "bytes");
        return resp;
    }

    private static async Task<DownloadTaskSnapshot> WaitForFinalAsync(DownloadEngine engine, string taskId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var snap = engine.GetAllTasks().FirstOrDefault(t => t.Id == taskId);
            if (snap is not null && snap.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled)
                return snap;
            await Task.Delay(20);
        }
        throw new TimeoutException($"任务 {taskId} 未在时限内结束");
    }
}
