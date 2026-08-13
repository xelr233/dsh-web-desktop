using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DSHWeb;

public sealed class MainForm : Form
{
    private readonly WebView2 _web = new();
    private readonly NotifyIcon _tray = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly string _logDir = AppContext.BaseDirectory;
    private readonly int _port;           // 监听端口: 命令行 --port > 配置文件 > 3080
    private string _workDir;              // dsh 源码目录: 配置文件 workDir > exe 所在目录; 首次引导可更新
    private string? _nodeExe;             // node 可执行文件: 配置文件 nodeExe > PATH 查找

    private Process? _serverProc;          // 仅记录本程序自己启动的服务进程
    private bool _serverAlreadyRunning;    // 启动前端口已被占用(如终端版)
    private bool _shuttingDown;
    private IntPtr _jobHandle;             // Job Object: EXE 意外死亡时自动杀掉服务进程

    // 启动动画(等待网关拉起时显示)
    private Panel? _bootOverlay;
    private Label? _bootEmoji;
    private Label? _bootTitle;
    private Label? _bootSub;
    private readonly System.Windows.Forms.Timer _bootTimer = new() { Interval = 350 };
    private int _bootFrame;
    private static readonly string[] s_bootEmojis = { "🐳", "🚀", "✨", "🌊", "⚡" };
    private static readonly string[] s_bootSpinners = { "◐", "◓", "◑", "◒" };

    public MainForm(int port)
    {
        var cfg = LoadConfig();
        _port = port;
        _workDir = string.IsNullOrWhiteSpace(cfg?.WorkDir) ? AppContext.BaseDirectory : cfg!.WorkDir;
        _nodeExe = !string.IsNullOrWhiteSpace(cfg?.NodeExe) && File.Exists(cfg.NodeExe)
            ? cfg.NodeExe
            : FindNodeOnPath();
        Text = "DeepSeek Harness";
        Width = 1280;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 620);

        // WebView2 铺满整个窗口(不留状态栏, 避免遮挡网页左下角的设置按钮)
        _web.Dock = DockStyle.Fill;
        Controls.Add(_web);

        // 启动动画(盖在 WebView2 之上, 网关拉起后隐藏)
        CreateBootOverlay();

        // 托盘/窗口图标: dsh 官方黑鲸鱼
        var icon = LoadWhaleIcon();
        Icon = icon;
        _tray.Icon = icon;
        _tray.Text = "DSH-Web · DeepSeek Harness";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowWindow();

        _trayMenu.Items.Add("显示窗口", null, (_, _) => ShowWindow());
        _trayMenu.Items.Add("在浏览器中打开", null, (_, _) => OpenInBrowser());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("退出", null, (_, _) => RealExit());
        _tray.ContextMenuStrip = _trayMenu;

        // 最小化 -> 隐藏到托盘
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && !_shuttingDown)
                HideToTray();
        };

        // 点 X -> 也进托盘, 只有托盘菜单"退出"才真正退出
        FormClosing += (_, e) =>
        {
            if (!_shuttingDown && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
            }
        };
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await InitWebViewAsync();
        }
        catch (Exception ex)
        {
            Log("err", "WebView2 初始化失败: " + ex);
            MessageBox.Show(this, "WebView2 初始化失败:\n" + ex.Message, "DSH-Web", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetTrayStatus("WebView2 初始化失败");
            return;
        }

        try
        {
            // 启动动画: 服务拉起期间显示
            _bootTimer.Start();
            LayoutBootBlock();
            SetBootSub("正在启动服务, 请稍候…");

            // 若端口未被占用, 则由本程序在后台静默启动 dsh web 服务
            _serverAlreadyRunning = IsPortListening(_port);
            if (!_serverAlreadyRunning)
            {
                // 首次运行引导: 没有 Harness 时询问"安装 / 我已安装(全盘搜索) / 退出"
                if (!HasValidHarness(_workDir))
                {
                    // 失败不退出: 循环重试, 用户明确取消才退出
                    bool resolved = false;
                    while (!resolved)
                    {
                        SetBootSub("正在准备 DeepSeek Harness…");
                        bool? r = await ResolveHarnessAsync();   // true=成功, false=失败, null=用户取消
                        if (r == true) { resolved = true; break; }
                        if (r == null) break;
                        var again = MessageBox.Show(this,
                            "配置 DeepSeek Harness 未完成。\n\n是否重试?",
                            "需要 DeepSeek Harness",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (again != DialogResult.Yes) break;
                    }
                    if (!resolved)
                    {
                        SetTrayStatus("未找到 DeepSeek Harness");
                        _shuttingDown = true;   // 绕过"进托盘"拦截, 直接退出
                        Close();
                        return;
                    }
                }
                SetBootSub("正在拉起网关…");
                StartServer();
            }

            bool ok = await WaitForServerAsync(TimeSpan.FromSeconds(60), s => SetBootSub(s));
            if (ok)
            {
                SetTrayStatus(_serverAlreadyRunning
                    ? $"服务已在运行 (端口 {_port})"
                    : $"服务已启动 (端口 {_port})");
                HideBootOverlay();
                Navigate();
            }
            else
            {
                SetTrayStatus("服务启动失败");
                _bootTimer.Stop();
                SetBootSub("启动失败, 请查看弹窗");
                var logTail = ReadLogTail();
                MessageBox.Show(this,
                    "dsh web 服务启动失败，请查看日志:\n" + logTail,
                    "DSH-Web 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (Exception ex)
        {
            Log("err", "启动服务失败: " + ex);
            SetTrayStatus("服务启动失败");
            _bootTimer.Stop();
            SetBootSub("启动失败, 请查看弹窗");
            MessageBox.Show(this,
                "启动 dsh web 服务失败:\n" + ex.Message,
                "DSH-Web 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------- 服务 ----------

    private void StartServer()
    {
        var binTs = Path.Combine(_workDir, "apps", "cli", "src", "bin.ts");
        if (!File.Exists(binTs))
            throw new InvalidOperationException(
                $"未找到 dsh 源码入口:\n{binTs}\n\n" +
                "请把 DSH-Web.exe 放到 DeepSeek-Harness 源码根目录,\n" +
                "或在程序同目录的 dsh-web.config.json 中配置 workDir。");
        if (string.IsNullOrEmpty(_nodeExe))
            throw new InvalidOperationException(
                "未找到 Node.js。\n请安装 Node.js 并加入 PATH,\n" +
                "或在 dsh-web.config.json 中配置 nodeExe。");

        var psi = new ProcessStartInfo
        {
            FileName = _nodeExe,
            WorkingDirectory = _workDir,
            UseShellExecute = false,
            CreateNoWindow = true,               // 关键: 无窗口
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--import");
        psi.ArgumentList.Add("tsx/esm");
        psi.ArgumentList.Add("apps/cli/src/bin.ts");
        psi.ArgumentList.Add("web");
        if (_port != 3080)
        {
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add(_port.ToString());
        }

        try
        {
            _serverProc = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 node 进程");
            _serverProc.OutputDataReceived += (_, e) => Log("out", e.Data);
            _serverProc.ErrorDataReceived += (_, e) => Log("err", e.Data);
            _serverProc.BeginOutputReadLine();
            _serverProc.BeginErrorReadLine();
            ProtectWithJobObject(_serverProc);   // 硬杀本程序时系统自动连带杀掉服务
            SetTrayStatus($"正在启动服务 (端口 {_port})…");
        }
        catch (Exception ex)
        {
            Log("err", "启动 node 失败: " + ex);
            throw;
        }
    }

    private async Task<bool> WaitForServerAsync(TimeSpan timeout, Action<string>? progress = null)
    {
        var sw = Stopwatch.StartNew();
        int lastSec = -1;
        while (sw.Elapsed < timeout)
        {
            if (_serverProc is { HasExited: true })
                return false;                                   // 服务进程提前退出
            if (IsPortListening(_port))
                return true;
            if (progress != null)
            {
                int sec = (int)sw.Elapsed.TotalSeconds;
                if (sec != lastSec && sec % 3 == 0)
                {
                    lastSec = sec;
                    progress($"已等待 {sec} 秒, 首次启动可能需要 20~60 秒…");
                }
            }
            await Task.Delay(400);
        }
        return IsPortListening(_port);
    }

    private static bool IsPortListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect("127.0.0.1", port);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- WebView2 ----------

    private async Task InitWebViewAsync()
    {
        var userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DSH-Web-WebView2");
        var env = await CoreWebView2Environment.CreateAsync(null, userData);
        await _web.EnsureCoreWebView2Async(env);

        // 保留浏览器完整行为: 新窗口链接交给系统默认浏览器
        _web.CoreWebView2.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { /* ignore */ }
        };

        // 允许下载(保存到系统默认下载目录), 保证附件/导出等功能可用
        _web.CoreWebView2.DownloadStarting += (_, e) =>
        {
            e.Handled = true;
        };
    }

    private void Navigate()
    {
        try
        {
            _web.CoreWebView2?.Navigate($"http://127.0.0.1:{_port}");
        }
        catch (Exception ex)
        {
            Log("err", "页面导航失败: " + ex);
        }
    }

    // ---------- 托盘 ----------

    /// <summary>状态信息显示在托盘提示文字上(鼠标悬停可见), 不占用网页界面</summary>
    private void SetTrayStatus(string text)
    {
        try { _tray.Text = "DSH-Web · " + text; } catch { /* ignore */ }
    }

    // ---------- 启动动画 ----------

    /// <summary>全屏启动动画: 大鲸鱼表情轮播 + "正在拉起网关…" + 旋转指示器</summary>
    private void CreateBootOverlay()
    {
        _bootOverlay = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

        // 注意: 不用 Dock=Fill + TableLayoutPanel(会导致行高塌缩、元素叠在一起),
        // 改为 AutoSize 标签 + 手动居中布局(LayoutBootBlock)
        _bootEmoji = new Label
        {
            Text = "🐳",
            AutoSize = true,
            Font = new Font("Segoe UI Emoji", 48f),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _bootTitle = new Label
        {
            Text = "正在拉起网关…",
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 70, 120),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _bootSub = new Label
        {
            Text = "◐ 正在启动服务, 请稍候",
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 11f),
            ForeColor = Color.FromArgb(120, 132, 152),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var footer = new Label
        {
            Text = "DeepSeek Harness Desktop",
            Dock = DockStyle.Bottom,
            Height = 28,
            Font = new Font("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(170, 178, 190),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        _bootOverlay.Controls.Add(footer);
        _bootOverlay.Controls.Add(_bootEmoji);
        _bootOverlay.Controls.Add(_bootTitle);
        _bootOverlay.Controls.Add(_bootSub);
        _bootOverlay.Resize += (_, _) => LayoutBootBlock();
        Controls.Add(_bootOverlay);
        _bootOverlay.BringToFront();

        // 表情 + 旋转指示器动画
        _bootTimer.Tick += (_, _) =>
        {
            _bootFrame++;
            if (_bootEmoji != null)
            {
                _bootEmoji.Text = s_bootEmojis[_bootFrame % s_bootEmojis.Length];
                LayoutBootBlock();
            }
            if (_bootSub != null && _bootSub.Tag is string msg)
            {
                _bootSub.Text = s_bootSpinners[_bootFrame % s_bootSpinners.Length] + " " + msg;
                LayoutBootBlock();
            }
        };
    }

    /// <summary>手动居中布局: 表情/标题/副标题三行垂直排列, 整体居中略偏上</summary>
    private void LayoutBootBlock()
    {
        if (_bootOverlay == null || _bootEmoji == null || _bootTitle == null || _bootSub == null) return;
        int w = _bootOverlay.ClientSize.Width;
        int h = _bootOverlay.ClientSize.Height;
        if (w <= 0 || h <= 0) return;

        const int gapEmoji = 10;    // 表情与标题间距
        const int gapTitle = 16;    // 标题与副标题间距
        int blockH = _bootEmoji.Height + gapEmoji + _bootTitle.Height + gapTitle + _bootSub.Height;
        int y = Math.Max(10, (h - blockH) / 2 - 24);   // 整体居中略偏上

        _bootEmoji.Location = new Point((w - _bootEmoji.Width) / 2, y);
        _bootTitle.Location = new Point((w - _bootTitle.Width) / 2, y + _bootEmoji.Height + gapEmoji);
        _bootSub.Location = new Point((w - _bootSub.Width) / 2,
            y + _bootEmoji.Height + gapEmoji + _bootTitle.Height + gapTitle);
    }

    /// <summary>更新启动动画的状态行(Tag 存正文, Timer 只轮换 spinner 前缀)</summary>
    private void SetBootSub(string text)
    {
        if (_bootSub != null)
        {
            _bootSub.Tag = text;
            _bootSub.Text = s_bootSpinners[_bootFrame % s_bootSpinners.Length] + " " + text;
            LayoutBootBlock();
        }
    }

    private void HideBootOverlay()
    {
        _bootTimer.Stop();
        if (_bootOverlay != null) _bootOverlay.Visible = false;
    }

    private void HideToTray()
    {
        Hide();
        _tray.ShowBalloonTip(1500, "DSH-Web", "已最小化到托盘，双击图标可恢复窗口。", ToolTipIcon.Info);
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OpenInBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"http://127.0.0.1:{_port}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("err", "打开浏览器失败: " + ex);
        }
    }

    private void RealExit()
    {
        _shuttingDown = true;
        _bootTimer.Stop();
        try { _web.Dispose(); } catch { /* ignore */ }

        KillOwnServer();

        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

    /// <summary>只停掉本程序启动的服务, 不动外部(终端)启动的实例; 幂等可重复调用</summary>
    private void KillOwnServer()
    {
        if (_serverProc is { HasExited: false })
        {
            try { _serverProc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            try { _serverProc.WaitForExit(3000); } catch { /* ignore */ }
            _serverProc.Dispose();
            _serverProc = null;
        }
        if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
    }

    // ---------- Job Object: 进程意外死亡时系统自动终止服务 ----------

    private void ProtectWithJobObject(Process p)
    {
        try
        {
            _jobHandle = CreateJobObject(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            uint size = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            if (!SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ref info, size))
                return;
            AssignProcessToJobObject(_jobHandle, p.Handle);
        }
        catch
        {
            // 失败则退回显式清理(托盘"退出"仍会杀服务), 不影响使用
        }
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int JobObjectExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob, int JobObjectInformationClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation, uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    // ---------- 工具 ----------

    private static int ParsePortArg()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--port" && int.TryParse(args[i + 1], out int p) && p > 0 && p < 65536)
                return p;
        }
        return 0; // 未指定
    }

    // ---------- 配置 ----------

    /// <summary>端口解析: 命令行 --port > 配置文件 > 3080</summary>
    public static int ResolvePort()
    {
        int cli = ParsePortArg();
        if (cli > 0) return cli;
        var cfg = LoadConfig();
        return cfg?.Port > 0 ? cfg.Port : 3080;
    }

    /// <summary>dsh-web.config.json (放在 EXE 同目录, 可选)</summary>
    private sealed class AppConfig
    {
        public int Port { get; set; }
        public string? WorkDir { get; set; }
        public string? NodeExe { get; set; }
    }

    private static AppConfig? LoadConfig()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "dsh-web.config.json");
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<AppConfig>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            return null; // 配置缺失/损坏时按默认值运行
        }
    }

    /// <summary>在 PATH 环境变量中查找 node.exe</summary>
    private static string? FindNodeOnPath()
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), "node.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* ignore */ }
        }
        return null;
    }

    // ---------- 首次运行引导 ----------

    private static bool HasValidHarness(string dir) =>
        !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "apps", "cli", "src", "bin.ts"));

    /// <summary>询问用户如何处理缺失的 Harness; true=已解决, false=失败(可重试), null=用户取消</summary>
    private async Task<bool?> ResolveHarnessAsync()
    {
        var choice = MessageBox.Show(this,
            "没有找到 DeepSeek Harness(缺少 apps\\cli\\src\\bin.ts)。\n\n" +
            "· 选【是】→ 自动安装(自动下载, 无需 Git, 需要联网)\n" +
            "· 选【否】→ 我已安装, 自动全盘搜索已有目录\n" +
            "· 选【取消】→ 退出程序",
            "需要 DeepSeek Harness",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return choice switch
        {
            DialogResult.Yes => await InstallHarnessAsync(),
            DialogResult.No => await SearchExistingHarnessAsync(),
            _ => null,
        };
    }

    /// <summary>全盘搜索已安装的 DeepSeek Harness, 让用户选择并写入配置</summary>
    private async Task<bool> SearchExistingHarnessAsync()
    {
        // 进度窗口
        using var progress = new Form
        {
            Text = "搜索 DeepSeek Harness",
            Width = 480, Height = 130,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
        };
        var lbl = new Label
        {
            Text = "正在全盘搜索…",
            Dock = DockStyle.Top, Height = 52,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var btnCancel = new Button { Text = "取消", Dock = DockStyle.Bottom, Height = 30 };
        progress.Controls.Add(lbl);
        progress.Controls.Add(btnCancel);

        using var cts = new CancellationTokenSource();
        btnCancel.Click += (_, _) => cts.Cancel();
        progress.FormClosing += (_, e) =>
        {
            if (!cts.IsCancellationRequested)
            {
                e.Cancel = true;
                cts.Cancel();
            }
        };

        var task = Task.Run(() => FindHarnessCandidates(
            dir => { try { lbl.BeginInvoke(() => lbl.Text = "正在扫描: " + dir); } catch { /* ignore */ } },
            cts.Token));

        progress.Show(this);
        List<string> candidates;
        try
        {
            candidates = await task;
        }
        catch (OperationCanceledException)
        {
            progress.Close();
            return false;
        }
        finally
        {
            if (progress.Visible) progress.Close();
        }

        if (candidates.Count == 0)
        {
            MessageBox.Show(this,
                "全盘搜索没有找到 DeepSeek Harness。\n" +
                "请选择【自动安装】, 或手动克隆后配置 dsh-web.config.json。",
                "未找到", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        var picked = PickCandidate(candidates);
        if (picked == null) return false;
        _workDir = picked;
        SaveConfig();
        SetTrayStatus($"已使用 {picked}");
        return true;
    }

    /// <summary>深度受限的全盘搜索(跳过系统目录), 最多返回 30 个候选</summary>
    private static List<string> FindHarnessCandidates(Action<string> onProgress, CancellationToken ct)
    {
        var results = new List<string>();
        int scanned = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            foreach (var dir in EnumerateDirs(drive.RootDirectory.FullName, 0, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (++scanned % 200 == 0) onProgress(dir);
                if (HasValidHarness(dir))
                {
                    results.Add(dir);
                    if (results.Count >= 30) return results;
                }
            }
        }
        return results;
    }

    private static readonly HashSet<string> s_skipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "windows", "$recycle.bin", "system volume information",
        "program files", "program files (x86)", "appdata", "programdata", "recovery",
        "perflogs", "msocache", "intel", "nvidia", "amd", "temp", "tmp", "cache",
    };

    private static IEnumerable<string> EnumerateDirs(string root, int depth, CancellationToken ct)
    {
        if (depth > 6) yield break;
        IEnumerable<string> subs;
        try { subs = Directory.EnumerateDirectories(root); }
        catch { yield break; }
        foreach (var sub in subs)
        {
            ct.ThrowIfCancellationRequested();
            if (s_skipDirs.Contains(Path.GetFileName(sub))) continue;
            yield return sub;
            foreach (var inner in EnumerateDirs(sub, depth + 1, ct)) yield return inner;
        }
    }

    /// <summary>候选目录选择窗口; 返回选中路径或 null</summary>
    private static string? PickCandidate(List<string> candidates)
    {
        using var dlg = new Form
        {
            Text = "选择 DeepSeek Harness 目录",
            Width = 620, Height = 400,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
        };
        var list = new ListBox { Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "使用此目录", DialogResult = DialogResult.OK, Enabled = false, Width = 110 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Width = 80 };
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(ok);
        var hint = new Label
        {
            Text = "找到以下候选目录(含 apps\\cli\\src\\bin.ts), 请选择:",
            Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleLeft,
        };
        dlg.Controls.Add(list);
        dlg.Controls.Add(bottom);
        dlg.Controls.Add(hint);

        var map = new Dictionary<string, string>();
        foreach (var c in candidates)
        {
            var display = Directory.Exists(Path.Combine(c, "node_modules"))
                ? c
                : c + "   [缺少 node_modules, 需先安装依赖]";
            map[display] = c;
            list.Items.Add(display);
        }
        list.SelectedIndexChanged += (_, _) => ok.Enabled = list.SelectedIndex >= 0;
        if (list.Items.Count > 0) list.SelectedIndex = 0;

        return dlg.ShowDialog() == DialogResult.OK && list.SelectedItem is string s && map.TryGetValue(s, out var real)
            ? real
            : null;
    }

    private const string HarnessRepoZip =
        "https://github.com/deepseek-ai/DeepSeek-Harness/archive/refs/heads/master.zip";
    private const string HarnessRepoGit =
        "https://github.com/deepseek-ai/DeepSeek-Harness.git";

    /// <summary>自动安装: 下载官方 zip(无需 Git) + 解压 + 装依赖; 成功则写入配置</summary>
    private async Task<bool> InstallHarnessAsync()
    {
        // 1. Node.js 检查(装依赖必需), 缺失时引导下载并允许重试
        if (!RunHidden("node", "--version"))
        {
            var r = MessageBox.Show(this,
                "未检测到 Node.js —— 安装 DeepSeek Harness 需要它。\n\n" +
                "是否打开 Node.js 官网下载?(https://nodejs.org/)\n" +
                "安装完成后回到本程序, 点【重试】即可继续。",
                "需要 Node.js", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r == DialogResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo("https://nodejs.org/") { UseShellExecute = true }); } catch { /* ignore */ }
            }
            return false;
        }

        // 2. 选择安装位置
        using var fbd = new FolderBrowserDialog
        {
            Description = "选择安装位置(将在此创建 DeepSeek-Harness 文件夹)",
            UseDescriptionForTitle = true,
            SelectedPath = AppContext.BaseDirectory,
        };
        if (fbd.ShowDialog(this) != DialogResult.OK) return false;
        var target = Path.Combine(fbd.SelectedPath, "DeepSeek-Harness");

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            var r = MessageBox.Show(this,
                $"目标目录已存在且非空:\n{target}\n\n是否清空后重新安装?",
                "目录已存在", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return false;
            try { Directory.Delete(target, true); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法清空目录:\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        // 3. 下载官方 zip(无需 Git), 带进度
        var zipPath = Path.Combine(Path.GetTempPath(), "dsh-harness-download.zip");
        SetBootSub("正在下载 DeepSeek Harness(约几十 MB)…");
        bool downloaded = await DownloadFileAsync(HarnessRepoZip, zipPath,
            (done, total) =>
            {
                if (total > 0) SetBootSub($"正在下载 DeepSeek Harness… {done * 100 / total}%");
            });
        if (!downloaded)
        {
            // 回退方案: 有 Git 就用 git clone
            if (RunHidden("git", "--version"))
            {
                SetBootSub("下载失败, 改用 Git 克隆…");
                if (RunVisible("git", $"clone --depth 1 {HarnessRepoGit} \"{target}\""))
                    return FinishInstall(target);
            }
            MessageBox.Show(this,
                "下载失败(请检查网络连接)。\n\n" +
                "也可以手动安装:\n" +
                $"1. 用浏览器打开: {HarnessRepoZip}\n" +
                "2. 解压后把文件夹改名为 DeepSeek-Harness\n" +
                "3. 放好后选【我已安装】全盘搜索即可",
                "下载失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // 4. 解压到目标目录
        SetBootSub("正在解压…");
        try
        {
            var extractDir = Path.Combine(fbd.SelectedPath, ".dsh-extract-tmp");
            if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
            Directory.CreateDirectory(extractDir);
            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, extractDir);
            var root = Directory.EnumerateDirectories(extractDir).FirstOrDefault();
            if (root == null) throw new InvalidOperationException("压缩包内容为空");
            Directory.Move(root, target);
            Directory.Delete(extractDir, true);
        }
        catch (Exception ex)
        {
            Log("err", "解压失败: " + ex);
            MessageBox.Show(this, "解压失败:\n" + ex.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* ignore */ }
        }

        return FinishInstall(target);
    }

    /// <summary>装依赖并收尾(验证 node_modules + 写配置)</summary>
    private bool FinishInstall(string target)
    {
        if (!HasValidHarness(target))
        {
            MessageBox.Show(this,
                "文件已就位但未找到 apps\\cli\\src\\bin.ts, 请检查。",
                "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // 包管理器: pnpm > corepack 启用 pnpm > npm
        string pm = "pnpm";
        if (!RunHidden("pnpm", "--version"))
        {
            RunVisible("corepack", "enable pnpm");
            if (!RunHidden("pnpm", "--version")) pm = "npm";
        }
        SetBootSub($"正在安装依赖({pm} install), 首次可能耗时较长…");
        if (!RunVisible(pm, "install", target))
        {
            MessageBox.Show(this,
                $"依赖安装失败({pm} install)。\n可手动在目录中运行:\ncd /d \"{target}\" && {pm} install\n\n完成后选【我已安装】搜索即可。",
                "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        if (!Directory.Exists(Path.Combine(target, "node_modules")))
        {
            MessageBox.Show(this,
                "未生成 node_modules, 安装可能不完整。\n可手动在目录中运行 pnpm install。",
                "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        _workDir = target;
        SaveConfig();
        MessageBox.Show(this,
            $"DeepSeek Harness 安装完成:\n{target}\n\n正在启动服务…",
            "安装完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    /// <summary>带进度的 HTTP 下载(自动跟随跳转)</summary>
    private static async Task<bool> DownloadFileAsync(string url, string dest, Action<long, long>? progress)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DSH-Web-Desktop");
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode) return false;
            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(dest);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Invoke(done, total);
            }
            return true;
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "dsh-web.err.log"), $"[{DateTime.Now:HH:mm:ss}] 下载失败: {ex}{Environment.NewLine}"); } catch { /* ignore */ }
            return false;
        }
    }

    /// <summary>隐藏运行并检查成败(用于版本探测; 经 cmd 以兼容 .cmd 命令)</summary>
    private static bool RunHidden(string file, string args)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add($"{file} {args}");
            using var p = Process.Start(psi);
            if (p == null) return false;
            _ = p.StandardOutput.ReadToEnd();
            _ = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }
    }

    /// <summary>可见窗口运行并等待结束(用于安装过程, 让用户看到进度)</summary>
    private static bool RunVisible(string file, string args, string? workDir = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = true,          // 兼容 pnpm.cmd / corepack.cmd
                WorkingDirectory = workDir ?? AppContext.BaseDirectory,
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }
    }

    /// <summary>把当前有效配置写入 EXE 同目录的 dsh-web.config.json</summary>
    private void SaveConfig()
    {
        try
        {
            var cfg = new { port = _port, workDir = _workDir, nodeExe = _nodeExe };
            var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "dsh-web.config.json"), json);
            Log("out", "配置已保存: " + _workDir);
        }
        catch (Exception ex)
        {
            Log("err", "写入配置失败: " + ex);
        }
    }

    private void Log(string kind, string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        try
        {
            File.AppendAllText(
                Path.Combine(_logDir, $"dsh-web.{kind}.log"),
                $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }

    private string ReadLogTail(int maxChars = 800)
    {
        try
        {
            var err = Path.Combine(_logDir, "dsh-web.err.log");
            if (!File.Exists(err)) return "(无错误日志)";
            var text = File.ReadAllText(err);
            return text.Length <= maxChars ? text : "…" + text[^maxChars..];
        }
        catch { return "(无法读取日志)"; }
    }

    /// <summary>从嵌入资源加载 dsh 官方黑鲸鱼图标</summary>
    private static Icon LoadWhaleIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("DSHWeb.app.ico");
        if (stream != null)
            return new Icon(stream);
        return SystemIcons.Application;
    }
}
