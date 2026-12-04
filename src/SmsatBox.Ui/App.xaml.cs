using System.Windows;
using System.Windows.Threading;

namespace SmsatBox.Ui;

public partial class App : Application
{
    /// <summary>全局共享的应用服务（模组 + 数据库 + 上行）。</summary>
    public static Core.App.SmsatBoxService? Service { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 未处理异常不要让程序直接消失，弹个框告诉用户
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ShowFatal(ex);
        };

        try
        {
            var settings = Core.App.SmsatBoxService.LoadSettings();
            Service = new Core.App.SmsatBoxService(settings);
        }
        catch (Exception ex)
        {
            ShowFatal(ex);
            Shutdown(1);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ShowFatal(e.Exception);
        e.Handled = true;
    }

    private static void ShowFatal(Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"程序遇到错误：\n\n{ex.Message}\n\n{ex.GetType().Name}",
                "SMSATBOX", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // 弹框都失败就只能算了
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Service?.Dispose(); } catch { /* 退出时忽略 */ }
        base.OnExit(e);
    }
}
