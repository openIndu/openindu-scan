using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Core;

/// <summary>一条扫码记录。</summary>
public sealed class ScanRecord
{
    public long Id { get; set; }
    public long? CycleId { get; set; }
    public DateTime ScanTime { get; set; }
    public long DurationMs { get; set; }
    public string Barcode { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Channel { get; set; } = "";
    /// <summary>OK = 正常读到码;NG = 超时/读失败。</summary>
    public string Result { get; set; } = "OK";
    public string Operator { get; set; } = "";
    public bool DuplicateTransmission { get; set; }
    public bool DuplicateProduct { get; set; }
    public long? DuplicateOfId { get; set; }
}

public sealed class ScanCycle
{
    public long Id { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public long DurationMs { get; set; }
    public string Result { get; set; } = "NG";
    public string Mode { get; set; } = "Auto";
    public string Station { get; set; } = "";
    public int? RequestValue { get; set; }
    public string Operator { get; set; } = "";
}

public sealed record PagedRecords(IReadOnlyList<ScanRecord> Items, long Total, int Page, int PageSize);
public sealed record CycleSummary(long Total, long Ok, long Ng)
{
    public double? SuccessRate => Total == 0 ? null : (double)Ok / Total;
}

/// <summary>M14:扫码枪记录口径汇总(与周期口径分开使用)。</summary>
internal sealed record ScanTrendPoint(string Label, long Total, long Ok)
{
    public long Ng => Total - Ok;
}

public sealed record DeviceRecordSummary(string DeviceId, string Channel, long Total, long Ok, long Ng);

public sealed class UserAccount
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Role { get; set; } = "operator"; // admin / engineer / operator,未知值按最低权限处理
    public DateTime CreatedAt { get; set; }
}

/// <summary>SQLite 本地库:扫码记录 + 用户账号。</summary>
public sealed class Database
{
    private readonly string _connString;

    /// <summary>The canonical database file used by this process.</summary>
    public string DatabasePath { get; }

    public Database(string dbPath)
    {
        DatabasePath = Path.GetFullPath(dbPath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connString = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        EnsureSchema();
        SeedAdmin();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connString);
        conn.Open();
        // M6:外部工具持锁时最多等 2 秒,避免 UI 线程默认 30 秒假死
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA busy_timeout = 2000";
            cmd.ExecuteNonQuery();
        }
        return conn;
    }

    private void EnsureSchema()
    {
        // M6:WAL 减少读写互斥(持久属性,设一次即可)
        using (var conn = Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode = WAL";
            cmd.ExecuteNonQuery();
        }
        using var conn2 = Open();
        using var cmd2 = conn2.CreateCommand();
        cmd2.CommandText = """
            CREATE TABLE IF NOT EXISTS scan_record (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                scan_time TEXT NOT NULL,
                barcode   TEXT NOT NULL,
                channel   TEXT NOT NULL,
                result    TEXT NOT NULL,
                operator  TEXT NOT NULL,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                duplicate_transmission INTEGER NOT NULL DEFAULT 0,
                duplicate_product INTEGER NOT NULL DEFAULT 0,
                duplicate_of_id INTEGER NULL,
                scan_time_ticks INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_record_time ON scan_record(scan_time);
            CREATE TABLE IF NOT EXISTS users (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                username   TEXT UNIQUE NOT NULL,
                pwd_hash   TEXT NOT NULL,
                salt       TEXT NOT NULL,
                role       TEXT NOT NULL DEFAULT 'operator',
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS day_seq (
                day TEXT PRIMARY KEY,
                seq INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS scan_cycle (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                started_at  TEXT NOT NULL,
                finished_at TEXT NOT NULL,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                result      TEXT NOT NULL,
                mode        TEXT NOT NULL,
                operator    TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_cycle_started ON scan_cycle(started_at);
            CREATE TABLE IF NOT EXISTS cim_sync_state (
                destination TEXT PRIMARY KEY,
                acknowledged_id INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS cim_source (
                id INTEGER PRIMARY KEY CHECK(id = 1),
                identity TEXT NOT NULL
            );
            INSERT OR IGNORE INTO cim_source(id, identity) VALUES(1, lower(hex(randomblob(16))));
            CREATE TABLE IF NOT EXISTS config_audit (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                batch_id    TEXT NOT NULL,
                audit_time  TEXT NOT NULL,
                operator    TEXT NOT NULL,
                role        TEXT NOT NULL,
                result      TEXT NOT NULL,
                reason      TEXT NOT NULL DEFAULT '',
                path        TEXT NOT NULL DEFAULT '',
                old_value   TEXT NOT NULL DEFAULT '',
                new_value   TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS idx_config_audit_time ON config_audit(audit_time);
            CREATE TABLE IF NOT EXISTS webhook_delivery (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                delivery_id      TEXT NOT NULL,
                event            TEXT NOT NULL,
                payload          TEXT NOT NULL,
                status           TEXT NOT NULL,
                attempts         INTEGER NOT NULL DEFAULT 0,
                last_error       TEXT NOT NULL DEFAULT '',
                created_at       TEXT NOT NULL,
                next_attempt_at  TEXT NOT NULL,
                delivered_at     TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_webhook_delivery_due ON webhook_delivery(status, next_attempt_at);
            """;
        cmd2.ExecuteNonQuery();
        EnsureColumn(conn2, "scan_cycle", "station", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn2, "scan_cycle", "request_value", "INTEGER NULL");
        EnsureColumn(conn2, "scan_cycle", "duration_ms", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn2, "scan_record", "cycle_id", "INTEGER NULL");
        EnsureColumn(conn2, "scan_record", "device_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn2, "scan_record", "duration_ms", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn2, "scan_record", "duplicate_transmission", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn2, "scan_record", "duplicate_product", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn2, "scan_record", "duplicate_of_id", "INTEGER NULL");
        EnsureColumn(conn2, "scan_record", "scan_time_ticks", "INTEGER NOT NULL DEFAULT 0");
        using var idx = conn2.CreateCommand();
        idx.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_record_cycle_device ON scan_record(cycle_id, device_id);
            CREATE INDEX IF NOT EXISTS idx_record_barcode_time ON scan_record(barcode, scan_time);
            CREATE INDEX IF NOT EXISTS idx_record_device ON scan_record(device_id);
            CREATE INDEX IF NOT EXISTS idx_record_device_barcode_ticks ON scan_record(device_id, barcode, scan_time_ticks);
            CREATE INDEX IF NOT EXISTS idx_record_product_ticks ON scan_record(barcode, scan_time_ticks);
            DROP INDEX IF EXISTS idx_record_cycle;
            """;
        idx.ExecuteNonQuery();
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
        reader.Close();
        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    private void SeedAdmin()
    {
        using var conn = Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM users";
            var n = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
            if (n > 0) return;
        }
        AddUserCore(conn, "admin", "123456", "admin");
        Logger.Info("已初始化默认账号 admin/123456,请在用户管理中尽快修改密码");
    }

    /// <summary>Returns whether at least one account currently has the administrator role.</summary>
    public bool HasAdministrator()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM users WHERE lower(trim(role)) = 'admin')";
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L) == 1;
    }

    /// <summary>
    /// Explicit test-environment recovery. It never changes an existing account or password:
    /// a consistent backup is created first, then a new administrator is inserted only when
    /// the database has users but no administrator.
    /// </summary>
    public bool RecoverTestAdministrator(string username, string newPassword, string backupPath, string confirmation,
        bool testRecoveryAuthorized = false)
    {
        if (!testRecoveryAuthorized)
            throw new InvalidOperationException(Tr("测试管理员恢复未授权；请显式启用测试环境恢复开关"));
        username = username.Trim();
        if (!string.Equals(confirmation, "RECOVER TEST ADMIN", StringComparison.Ordinal))
            throw new InvalidOperationException(Tr("恢复确认短语不正确"));
        if (username.Length == 0 || newPassword.Length < 8)
            throw new ArgumentException(Tr("恢复账号不能为空，密码至少 8 位"));
        if (HasAdministrator())
            throw new InvalidOperationException(Tr("数据库中已有管理员，禁止执行恢复"));

        var fullBackupPath = Path.GetFullPath(backupPath);
        if (string.Equals(fullBackupPath, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Tr("备份路径不能与当前数据库相同"));
        Directory.CreateDirectory(Path.GetDirectoryName(fullBackupPath)!);

        using var source = Open();
        using (var check = source.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM users WHERE username = $u";
            check.Parameters.AddWithValue("$u", username);
            if (Convert.ToInt64(check.ExecuteScalar() ?? 0L) != 0)
                throw new InvalidOperationException(Tr("恢复账号名已存在，请使用其他用户名"));
        }

        var backupConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullBackupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
        using (var backup = new SqliteConnection(backupConnectionString))
        {
            backup.Open();
            source.BackupDatabase(backup);
        }

        AddUserCore(source, username, newPassword, "admin");
        Logger.Warn($"测试环境管理员恢复完成: account={username}, database={DatabasePath}, backup={fullBackupPath}");
        return true;
    }

    // ---------- 扫码记录 ----------

    public long InsertRecord(ScanRecord r)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO scan_record(cycle_id,scan_time,barcode,device_id,channel,result,operator,duration_ms,
                duplicate_transmission,duplicate_product,duplicate_of_id,scan_time_ticks)
            VALUES ($cycle,$t,$b,$device,$c,$r,$o,$d,$dt,$dp,$duplicateOf,$ticks);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$cycle", (object?)r.CycleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", r.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$b", r.Barcode);
        cmd.Parameters.AddWithValue("$device", r.DeviceId);
        cmd.Parameters.AddWithValue("$c", r.Channel);
        cmd.Parameters.AddWithValue("$r", r.Result);
        cmd.Parameters.AddWithValue("$o", r.Operator);
        cmd.Parameters.AddWithValue("$d", Math.Max(0, r.DurationMs));
        cmd.Parameters.AddWithValue("$dt", r.DuplicateTransmission ? 1 : 0);
        cmd.Parameters.AddWithValue("$dp", r.DuplicateProduct ? 1 : 0);
        cmd.Parameters.AddWithValue("$duplicateOf", (object?)r.DuplicateOfId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ticks", r.ScanTime.Ticks);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    public (long? DeviceDuplicate, long? ProductDuplicate) FindDuplicates(string deviceId, string barcode,
        DateTime deviceFrom, DateTime at, string station, bool checkProduct, bool allStations, DateTime productFrom)
    {
        if (string.IsNullOrEmpty(barcode) || (string.IsNullOrEmpty(deviceId) && !checkProduct)) return (null, null);
        using var conn = Open();
        long? deviceDuplicate = null;
        if (!string.IsNullOrEmpty(deviceId))
        {
            using var device = conn.CreateCommand();
            device.CommandText = "SELECT id FROM scan_record WHERE device_id=$device AND barcode=$barcode AND scan_time_ticks>=$from AND scan_time_ticks<=$at ORDER BY scan_time_ticks DESC LIMIT 1";
            device.Parameters.AddWithValue("$device", deviceId);
            device.Parameters.AddWithValue("$barcode", barcode);
            device.Parameters.AddWithValue("$from", deviceFrom.Ticks);
            device.Parameters.AddWithValue("$at", at.Ticks);
            if (device.ExecuteScalar() is { } value) deviceDuplicate = Convert.ToInt64(value);
        }
        long? productDuplicate = null;
        if (checkProduct)
        {
            using var product = conn.CreateCommand();
            product.CommandText = """
                SELECT r.id FROM scan_record r LEFT JOIN scan_cycle c ON c.id=r.cycle_id
                WHERE r.barcode=$barcode AND r.result='OK' AND r.duplicate_product=0 AND r.duplicate_transmission=0
                  AND r.scan_time >= $from AND r.scan_time <= $at
                  AND ($allStations=1 OR c.station=$station)
                ORDER BY r.id DESC LIMIT 1
                """;
            product.Parameters.AddWithValue("$barcode", barcode);
            product.Parameters.AddWithValue("$station", station);
            product.Parameters.AddWithValue("$allStations", allStations ? 1 : 0);
            product.Parameters.AddWithValue("$from", productFrom.ToString("yyyy-MM-dd HH:mm:ss"));
            product.Parameters.AddWithValue("$at", at.ToString("yyyy-MM-dd HH:mm:ss"));
            if (product.ExecuteScalar() is { } value) productDuplicate = Convert.ToInt64(value);
        }
        return (deviceDuplicate, productDuplicate);
    }

    public long InsertCycle(ScanCycle cycle, IReadOnlyList<ScanRecord> records)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO scan_cycle(started_at,finished_at,duration_ms,result,mode,operator,station,request_value) VALUES($s,$f,$d,$r,$m,$o,$station,$request); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$s", cycle.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$f", cycle.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$d", Math.Max(0, cycle.DurationMs));
            cmd.Parameters.AddWithValue("$r", cycle.Result);
            cmd.Parameters.AddWithValue("$m", cycle.Mode);
            cmd.Parameters.AddWithValue("$station", cycle.Station);
            cmd.Parameters.AddWithValue("$request", (object?)cycle.RequestValue ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$o", cycle.Operator);
            cycle.Id = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }
        foreach (var record in records)
        {
            record.CycleId = cycle.Id;
            record.DurationMs = Math.Max(0, cycle.DurationMs);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO scan_record(cycle_id,scan_time,barcode,device_id,channel,result,operator,duration_ms,duplicate_transmission,duplicate_product,duplicate_of_id,scan_time_ticks) VALUES($cycle,$t,$b,$device,$c,$r,$o,$d,$dt,$dp,$duplicateOf,$ticks); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$cycle", cycle.Id);
            cmd.Parameters.AddWithValue("$t", record.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$b", record.Barcode);
            cmd.Parameters.AddWithValue("$device", record.DeviceId);
            cmd.Parameters.AddWithValue("$c", record.Channel);
            cmd.Parameters.AddWithValue("$r", record.Result);
            cmd.Parameters.AddWithValue("$o", record.Operator);
            cmd.Parameters.AddWithValue("$d", Math.Max(0, record.DurationMs));
            cmd.Parameters.AddWithValue("$dt", record.DuplicateTransmission ? 1 : 0);
            cmd.Parameters.AddWithValue("$dp", record.DuplicateProduct ? 1 : 0);
            cmd.Parameters.AddWithValue("$duplicateOf", (object?)record.DuplicateOfId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ticks", record.ScanTime.Ticks);
            record.Id = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }
        tx.Commit();
        return cycle.Id;
    }

    public List<ScanRecord> QueryRecords(DateTime from, DateTime to, string barcodeLike, int limit = 1000)
    {
        var list = new List<ScanRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, cycle_id, scan_time, barcode, device_id, channel, result, operator, duration_ms, duplicate_transmission, duplicate_product, duplicate_of_id FROM scan_record
            WHERE scan_time >= $f AND scan_time <= $to AND barcode LIKE $k
            ORDER BY id DESC LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd 00:00:00"));
        cmd.Parameters.AddWithValue("$to", to.ToString("yyyy-MM-dd 23:59:59"));
        cmd.Parameters.AddWithValue("$k", "%" + barcodeLike + "%");
        cmd.Parameters.AddWithValue("$lim", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadRecord(reader));
        }
        return list;
    }

    /// <summary>Returns the newest scan records across all dates for the workbench preview.</summary>
    public List<ScanRecord> QueryRecentRecords(int limit = 500)
    {
        var list = new List<ScanRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, cycle_id, scan_time, barcode, device_id, channel, result, operator, duration_ms, duplicate_transmission, duplicate_product, duplicate_of_id
            FROM scan_record
            ORDER BY id DESC
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 5000));
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadRecord(reader));
        return list;
    }

    public PagedRecords QueryRecordsPage(DateTime from, DateTime to, string productId, string deviceId, int page, int pageSize, bool exactTimes = false)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 500);
        using var conn = Open();
        using var snapshot = conn.BeginTransaction(deferred: true);
        var where = RecordFilter(conn, snapshot, from, to, productId, deviceId, exactTimes);
        long total;
        using (var count = conn.CreateCommand())
        {
            count.Transaction = snapshot;
            count.CommandText = $"SELECT COUNT(*) FROM scan_record WHERE {where}";
            AddRecordFilters(count, from, to, productId, deviceId, exactTimes);
            total = Convert.ToInt64(count.ExecuteScalar() ?? 0L);
        }

        var offset = (page - 1L) * pageSize;
        if (offset >= total) return new PagedRecords([], total, page, pageSize);
        var limit = (int)Math.Min(pageSize, total - offset);
        var reverseOffset = total - offset - limit;
        var reverse = reverseOffset < offset;
        var items = new List<ScanRecord>(limit);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = snapshot;
        var direction = reverse ? "ASC" : "DESC";
        cmd.CommandText = $"SELECT id,cycle_id,scan_time,barcode,device_id,channel,result,operator,duration_ms,duplicate_transmission,duplicate_product,duplicate_of_id FROM scan_record WHERE {where} ORDER BY id {direction} LIMIT $limit OFFSET $offset";
        AddRecordFilters(cmd, from, to, productId, deviceId, exactTimes);
        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", reverse ? reverseOffset : offset);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) items.Add(ReadRecord(reader));
        if (reverse) items.Reverse();
        return new PagedRecords(items, total, page, pageSize);
    }

    public List<ScanRecord> QueryAllRecords(DateTime from, DateTime to, string productId, string deviceId)
    {
        var result = new List<ScanRecord>();
        var page = 1;
        while (true)
        {
            var batch = QueryRecordsPage(from, to, productId, deviceId, page++, 500);
            result.AddRange(batch.Items);
            if (result.Count >= batch.Total || batch.Items.Count == 0) return result;
        }
    }

    /// <summary>Streams matching rows directly from SQLite without retaining the full export in memory.</summary>
    public IEnumerable<ScanRecord> EnumerateRecords(DateTime from, DateTime to, string productId, string deviceId, bool exactTimes = false)
    {
        using var conn = Open();
        using var snapshot = conn.BeginTransaction(deferred: true);
        var where = RecordFilter(conn, snapshot, from, to, productId, deviceId, exactTimes);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = snapshot;
        cmd.CommandText = $"""
            SELECT id,cycle_id,scan_time,barcode,device_id,channel,result,operator,duration_ms,duplicate_transmission,duplicate_product,duplicate_of_id
            FROM scan_record
            WHERE {where}
            ORDER BY id
            """;
        AddRecordFilters(cmd, from, to, productId, deviceId, exactTimes);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) yield return ReadRecord(reader);
    }

    // A historical standalone read has no grouping key. Count it once alongside stored cycles.
    private const string DashboardCycles = """
        WITH counted AS (
            SELECT c.started_at, c.result FROM scan_cycle c
            WHERE $device = '' OR EXISTS (
                SELECT 1 FROM scan_record r WHERE r.cycle_id = c.id AND r.device_id = $device)
            UNION ALL
            SELECT scan_time, result FROM scan_record
            WHERE cycle_id IS NULL AND ($device = '' OR device_id = $device)
        )
        """;
    public CycleSummary GetCycleSummary(DateTime fromInclusive, DateTime toExclusive, string deviceId = "")
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = DashboardCycles + " " + """
            SELECT COUNT(*),
                   COALESCE(SUM(CASE WHEN c.result='OK' THEN 1 ELSE 0 END),0),
                   COALESCE(SUM(CASE WHEN c.result='NG' THEN 1 ELSE 0 END),0)
            FROM counted c
            WHERE c.started_at >= $f AND c.started_at < $to
            """;
        cmd.Parameters.AddWithValue("$f", fromInclusive.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$to", toExclusive.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$device", deviceId ?? "");
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return new CycleSummary(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    internal Dictionary<string, CycleSummary> GetCycleTrend(DateTime from, DateTime toInclusive, string deviceId, bool monthly)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = DashboardCycles + " " + """
            SELECT substr(c.started_at, 1, $length), COUNT(*),
                   COUNT(CASE WHEN c.result = 'OK' THEN 1 END),
                   COUNT(CASE WHEN c.result = 'NG' THEN 1 END)
            FROM counted c
            WHERE c.started_at BETWEEN $from AND $to
            GROUP BY 1
            """;
        cmd.Parameters.AddWithValue("$length", monthly ? 7 : 10);
        cmd.Parameters.AddWithValue("$from", from.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$to", toInclusive.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$device", deviceId);
        using var reader = cmd.ExecuteReader();
        var buckets = new Dictionary<string, CycleSummary>(StringComparer.Ordinal);
        while (reader.Read())
            buckets.Add(reader.GetString(0), new CycleSummary(reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
        return buckets;
    }

    /// <summary>M9:历史记录中出现过的设备(稳定 ID + 最近通道名),供记录窗口按设备筛选。</summary>
    public (string DeviceId, string Channel)[] GetKnownDevices()
    {
        var list = new List<(string, string)>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.device_id, r.channel
            FROM scan_record r
            WHERE r.device_id <> '' AND r.id = (
                SELECT r2.id FROM scan_record r2
                WHERE r2.device_id = r.device_id ORDER BY r2.id DESC LIMIT 1)
            ORDER BY r.channel
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetString(0), reader.GetString(1)));
        return list.ToArray();
    }

    internal ScanTrendPoint[] GetScanWindows(DateTime now, string deviceId)
    {
        // 标签是看板上的显示文字,按界面语言生成
        (string Label, DateTime Start)[] ranges =
        [
            (Tr("今日"), now.Date), (Tr("过去24小时"), now.AddHours(-24)),
            (Tr("本周"), now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7))), (Tr("过去一周"), now.AddDays(-7)),
            (Tr("本月"), new DateTime(now.Year, now.Month, 1)), (Tr("过去一月"), now.AddMonths(-1)),
            (Tr("本年"), new DateTime(now.Year, 1, 1)), (Tr("过去一年"), now.AddYears(-1))
        ];
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        var columns = new List<string>();
        for (int i = 0; i < ranges.Length; i++)
        {
            columns.Add($"COUNT(CASE WHEN scan_time >= $t{i} THEN 1 END)");
            columns.Add($"COUNT(CASE WHEN scan_time >= $t{i} AND result = 'OK' THEN 1 END)");
            cmd.Parameters.AddWithValue($"$t{i}", ranges[i].Start.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        cmd.CommandText = $"""
            SELECT {string.Join(", ", columns)} FROM scan_record
            WHERE scan_time BETWEEN $first AND $now AND ($device = '' OR device_id = $device)
            """;
        cmd.Parameters.AddWithValue("$first", ranges.Min(range => range.Start).ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$now", now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$device", deviceId);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return ranges.Select((range, i) => new ScanTrendPoint(range.Label,
            reader.GetInt64(i * 2), reader.GetInt64(i * 2 + 1))).ToArray();
    }

    internal (ScanTrendPoint[] Daily, ScanTrendPoint[] Hourly) GetScanTrends(DateTime now, string deviceId, DateTime? from = null)
    {
        var start = from ?? now.Date.AddDays(-29);
        var days = (now.Date - start.Date).Days + 1;
        var byMonth = days > 366;
        var periods = byMonth ? (now.Year - start.Year) * 12 + now.Month - start.Month + 1 : days;
        var daily = Enumerable.Range(0, periods)
            .Select(i => new ScanTrendPoint(byMonth ? start.AddMonths(i).ToString("yyyy-MM")
                : start.AddDays(i).ToString(start.Year == now.Year ? "MM-dd" : "yyyy-MM-dd"), 0, 0)).ToArray();
        var hourly = Enumerable.Range(0, from.HasValue ? 24 : now.Hour + 1)
            .Select(i => new ScanTrendPoint($"{i:00}:00", 0, 0)).ToArray();

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT substr(scan_time, 1, 13) AS hour_key, COUNT(*),
                   COUNT(CASE WHEN result = 'OK' THEN 1 END)
            FROM scan_record
            WHERE scan_time >= $start AND scan_time <= $now
              AND ($device = '' OR device_id = $device)
            GROUP BY hour_key
            """;
        cmd.Parameters.AddWithValue("$start", start.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$now", now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$device", deviceId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!DateTime.TryParseExact(reader.GetString(0), "yyyy-MM-dd HH",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var hour))
                continue;
            var index = byMonth ? (hour.Year - start.Year) * 12 + hour.Month - start.Month : (hour.Date - start.Date).Days;
            var total = reader.GetInt64(1);
            var ok = reader.GetInt64(2);
            var day = daily[index];
            daily[index] = day with { Total = day.Total + total, Ok = day.Ok + ok };
            if (from.HasValue || hour.Date == now.Date)
            {
                var bucket = hourly[hour.Hour];
                hourly[hour.Hour] = bucket with { Total = bucket.Total + total, Ok = bucket.Ok + ok };
            }
        }
        return (daily, hourly);
    }

    public DeviceRecordSummary[] GetDeviceRecordSummary(DateTime fromInclusive, DateTime toExclusive)
    {
        var list = new List<DeviceRecordSummary>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.device_id,
                   (SELECT r2.channel FROM scan_record r2 WHERE r2.device_id = r.device_id ORDER BY r2.id DESC LIMIT 1),
                   COUNT(*),
                   COALESCE(SUM(CASE WHEN result='OK' THEN 1 ELSE 0 END),0),
                   COALESCE(SUM(CASE WHEN result='NG' THEN 1 ELSE 0 END),0)
            FROM scan_record r WHERE scan_time >= $f AND scan_time < $to
            GROUP BY r.device_id ORDER BY 2
            """;
        cmd.Parameters.AddWithValue("$f", fromInclusive.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$to", toExclusive.ToString("yyyy-MM-dd HH:mm:ss"));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new DeviceRecordSummary(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
        return list.ToArray();
    }

    private static string RecordFilter(SqliteConnection conn, SqliteTransaction snapshot,
        DateTime from, DateTime to, string productId, string deviceId, bool exactTimes)
    {
        var scope = "scan_time >= $f AND scan_time <= $to";
        if (!string.IsNullOrEmpty(deviceId)) scope += " AND device_id = $device";
        if (string.IsNullOrEmpty(productId)) return scope;
        if (!exactTimes) return scope + " AND barcode LIKE $k";

        // Use the barcode index for exact matches before trying the literal substring fallback.
        using var probe = conn.CreateCommand();
        probe.Transaction = snapshot;
        probe.CommandText = $"SELECT 1 FROM scan_record WHERE {scope} AND barcode = $k LIMIT 1";
        AddRecordFilters(probe, from, to, productId, deviceId, exactTimes);
        return probe.ExecuteScalar() != null ? scope + " AND barcode = $k" : scope + " AND instr(barcode, $k) > 0";
    }

    private static void AddRecordFilters(SqliteCommand cmd, DateTime from, DateTime to, string productId, string deviceId, bool exactTimes)
    {
        cmd.Parameters.AddWithValue("$f", from.ToString(exactTimes ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd 00:00:00"));
        cmd.Parameters.AddWithValue("$to", to.ToString(exactTimes ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd 23:59:59"));
        cmd.Parameters.AddWithValue("$k", exactTimes && !string.IsNullOrEmpty(productId) ? productId : "%" + productId + "%");
        cmd.Parameters.AddWithValue("$device", deviceId ?? "");
    }

    internal string CimSourceId()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT identity FROM cim_source WHERE id=1";
        return (string)cmd.ExecuteScalar()!;
    }

    internal (long Acknowledged, ScanRecord[] Items) ReadCimBatch(string destination, int size)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT acknowledged_id FROM cim_sync_state WHERE destination=$destination";
        cmd.Parameters.AddWithValue("$destination", destination);
        var acknowledged = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        cmd.CommandText = """
            SELECT id,cycle_id,scan_time,barcode,device_id,channel,result,operator,duration_ms,duplicate_transmission,duplicate_product,duplicate_of_id
            FROM scan_record WHERE id > $cursor ORDER BY id LIMIT $size
            """;
        cmd.Parameters.AddWithValue("$cursor", acknowledged);
        cmd.Parameters.AddWithValue("$size", size);
        using var reader = cmd.ExecuteReader();
        var items = new List<ScanRecord>();
        while (reader.Read()) items.Add(ReadRecord(reader));
        return (acknowledged, items.ToArray());
    }

    internal void AcknowledgeCimBatch(string destination, long lastId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cim_sync_state(destination, acknowledged_id) VALUES ($destination, $last)
            ON CONFLICT(destination) DO UPDATE SET acknowledged_id = max(acknowledged_id, excluded.acknowledged_id)
            """;
        cmd.Parameters.AddWithValue("$destination", destination);
        cmd.Parameters.AddWithValue("$last", lastId);
        cmd.ExecuteNonQuery();
    }

    private static ScanRecord ReadRecord(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        CycleId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
        ScanTime = DateTime.Parse(reader.GetString(2)),
        Barcode = reader.GetString(3),
        DeviceId = reader.GetString(4),
        Channel = reader.GetString(5),
        Result = reader.GetString(6),
        Operator = reader.GetString(7),
        DurationMs = reader.GetInt64(8),
        DuplicateTransmission = reader.GetInt64(9) != 0,
        DuplicateProduct = reader.GetInt64(10) != 0,
        DuplicateOfId = reader.IsDBNull(11) ? null : reader.GetInt64(11),
    };

    public (long Total, long Ok) CountRecords(DateTime from, DateTime to)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*), COUNT(CASE WHEN result = 'OK' THEN 1 END)
            FROM scan_record WHERE scan_time >= $from AND scan_time <= $to
            """;
        cmd.Parameters.AddWithValue("$from", from.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$to", to.ToString("yyyy-MM-dd HH:mm:ss"));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    /// <summary>审计日志的一行:同一个 batch_id 的多行属于同一次保存尝试。</summary>
    public sealed record ConfigAuditRow(long Id, string BatchId, DateTime Time, string Operator, string Role,
        string Result, string Reason, string Path, string OldValue, string NewValue);

    /// <summary>记录一次参数保存尝试:每个改动一行;没有改动时也保留一行,留下这次尝试本身。</summary>
    public void InsertConfigAudit(ConfigAuditEntry entry)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        var rows = entry.Changes.Count == 0
            ? new List<ConfigChange> { new("", "", "") }
            : entry.Changes;
        foreach (var change in rows)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO config_audit(batch_id,audit_time,operator,role,result,reason,path,old_value,new_value)
                VALUES($batch,$time,$operator,$role,$result,$reason,$path,$old,$new);
                """;
            cmd.Parameters.AddWithValue("$batch", entry.BatchId);
            cmd.Parameters.AddWithValue("$time", entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            cmd.Parameters.AddWithValue("$operator", entry.Operator);
            cmd.Parameters.AddWithValue("$role", entry.Role);
            cmd.Parameters.AddWithValue("$result", entry.Result);
            cmd.Parameters.AddWithValue("$reason", entry.Reason);
            cmd.Parameters.AddWithValue("$path", change.Path);
            cmd.Parameters.AddWithValue("$old", change.OldValue);
            cmd.Parameters.AddWithValue("$new", change.NewValue);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>按时间倒序取最近的参数审计记录;同一次保存的多行保持改动顺序。</summary>
    public List<ConfigAuditRow> QueryConfigAudit(int limit = 200)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id,batch_id,audit_time,operator,role,result,reason,path,old_value,new_value
            FROM config_audit ORDER BY audit_time DESC, id ASC LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        var rows = new List<ConfigAuditRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add(new ConfigAuditRow(
                reader.GetInt64(0), reader.GetString(1),
                DateTime.ParseExact(reader.GetString(2), "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.GetString(8), reader.GetString(9)));
        return rows;
    }

    private const string AuditTimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

    // ---------- Webhook 投递记录 ----------

    private static WebhookDelivery ReadWebhookDelivery(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        DeliveryId = reader.GetString(1),
        Event = reader.GetString(2),
        Payload = reader.GetString(3),
        Status = reader.GetString(4),
        Attempts = (int)reader.GetInt64(5),
        LastError = reader.GetString(6),
        CreatedAt = DateTime.ParseExact(reader.GetString(7), AuditTimeFormat, System.Globalization.CultureInfo.InvariantCulture),
        NextAttemptAt = DateTime.ParseExact(reader.GetString(8), AuditTimeFormat, System.Globalization.CultureInfo.InvariantCulture),
        DeliveredAt = reader.IsDBNull(9) ? null : DateTime.ParseExact(reader.GetString(9), AuditTimeFormat, System.Globalization.CultureInfo.InvariantCulture),
    };

    private const string WebhookColumns =
        "id,delivery_id,event,payload,status,attempts,last_error,created_at,next_attempt_at,delivered_at";

    /// <summary>记下一条待投递的 Webhook 事件。只保留最近 5000 条投递记录。</summary>
    public void InsertWebhookDelivery(WebhookDelivery delivery)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM webhook_delivery WHERE id <= (SELECT MAX(id) FROM webhook_delivery) - 5000;
                """;
            cmd.ExecuteNonQuery();
        }
        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO webhook_delivery(delivery_id,event,payload,status,attempts,last_error,created_at,next_attempt_at,delivered_at)
            VALUES($id,$event,$payload,$status,$attempts,$error,$created,$next,$delivered);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$id", delivery.DeliveryId);
        insert.Parameters.AddWithValue("$event", delivery.Event);
        insert.Parameters.AddWithValue("$payload", delivery.Payload);
        insert.Parameters.AddWithValue("$status", delivery.Status);
        insert.Parameters.AddWithValue("$attempts", delivery.Attempts);
        insert.Parameters.AddWithValue("$error", delivery.LastError);
        insert.Parameters.AddWithValue("$created", delivery.CreatedAt.ToString(AuditTimeFormat));
        insert.Parameters.AddWithValue("$next", delivery.NextAttemptAt.ToString(AuditTimeFormat));
        insert.Parameters.AddWithValue("$delivered", (object?)delivery.DeliveredAt?.ToString(AuditTimeFormat) ?? DBNull.Value);
        delivery.Id = Convert.ToInt64(insert.ExecuteScalar() ?? 0L);
        tx.Commit();
    }

    /// <summary>到了投递或重试时间的事件,按产生顺序。</summary>
    public List<WebhookDelivery> DueWebhookDeliveries(int limit)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {WebhookColumns} FROM webhook_delivery WHERE status = 'Pending' AND next_attempt_at <= $now ORDER BY id LIMIT $limit";
        cmd.Parameters.AddWithValue("$now", DateTime.Now.ToString(AuditTimeFormat));
        cmd.Parameters.AddWithValue("$limit", limit);
        var deliveries = new List<WebhookDelivery>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) deliveries.Add(ReadWebhookDelivery(reader));
        return deliveries;
    }

    public void UpdateWebhookDelivery(WebhookDelivery delivery)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE webhook_delivery SET status=$status, attempts=$attempts, last_error=$error,
                next_attempt_at=$next, delivered_at=$delivered WHERE id=$id
            """;
        cmd.Parameters.AddWithValue("$status", delivery.Status);
        cmd.Parameters.AddWithValue("$attempts", delivery.Attempts);
        cmd.Parameters.AddWithValue("$error", delivery.LastError);
        cmd.Parameters.AddWithValue("$next", delivery.NextAttemptAt.ToString(AuditTimeFormat));
        cmd.Parameters.AddWithValue("$delivered", (object?)delivery.DeliveredAt?.ToString(AuditTimeFormat) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", delivery.Id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>最近的投递记录,新的在前。</summary>
    public List<WebhookDelivery> QueryWebhookDeliveries(int limit = 50)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {WebhookColumns} FROM webhook_delivery ORDER BY id DESC LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", limit);
        var deliveries = new List<WebhookDelivery>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) deliveries.Add(ReadWebhookDelivery(reader));
        return deliveries;
    }

    public (IReadOnlyList<WebhookDelivery> Items, long Total) QueryWebhookDeliveries(string keyword, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 200);
        keyword = keyword?.Trim() ?? "";
        using var conn = Open();
        using var count = conn.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM webhook_delivery WHERE $k = '' OR delivery_id LIKE $like OR event LIKE $like OR status LIKE $like OR last_error LIKE $like";
        count.Parameters.AddWithValue("$k", keyword);
        count.Parameters.AddWithValue("$like", "%" + keyword + "%");
        var total = Convert.ToInt64(count.ExecuteScalar() ?? 0L);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {WebhookColumns} FROM webhook_delivery WHERE $k = '' OR delivery_id LIKE $like OR event LIKE $like OR status LIKE $like OR last_error LIKE $like ORDER BY id DESC LIMIT $limit OFFSET $offset";
        cmd.Parameters.AddWithValue("$k", keyword);
        cmd.Parameters.AddWithValue("$like", "%" + keyword + "%");
        cmd.Parameters.AddWithValue("$limit", pageSize);
        cmd.Parameters.AddWithValue("$offset", (page - 1L) * pageSize);
        var items = new List<WebhookDelivery>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) items.Add(ReadWebhookDelivery(reader));
        return (items, total);
    }

    public long CountAll()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM scan_record";
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    public long CountToday()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM scan_record WHERE scan_time >= $t";
        cmd.Parameters.AddWithValue("$t", DateTime.Today.ToString("yyyy-MM-dd 00:00:00"));
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    public int DeleteRecord(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM scan_record WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 当日 OK 扫码序号 +1 并返回(拍板口径:单调不减,删除记录不影响)。
    /// </summary>
    public long NextSequence()
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        var day = DateTime.Today.ToString("yyyy-MM-dd");
        long seq;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT seq FROM day_seq WHERE day = $d";
            cmd.Parameters.AddWithValue("$d", day);
            var o = cmd.ExecuteScalar();
            seq = o == null ? 1 : Convert.ToInt64(o) + 1;
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO day_seq(day, seq) VALUES($d, $s) ON CONFLICT(day) DO UPDATE SET seq = $s";
            cmd.Parameters.AddWithValue("$d", day);
            cmd.Parameters.AddWithValue("$s", seq);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return seq;
    }

    /// <summary>读取当前已发到的当日序号(不推进)。</summary>
    public long GetTodaySequence()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT seq FROM day_seq WHERE day = $d";
        cmd.Parameters.AddWithValue("$d", DateTime.Today.ToString("yyyy-MM-dd"));
        var o = cmd.ExecuteScalar();
        return o == null ? 0 : Convert.ToInt64(o);
    }

    // ---------- 用户 ----------

    private static string Hash(string salt, string password)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(salt + password));
        return Convert.ToHexString(bytes);
    }

    private static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private void AddUserCore(SqliteConnection conn, string username, string password, string role)
    {
        var salt = NewSalt();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO users(username, pwd_hash, salt, role, created_at)
            VALUES ($u, $h, $s, $r, $c)
            """;
        cmd.Parameters.AddWithValue("$u", username);
        cmd.Parameters.AddWithValue("$h", Hash(salt, password));
        cmd.Parameters.AddWithValue("$s", salt);
        cmd.Parameters.AddWithValue("$r", role);
        cmd.Parameters.AddWithValue("$c", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.ExecuteNonQuery();
    }

    public bool AddUser(string username, string password, string role)
    {
        using var conn = Open();
        try
        {
            AddUserCore(conn, username, password, role);
            return true;
        }
        catch (SqliteException)
        {
            return false; // 用户名重复等
        }
    }

    public bool DeleteUser(long id, string username)
    {
        if (string.Equals(username, "admin", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Warn("拒绝删除内置管理员账号 admin");
            return false;
        }
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM users WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<UserAccount> ListUsers()
    {
        var list = new List<UserAccount>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, username, role, created_at FROM users ORDER BY id";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new UserAccount
            {
                Id = reader.GetInt64(0),
                Username = reader.GetString(1),
                Role = reader.GetString(2),
                CreatedAt = DateTime.Parse(reader.GetString(3)),
            });
        }
        return list;
    }

    /// <summary>校验登录,返回账号;失败返回 null。</summary>
    public UserAccount? ValidateUser(string username, string password)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, username, pwd_hash, salt, role, created_at FROM users WHERE username = $u";
        cmd.Parameters.AddWithValue("$u", username);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var hash = reader.GetString(2);
        var salt = reader.GetString(3);
        if (!string.Equals(Hash(salt, password), hash, StringComparison.OrdinalIgnoreCase))
            return null;
        return new UserAccount
        {
            Id = reader.GetInt64(0),
            Username = reader.GetString(1),
            Role = reader.GetString(4),
            CreatedAt = DateTime.Parse(reader.GetString(5)),
        };
    }

    public bool ChangePassword(long userId, string newPassword)
    {
        var salt = NewSalt();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET pwd_hash = $h, salt = $s WHERE id = $id";
        cmd.Parameters.AddWithValue("$h", Hash(salt, newPassword));
        cmd.Parameters.AddWithValue("$s", salt);
        cmd.Parameters.AddWithValue("$id", userId);
        return cmd.ExecuteNonQuery() > 0;
    }
}
