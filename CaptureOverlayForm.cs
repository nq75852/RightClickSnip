using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace RightClickSnip
{
    internal sealed class CaptureOverlayForm : Form
    {
        private const int HandleSize = 8;
        private const int HandleHitMargin = 6;

        private readonly Bitmap _screenBitmap;
        private readonly Rectangle _virtualScreen;
        private readonly AppSettings _settings;

        private Rectangle _selection = Rectangle.Empty;
        private bool _hasSelection;

        private DragMode _dragMode = DragMode.None;
        private Point _dragStart;
        private Rectangle _selectionAtDragStart;

        private AnnotationTool _activeTool = AnnotationTool.None;
        private Color _activeColor = Color.FromArgb(239, 68, 68);
        private readonly List<AnnotationItem> _annotations = new List<AnnotationItem>();
        private AnnotationItem _activeAnnotation;

        private Panel _toolbar;
        private Button _btnRect;
        private Button _btnArrow;
        private Button _btnPen;
        private Button _btnUndo;
        private readonly List<Panel> _colorSwatches = new List<Panel>();

        private static readonly Color[] PaletteColors =
        {
            Color.FromArgb(239, 68, 68),   // Red
            Color.FromArgb(59, 130, 246),  // Blue
            Color.FromArgb(250, 204, 21),  // Yellow
            Color.FromArgb(34, 197, 94)    // Green
        };

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ResultMessage { get; private set; }

        private enum DragMode
        {
            None,
            NewSelection,
            MoveSelection,
            ResizeNW, ResizeN, ResizeNE,
            ResizeE, ResizeSE, ResizeS,
            ResizeSW, ResizeW,
            DrawAnnotation
        }

        public CaptureOverlayForm(Bitmap screenBitmap, Rectangle virtualScreen, Rectangle? initialSelectionScreenRect, AppSettings settings)
        {
            _screenBitmap = screenBitmap;
            _virtualScreen = virtualScreen;
            _settings = settings;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualScreen;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;

            if (initialSelectionScreenRect.HasValue)
            {
                var r = initialSelectionScreenRect.Value;
                r.Offset(-virtualScreen.Left, -virtualScreen.Top);
                r = Rectangle.Intersect(r, new Rectangle(0, 0, virtualScreen.Width, virtualScreen.Height));
                if (r.Width >= 10 && r.Height >= 10)
                {
                    _selection = r;
                    _hasSelection = true;
                }
            }

            BuildToolbar();
            if (_hasSelection)
            {
                PositionToolbar();
                _toolbar.Visible = true;
            }

            MouseDown += OnOverlayMouseDown;
            MouseMove += OnOverlayMouseMove;
            MouseUp += OnOverlayMouseUp;
            MouseDoubleClick += OnOverlayMouseDoubleClick;
            KeyDown += OnOverlayKeyDown;
            Shown += (s, e) =>
            {
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
            };
        }

        private void BuildToolbar()
        {
            _toolbar = new Panel
            {
                BackColor = Color.FromArgb(30, 41, 59),
                Height = 38,
                Visible = false,
                Padding = new Padding(6, 5, 6, 5)
            };

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };

            _btnRect = CreateToolbarButton("矩形", (s, e) => SetTool(AnnotationTool.Rectangle), 50);
            _btnArrow = CreateToolbarButton("箭头", (s, e) => SetTool(AnnotationTool.Arrow), 50);
            _btnPen = CreateToolbarButton("画笔", (s, e) => SetTool(AnnotationTool.Pen), 50);

            flow.Controls.Add(_btnRect);
            flow.Controls.Add(_btnArrow);
            flow.Controls.Add(_btnPen);

            flow.Controls.Add(CreateSeparator());

            foreach (var col in PaletteColors)
            {
                var colorCopy = col;
                var swatch = new Panel
                {
                    Width = 20,
                    Height = 20,
                    BackColor = colorCopy,
                    Margin = new Padding(3, 4, 3, 4),
                    Cursor = Cursors.Hand,
                    Tag = colorCopy
                };
                swatch.Paint += (s, e) =>
                {
                    var p = (Panel)s;
                    if ((Color)p.Tag == _activeColor)
                    {
                        using (var pen = new Pen(Color.White, 2f))
                        {
                            e.Graphics.DrawRectangle(pen, 1, 1, p.Width - 3, p.Height - 3);
                        }
                    }
                    else
                    {
                        using (var pen = new Pen(Color.FromArgb(71, 85, 105), 1f))
                        {
                            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                        }
                    }
                };
                swatch.Click += (s, e) =>
                {
                    _activeColor = colorCopy;
                    foreach (var sw in _colorSwatches) sw.Invalidate();
                };
                _colorSwatches.Add(swatch);
                flow.Controls.Add(swatch);
            }

            flow.Controls.Add(CreateSeparator());

            _btnUndo = CreateToolbarButton("撤销", (s, e) => UndoAnnotation(), 48);
            var btnSave = CreateToolbarButton("保存", (s, e) => SaveAndClose(), 48);
            var btnCopy = CreateToolbarButton("✓ 复制", (s, e) => CopyAndClose(), 66, Color.FromArgb(22, 163, 74));
            var btnCancel = CreateToolbarButton("✕ 取消", (s, e) => CancelAndClose(), 64);

            flow.Controls.Add(_btnUndo);
            flow.Controls.Add(btnSave);
            flow.Controls.Add(btnCopy);
            flow.Controls.Add(btnCancel);

            _toolbar.Controls.Add(flow);

            int totalWidth = 14;
            foreach (Control c in flow.Controls)
            {
                totalWidth += c.Width + c.Margin.Horizontal;
            }
            _toolbar.Width = totalWidth;
            _toolbar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(71, 85, 105), 1f))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, _toolbar.Width - 1, _toolbar.Height - 1);
                }
            };

            Controls.Add(_toolbar);
            UpdateToolButtonStyles();
        }

        private static Control CreateSeparator()
        {
            return new Panel
            {
                Width = 1,
                Height = 20,
                BackColor = Color.FromArgb(71, 85, 105),
                Margin = new Padding(6, 4, 6, 4)
            };
        }

        private static Button CreateToolbarButton(string text, EventHandler onClick, int width, Color? backColor = null)
        {
            var btn = new Button
            {
                Text = text,
                Width = width,
                Height = 26,
                FlatStyle = FlatStyle.Flat,
                BackColor = backColor ?? Color.FromArgb(51, 65, 85),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                Margin = new Padding(2, 1, 2, 1),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += onClick;
            return btn;
        }

        private void SetTool(AnnotationTool tool)
        {
            _activeTool = (_activeTool == tool) ? AnnotationTool.None : tool;
            UpdateToolButtonStyles();
            UpdateCursor(PointToClient(Cursor.Position));
        }

        private void UpdateToolButtonStyles()
        {
            Color activeBg = Color.FromArgb(37, 99, 235);
            Color idleBg = Color.FromArgb(51, 65, 85);
            _btnRect.BackColor = _activeTool == AnnotationTool.Rectangle ? activeBg : idleBg;
            _btnArrow.BackColor = _activeTool == AnnotationTool.Arrow ? activeBg : idleBg;
            _btnPen.BackColor = _activeTool == AnnotationTool.Pen ? activeBg : idleBg;
            _btnUndo.Enabled = _annotations.Count > 0;
            _btnUndo.ForeColor = _annotations.Count > 0 ? Color.White : Color.FromArgb(148, 163, 184);
        }

        private void UndoAnnotation()
        {
            if (_annotations.Count == 0) return;
            _annotations.RemoveAt(_annotations.Count - 1);
            UpdateToolButtonStyles();
            Invalidate();
        }

        private void PositionToolbar()
        {
            if (!_hasSelection || _selection.Width < 1 || _selection.Height < 1)
            {
                _toolbar.Visible = false;
                return;
            }

            // Determine the monitor containing the bottom-right / center of the selection
            Point selCenterScreen = new Point(
                _selection.Left + _selection.Width / 2 + _virtualScreen.Left,
                _selection.Top + _selection.Height / 2 + _virtualScreen.Top);
            Rectangle monBounds = Screen.FromPoint(selCenterScreen).Bounds;
            monBounds.Offset(-_virtualScreen.Left, -_virtualScreen.Top);

            const int gap = 8;
            int x = _selection.Right - _toolbar.Width;
            int y = _selection.Bottom + gap;

            if (y + _toolbar.Height > monBounds.Bottom - 4)
            {
                int aboveY = _selection.Top - _toolbar.Height - gap;
                if (aboveY >= monBounds.Top + 4)
                {
                    y = aboveY;
                }
                else
                {
                    y = _selection.Bottom - _toolbar.Height - gap;
                    if (y < monBounds.Top + 4) y = monBounds.Top + 4;
                }
            }

            if (x < monBounds.Left + 4) x = monBounds.Left + 4;
            if (x + _toolbar.Width > monBounds.Right - 4) x = monBounds.Right - _toolbar.Width - 4;

            _toolbar.Location = new Point(x, y);
            _toolbar.Visible = true;
            _toolbar.BringToFront();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(_screenBitmap, 0, 0);

            using (var dimBrush = new SolidBrush(Color.FromArgb(130, 0, 0, 0)))
            {
                if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0)
                {
                    g.FillRectangle(dimBrush, 0, 0, Width, Height);
                    DrawHintBanner(g);
                    return;
                }

                // Draw 4 surrounding mask rectangles around the clear selection region
                var s = _selection;
                g.FillRectangle(dimBrush, 0, 0, Width, s.Top);
                g.FillRectangle(dimBrush, 0, s.Bottom, Width, Height - s.Bottom);
                g.FillRectangle(dimBrush, 0, s.Top, s.Left, s.Height);
                g.FillRectangle(dimBrush, s.Right, s.Top, Width - s.Right, s.Height);
            }

            // Clip annotations inside the selection rectangle
            var oldClip = g.Clip;
            g.SetClip(_selection);
            foreach (var item in _annotations)
            {
                item.Draw(g, 0, 0);
            }
            if (_activeAnnotation != null)
            {
                _activeAnnotation.Draw(g, 0, 0);
            }
            g.Clip = oldClip;

            // Selection border
            using (var borderPen = new Pen(Color.FromArgb(59, 130, 246), 1.5f))
            {
                g.DrawRectangle(borderPen, _selection.X, _selection.Y, _selection.Width - 1, _selection.Height - 1);
            }

            // 8 resize handles
            using (var fill = new SolidBrush(Color.White))
            using (var border = new Pen(Color.FromArgb(59, 130, 246), 1.2f))
            {
                foreach (var h in GetHandleRects(_selection))
                {
                    g.FillRectangle(fill, h);
                    g.DrawRectangle(border, h);
                }
            }

            // Size badge
            string sizeText = $"{_selection.Width} × {_selection.Height}";
            using (var font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            {
                var sz = g.MeasureString(sizeText, font);
                int bw = (int)Math.Ceiling(sz.Width) + 12;
                int bh = (int)Math.Ceiling(sz.Height) + 4;
                int bx = _selection.Left;
                int by = _selection.Top - bh - 5;
                if (by < 4) by = _selection.Top + 5;

                using (var bg = new SolidBrush(Color.FromArgb(200, 15, 23, 42)))
                using (var fg = new SolidBrush(Color.White))
                {
                    g.FillRectangle(bg, bx, by, bw, bh);
                    g.DrawString(sizeText, font, fg, bx + 6, by + 2);
                }
            }
        }

        private void DrawHintBanner(Graphics g)
        {
            Point monCenter = Cursor.Position;
            Rectangle mon = Screen.FromPoint(monCenter).Bounds;
            mon.Offset(-_virtualScreen.Left, -_virtualScreen.Top);

            string text = "拖动鼠标框选截图区域 · 双击或按 Enter 复制 · Esc / 右键取消";
            using (var font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            {
                var sz = g.MeasureString(text, font);
                int w = (int)Math.Ceiling(sz.Width) + 28;
                int h = (int)Math.Ceiling(sz.Height) + 14;
                int x = mon.Left + (mon.Width - w) / 2;
                int y = mon.Top + 26;

                using (var bg = new SolidBrush(Color.FromArgb(210, 15, 23, 42)))
                using (var fg = new SolidBrush(Color.FromArgb(241, 245, 249)))
                using (var border = new Pen(Color.FromArgb(71, 85, 105), 1f))
                {
                    g.FillRectangle(bg, x, y, w, h);
                    g.DrawRectangle(border, x, y, w, h);
                    g.DrawString(text, font, fg, x + 14, y + 7);
                }
            }
        }

        private static Rectangle[] GetHandleRects(Rectangle s)
        {
            int hs = HandleSize;
            int half = hs / 2;
            int mx = s.Left + s.Width / 2;
            int my = s.Top + s.Height / 2;
            return new[]
            {
                new Rectangle(s.Left - half, s.Top - half, hs, hs),       // NW
                new Rectangle(mx - half, s.Top - half, hs, hs),           // N
                new Rectangle(s.Right - half, s.Top - half, hs, hs),      // NE
                new Rectangle(s.Right - half, my - half, hs, hs),         // E
                new Rectangle(s.Right - half, s.Bottom - half, hs, hs),   // SE
                new Rectangle(mx - half, s.Bottom - half, hs, hs),        // S
                new Rectangle(s.Left - half, s.Bottom - half, hs, hs),    // SW
                new Rectangle(s.Left - half, my - half, hs, hs)           // W
            };
        }

        private DragMode HitTest(Point pt)
        {
            if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0)
                return DragMode.NewSelection;

            if (_activeTool != AnnotationTool.None)
            {
                return _selection.Contains(pt) ? DragMode.DrawAnnotation : DragMode.None;
            }

            var handles = GetHandleRects(_selection);
            var modes = new[]
            {
                DragMode.ResizeNW, DragMode.ResizeN, DragMode.ResizeNE,
                DragMode.ResizeE, DragMode.ResizeSE, DragMode.ResizeS,
                DragMode.ResizeSW, DragMode.ResizeW
            };
            for (int i = 0; i < handles.Length; i++)
            {
                var hit = Rectangle.Inflate(handles[i], HandleHitMargin, HandleHitMargin);
                if (hit.Contains(pt)) return modes[i];
            }

            if (_selection.Contains(pt)) return DragMode.MoveSelection;
            return DragMode.NewSelection;
        }

        private void UpdateCursor(Point pt)
        {
            switch (HitTest(pt))
            {
                case DragMode.ResizeNW:
                case DragMode.ResizeSE:
                    Cursor = Cursors.SizeNWSE;
                    break;
                case DragMode.ResizeNE:
                case DragMode.ResizeSW:
                    Cursor = Cursors.SizeNESW;
                    break;
                case DragMode.ResizeN:
                case DragMode.ResizeS:
                    Cursor = Cursors.SizeNS;
                    break;
                case DragMode.ResizeE:
                case DragMode.ResizeW:
                    Cursor = Cursors.SizeWE;
                    break;
                case DragMode.MoveSelection:
                    Cursor = Cursors.SizeAll;
                    break;
                case DragMode.DrawAnnotation:
                    Cursor = Cursors.Cross;
                    break;
                default:
                    Cursor = Cursors.Cross;
                    break;
            }
        }

        private void OnOverlayMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (_activeTool != AnnotationTool.None)
                {
                    _activeTool = AnnotationTool.None;
                    UpdateToolButtonStyles();
                    UpdateCursor(e.Location);
                }
                else
                {
                    CancelAndClose();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            var hit = HitTest(e.Location);
            _dragMode = hit;
            _dragStart = e.Location;
            _selectionAtDragStart = _selection;

            if (hit == DragMode.NewSelection)
            {
                _annotations.Clear();
                _activeTool = AnnotationTool.None;
                UpdateToolButtonStyles();
                _toolbar.Visible = false;
                _selection = new Rectangle(e.X, e.Y, 0, 0);
                _hasSelection = true;
                Invalidate();
            }
            else if (hit == DragMode.DrawAnnotation)
            {
                Point p = ClampToSelection(e.Location);
                if (_activeTool == AnnotationTool.Rectangle)
                {
                    _activeAnnotation = new RectAnnotation { Color = _activeColor, Start = p, End = p };
                }
                else if (_activeTool == AnnotationTool.Arrow)
                {
                    _activeAnnotation = new ArrowAnnotation { Color = _activeColor, Start = p, End = p };
                }
                else if (_activeTool == AnnotationTool.Pen)
                {
                    var penAnn = new PenAnnotation { Color = _activeColor };
                    penAnn.Points.Add(p);
                    _activeAnnotation = penAnn;
                }
                Invalidate();
            }
        }

        private void OnOverlayMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragMode == DragMode.None)
            {
                UpdateCursor(e.Location);
                return;
            }

            int dx = e.X - _dragStart.X;
            int dy = e.Y - _dragStart.Y;
            var bounds = new Rectangle(0, 0, Width, Height);

            if (_dragMode == DragMode.NewSelection)
            {
                int x = Math.Min(_dragStart.X, e.X);
                int y = Math.Min(_dragStart.Y, e.Y);
                int w = Math.Abs(e.X - _dragStart.X);
                int h = Math.Abs(e.Y - _dragStart.Y);
                _selection = Rectangle.Intersect(new Rectangle(x, y, w, h), bounds);
                Invalidate();
            }
            else if (_dragMode == DragMode.MoveSelection)
            {
                int nx = Math.Max(0, Math.Min(Width - _selectionAtDragStart.Width, _selectionAtDragStart.X + dx));
                int ny = Math.Max(0, Math.Min(Height - _selectionAtDragStart.Height, _selectionAtDragStart.Y + dy));
                int shiftX = nx - _selection.X;
                int shiftY = ny - _selection.Y;
                _selection = new Rectangle(nx, ny, _selectionAtDragStart.Width, _selectionAtDragStart.Height);
                if (shiftX != 0 || shiftY != 0)
                {
                    ShiftAnnotations(shiftX, shiftY);
                }
                PositionToolbar();
                Invalidate();
            }
            else if (_dragMode == DragMode.DrawAnnotation && _activeAnnotation != null)
            {
                Point p = ClampToSelection(e.Location);
                if (_activeAnnotation is RectAnnotation ra) ra.End = p;
                else if (_activeAnnotation is ArrowAnnotation aa) aa.End = p;
                else if (_activeAnnotation is PenAnnotation pa) pa.Points.Add(p);
                Invalidate();
            }
            else
            {
                ResizeSelection(dx, dy);
                PositionToolbar();
                Invalidate();
            }
        }

        private void OnOverlayMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (_dragMode == DragMode.DrawAnnotation && _activeAnnotation != null)
            {
                _annotations.Add(_activeAnnotation);
                _activeAnnotation = null;
                UpdateToolButtonStyles();
            }
            else if (_dragMode == DragMode.NewSelection)
            {
                if (_selection.Width < 5 || _selection.Height < 5)
                {
                    _hasSelection = false;
                    _selection = Rectangle.Empty;
                    _toolbar.Visible = false;
                }
                else
                {
                    PositionToolbar();
                }
            }
            else if (_hasSelection && _selection.Width >= 5 && _selection.Height >= 5)
            {
                PositionToolbar();
            }

            _dragMode = DragMode.None;
            UpdateCursor(e.Location);
            Invalidate();
        }

        private void OnOverlayMouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left &&
                _activeTool == AnnotationTool.None &&
                _hasSelection &&
                _selection.Width >= 5 &&
                _selection.Height >= 5 &&
                _selection.Contains(e.Location))
            {
                CopyAndClose();
            }
        }

        private void OnOverlayKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CancelAndClose();
            }
            else if (e.KeyCode == Keys.Enter && _hasSelection && _selection.Width >= 5 && _selection.Height >= 5)
            {
                e.Handled = true;
                CopyAndClose();
            }
            else if (e.Control && e.KeyCode == Keys.Z)
            {
                e.Handled = true;
                UndoAnnotation();
            }
            else if (e.Control && e.KeyCode == Keys.S && _hasSelection && _selection.Width >= 5 && _selection.Height >= 5)
            {
                e.Handled = true;
                SaveAndClose();
            }
        }

        private void ResizeSelection(int dx, int dy)
        {
            int l = _selectionAtDragStart.Left;
            int t = _selectionAtDragStart.Top;
            int r = _selectionAtDragStart.Right;
            int b = _selectionAtDragStart.Bottom;

            switch (_dragMode)
            {
                case DragMode.ResizeNW: l += dx; t += dy; break;
                case DragMode.ResizeN:  t += dy; break;
                case DragMode.ResizeNE: r += dx; t += dy; break;
                case DragMode.ResizeE:  r += dx; break;
                case DragMode.ResizeSE: r += dx; b += dy; break;
                case DragMode.ResizeS:  b += dy; break;
                case DragMode.ResizeSW: l += dx; b += dy; break;
                case DragMode.ResizeW:  l += dx; break;
            }

            int x = Math.Max(0, Math.Min(l, r));
            int y = Math.Max(0, Math.Min(t, b));
            int right = Math.Min(Width, Math.Max(l, r));
            int bottom = Math.Min(Height, Math.Max(t, b));
            _selection = Rectangle.FromLTRB(x, y, Math.Max(x + 5, right), Math.Max(y + 5, bottom));
        }

        private void ShiftAnnotations(int dx, int dy)
        {
            foreach (var ann in _annotations)
            {
                if (ann is RectAnnotation ra)
                {
                    ra.Start = new Point(ra.Start.X + dx, ra.Start.Y + dy);
                    ra.End = new Point(ra.End.X + dx, ra.End.Y + dy);
                }
                else if (ann is ArrowAnnotation aa)
                {
                    aa.Start = new Point(aa.Start.X + dx, aa.Start.Y + dy);
                    aa.End = new Point(aa.End.X + dx, aa.End.Y + dy);
                }
                else if (ann is PenAnnotation pa)
                {
                    for (int i = 0; i < pa.Points.Count; i++)
                    {
                        pa.Points[i] = new Point(pa.Points[i].X + dx, pa.Points[i].Y + dy);
                    }
                }
            }
        }

        private Point ClampToSelection(Point pt)
        {
            int x = Math.Max(_selection.Left, Math.Min(_selection.Right - 1, pt.X));
            int y = Math.Max(_selection.Top, Math.Min(_selection.Bottom - 1, pt.Y));
            return new Point(x, y);
        }

        private Bitmap RenderFinalBitmap()
        {
            var rect = Rectangle.Intersect(_selection, new Rectangle(0, 0, _screenBitmap.Width, _screenBitmap.Height));
            var result = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(result))
            {
                g.DrawImage(_screenBitmap, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (var item in _annotations)
                {
                    item.Draw(g, -rect.X, -rect.Y);
                }
            }
            return result;
        }

        private void CopyAndClose()
        {
            if (!_hasSelection || _selection.Width < 5 || _selection.Height < 5) return;
            using (var bmp = RenderFinalBitmap())
            {
                Clipboard.SetDataObject(bmp, true, 5, 50);
                ResultMessage = $"已复制截图到剪贴板（{bmp.Width} × {bmp.Height}）";
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private void SaveAndClose()
        {
            if (!_hasSelection || _selection.Width < 5 || _selection.Height < 5) return;
            using (var bmp = RenderFinalBitmap())
            {
                bool prevTopMost = TopMost;
                TopMost = false;
                Hide();

                string initialDir = (!string.IsNullOrEmpty(_settings.LastSaveDirectory) && Directory.Exists(_settings.LastSaveDirectory))
                    ? _settings.LastSaveDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

                using (var dlg = new SaveFileDialog())
                {
                    dlg.Title = "保存截图";
                    dlg.Filter = "PNG 图片 (*.png)|*.png";
                    dlg.DefaultExt = "png";
                    dlg.InitialDirectory = initialDir;
                    dlg.FileName = $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png";

                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        bmp.Save(dlg.FileName, ImageFormat.Png);
                        _settings.LastSaveDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
                        _settings.Save();
                        ResultMessage = $"截图已保存：{Path.GetFileName(dlg.FileName)}（{bmp.Width} × {bmp.Height}）";
                        DialogResult = DialogResult.OK;
                        Close();
                        return;
                    }
                }

                // User canceled SaveFileDialog — restore overlay with existing annotations
                TopMost = prevTopMost;
                Show();
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
            }
        }

        private void CancelAndClose()
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }
}
