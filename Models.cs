using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text.Json;

namespace RightClickSnip
{
    internal enum SnipCommand
    {
        Region,
        ActiveWindow,
        FullscreenCopy,
        FullscreenSave
    }

    internal enum AnnotationTool
    {
        None,
        Rectangle,
        Arrow,
        Pen
    }

    internal sealed class AppSettings
    {
        public int HoldDurationMs { get; set; } = 400;
        public string LastSaveDirectory { get; set; } = "";

        private static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "RightClickSnip");
                return Path.Combine(dir, "settings.json");
            }
        }

        public static AppSettings Load()
        {
            try
            {
                string path = SettingsPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var cfg = JsonSerializer.Deserialize<AppSettings>(json);
                    if (cfg != null)
                    {
                        if (cfg.HoldDurationMs < 200 || cfg.HoldDurationMs > 1500)
                            cfg.HoldDurationMs = 400;
                        return cfg;
                    }
                }
            }
            catch
            {
                // Return defaults on read failure
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                string path = SettingsPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                var opts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(path, JsonSerializer.Serialize(this, opts));
            }
            catch
            {
                // Ignore save error
            }
        }
    }

    internal abstract class AnnotationItem
    {
        public Color Color { get; set; } = Color.FromArgb(239, 68, 68);
        public float StrokeWidth { get; set; } = 3f;

        public abstract void Draw(Graphics g, int offsetX, int offsetY);
    }

    internal sealed class RectAnnotation : AnnotationItem
    {
        public Point Start { get; set; }
        public Point End { get; set; }

        public override void Draw(Graphics g, int offsetX, int offsetY)
        {
            int x1 = Math.Min(Start.X, End.X) + offsetX;
            int y1 = Math.Min(Start.Y, End.Y) + offsetY;
            int w = Math.Abs(End.X - Start.X);
            int h = Math.Abs(End.Y - Start.Y);
            if (w < 1 && h < 1) return;

            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color, StrokeWidth))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawRectangle(pen, x1, y1, w, h);
            }
            g.SmoothingMode = oldMode;
        }
    }

    internal sealed class ArrowAnnotation : AnnotationItem
    {
        public Point Start { get; set; }
        public Point End { get; set; }

        public override void Draw(Graphics g, int offsetX, int offsetY)
        {
            var p1 = new Point(Start.X + offsetX, Start.Y + offsetY);
            var p2 = new Point(End.X + offsetX, End.Y + offsetY);
            if (p1 == p2) return;

            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color, StrokeWidth))
            using (var cap = new AdjustableArrowCap(5f, 6f, true))
            {
                pen.StartCap = LineCap.Round;
                pen.CustomEndCap = cap;
                g.DrawLine(pen, p1, p2);
            }
            g.SmoothingMode = oldMode;
        }
    }

    internal sealed class PenAnnotation : AnnotationItem
    {
        public List<Point> Points { get; } = new List<Point>();

        public override void Draw(Graphics g, int offsetX, int offsetY)
        {
            if (Points.Count == 0) return;

            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Points.Count == 1)
            {
                using (var brush = new SolidBrush(Color))
                {
                    float r = StrokeWidth / 2f;
                    g.FillEllipse(brush, Points[0].X + offsetX - r, Points[0].Y + offsetY - r, StrokeWidth, StrokeWidth);
                }
            }
            else
            {
                var pts = new Point[Points.Count];
                for (int i = 0; i < Points.Count; i++)
                {
                    pts[i] = new Point(Points[i].X + offsetX, Points[i].Y + offsetY);
                }
                using (var pen = new Pen(Color, StrokeWidth))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, pts);
                }
            }
            g.SmoothingMode = oldMode;
        }
    }
}
