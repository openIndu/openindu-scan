using System.Runtime.InteropServices;

namespace OpenIndu.Scan.UI;

internal sealed class QueryDatePicker : DateTimePicker
{
    private const int SetMonthCalendarStyle = 0x100B;
    private const int GetMonthCalendarStyle = 0x100C;
    private const int HideTodayFooter = 0x0010;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var style = SendMessage(Handle, GetMonthCalendarStyle, 0, 0);
        SendMessage(Handle, SetMonthCalendarStyle, 0, style | HideTodayFooter);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint handle, int message, nint wParam, nint lParam);
}
