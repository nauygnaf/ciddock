using System.IO;
using System.Text.Json;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class SecretStoreTests
{
    private static string NewTempVaultPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ciddock-vault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "vault.json");
    }

    [Fact]
    public void Scrub_RedactsPlaintextUrlEncodedAndExtraTokens()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            var store = new SecretStore(vaultPath);
            var storedToken = "tok+slash/eq=space 123";
            var tempToken = "ephemeral+token/999=";
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw1",
                Name = "Test",
                BaseUrl = "https://gw.example.com",
                AuthMode = "PinataHeader",
                Token = storedToken
            });

            var rawMsg = $"plain={storedToken}; enc={Uri.EscapeDataString(storedToken)}; tmp={tempToken}; tmpEnc={Uri.EscapeDataString(tempToken)}";
            var scrubbed = store.Scrub(rawMsg, tempToken);

            Assert.DoesNotContain(storedToken, scrubbed);
            Assert.DoesNotContain(Uri.EscapeDataString(storedToken), scrubbed);
            Assert.DoesNotContain(tempToken, scrubbed);
            Assert.DoesNotContain(Uri.EscapeDataString(tempToken), scrubbed);
            Assert.Equal("plain=***; enc=***; tmp=***; tmpEnc=***", scrubbed);

            // Ensure vault.json on disk never contains plaintext token
            var disk = File.ReadAllText(vaultPath);
            Assert.DoesNotContain(storedToken, disk);
            Assert.Contains("dpapi:v1:", disk);

            // Fallback structural scrubbing catches rotated/deleted tokens too
            var rotatedLeak = "GET /ipfs/cid?pinataGatewayToken=old_secret_999&x=1 Authorization: Bearer deadbeef123 x-pinata-gateway-token: legacy_key_456";
            var structurallyScrubbed = store.Scrub(rotatedLeak);
            Assert.DoesNotContain("old_secret_999", structurallyScrubbed);
            Assert.DoesNotContain("deadbeef123", structurallyScrubbed);
            Assert.DoesNotContain("legacy_key_456", structurallyScrubbed);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SaveGateway_BlocksPlaintextHttpForAuthenticatedRemoteGateways_AllowsLoopbackAndHttps()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            var store = new SecretStore(vaultPath);
            Assert.Throws<InvalidOperationException>(() => store.SaveGateway(new SaveGatewayRequest
            {
                Id = "bad-http",
                Name = "Insecure",
                BaseUrl = "http://remote-gw.example.com",
                AuthMode = "PinataHeader",
                Token = "tok"
            }));

            // Localhost HTTP debugging is allowed
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "local-http",
                Name = "Local Kubo",
                BaseUrl = "http://127.0.0.1:8080",
                AuthMode = "PinataHeader",
                Token = "tok"
            });

            // Public unauthenticated HTTP gateway is allowed
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "public-http",
                Name = "Public",
                BaseUrl = "http://public.example.com",
                AuthMode = "None"
            });
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SnapshotRawAndGetActiveGateway_ReturnIsolatedCopies()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            var store = new SecretStore(vaultPath);
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw1",
                Name = "Orig",
                BaseUrl = "https://orig.example.com",
                AuthMode = "PinataHeader",
                Token = "secret-token-sample"
            });
            store.SetActiveGateway("gw1");

            var rawCopy = store.SnapshotRaw();
            rawCopy.Theme = "mutated";
            rawCopy.Gateways[0].BaseUrl = "https://evil.example.com";

            var activeCopy = store.GetActiveGateway()!;
            activeCopy.BaseUrl = "https://evil2.example.com";

            var fresh = store.GetActiveGateway()!;
            Assert.Equal("https://orig.example.com", fresh.BaseUrl);
            Assert.Equal("ikb", store.GetSafeConfig().Theme);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void HistoryLimitIsUnifiedAt100_AndLegacySchemaMigrates()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            // Write legacy vault.json without schemaVersion
            var legacyJson = @"{
  ""activeGatewayId"": ""legacy-1"",
  ""downloadDir"": """",
  ""parallelWorkers"": 8,
  ""theme"": ""ikb"",
  ""gateways"": [{ ""id"": ""legacy-1"", ""name"": ""Legacy"", ""baseUrl"": ""https://legacy.example"", ""authMode"": 0, ""customHeaderName"": ""x-pinata-gateway-token"", ""encryptedToken"": """" }],
  ""history"": []
}";
            File.WriteAllText(vaultPath, legacyJson);

            var store = new SecretStore(vaultPath);
            Assert.Equal(VaultConfig.CurrentSchemaVersion, store.SnapshotRaw().SchemaVersion);

            for (var i = 0; i < 120; i++)
            {
                store.AddHistory(new HistoryItem
                {
                    Id = $"h-{i}",
                    Cid = "QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX",
                    FileName = $"file-{i}.bin",
                    FilePath = $"C:\\tmp\\file-{i}.bin",
                    SizeBytes = i
                });
            }

            var safe = store.GetSafeConfig();
            Assert.Equal(SecretStore.MaxHistoryCount, safe.History.Count);
            Assert.Equal(100, safe.History.Count);

            using var doc = JsonDocument.Parse(File.ReadAllText(vaultPath));
            Assert.Equal(VaultConfig.CurrentSchemaVersion, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CrossProcessLock_HandlesConcurrentWritersWithoutCorruption()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
            {
                var store = new SecretStore(vaultPath);
                store.SaveGateway(new SaveGatewayRequest
                {
                    Id = $"gw-{i}",
                    Name = $"GW {i}",
                    BaseUrl = $"https://gw{i}.example.com",
                    AuthMode = "None"
                });
            })).ToArray();

            await Task.WhenAll(tasks);

            // Resulting file must always be valid JSON and loadable without fallback corruption backup.
            var reloaded = new SecretStore(vaultPath);
            Assert.NotEmpty(reloaded.GetSafeConfig().Gateways);
            var corruptBackups = Directory.GetFiles(Path.GetDirectoryName(vaultPath)!, "*.corrupt-*");
            Assert.Empty(corruptBackups);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ConcurrentAddHistory_AcrossTwoInstances_PreservesBothEntries()
    {
        var vaultPath = NewTempVaultPath();
        try
        {
            // Both instances start from the same initial state before concurrent writes.
            var storeA = new SecretStore(vaultPath);
            var storeB = new SecretStore(vaultPath);
            const int perInstance = 15;
            using var gate = new ManualResetEventSlim(false);

            var taskA = Task.Run(() =>
            {
                gate.Wait();
                for (var i = 0; i < perInstance; i++)
                {
                    storeA.AddHistory(new HistoryItem
                    {
                        Id = $"a-{i}",
                        Cid = "QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX",
                        FileName = $"from-a-{i}.bin",
                        FilePath = $"C:\\tmp\\from-a-{i}.bin",
                        SizeBytes = i + 1
                    });
                }
            });

            var taskB = Task.Run(() =>
            {
                gate.Wait();
                for (var i = 0; i < perInstance; i++)
                {
                    storeB.AddHistory(new HistoryItem
                    {
                        Id = $"b-{i}",
                        Cid = "QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX",
                        FileName = $"from-b-{i}.bin",
                        FilePath = $"C:\\tmp\\from-b-{i}.bin",
                        SizeBytes = i + 100
                    });
                }
            });

            gate.Set();
            await Task.WhenAll(taskA, taskB);

            var reloaded = new SecretStore(vaultPath);
            var ids = reloaded.GetSafeConfig().History.Select(h => h.Id).ToHashSet();
            Assert.Equal(perInstance * 2, ids.Count);
            for (var i = 0; i < perInstance; i++)
            {
                Assert.Contains($"a-{i}", ids);
                Assert.Contains($"b-{i}", ids);
            }

            var corruptBackups = Directory.GetFiles(Path.GetDirectoryName(vaultPath)!, "*.corrupt-*");
            Assert.Empty(corruptBackups);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(vaultPath)!, recursive: true); } catch { }
        }
    }
}
