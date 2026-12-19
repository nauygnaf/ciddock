using System.Collections.Concurrent;
using System.IO;
using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class PathLockTests
{
    [Fact]
    public async Task ConcurrentReserveAndCommit_NeverOverwritesOrCollides()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ciddock-pathlock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        const int workers = 24;
        var finalPaths = new ConcurrentBag<string>();

        try
        {
            var desired = Path.Combine(dir, "same-name");
            var tasks = Enumerable.Range(0, workers).Select(i => Task.Run(async () =>
            {
                var reserved = DownloadEngine.ReservePath(desired);
                var part = reserved + ".part";
                try
                {
                    // Write PNG header + unique worker marker so CommitPartAndEnsureExtension also sniffs ".png"
                    var payload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }
                        .Concat(Encoding.UTF8.GetBytes($"worker-{i:D2}"))
                        .ToArray();
                    await File.WriteAllBytesAsync(part, payload);
                    await Task.Delay(5);
                    var committed = DownloadEngine.CommitPartAndEnsureExtension(part, reserved, "image/png");
                    finalPaths.Add(committed);
                }
                finally
                {
                    DownloadEngine.ReleasePath(reserved);
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            var uniquePaths = finalPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(workers, uniquePaths.Count);
            Assert.All(uniquePaths, p =>
            {
                Assert.True(File.Exists(p));
                Assert.EndsWith(".png", p, StringComparison.OrdinalIgnoreCase);
            });

            var contents = uniquePaths
                .Select(p => Encoding.UTF8.GetString(File.ReadAllBytes(p).Skip(8).ToArray()))
                .OrderBy(s => s)
                .ToList();
            var expected = Enumerable.Range(0, workers).Select(i => $"worker-{i:D2}").OrderBy(s => s).ToList();
            Assert.Equal(expected, contents);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
