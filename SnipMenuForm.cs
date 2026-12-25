using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RightClickSnip
{
    internal sealed class SnipMenuForm : Form
    {
        private static readonly Color BgColor = Color.FromArgb(30, 41, 59);       // #1E293B
        private static readonly Color BorderColor = Color.FromArgb(51, 65, 85);   // #334155
        private static readonly Color HoverColor = Color.FromArgb(51, 65, 85);    // #334155
        private static readonly Color TextColor = Color.FromArgb(241, 245, 249);  // #F1F5F9
        private static readonly Color MutedColor = Color.FromArgb(148, 163, 184); // #94A3B8
        private static readonly Color AccentColor = Color.FromArgb(59, 130, 246); // #3B82F6

        private readonly Action<SnipCommand> _onCommand;
        private readonly MenuEntry[] _entries;
        private int _hoverIndex = -1;
        private bool _closingForAction;

        private sealed class MenuEntry
        {
            public SnipCommand Command;
            public string Icon;
            public string Title;
            public string Subtitle;
            public Rectangle Bounds;
        }

        public SnipMenuForm(Action<SnipCommand> onCommand)
        {
            _onCommand = onCommand;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = BgColor;
            DoubleBuffered = true;
            KeyPreview = true;
            Width = 236;
            Padding = new Padding(0);

            _entries = new[]
            {
                new MenuEntry
                {
                    Command = SnipCommand.Region,
                    Icon = "✂",
                    Title = "框选截图",
                    Subtitle = "自由拖动选区并标注"
                },
                new MenuEntry
                {
                    Command = SnipCommand.ActiveWindow,
                    Icon = "▭",
                    Title = "截取当前窗口",
                    Subtitle = "自动预选鼠标所在窗口"
                },
                new MenuEntry
                {
                    Command = SnipCommand.FullscreenCopy,
                    Icon = "▣",
                    Title = "全屏截图（复制）",
                    Subtitle = "截取当前屏幕到剪贴板"
                },
                new MenuEntry
                {
                    Command = SnipCommand.FullscreenSave,
                    Icon = "💾",
                    Title = "全屏截图（保存 PNG）",
                    Subtitle = "截取当前屏幕并另存为"
                }
            };

            const int headerHeight = 28;
            const int rowHeight = 46;
            const int bottomPad = 8;

            for (int i = 0; i < _entries.Length; i++)
            {
                _entries[i].Bounds = new Rectangle(6, headerHeight + i * rowHeight, Width - 12, rowHeight - 2);
            }

            Height = headerHeight + _entries.Length * rowHeight + bottomPad;
            ApplyRoundedRegion(10);

            MouseMove += OnMenuMouseMove;
            MouseLeave += (s, e) => { if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); } };
            MouseUp += OnMenuMouseUp;
            KeyDown += OnMenuKeyDown;
            Deactivate += (s, e) =>
            {
                if (!_closingForAction && Visible)
                {
                    Hide();
                }
            };
        }

        public void ShowAtCursor(Point screenPoint)
        {
            _hoverIndex = -1;
            _closingForAction = false;

            Rectangle workArea = Screen.FromPoint(screenPoint).WorkingArea;
            int x = screenPoint.X + 4;
            int y = screenPoint.Y + 4;

            if (x + Width > workArea.Right) x = screenPoint.X - Width - 4;
            if (y + Height > workArea.Bottom) y = screenPoint.Y - Height - 4;
            if (x < workArea.Left) x = workArea.Left + 4;
            if (y < workArea.Top) y = workArea.Top + 4;

            Location = new Point(x, y);
            Show();
            BringToFront();
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            Invalidate();
        }

        private void ApplyRoundedRegion(int radius)
        {
            using (var path = CreateRoundedRectPath(new Rectangle(0, 0, Width, Height), radius))
            {
                Region = new Region(path);
            }
        }

        private static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Header label
            using (var headerFont = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Regular))
            using (var mutedBrush = new SolidBrush(MutedColor))
            {
                g.DrawString("快捷截图菜单  (Esc 取消)", headerFont, mutedBrush, new PointF(14, 7));
            }

            // Divider line
            using (var pen = new Pen(BorderColor, 1f))
            {
                g.DrawLine(pen, 10, 24, Width - 10, 24);
            }

            // Menu items
            using (var iconFont = new Font("Segoe UI Symbol", 12f, FontStyle.Regular))
            using (var titleFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (var subFont = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Regular))
            using (var textBrush = new SolidBrush(TextColor))
            using (var subBrush = new SolidBrush(MutedColor))
            using (var accentBrush = new SolidBrush(AccentColor))
            using (var hoverBrush = new SolidBrush(HoverColor))
            {
                for (int i = 0; i < _entries.Length; i++)
                {
                    var item = _entries[i];
                    if (i == _hoverIndex)
                    {
                        using (var hp = CreateRoundedRectPath(item.Bounds, 6))
                        {
                            g.FillPath(hoverBrush, hp);
                        }
                    }

                    // Icon
                    var iconRect = new RectangleF(item.Bounds.X + 8, item.Bounds.Y, 26, item.Bounds.Height);
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(item.Icon, iconFont, i == _hoverIndex ? accentBrush : textBrush, iconRect, sf);
                    }

                    // Title & subtitle
                    g.DrawString(item.Title, titleFont, textBrush, new PointF(item.Bounds.X + 38, item.Bounds.Y + 6));
                    g.DrawString(item.Subtitle, subFont, subBrush, new PointF(item.Bounds.X + 38, item.Bounds.Y + 25));
                }
            }

            // Outer border
            using (var borderPath = CreateRoundedRectPath(new Rectangle(0, 0, Width - 1, Height - 1), 10))
            using (var borderPen = new Pen(BorderColor, 1.5f))
            {
                g.DrawPath(borderPen, borderPath);
            }
        }

        private void OnMenuMouseMove(object sender, MouseEventArgs e)
        {
            int found = -1;
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].Bounds.Contains(e.Location))
                {
                    found = i;
                    break;
                }
            }
            if (found != _hoverIndex)
            {
                _hoverIndex = found;
                Cursor = found >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        private void OnMenuMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].Bounds.Contains(e.Location))
                {
                    var cmd = _entries[i].Command;
                    _closingForAction = true;
                    Hide();
                    _closingForAction = false;
                    _onCommand?.Invoke(cmd);
                    return;
                }
            }
        }

        private void OnMenuKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Hide();
            }
        }
    }
}
