using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DSHWeb;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); // 高 DPI 感知: 字体清晰不模糊
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // 崩溃兜底: 未捕获异常写入日志, 方便排查
        Application.ThreadException += (_, e) => LogCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));

        // 单实例: 按端口区分, 同端口只允许一个实例
        int port = MainForm.ResolvePort();
        using var mutex = new Mutex(true, $@"Local\DSH-Web-{port}", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                $"DSH-Web 已在端口 {port} 运行，请查看右下角系统托盘图标。",
                "DSH-Web",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Application.Run(new MainForm(port));
    }

    private static void LogCrash(Exception? ex)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "dsh-web.crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }
}
