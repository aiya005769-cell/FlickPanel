using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace FlickPanel;

internal sealed class App : Application
{
    SettingsStore? _store;
    Forms.NotifyIcon? _tray;
    MainWindow? _panel;

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "FlickPanel.SingleInstance" + Suffix, out bool first);
        if (!first && !TakeOverFromRunning(mutex)) return; // もう動いている → そちらにパネルを出してもらって終わり

        // タッチ・ペンを Windows の Pointer（WM_POINTER）で受け取る。
        // 古い方式（WISP）は、画面ロックや画面設定の変化のときに WPF の内部で例外を出して落ちることがあった
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport",
            Environment.GetEnvironmentVariable("FLICKPANEL_WISP") != "1"); // 1 は比較の調査用

        // 落ちたときは理由を crash.log に残す
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("unhandled", e.ExceptionObject as Exception);

        var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
        // UI スレッドの予期しないエラーは記録して続ける（キーボードが消えるよりよい）
        app.DispatcherUnhandledException += (_, e) => { LogCrash("ui", e.Exception); e.Handled = true; };
        app.Run();
    }

    // 調査用：FLICKPANEL_INSTANCE を付けると、普段の FlickPanel を止めずに別の 1 つとして動かせる
    static readonly string Suffix = Environment.GetEnvironmentVariable("FLICKPANEL_INSTANCE") is { Length: > 0 } s ? "." + s : "";
    static readonly string ShowRequestName = "FlickPanel.ShowRequest" + Suffix, ShowAckName = "FlickPanel.ShowAck" + Suffix;

    /// <summary>
    /// 2 回目に起動されたとき：動いている FlickPanel にパネルを出すよう頼む（exe を開いたのに何も出ない、をなくす）。
    /// 返事がない（終了の途中で止まっている・固まっている）ときは、それを終わらせて自分が起動する。
    /// </summary>
    /// <returns>true = 自分が起動を続ける</returns>
    static bool TakeOverFromRunning(Mutex mutex)
    {
        try
        {
            using var request = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestName);
            using var ack = new EventWaitHandle(false, EventResetMode.AutoReset, ShowAckName);
            request.Set();
            if (ack.WaitOne(TimeSpan.FromSeconds(3))) return false; // 動いている方がパネルを出した
        }
        catch (Exception) { }

        LogCrash("takeover", new Exception("動いている FlickPanel が応答しないので終了させて起動し直します"));
        int self = Environment.ProcessId;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("FlickPanel"))
        {
            if (p.Id == self) continue;
            try { p.Kill(); p.WaitForExit(3000); } catch (Exception) { }
        }
        try { return mutex.WaitOne(TimeSpan.FromSeconds(3)); }
        catch (AbandonedMutexException) { return true; } // 前のプロセスが持ったまま終わった → 引き継げている
    }

    /// <summary>2 回目の起動からの「パネルを出して」を待つ（別スレッド）</summary>
    void ListenShowRequests()
    {
        var t = new Thread(() =>
        {
            try
            {
                using var request = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestName);
                using var ack = new EventWaitHandle(false, EventResetMode.AutoReset, ShowAckName);
                while (request.WaitOne())
                {
                    // UI スレッドで実際に出せたら返事をする（固まっていたら返事は出ない）
                    Dispatcher.BeginInvoke(() => { ShowPanel(); ack.Set(); });
                }
            }
            catch (Exception) { }
        }) { IsBackground = true, Name = "FlickPanel.ShowRequests" };
        t.Start();
    }

    static void LogCrash(string kind, Exception? ex)
    {
        try
        {
            var path = System.IO.Path.Combine(SettingsStore.Dir, "crash.log");
            var fi = new System.IO.FileInfo(path);
            if (fi.Exists && fi.Length > 256 * 1024) System.IO.File.Move(path, path + ".old", overwrite: true);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{kind}] {ex}\n\n");
        }
        catch (Exception) { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _store = new SettingsStore();
        var settings = _store.Load().Normalize();
        _panel = new MainWindow(_store, settings);
        MainWindow = _panel;
        // 起動しただけでは出さない（タスクトレイに常駐）。ウィンドウの中身だけ先に作っておく
        new System.Windows.Interop.WindowInteropHelper(_panel).EnsureHandle();
        CreateTray();
        ListenShowRequests();

        // 入力欄を指でタッチしたら出し、入力欄以外に移ったら隠す（Windows のタッチキーボードと同じ）
        _settings = settings;
        _store.Changed += s => _settings = s;
        _touch = new TouchFocusWatcher(
            enabled: () => _settings.AutoShowOnTouch,
            show: at =>
            {
                if (_panel == null) return;
                if (!_panel.IsVisible) ShowPanel();
                if (at is { } p) _panel.MoveToMonitorOf(p); // タッチした入力欄のある画面に出す
            },
            hide: () => { if (_panel is { IsVisible: true }) _panel.HidePanel(restoreFocus: false); });
        _panel.TouchSeen += _touch.Touched;
        _panel.PanelTouched += _touch.PanelTouched;
        _touch.RawTouch += _panel.OnRawTouch; // 入力欄を指で触ってカーソルを動かしたのに気づく

        // モニターをつないだ・外したら、パネルが見えない場所に残らないようにする
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
            _panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                TouchPoint.Reset(); // タッチ画面の割り当て先を読み直す
                _panel.EnsureOnScreen();
            });
    }
    FlickPanel.Core.FlickSettings _settings = new();
    TouchFocusWatcher? _touch;

    /// <summary>タスクトレイ常駐。左クリックで表示／非表示、右クリックでメニュー。</summary>
    void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("表示", null, (_, _) => ShowPanel());
        menu.Items.Add("隠す", null, (_, _) => _panel?.HidePanel(restoreFocus: false));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => _panel?.Close());

        _tray = new Forms.NotifyIcon
        {
            Icon = MakeIcon(),
#if CLASSIC_FLICK
            Text = "FlickPanel 前の感度（入力欄を指でタッチすると出ます。クリックで表示／非表示）",
#else
            Text = "FlickPanel（入力欄を指でタッチすると出ます。クリックで表示／非表示）",
#endif
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, a) =>
        {
            if (a.Button != Forms.MouseButtons.Left || _panel == null) return;
            if (_panel.IsVisible) _panel.HidePanel(restoreFocus: false); else ShowPanel();
        };
    }

    void ShowPanel()
    {
        if (_panel == null) return;
        var before = Native.GetForegroundWindow();
        _panel.Show(); // ShowActivated=false なので通常は入力先のフォーカスを奪わない
        _panel.EnsureOnScreen(); // 外したモニターの上に残っていたら見える場所へ
        // 念のため：表示した拍子にパネルが前面になってしまったら、元のアプリに返す
        _panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(_panel).Handle;
            if (before != IntPtr.Zero && before != hwnd && Native.GetForegroundWindow() == hwnd)
                Native.SetForegroundWindow(before);
        });
    }

    /// <summary>「あ」と書いたトレイアイコンを作る。</summary>
    static Drawing.Icon MakeIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x3C, 0x40, 0x43));
            g.FillEllipse(bg, 0, 0, 31, 31);
            using var font = new Drawing.Font("Yu Gothic UI", 17, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            var fmt = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
            g.DrawString("あ", font, Drawing.Brushes.White, new Drawing.RectangleF(0, 1, 32, 32), fmt);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 終了の後片付けがどこかで止まっても、3 秒で必ずプロセスを終わらせる
        // （残ったままだと、次に exe を開いても「もう動いている」と判断されて起動しない）
        new Thread(() =>
        {
            Thread.Sleep(3000);
            LogCrash("exit", new Exception("終了処理が 3 秒で終わらなかったので強制終了しました"));
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }) { IsBackground = true }.Start();
        if (_tray != null)
        {
            _tray.Visible = false; // 終了後にアイコンが残らないように
            _tray.Dispose();
        }
        _touch?.Dispose();
        _store?.Dispose();
        base.OnExit(e);
    }
}
