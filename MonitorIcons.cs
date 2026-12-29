using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace StatsOSD
{
    // Small vector symbols rasterized only when the window moves to a different DPI.
    internal static class MonitorIcons
    {
        internal static ImageList Navigation(int size) => Images(size, size, 4, DrawNavigation);
        internal static ImageList Devices(int size, int height) => Images(size, height, 3, DrawDevice);

        internal static GraphicsPath RoundedRect(Rectangle rect, int diameter)
        {
            int d = Math.Min(diameter, Math.Min(rect.Width, rect.Height));
            var path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static ImageList Images(int width, int height, int count, Action<Graphics, int> draw)
        {
            var list = new ImageList { ImageSize = new Size(width, height), ColorDepth = ColorDepth.Depth32Bit };
            // Create the native image list before releasing the temporary bitmaps.
            _ = list.Handle;
            for (int i = 0; i < count; i++)
            {
                using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using var graphics = Graphics.FromImage(bitmap);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TranslateTransform(0, (height - width) / 2f);
                graphics.ScaleTransform(width / 24f, width / 24f);
                draw(graphics, i);
                list.Images.Add(bitmap);
            }
            return list;
        }

        private static void DrawNavigation(Graphics g, int index)
        {
            var bg = index switch
            {
                0 => Color.FromArgb(22, 160, 108),
                1 => Color.FromArgb(25, 128, 241),
                2 => Color.FromArgb(147, 92, 217),
                _ => Color.FromArgb(113, 124, 143)
            };
            using var brush = new SolidBrush(bg);
            using var tile = RoundedRect(new Rectangle(1, 1, 22, 22), 11);
            g.FillPath(brush, tile);
            using var pen = new Pen(Color.White, 1.6f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            switch (index)
            {
                case 0:
                    g.DrawLines(pen, new Point[] { new(4,13), new(7,13), new(10,6), new(13,18), new(16,11), new(19,11) });
                    break;
                case 1:
                    g.DrawRectangle(pen, 5, 6, 14, 11);
                    g.DrawLine(pen, 5, 14, 19, 14);
                    break;
                case 2:
                    g.DrawLines(pen, new Point[] { new(9,8), new(5,8), new(5,18), new(15,18), new(15,15) });
                    g.DrawRectangle(pen, 9, 5, 10, 8);
                    break;
                default:
                    for (int row = 0; row < 3; row++)
                    {
                        int x = row == 1 ? 15 : 9, y = 7 + 5 * row;
                        g.DrawLine(pen, 6, y, 18, y);
                        g.FillEllipse(brush, x - 2, y - 2, 4, 4);
                        g.DrawEllipse(pen, x - 1.5f, y - 1.5f, 3, 3);
                    }
                    break;
            }
        }

        private static void DrawDevice(Graphics g, int index)
        {
            using var pen = new Pen(MonitorWindow.Accent(index), 1.9f) { LineJoin = LineJoin.Round };
            if (index == 0)
            {
                g.DrawRectangle(pen, 5, 5, 14, 14);
                g.DrawRectangle(pen, 9, 9, 6, 6);
                for (int i = 8; i <= 16; i += 4)
                {
                    g.DrawLine(pen, i, 2, i, 5); g.DrawLine(pen, i, 19, i, 22);
                    g.DrawLine(pen, 2, i, 5, i); g.DrawLine(pen, 19, i, 22, i);
                }
            }
            else if (index == 1)
            {
                g.DrawRectangle(pen, 3, 6, 18, 11);
                g.DrawEllipse(pen, 6, 9, 5, 5);
                g.DrawEllipse(pen, 14, 9, 5, 5);
                g.DrawLine(pen, 3, 3, 3, 20);
                g.DrawLine(pen, 8, 20, 16, 20);
            }
            else
            {
                g.DrawRectangle(pen, 2, 6, 20, 11);
                for (int i = 6; i <= 18; i += 4)
                {
                    g.DrawLine(pen, i, 9, i, 14);
                    g.DrawLine(pen, i, 17, i, 20);
                }
            }
        }
    }
}
