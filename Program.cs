using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RightClickSnip
{
    internal sealed class RightClickSnipContext : ApplicationContext
    {
        private const string AppName = "RightClickSnip";
        private const string StartupRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const int DragThresholdPx = 8;

        private readonly AppSettings _settings;
        private readonly Control _syncControl;
        private readonly SnipMenuForm _menuForm;
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _miEnabled;
        private readonly ToolStripMenuItem _miAutoStart;
        private readonly ToolStripMenuItem[] _durationItems;
        private readonly System.Windows.Forms.Timer _holdTimer;

        // Keep delegate in an instance field so GC never collects it while the hook is active
        private readonly NativeMethods.LowLevelMouseProc _mouseProc;
        private IntPtr _hookId = IntPtr.Zero;

        private bool _enabled = true;
        private bool _isCapturing;
        private bool _trayMenuOpen;

        private bool _isHolding;
        private bool _longPressFired;
        private bool _dragReplayed;
        private bool _dragDownSent;
        private int _pressSeq;
        private Point _downPoint;
        private Rectangle? _targetWindowRect;

        public RightClickSnipContext()
        {
            _settings = AppSettings.Load();

            // Hidden UI-thread control used for safe BeginInvoke marshaling from HookCallback
            _syncControl = new Control();
            var _ = _syncControl.Handle;

            _menuForm = new SnipMenuForm(OnMenuCommand);
            var _m = _menuForm.Handle;

            _holdTimer = new System.Windows.Forms.Timer { Interval = _settings.HoldDurationMs };
            _holdTimer.Tick += OnHoldTimerTick;

            // Build tray menu
            _miEnabled = new ToolStripMenuItem("启用长按右键截图", null, ToggleEnabled) { Checked = true };

            var miDurationRoot = new ToolStripMenuItem("长按触发时长");
            int[] durations = { 300, 400, 500, 600 };
            string[] labels = { "0.3 秒", "0.4 秒（默认）", "0.5 秒", "0.6 秒" };
            _durationItems = new ToolStripMenuItem[durations.Length];
            for (int i = 0; i < durations.Length; i++)
            {
                int ms = durations[i];
                var item = new ToolStripMenuItem(labels[i], null, (s, e) => SetHoldDuration(ms))
                {
                    Checked = _settings.HoldDurationMs == ms,
                    Tag = ms
                };
                _durationItems[i] = item;
                miDurationRoot.DropDownItems.Add(item);
            }

            _miAutoStart = new ToolStripMenuItem("开机自启动", null, ToggleAutoStart) { Checked = IsAutoStartEnabled() };

            var menu = new ContextMenuStrip();
            menu.Opening += (s, e) => _trayMenuOpen = true;
            menu.Closed += (s, e) => _trayMenuOpen = false;
            menu.Items.Add(_miEnabled);
            menu.Items.Add(new ToolStripMenuItem("立即框选截图", null, (s, e) => TriggerCapture(SnipCommand.Region)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miDurationRoot);
            menu.Items.Add(_miAutoStart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, ExitApp);

            _trayIcon = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = "RightClickSnip - 长按右键截图（运行中）",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += ToggleEnabled;

            // Install global low-level mouse hook
            _mouseProc = HookCallback;
            using (var curProc = Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                IntPtr hMod = NativeMethods.GetModuleHandle(curMod != null ? curMod.ModuleName : null);
                _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, hMod, 0);
            }

            _trayIcon.ShowBalloonTip(
                2800,
                "RightClickSnip 已启动",
                $"任意界面长按右键 {_settings.HoldDurationMs / 1000.0:0.0} 秒即可弹出截图菜单（短按保持各软件原右键菜单不变）",
                ToolTipIcon.Info);
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new LinearGradientBrush(
                    new Rectangle(0, 0, 32, 32),
                    Color.FromArgb(37, 99, 235),
                    Color.FromArgb(79, 70, 229),
                    45f))
                {
                    g.FillEllipse(brush, 1, 1, 30, 30);
                }
                using (var font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("截", font, Brushes.White, new RectangleF(0, 1, 32, 31), sf);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            int msg = wParam.ToInt32();
            if (msg != NativeMethods.WM_RBUTTONDOWN &&
                msg != NativeMethods.WM_RBUTTONUP &&
                msg != NativeMethods.WM_MOUSEMOVE)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            var ms = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

            // Never intercept our own injected events or any injected input
            if ((ms.flags & NativeMethods.LLMHF_INJECTED) != 0 || ms.dwExtraInfo == NativeMethods.INJECTED_MAGIC)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // Always resolve completion of an active right-button gesture BEFORE checking UI bypass flags
            // so WM_RBUTTONUP is never leaked when _menuForm becomes visible.
            if (msg == NativeMethods.WM_RBUTTONUP)
            {
                if (_longPressFired)
                {
                    _pressSeq++;
                    _longPressFired = false;
                    _isHolding = false;
                    // Swallow the up event so the underlying app does not open its native context menu
                    return (IntPtr)1;
                }

                if (_dragReplayed)
                {
                    _pressSeq++;
                    _dragReplayed = false;
                    if (_dragDownSent)
                    {
                        _dragDownSent = false;
                        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }
                    // BeginInvoke for drag-down has not executed yet; swallow real up and let it emit a balanced click.
                    return (IntPtr)1;
                }

                if (_isHolding)
                {
                    _pressSeq++;
                    _holdTimer.Stop();
                    _isHolding = false;

                    _syncControl.BeginInvoke((Action)(() =>
                    {
                        NativeMethods.SendRightClick();
                    }));

                    return (IntPtr)1;
                }

                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            if (!_enabled || _isCapturing || _menuForm.Visible || _trayMenuOpen)
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            if (msg == NativeMethods.WM_RBUTTONDOWN)
            {
                _pressSeq++;
                _downPoint = new Point(ms.pt.X, ms.pt.Y);
                _isHolding = true;
                _longPressFired = false;
                _dragReplayed = false;
                _dragDownSent = false;
                _targetWindowRect = NativeMethods.GetRootWindowRectAtPoint(_downPoint);

                _holdTimer.Stop();
                _holdTimer.Interval = _settings.HoldDurationMs;
                _holdTimer.Start();

                return (IntPtr)1;
            }

            if (msg == NativeMethods.WM_MOUSEMOVE && _isHolding && !_longPressFired)
            {
                if (Math.Abs(ms.pt.X - _downPoint.X) > DragThresholdPx ||
                    Math.Abs(ms.pt.Y - _downPoint.Y) > DragThresholdPx)
                {
                    _holdTimer.Stop();
                    _isHolding = false;
                    _dragReplayed = true;
                    _dragDownSent = false;
                    int seq = _pressSeq;

                    _syncControl.BeginInvoke((Action)(() =>
                    {
                        if (_pressSeq == seq && _dragReplayed)
                        {
                            _dragDownSent = true;
                            NativeMethods.SendRightDown();
                        }
                        else if (_pressSeq != seq)
                        {
                            NativeMethods.SendRightClick();
                        }
                    }));
                }
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private void OnHoldTimerTick(object sender, EventArgs e)
        {
            _holdTimer.Stop();
            if (!_isHolding || !_enabled || _isCapturing || _trayMenuOpen)
                return;

            _longPressFired = true;
            _menuForm.ShowAtCursor(_downPoint);
        }

        private void OnMenuCommand(SnipCommand cmd)
        {
            TriggerCapture(cmd);
        }

        private void TriggerCapture(SnipCommand cmd)
        {
            if (_isCapturing) return;
            _isCapturing = true;

            // Delay briefly so the popup/tray menu disappears completely before CopyFromScreen
            var delayTimer = new System.Windows.Forms.Timer { Interval = 60 };
            delayTimer.Tick += (s, e) =>
            {
                delayTimer.Stop();
                delayTimer.Dispose();
                ExecuteCapture(cmd);
            };
            delayTimer.Start();
        }

        private void ExecuteCapture(SnipCommand cmd)
        {
            try
            {
                if (cmd == SnipCommand.FullscreenCopy || cmd == SnipCommand.FullscreenSave)
                {
                    Rectangle screenBounds = Screen.FromPoint(_downPoint).Bounds;
                    using (var bmp = CaptureRegion(screenBounds))
                    {
                        if (cmd == SnipCommand.FullscreenCopy)
                        {
                            Clipboard.SetDataObject(bmp, true, 5, 50);
                            ShowTip("全屏截图已复制", $"已复制到剪贴板（{bmp.Width} × {bmp.Height}）");
                        }
                        else
                        {
                            SaveBitmapWithDialog(bmp);
                        }
                    }
                    return;
                }

                Rectangle virtualScreen = SystemInformation.VirtualScreen;
                using (var fullBmp = CaptureRegion(virtualScreen))
                {
                    Rectangle? initialSel = (cmd == SnipCommand.ActiveWindow) ? _targetWindowRect : null;
                    using (var overlay = new CaptureOverlayForm(fullBmp, virtualScreen, initialSel, _settings))
                    {
                        if (overlay.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(overlay.ResultMessage))
                        {
                            ShowTip("截图完成", overlay.ResultMessage);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ShowTip("截图失败", ex.Message, ToolTipIcon.Error);
            }
            finally
            {
                _isCapturing = false;
                _isHolding = false;
                _longPressFired = false;
                _dragReplayed = false;
            }
        }

        private static Bitmap CaptureRegion(Rectangle bounds)
        {
            var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            return bmp;
        }

        private void SaveBitmapWithDialog(Bitmap bmp)
        {
            string initialDir = (!string.IsNullOrEmpty(_settings.LastSaveDirectory) && Directory.Exists(_settings.LastSaveDirectory))
                ? _settings.LastSaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "保存全屏截图";
                dlg.Filter = "PNG 图片 (*.png)|*.png";
                dlg.DefaultExt = "png";
                dlg.InitialDirectory = initialDir;
                dlg.FileName = $"全屏截图_{DateTime.Now:yyyyMMdd_HHmmss}.png";

                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    bmp.Save(dlg.FileName, ImageFormat.Png);
                    _settings.LastSaveDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
                    _settings.Save();
                    ShowTip("截图已保存", $"{Path.GetFileName(dlg.FileName)}（{bmp.Width} × {bmp.Height}）");
                }
            }
        }

        private void ShowTip(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
        {
            _trayIcon.ShowBalloonTip(2000, title, text, icon);
        }

        private void ToggleEnabled(object sender, EventArgs e)
        {
            _enabled = !_enabled;
            _miEnabled.Checked = _enabled;
            _trayIcon.Text = _enabled
                ? "RightClickSnip - 长按右键截图（运行中）"
                : "RightClickSnip - 长按右键截图（已暂停）";

            if (!_enabled)
            {
                _holdTimer.Stop();
                _pressSeq++;
                _isHolding = false;
                _longPressFired = false;
                _dragReplayed = false;
                if (_dragDownSent)
                {
                    _dragDownSent = false;
                    NativeMethods.SendRightUp();
                }
                if (_menuForm.Visible) _menuForm.Hide();
            }
        }

        private void SetHoldDuration(int ms)
        {
            _settings.HoldDurationMs = ms;
            _settings.Save();
            _holdTimer.Interval = ms;
            foreach (var item in _durationItems)
            {
                item.Checked = ((int)item.Tag == ms);
            }
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, false))
                {
                    return key?.GetValue(AppName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private void ToggleAutoStart(object sender, EventArgs e)
        {
            bool enable = !_miAutoStart.Checked;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true))
                {
                    if (key != null)
                    {
                        if (enable)
                            key.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                        else
                            key.DeleteValue(AppName, false);
                    }
                }
                _miAutoStart.Checked = enable;
            }
            catch
            {
                // Ignore registry error
            }
        }

        private void ExitApp(object sender, EventArgs e)
        {
            _holdTimer.Stop();
            _holdTimer.Dispose();

            _pressSeq++;
            _isHolding = false;
            _longPressFired = false;
            _dragReplayed = false;
            if (_dragDownSent)
            {
                _dragDownSent = false;
                NativeMethods.SendRightUp();
            }

            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _menuForm.Close();
            _menuForm.Dispose();
            _syncControl.Dispose();
            ExitThread();
        }
    }

    internal static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Local\\RightClickSnip_SingleInstance_Mutex", out createdNew);
            if (!createdNew)
            {
                return;
            }

            try
            {
                NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch
            {
                try { NativeMethods.SetProcessDPIAware(); } catch { }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new RightClickSnipContext());
        }
    }
}
