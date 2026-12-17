using OpenIndu.Scan.Core;
using Xunit;

namespace OpenIndu.Scan.Tests;

public sealed class ConfigAuditTests
{
    [Fact]
    public void UnchangedConfig_HasNoChanges()
    {
        var config = new AppConfig();
        Assert.Empty(ConfigAudit.Diff(config, config.Clone()));
    }

    [Fact]
    public void ChangedValues_AreReportedByConfigPath()
    {
        var before = new AppConfig();
        var after = before.Clone();
        after.Plc.Ip = "10.0.0.5";
        after.Scanners[0].Port = 9600;
        after.Language = "en";
        Assert.Equal(
        [
            new ConfigChange("Language", "\"zh-CN\"", "\"en\""),
            new ConfigChange("Plc.Ip", "\"192.0.2.39\"", "\"10.0.0.5\""),
            new ConfigChange($"Scanners[{after.Scanners[0].Name}].Port", "9004", "9600"),
        ], ConfigAudit.Diff(before, after));
    }

    [Fact]
    public void Scanners_ArePairedByDeviceId_AndAddedOrRemovedOnesAreReported()
    {
        var before = new AppConfig();
        before.Scanners.Add(new ScannerChannelConfig { DeviceId = "old", Name = "待删除" });
        var after = before.Clone();
        after.Scanners[0].Name = "上料扫码枪"; // 改名后设备 ID 不变,只应报告名称这一项
        after.Scanners.Add(new ScannerChannelConfig { DeviceId = "new", Name = "下料扫码枪" });
        after.Scanners.RemoveAll(scanner => scanner.DeviceId == "old");
        var changes = ConfigAudit.Diff(before, after);
        Assert.Equal("Scanners[上料扫码枪].Name", Assert.Single(changes.Where(c => c.Path.StartsWith("Scanners[上料扫码枪]"))).Path);
        Assert.Contains(changes, c => c.Path == "Scanners[下料扫码枪].Name" && c.OldValue == "null" && c.NewValue == "\"下料扫码枪\"");
        Assert.Contains(changes, c => c.Path == "Scanners[待删除].Port" && c.NewValue == "null");
        Assert.DoesNotContain(changes, c => c.Path.Contains("进料口扫码枪"));
    }

    [Theory]
    [InlineData("Cim.Endpoint", "http://user:pw@host/cim?token=abc&limit=2", "\"http://***@host/cim?token=***&limit=2\"")]
    [InlineData("Cim.Endpoint", "http://host/cim", "\"http://host/cim\"")]
    [InlineData("Cim.Secret", "abc", "\"******\"")]
    [InlineData("Cim.Secret", "", "\"\"")]
    [InlineData("Cim.Webhooks[0].SigningToken", "abc", "\"******\"")]
    [InlineData("Webhook.Secret", "s3cret", "\"******\"")]
    [InlineData("Webhook.Url", "http://10.0.0.9/hook?token=abc", "\"http://10.0.0.9/hook?token=***\"")]
    [InlineData("Plc.Ip", "10.0.0.1", "\"10.0.0.1\"")]
    [InlineData("Plc.Port", 2000, "2000")]
    [InlineData("Plc.HeartbeatDevice", "", "\"\"")]
    public void SensitiveValues_AreMasked(string path, object value, string expected) =>
        Assert.Equal(expected, ConfigAudit.Redact(path, value));

    [Fact]
    public void AuditRows_AreStoredPerChangeAndRejectedSavesKeepTheirReason()
    {
        var file = Path.Combine(Path.GetTempPath(), $"config-audit-{Guid.NewGuid():N}.db");
        var db = new Database(file);
        try
        {
            var time = new DateTime(2026, 12, 14, 17, 30, 0);
            db.InsertConfigAudit(new ConfigAuditEntry
            {
                BatchId = "b1", Time = time, Operator = "admin", Role = "admin", Result = "已保存", Reason = "",
                Changes = [new("Plc.Ip", "\"a\"", "\"b\""), new("Plc.Port", "1", "2")],
            });
            db.InsertConfigAudit(new ConfigAuditEntry
            {
                BatchId = "b2", Time = time.AddSeconds(1), Operator = "engineer", Role = "engineer",
                Result = "已拒绝", Reason = "仅管理员可以修改参数", Changes = [],
            });
            var rows = db.QueryConfigAudit(10);
            Assert.Equal(3, rows.Count);
            Assert.Equal(["已拒绝", "已保存", "已保存"], rows.Select(row => row.Result));
            var rejected = rows[0];
            Assert.Equal(("b2", "engineer", "仅管理员可以修改参数", ""), (rejected.BatchId, rejected.Operator, rejected.Reason, rejected.Path));
            Assert.Equal(("Plc.Ip", "\"a\"", "\"b\""), (rows[1].Path, rows[1].OldValue, rows[1].NewValue));
            Assert.Equal(time.AddSeconds(1), rows[0].Time);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }
}
