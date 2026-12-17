using System.Text;
using Microsoft.Data.Sqlite;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Engine;
using OpenIndu.Scan.UI;
using Xunit;

namespace OpenIndu.Scan.Tests;

public class DatabaseTests : IDisposable
{
    private readonly Database _db;
    private readonly string _path;

    public DatabaseTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"uvtest_{Guid.NewGuid():N}.db");
        _db = new Database(_path);
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public void ScannerWindows_CountCalendarAndRollingBoundariesPerDevice()
    {
        var now = new DateTime(2024, 4, 1, 12, 30, 0); // Monday
        void Insert(DateTime time, string scanner = "A", string result = "OK") =>
            _db.InsertRecord(new ScanRecord { ScanTime = time, DeviceId = scanner, Result = result });
        Insert(now, result: "NG");
        Insert(now.Date);
        Insert(now.AddHours(-24));
        Insert(now.AddDays(-7));
        Insert(now.AddMonths(-1));
        Insert(new DateTime(2024, 1, 1));
        Insert(now.AddYears(-1));
        Insert(now.AddYears(-1).AddSeconds(-1));
        Insert(now.AddSeconds(1));
        Insert(now, "B");

        var ranges = _db.GetScanWindows(now, "A");
        Assert.Equal(new long[] { 2, 3, 2, 4, 2, 5, 6, 7 }, ranges.Select(x => x.Total));
        Assert.All(ranges, x => Assert.Equal(1L, x.Ng));
        Assert.Equal(3L, _db.GetScanWindows(now, "")[0].Total);
        var (daily, hourly) = _db.GetScanTrends(now, "A", now.AddDays(-7));
        Assert.Equal(8, daily.Length);
        Assert.Equal(4L, daily.Sum(x => x.Total));
        Assert.Equal(3L, hourly[12].Total);
        Assert.Equal(1L, hourly[12].Ng);
        Assert.Equal(1L, _db.GetScanTrends(now, "A", now).Daily.Single().Total);
    }

    [Fact]
    public void RecordSearch_ExactMatchTakesPriorityOnlyWithinSelectedScope()
    {
        var end = new DateTime(2024, 2, 29, 13, 0, 1);
        var start = end.AddSeconds(-1);
        void Insert(string id, string scanner, DateTime at) =>
            _db.InsertRecord(new ScanRecord { ScanTime = at, DeviceId = scanner, Barcode = id });
        Insert("ID_3", "A", end);
        Insert("ID_3suffix", "A", start);
        Insert("ID_3suffix", "B", end);
        Insert("IDx3", "B", end);
        void Check(DateTime until, string scanner, string expected)
        {
            var page = _db.QueryRecordsPage(start, until, "ID_3", scanner, 1, 10, exactTimes: true);
            Assert.Equal(1L, page.Total);
            Assert.Equal(expected, Assert.Single(page.Items).Barcode);
            Assert.Equal(expected, Assert.Single(_db.EnumerateRecords(start, until, "ID_3", scanner, exactTimes: true)).Barcode);
        }
        Check(end, "A", "ID_3");
        Check(start, "A", "ID_3suffix");
        Check(end, "B", "ID_3suffix");
    }

    [Fact]
    public void Insert_Query_Count_Delete()
    {
        var id = _db.InsertRecord(new ScanRecord
        {
            ScanTime = DateTime.Now,
            Barcode = "F0GRG008",
            Channel = "进料口扫码枪",
            Result = "OK",
            Operator = "admin",
        });
        Assert.True(id > 0);

        Assert.Equal(1, _db.CountAll());
        Assert.Equal(1, _db.CountToday());

        var list = _db.QueryRecords(DateTime.Today, DateTime.Today, "F0GRG", 100);
        Assert.Single(list);
        Assert.Equal("F0GRG008", list[0].Barcode);
        Assert.Equal("OK", list[0].Result);

        Assert.Equal(1, _db.DeleteRecord(id));
        Assert.Equal(0, _db.CountAll());
    }

    [Fact]
    public void BarcodeFilter_IsLikeMatch()
    {
        _db.InsertRecord(new ScanRecord { ScanTime = DateTime.Now, Barcode = "AAA111", Channel = "c", Result = "OK", Operator = "o" });
        _db.InsertRecord(new ScanRecord { ScanTime = DateTime.Now, Barcode = "BBB222", Channel = "c", Result = "OK", Operator = "o" });
        Assert.Single(_db.QueryRecords(DateTime.Today, DateTime.Today, "AAA", 100));
    }

    [Fact]
    public void Cycle_Paging_DeviceFilter_AndSummary()
    {
        var now = DateTime.Now;
        for (var i = 0; i < 25; i++)
        {
            var ok = i % 2 == 0;
            _db.InsertCycle(new ScanCycle
            {
                StartedAt = now.AddSeconds(i), FinishedAt = now.AddSeconds(i + 1),
                Result = ok ? "OK" : "NG", Mode = "Auto", Operator = "tester",
            },
            [new ScanRecord
            {
                ScanTime = now.AddSeconds(i), Barcode = ok ? $"P{i:000}" : "",
                DeviceId = i % 3 == 0 ? "scanner-a" : "scanner-b",
                Channel = i == 24 ? "扫码枪（改名后）" : "扫码枪", Result = ok ? "OK" : "NG", Operator = "tester",
            }]);
        }

        var first = _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "", "", 1, 10);
        var second = _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "", "", 2, 10);
        Assert.Equal(25, first.Total);
        Assert.Equal(10, first.Items.Count);
        Assert.DoesNotContain(second.Items, r => first.Items.Any(x => x.Id == r.Id));
        Assert.Equal(9, _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "", "scanner-a", 1, 50).Total);

        var summary = _db.GetCycleSummary(DateTime.Today, DateTime.Today.AddDays(1));
        Assert.Equal(25, summary.Total);
        Assert.Equal(13, summary.Ok);
        Assert.Equal(12, summary.Ng);
        Assert.Equal(0.52, summary.SuccessRate);
        var scannerA = _db.GetCycleSummary(DateTime.Today, DateTime.Today.AddDays(1), "scanner-a");
        Assert.Equal(9, scannerA.Total);
        Assert.Equal(5, scannerA.Ok);
        Assert.Equal(4, scannerA.Ng);
        Assert.Equal(25, _db.QueryAllRecords(DateTime.Today, DateTime.Today, "", "").Count);

        // #14:周期口径总数=成功+失败;扫码枪记录口径单列,按设备分组
        Assert.Equal(summary.Ok + summary.Ng, summary.Total);
        Assert.Equal(0, _db.GetDeviceRecordSummary(DateTime.Today.AddDays(-2), DateTime.Today.AddDays(-1)).Length);
        var dev = _db.GetDeviceRecordSummary(DateTime.Today, DateTime.Today.AddDays(1));
        Assert.Equal(2, dev.Length);
        Assert.All(dev, d => Assert.Equal(d.Ok + d.Ng, d.Total));
        Assert.Equal(25, dev.Sum(d => d.Total));
        Assert.Equal("扫码枪（改名后）", Assert.Single(dev, d => d.DeviceId == "scanner-a").Channel);
        Assert.Equal("扫码枪（改名后）", Assert.Single(_db.GetKnownDevices(), d => d.DeviceId == "scanner-a").Channel);

        // 空窗口:成功率返回 null 而非除零
        var empty = _db.GetCycleSummary(DateTime.Today.AddDays(-5), DateTime.Today.AddDays(-4));
        Assert.Equal(0, empty.Total);
        Assert.Null(empty.SuccessRate);
    }

    [Fact]
    public void QueryRecordsPage_OverThousandRecords_PagesWithoutOverlapOrGap()
    {
        // #13 验收:超过 1000 条记录时翻页不重复、不遗漏,导出不受旧 1000 条上限影响
        var now = DateTime.Now;
        for (var i = 0; i < 1050; i++)
            _db.InsertRecord(new ScanRecord
            {
                ScanTime = now,
                Barcode = $"BK{i:0000}",
                Channel = "扫码枪",
                Result = "OK",
                Operator = "tester",
            });

        var seen = new List<long>();
        for (var page = 1; page <= 11; page++)
        {
            var result = _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "", "", page, 100);
            Assert.Equal(1050, result.Total);
            var expected = page < 11 ? 100 : 50;
            Assert.Equal(expected, result.Items.Count);
            seen.AddRange(result.Items.Select(r => r.Id));
        }
        Assert.Equal(1050, seen.Distinct().Count());

        // 越界页返回空数据,总数不变
        var beyond = _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "", "", 12, 100);
        Assert.Equal(1050, beyond.Total);
        Assert.Empty(beyond.Items);

        // 筛选条件与分页叠加
        Assert.Equal(1, _db.QueryRecordsPage(DateTime.Today, DateTime.Today, "BK1049", "", 1, 100).Total);

        // 全量导出走分批读取,突破旧 1000 条上限
        Assert.Equal(1050, _db.EnumerateRecords(DateTime.Today, DateTime.Today, "", "").Count());
    }

    [Fact]
    public void SessionRoleHierarchy_UnknownRoleGetsNothing()
    {
        // #8:operator < engineer < admin,未知/空角色为 0,不得静默取得权限
        Session.Current = new UserAccount { Username = "a", Role = "Admin" };
        Assert.True(Session.IsAdmin);
        Assert.True(Session.IsEngineerOrAbove);

        Session.Current = new UserAccount { Username = "e", Role = "Engineer" };
        Assert.False(Session.IsAdmin);
        Assert.True(Session.IsEngineerOrAbove);

        Session.Current = new UserAccount { Username = "o", Role = "operator" };
        Assert.False(Session.IsEngineerOrAbove);
        Assert.False(Session.IsAdmin);

        Session.Current = new UserAccount { Username = "x", Role = "weird" };
        Assert.Equal(0, Session.RoleLevel);
        Assert.False(Session.IsEngineerOrAbove);

        Session.Current = new UserAccount { Username = "y", Role = "" };
        Assert.Equal(0, Session.RoleLevel);

        Session.Current = null;
        Assert.Equal(0, Session.RoleLevel);
    }

    [Fact]
    public void Sequence_MonotonicAcrossDeletes()
    {
        // 拍板口径:当日序号按 OK 扫码递增,删除记录不回退
        Assert.Equal(0, _db.GetTodaySequence());
        Assert.Equal(1, _db.NextSequence());
        Assert.Equal(2, _db.NextSequence());
        var id = _db.InsertRecord(new ScanRecord { ScanTime = DateTime.Now, Barcode = "X", Channel = "c", Result = "OK", Operator = "o" });
        Assert.Equal(1, _db.DeleteRecord(id));
        Assert.Equal(3, _db.NextSequence());
        Assert.Equal(3, _db.GetTodaySequence());
    }

    [Fact]
    public void Users_SeedValidateChange()
    {
        var admin = _db.ValidateUser("admin", "123456");
        Assert.NotNull(admin);
        Assert.Equal("admin", admin!.Role);
        Assert.Null(_db.ValidateUser("admin", "wrong"));

        Assert.True(_db.AddUser("op1", "pwd1", "operator"));
        Assert.False(_db.AddUser("op1", "x", "operator")); // 重复用户名
        var op = _db.ValidateUser("op1", "pwd1");
        Assert.NotNull(op);

        Assert.True(_db.ChangePassword(op!.Id, "newpwd"));
        Assert.Null(_db.ValidateUser("op1", "pwd1"));
        Assert.NotNull(_db.ValidateUser("op1", "newpwd"));

        // admin 不可删
        Assert.False(_db.DeleteUser(admin!.Id, "admin"));
        Assert.True(_db.DeleteUser(op.Id, "op1"));
        Assert.Equal(1, _db.ListUsers().Count); // 只剩 admin
    }

    [Fact]
    public void DatabasePath_IsCanonical_AndDefaultPasswordChangeSurvivesRestart()
    {
        Assert.True(Path.IsPathFullyQualified(_db.DatabasePath));
        var admin = _db.ValidateUser("admin", "123456");
        Assert.NotNull(admin);
        var changedPassword = Guid.NewGuid().ToString("N");
        Assert.True(_db.ChangePassword(admin!.Id, changedPassword));

        var reopened = new Database(_path);
        Assert.Null(reopened.ValidateUser("admin", "123456"));
        Assert.NotNull(reopened.ValidateUser("admin", changedPassword));
    }

    [Fact]
    public void MissingAdministrator_IsNotSilentlyRecreated_AndExplicitRecoveryBacksUpFirst()
    {
        // Simulate a legacy/test database that still has users but lost its administrator role.
        using (var conn = new SqliteConnection($"Data Source={_path}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE users SET role='operator' WHERE username='admin'";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        var reopened = new Database(_path);
        Assert.False(reopened.HasAdministrator());
        Assert.Equal("operator", reopened.ValidateUser("admin", "123456")!.Role);

        var backup = Path.Combine(Path.GetTempPath(), $"openindu-admin-recovery-{Guid.NewGuid():N}.db");
        var recoveryPassword = Guid.NewGuid().ToString("N");
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                reopened.RecoverTestAdministrator("recovery-admin", recoveryPassword, backup, "RECOVER TEST ADMIN"));
            Assert.True(reopened.RecoverTestAdministrator("recovery-admin", recoveryPassword, backup, "RECOVER TEST ADMIN", true));
            Assert.True(File.Exists(backup));
            Assert.True(reopened.HasAdministrator());
            Assert.Equal("admin", reopened.ValidateUser("recovery-admin", recoveryPassword)!.Role);
            Assert.Equal("operator", reopened.ValidateUser("admin", "123456")!.Role);
            Assert.Throws<InvalidOperationException>(() =>
                reopened.RecoverTestAdministrator("another", Guid.NewGuid().ToString("N"), backup + ".second", "RECOVER TEST ADMIN", true));
        }
        finally
        {
            try { File.Delete(backup); } catch { }
        }
    }
}

public class AppConfigTests
{
    [Fact]
    public void SaveLoad_Roundtrip_PreservesValues()
    {
        var cfg = new AppConfig();
        cfg.RunMode = "Sim";
        cfg.SimTriggerIntervalMs = 1234;
        cfg.Language = "en";
        cfg.Plc = new PlcConfig { Ip = "10.1.2.3", Port = 4567 };
        cfg.Scanners = new List<ScannerChannelConfig>
        {
            new() { Name = "测试枪", Terminator = "\r\n", TriggerCommand = "R\r" },
        };
        cfg.Save();
        var loaded = AppConfig.Load();
        Assert.Equal("Sim", loaded.RunMode);
        Assert.Equal(1234, loaded.SimTriggerIntervalMs);
        Assert.Equal("en", loaded.Language);
        Assert.Equal("10.1.2.3", loaded.Plc.Ip);
        Assert.Equal(4567, loaded.Plc.Port);
        Assert.Single(loaded.Scanners);
        Assert.Equal("测试枪", loaded.Scanners[0].Name);
        Assert.Equal("\r\n", loaded.Scanners[0].Terminator);   // 转义往返
        Assert.Equal("R\r", loaded.Scanners[0].TriggerCommand);
    }

    [Fact]
    public void Clone_IsDeepCopy()
    {
        var cfg = new AppConfig();
        var snap = cfg.Clone();
        snap.Plc.Ip = "10.9.9.9";
        snap.Scanners[0].Name = "改名";
        Assert.NotEqual("10.9.9.9", cfg.Plc.Ip);                // 快照不影响原配置(M1)
        Assert.NotEqual("改名", cfg.Scanners[0].Name);
    }
}

public class CsvExporterTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"uvtest_{Guid.NewGuid():N}.csv");

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public void Export_PreservesDestinationWhenEmptyOrEnumerationFails()
    {
        const string original = "existing data";
        File.WriteAllText(_path, original);
        Assert.Equal(0, CsvExporter.Export([], _path));
        Assert.Equal(original, File.ReadAllText(_path));

        static IEnumerable<ScanRecord> FaultAfterFirstRow()
        {
            yield return new ScanRecord { Barcode = "FIRST" };
            throw new IOException("Read interrupted");
        }

        Assert.Throws<IOException>(() => CsvExporter.Export(FaultAfterFirstRow(), _path));
        Assert.Equal(original, File.ReadAllText(_path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + ".*.tmp"));
    }

    [Fact]
    public void Export_HasBom_Header_And_Quoting()
    {
        var list = new List<ScanRecord>
        {
            new() { Id = 1, ScanTime = new DateTime(2026, 11, 21, 9, 47, 16), Barcode = "F0GRG008", Channel = "进料口扫码枪", Result = "OK", Operator = "admin" },
            new() { Id = 2, ScanTime = new DateTime(2026, 11, 21, 9, 48, 0), Barcode = "A,B\"C", Channel = "c", Result = "NG", Operator = "op" },
        };
        Assert.Equal(2, CsvExporter.Export(list, _path));

        var bytes = File.ReadAllBytes(_path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]); // UTF-8 BOM

        var lines = File.ReadAllLines(_path, Encoding.UTF8);
        Assert.Equal("ID,时间,产品 ID,扫码枪,结果,设备重复上报,产品 ID 重复,重复来源记录 ID,操作员", lines[0]);
        Assert.Contains("F0GRG008", lines[1]);
        Assert.Contains("\"A,B\"\"C\"", lines[2]); // 逗号/引号被正确转义
    }
}

public class ScanEngineSimTests : IDisposable
{
    private readonly Database _db;
    private readonly string _dbPath;

    public ScanEngineSimTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"uvtest_{Guid.NewGuid():N}.db");
        _db = new Database(_dbPath);
    }

    public void Dispose()
    {
        try { File.Delete(_dbPath); } catch { }
    }

    private static AppConfig SimConfig()
    {
        var config = new AppConfig
        {
            RunMode = "Sim",
            SimAutoTrigger = true,
            SimTriggerIntervalMs = 600,
            Plc = new PlcConfig
            {
                Enabled = true,
                PollIntervalMs = 30,
                WordRules =
                [
                    new() { Name = "上料", RequestAddress = "D100", ResultAddress = "D101" },
                ],
                HeartbeatEnabled = true,
                HeartbeatDevice = "D900",
                HeartbeatIntervalMs = 1000,
            },
            Scanners =
            [
                new ScannerChannelConfig { Name = "模拟枪1", Enabled = true, TimeoutMs = 2000, Mode = "Command" },
            ],
        };
        config.Plc.WordRules[0].ScannerIds.Add(config.Scanners[0].DeviceId);
        return config;
    }

    [Fact]
    public async Task AutoMode_FullCycle_SavesRecord()
    {
        var cfg = SimConfig();
        // This test verifies one completed cycle. Keep the next simulated PLC
        // request well beyond the time needed to observe and stop the engine.
        cfg.SimTriggerIntervalMs = 2000;
        var saved = new TaskCompletionSource<ScanRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sequence = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var engine = new ScanEngine(cfg, _db, () => "tester");
        engine.RecordSaved += rec => saved.TrySetResult(rec);
        engine.SequenceAdvanced += s => sequence.TrySetResult(s);

        engine.StartAuto();
        Assert.True(engine.IsAutoRunning);

        var winner = await Task.WhenAny(saved.Task, Task.Delay(15000));
        Assert.Same(saved.Task, winner);
        var rec = saved.Task.Result;
        engine.StopAuto();
        Assert.Equal("OK", rec.Result);
        Assert.StartsWith("SIM", rec.Barcode);
        Assert.Equal("模拟枪1", rec.Channel);
        Assert.Equal("tester", rec.Operator);
        Assert.True(rec.Id > 0, "记录应已入库");
        Assert.Equal(1, _db.CountAll());
        Assert.Equal  (1, await sequence.Task.WaitAsync(TimeSpan.FromSeconds(5))); // OK 扫码应推进当日序号

        Assert.False(engine.IsAutoRunning);
    }

    [Fact]
    public void StartStop_Auto_WithoutTrigger_IsClean()
    {
        // H3 相关:开启后立即停止(周期未在途),不应产生任何记录或异常
        var cfg = SimConfig();
        cfg.SimTriggerIntervalMs = 600000; // 10 分钟内不触发
        using var engine = new ScanEngine(cfg, _db, () => "tester");
        engine.StartAuto();
        engine.StopAuto();
        Assert.False(engine.IsAutoRunning);
        Assert.Equal(0, _db.CountAll());
    }

    [Fact]
    public async Task StartAuto_AfterManualScan_DoesNotThrow()
    {
        // M2:手动扫码建立的通道,StartAuto 应先收掉再重建,不留孤儿循环
        var cfg = SimConfig();
        cfg.SimTriggerIntervalMs = 600000;
        using var engine = new ScanEngine(cfg, _db, () => "tester");
        await engine.ManualScanOnce();
        engine.StartAuto();
        engine.StopAuto();
        Assert.Equal(1, _db.CountAll()); // 只有手动那一条
    }

    [Fact]
    public async Task ManualScan_SingleCycle()
    {
        var cfg = SimConfig();
        cfg.SimAutoTrigger = false; // 手动模式不发模拟触发
        var saved = new TaskCompletionSource<ScanRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var engine = new ScanEngine(cfg, _db, () => "admin");
        engine.RecordSaved += rec => saved.TrySetResult(rec);

        await engine.ManualScanOnce();
        var winner = await Task.WhenAny(saved.Task, Task.Delay(10000));
        Assert.Same(saved.Task, winner);
        Assert.Equal("OK", saved.Task.Result.Result);
        Assert.Equal(1, _db.CountAll());
    }
}
