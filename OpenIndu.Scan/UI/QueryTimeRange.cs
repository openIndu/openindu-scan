using System.Globalization;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.UI;

internal static class QueryTimeRange
{
    internal static bool TryRead(DateTime startDate, string startText, DateTime endDate, string endText,
        out DateTime from, out DateTime to, out string error)
    {
        from = to = default;
        if (!TimeOnly.TryParseExact(startText.Trim(), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !TimeOnly.TryParseExact(endText.Trim(), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            error = Tr("请输入有效时间（HH:mm:ss）");
            return false;
        }

        from = startDate.Date + start.ToTimeSpan();
        to = endDate.Date + end.ToTimeSpan();
        error = from <= to ? "" : Tr("结束时间不能早于开始时间");
        return error.Length == 0;
    }
}
