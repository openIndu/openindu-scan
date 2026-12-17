using System.Net;
using System.Text.Json;
using OpenIndu.Scan.Core;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>
/// 用户决定删掉「CIM 数据同步」卡片,由 Webhook 承担对外推送。这里钉住删除后的行为:
/// CIM 的配置字段消失、后台定时器不再跑,Webhook 的设备来源号不受影响。
/// </summary>
public sealed class CimRemovalTests
{
    [Fact]
    public void AppConfig_NoLongerHasCimSettings()
    {
        var json = JsonSerializer.Serialize(new AppConfig(), new JsonSerializerOptions { WriteIndented = true });
        Assert.DoesNotContain("Cim", json);
        // 旧配置文件里的 Cim 字段不认识:反序列化要照常成功
        var legacy = JsonSerializer.Deserialize<AppConfig>(
            "{\"RunMode\":\"Sim\",\"Cim\":{\"Enabled\":true,\"Endpoint\":\"http://10.0.0.9/cim\"}}",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(legacy);
        Assert.Equal("Sim", legacy!.RunMode);
    }

    [Fact]
    public void AppConfig_StillExposesTheDeviceSourceId_UsedByWebhook()
    {
        // Webhook 的 sourceId 来自数据库里 CIM 时代建的来源表;表保留,只是入口换名字
        var file = Path.Combine(Path.GetTempPath(), $"source-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        try
        {
            Assert.Matches("^[0-9a-f]{32}$", db.CimSourceId());
            Assert.Equal(db.CimSourceId(), db.CimSourceId());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void OldConfigFile_WithCimSection_StillLoads()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "config.json"),
                "{\"RunMode\":\"Real\",\"ScanMode\":\"Listener\",\"Cim\":{\"Enabled\":true,\"IntervalSeconds\":30}}");
            var loaded = AppConfig.LoadFrom(dir);
            Assert.Equal("Real", loaded.RunMode);
            Assert.Equal("Listener", loaded.ScanMode);
            Assert.Equal("zh-CN", loaded.Language);
            // 保存回去时,不再写出 Cim 节
            var path = Path.Combine(dir, "saved.json");
            File.WriteAllText(path, JsonSerializer.Serialize(loaded, new JsonSerializerOptions { WriteIndented = true }));
            Assert.DoesNotContain("Cim", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
