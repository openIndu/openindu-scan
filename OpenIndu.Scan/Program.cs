using OpenIndu.Scan.Core;
using OpenIndu.Scan.UI;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        // 全局异常兜底:所有错误必须落日志,不允许静默
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Logger.Error("UI线程异常", e.Exception);
            MessageBox.Show(Tr("界面异常: ") + e.Exception.Message, Tr("错误"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Logger.Error("未处理异常: " + e.ExceptionObject);

        // 界面语言在启动时按配置设定一次,之后创建的窗体和提示都按这个语言显示;改了语言要重启才生效。
        // 必须排在任何窗体和完整配置加载之前:反序列化时会生成默认的设备名、工位名,它们按当时的语言生成。
        Strings.Use(AppConfig.PeekLanguage());
        var cfg = AppConfig.Load();
        Strings.Use(cfg.Language);
        Logger.SetLogDir(Path.Combine(AppContext.BaseDirectory, "logs"));
        Logger.Info($"程序启动,版本 {typeof(MainForm).Assembly.GetName().Version?.ToString(3)},模式 {cfg.RunMode}");

        var dbPath = Path.Combine(AppConfig.NormalizeStoragePath(cfg.Storage.DataDir), "records.db");
        Database db;
        try
        {
            db = new Database(dbPath);
        }
        catch (Exception ex)
        {
            // M6:库损坏/被独占时给出明确提示,而不是无提示闪退
            Logger.Error("数据库初始化失败", ex);
            MessageBox.Show(Tr("数据库初始化失败,程序无法启动:\n") + ex.Message + Tr("\n\n数据库路径: ") + dbPath +
                Tr("\n请检查文件是否被其他程序占用或已损坏。"), Tr("错误"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using var webhook = new WebhookDispatcher(db, () => cfg.Webhook);
        webhook.Start();
        Application.Run(new MainUiContext(cfg, db, webhook));
    }
}

/// <summary>
/// 持有主窗体的应用上下文。语言切换在窗体上直接进行:主窗体请求整窗重建时,先按新语言重设再新建一个主窗体;
/// 只有正常关闭才退出消息循环。数据、登录状态和 Webhook 不变,浏览位置回到工作台。
/// </summary>
internal sealed class MainUiContext : ApplicationContext
{
    private readonly AppConfig _cfg;
    private readonly Database _db;
    private readonly WebhookDispatcher _webhook;
    private bool _relaunch;

    public MainUiContext(AppConfig cfg, Database db, WebhookDispatcher webhook)
    {
        _cfg = cfg;
        _db = db;
        _webhook = webhook;
        Launch(requireLogin: true);
    }

    private void Launch(bool requireLogin)
    {
        Strings.Use(_cfg.Language);
        var form = new MainForm(_cfg, _db, requireLogin, _webhook, restoreLanguageSettings: !requireLogin);
        form.UiRelaunchRequested += () => _relaunch = true;
        MainForm = form;
        form.Show();
    }

    protected override void OnMainFormClosed(object? sender, EventArgs e)
    {
        if (_relaunch)
        {
            _relaunch = false;
            Launch(requireLogin: false); // 已登录过,换语言不必重新登录
            return;
        }
        base.OnMainFormClosed(sender, e);
    }
}
