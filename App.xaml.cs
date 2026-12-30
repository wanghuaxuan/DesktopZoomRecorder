using System.Windows;
using DesktopZoomRecorder.Services;

namespace DesktopZoomRecorder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            var logPath = ErrorLogService.Write("未处理的界面异常", args.Exception);
            MessageBox.Show($"程序发生异常，错误日志已保存:\n{logPath}", "程序异常", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                ErrorLogService.Write("未处理的程序异常", exception);
            }
        };

        base.OnStartup(e);
    }
}
