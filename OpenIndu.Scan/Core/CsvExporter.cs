using System.Text;

namespace OpenIndu.Scan.Core;

/// <summary>扫码记录导出 CSV(UTF-8 带 BOM,Excel 直接打开不乱码)。</summary>
public static class CsvExporter
{
    public static long Export(IEnumerable<ScanRecord> records, string path)
    {
        using var rows = records.GetEnumerator();
        if (!rows.MoveNext()) return 0;

        var target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            long count = 0;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                writer.WriteLine("ID,时间,产品 ID,扫码枪,结果,设备重复上报,产品 ID 重复,重复来源记录 ID,操作员");
                do
                {
                    var row = rows.Current;
                    writer.Write(row.Id); writer.Write(',');
                    writer.Write(Field(row.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"))); writer.Write(',');
                    writer.Write(Field(row.Barcode)); writer.Write(',');
                    writer.Write(Field(row.Channel)); writer.Write(',');
                    writer.Write(Field(row.Result)); writer.Write(',');
                    writer.Write(row.DuplicateTransmission ? "是" : "否"); writer.Write(',');
                    writer.Write(row.DuplicateProduct ? "是" : "否"); writer.Write(',');
                    writer.Write(row.DuplicateOfId?.ToString() ?? ""); writer.Write(',');
                    writer.WriteLine(Field(row.Operator));
                    count++;
                } while (rows.MoveNext());
            }
            File.Move(temporary, target, overwrite: true);
            return count;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException ex) { Logger.Warn($"清理 CSV 临时文件失败：{ex.Message}"); }
            catch (UnauthorizedAccessException ex) { Logger.Warn($"清理 CSV 临时文件失败：{ex.Message}"); }
        }
    }

    private static string Field(string? s)
    {
        s ??= "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}
