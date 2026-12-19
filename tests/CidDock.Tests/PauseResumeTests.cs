using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class PauseResumeTests
{
    private const string Cid = "bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi";

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;
        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request);
    }

    /// <summary>按固定块大小、带延迟地吐数据，制造一个足够长、可被暂停的下载窗口。</summary>
    private sealed class SlowStream : Stream
    {
        private readonly byte[] _data;
        private int _pos;

        public SlowStream(byte[] data, int start = 0)
        {
            _data = data;
            _pos = start;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            Thread.Sleep(8);
            return Fill(buffer.AsSpan(offset, count));
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(8, cancellationToken);
            return Fill(buffer.Span);
        }

        private int Fill(Span<byte> buffer)
        {
            var remaining = _data.Length - _pos;
            if (remaining <= 0) return 0;
            var n = Math.Min(Math.Min(buffer.Length, 4096), remaining);
            _data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
    }

    [Fact]
    public async Task Pause_KeepsPartFilesAndMarksPaused_ThenResumeCompletes()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-pause-" + Guid.NewGuid().ToString("N"));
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

            var payload = new byte[512 * 1024];
            new Random(42).NextBytes(payload);

            var handler = new StubHttpHandler(req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path != "/ipfs/" + Cid)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

                if (req.Method == HttpMethod.Head)
                {
                    var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                    head.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    head.Content.Headers.ContentLength = payload.Length;
                    head.Content.Headers.TryAddWithoutValidation("Accept-Ranges", "bytes");
                    return Task.FromResult(head);
                }

                if (req.Headers.Range is { Ranges.Count: > 0 } range && range.Ranges.First().From is long from)
                {
                    var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new StreamContent(new SlowStream(payload, (int)from))
                    };
                    partial.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    partial.Content.Headers.ContentLength = payload.Length - from;
                    partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, payload.Length - 1, payload.Length);
                    partial.Content.Headers.TryAddWithoutValidation("Accept-Ranges", "bytes");
                    return Task.FromResult(partial);
                }

                var full = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new SlowStream(payload))
                };
                full.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                full.Content.Headers.ContentLength = payload.Length;
                full.Content.Headers.TryAddWithoutValidation("Accept-Ranges", "bytes");
                return Task.FromResult(full);
            });

            // 并行阈值设得远大于文件本身，强制走单流路径，暂停语义才可预测。
            using var engine = new DownloadEngine(
                store, _ => { }, TimeSpan.FromSeconds(30), handler,
                logger: null, maxConcurrentTasks: 1, parallelMinBytes: 64L * 1024 * 1024);

            var created = engine.Enqueue(new ParsedCidItem(Cid, null, "payload.bin"), "payload.bin");

            var downloading = await WaitForAsync(engine, created.Id,
                s => s.Status == DownloadTaskStatus.Downloading && s.ReceivedBytes > 0);
            Assert.InRange(downloading.ReceivedBytes, 1, payload.Length);

            Assert.True(engine.Pause(created.Id));

            var paused = await WaitForAsync(engine, created.Id, s => s.Status == DownloadTaskStatus.Paused);
            Assert.True(paused.CanResume);
            Assert.Contains("已暂停", paused.ErrorMessage);
            Assert.NotEqual(DownloadTaskStatus.Completed, paused.Status);

            var parts = Directory.GetFiles(downloadDir, "*.part", SearchOption.AllDirectories);
            var metas = Directory.GetFiles(downloadDir, "*.part.json", SearchOption.AllDirectories);
            Assert.Single(parts);
            Assert.Single(metas);
            Assert.InRange(new FileInfo(parts[0]).Length, 1, payload.Length);

            // 暂停后不应再自动完成。
            await Task.Delay(300);
            Assert.Equal(DownloadTaskStatus.Paused, engine.GetAllTasks().Single(t => t.Id == created.Id).Status);

            // 继续下载应该从 .part 断点续传并最终完成。
            var resumed = engine.Resume(created.Id);
            Assert.NotNull(resumed);
            Assert.Equal(DownloadTaskStatus.Queued, resumed!.Status);

            var done = await WaitForAsync(engine, created.Id,
                s => s.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed);
            Assert.Equal(DownloadTaskStatus.Completed, done.Status);
            Assert.False(string.IsNullOrEmpty(done.FilePath));
            Assert.True(File.Exists(done.FilePath!));
            Assert.Equal(payload.Length, new FileInfo(done.FilePath!).Length);
            Assert.Empty(Directory.GetFiles(downloadDir, "*.part", SearchOption.AllDirectories));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Pause_UnknownTaskReturnsFalse()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-pause-miss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new SecretStore(Path.Combine(root, "vault.json"));
            using var engine = new DownloadEngine(store, _ => { });
            Assert.False(engine.Pause("does-not-exist"));
            Assert.Equal(0, engine.GetActiveTaskCount());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LoadResumableTasks_FindsNestedDirectoryParts()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-nested-resume-" + Guid.NewGuid().ToString("N"));
        var downloadDir = Path.Combine(root, "dl");
        var subDir = Path.Combine(downloadDir, "album", "disc1");
        Directory.CreateDirectory(subDir);
        try
        {
            var target = Path.Combine(subDir, "track.flac");
            File.WriteAllBytes(target + ".part", new byte[1024]);
            var metaJson = System.Text.Json.JsonSerializer.Serialize(new PartMetadata
            {
                TaskId = "nested123",
                Cid = "bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku",
                SubPath = "/disc1/track.flac",
                FileName = "track.flac",
                TargetPath = target,
                TotalBytes = 4096,
                ReceivedBytes = 1024,
                IsMultiSegment = false
            }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
            File.WriteAllText(target + ".part.json", metaJson);

            var store = new SecretStore(Path.Combine(root, "vault.json"));
            store.UpdatePreferences(downloadDir, 2, null);
            using var engine = new DownloadEngine(store, _ => { });

            var count = engine.LoadResumableTasks(downloadDir);
            Assert.Equal(1, count);
            var task = Assert.Single(engine.GetAllTasks());
            Assert.Equal("nested123", task.Id);
            Assert.Equal("album/disc1/track.flac", task.RelativePath);
            Assert.True(task.CanResume);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SpeedTracker_ResumeInitialBytes_DoesNotSpikeSpeed()
    {
        const long resumedFrom = 100L * 1024 * 1024; // 100 MB already downloaded
        var tracker = new DownloadEngine.SpeedTracker(resumedFrom);
        await Task.Delay(160);
        var emitted = tracker.ShouldEmit(resumedFrom + 16 * 1024, out var speed);
        Assert.True(emitted);
        // Should reflect ~16KB over ~160ms (~100 KB/s), nowhere near 100 MB / 0.16s (~600 MB/s).
        Assert.InRange(speed, 1024, 5L * 1024 * 1024);
    }

    private static async Task<DownloadTaskSnapshot> WaitForAsync(
        DownloadEngine engine, string taskId, Func<DownloadTaskSnapshot, bool> predicate, int timeoutSeconds = 20)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            var snap = engine.GetAllTasks().FirstOrDefault(t => t.Id == taskId);
            if (snap is not null && predicate(snap))
                return snap;
            await Task.Delay(20);
        }
        throw new TimeoutException($"任务 {taskId} 未在时限内进入预期状态");
    }
}
