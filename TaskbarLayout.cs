using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using SizeD = System.Windows.Size;

namespace StatsOSD
{
    internal sealed class TaskbarLayout
    {
        public IntPtr Host { get; }
        public Rectangle Area { get; }
        public bool Vertical { get; }

        private TaskbarLayout(IntPtr host, Rectangle area, bool vertical)
        {
            Host = host;
            Area = area;
            Vertical = vertical;
        }

        public static IntPtr CurrentTaskbar() => FindWindow("Shell_TrayWnd", null);

        internal readonly record struct ShellBounds(IntPtr Host, Rectangle Bar, Rectangle Tray, uint Dpi)
        {
            internal bool Vertical => Bar.Width < Bar.Height;
        }

        internal static ShellBounds? ReadShellBounds()
        {
            IntPtr host = CurrentTaskbar();
            if (host == IntPtr.Zero || !GetWindowRect(host, out var bar)) return null;
            IntPtr tray = FindWindowEx(host, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray == IntPtr.Zero || !GetWindowRect(tray, out var notification)) return null;
            var bounds = bar.ToRectangle();
            var trayBounds = Rectangle.Intersect(bounds, notification.ToRectangle());
            uint dpi = GetDpiForWindow(host);
            if (trayBounds.Width <= 0 || trayBounds.Height <= 0 || dpi == 0) return null;
            return new ShellBounds(host, bounds, trayBounds, dpi);
        }

        private static readonly Condition VisibleControls = BuildControlFilter();

        private static Condition BuildControlFilter()
        {
            var types = new[] { ControlType.Button, ControlType.ListItem, ControlType.TabItem,
                ControlType.MenuItem, ControlType.CheckBox, ControlType.RadioButton, ControlType.Edit,
                ControlType.SplitButton, ControlType.Hyperlink, ControlType.ComboBox };
            var conditions = Array.ConvertAll(types, t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t));
            return new AndCondition(new PropertyCondition(AutomationElement.IsOffscreenProperty, false), new OrCondition(conditions));
        }

        internal readonly record struct CardSizes(SizeD Horizontal, SizeD Vertical, double ReadingFontSize);

        public static TaskbarLayout Locate(double fontScale, CardSizes? cards = null)
        {
            if (ReadShellBounds() is not ShellBounds shell) return null;
            var (host, barBounds, trayBounds, dpi) = shell;
            bool vertical = shell.Vertical;

            var occupied = new List<Rectangle> { trayBounds };
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.BoundingRectangleProperty);
            bool foundButtons = false;
            var root = AutomationElement.FromHandle(host);
            using (cache.Activate())
            {
                foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, VisibleControls))
                {
                    var r = item.Cached.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 1 || r.Height < 1) continue;
                    var bounds = Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top),
                        (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
                    bounds.Intersect(barBounds);
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                    occupied.Add(bounds);
                    if (!trayBounds.Contains(bounds)) foundButtons = true;
                }
            }
            if (!foundButtons) return null;
            double dpiScale = dpi / 96.0;
            Rectangle area = cards.HasValue
                ? FindDetailedSpace(barBounds, occupied, vertical, dpiScale, cards.Value)
                : FindSpace(barBounds, occupied, vertical, dpiScale, fontScale);
            return FromPhysicalSlot(host, area, vertical, barBounds.Location);
        }

        private static TaskbarLayout FromPhysicalSlot(IntPtr host, Rectangle area, bool vertical, Point origin)
        {
            if (area.IsEmpty) return null;
            var screen = new NativeRect { Left = origin.X + area.Left, Top = origin.Y + area.Top,
                Right = origin.X + area.Right, Bottom = origin.Y + area.Bottom };
            return new TaskbarLayout(host, ToClientBounds(host, screen), vertical);
        }

        // Win32 positions child windows in client coordinates, which can be mirrored in RTL shells.
        private static Rectangle ToClientBounds(IntPtr host, NativeRect screen)
        {
            MapWindowPoints(IntPtr.Zero, host, ref screen, 2);
            return screen.ToRectangle();
        }

        // Return physical pixels relative to the taskbar. Prefer the last free interval before the tray.
        internal static Rectangle FindSpace(Rectangle bar, List<Rectangle> occupied, bool vertical, double scale, double fontScale)
        {
            double length = Math.Ceiling((vertical ? 102 : 135) * scale * fontScale);
            double thickness = Math.Min(vertical ? bar.Width : bar.Height, Math.Ceiling((vertical ? 48 : 34) * scale * fontScale));
            return FitInTaskbar(bar, occupied, vertical, scale, length, thickness, 1);
        }

        internal static Rectangle FindDetailedSpace(Rectangle bar, List<Rectangle> occupied, bool vertical, double scale, CardSizes cards)
        {
            SizeD size = vertical ? cards.Vertical : cards.Horizontal;
            double length = (vertical ? size.Height : size.Width) * scale;
            double thickness = (vertical ? size.Width : size.Height) * scale;
            // Larger configured text can shrink farther in a shallow taskbar and still be legible.
            // Keep the effective reading font size at or above 8 DIPs whenever downscaling.
            double minimumScale = Math.Min(1, 8 / cards.ReadingFontSize);
            return FitInTaskbar(bar, occupied, vertical, scale, length, thickness, minimumScale);
        }

        private static Rectangle FitInTaskbar(Rectangle bar, List<Rectangle> occupied, bool vertical, double dpiScale,
            double desiredLength, double desiredThickness, double minimumScale)
        {
            if (!(desiredLength > 0 && desiredThickness > 0)) return Rectangle.Empty;
            int origin = vertical ? bar.Top : bar.Left;
            int end = vertical ? bar.Bottom : bar.Right;
            int cross = vertical ? bar.Width : bar.Height;
            int padding = (int)Math.Ceiling(4 * dpiScale);
            double crossFit = Math.Min(1, cross / desiredThickness);
            double bestFit = minimumScale;
            Rectangle best = Rectangle.Empty;
            int cursor = origin;
            void ConsiderGap(int gapEnd)
            {
                int usable = gapEnd - cursor - 2 * padding;
                double fit = Math.Min(crossFit, usable / desiredLength);
                if (fit < bestFit) return;
                bestFit = fit;
                int length = (int)Math.Min(usable, Math.Ceiling(desiredLength * fit));
                int thickness = (int)Math.Min(cross, Math.Ceiling(desiredThickness * fit));
                int position = gapEnd - padding - length - origin;
                best = vertical ? new Rectangle((cross - thickness) / 2, position, thickness, length)
                                : new Rectangle(position, (cross - thickness) / 2, length, thickness);
            }
            occupied.Sort((a, b) => vertical ? a.Top.CompareTo(b.Top) : a.Left.CompareTo(b.Left));
            foreach (var item in occupied)
            {
                var rect = Rectangle.Intersect(bar, item);
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                int start = vertical ? rect.Top : rect.Left;
                ConsiderGap(start);
                cursor = Math.Max(cursor, vertical ? rect.Bottom : rect.Right);
            }
            ConsiderGap(end);
            return best;
        }

        public void ShowAt(IntPtr handle)
        {
            // Explorer may move, hide or cover the child even if the calculated slot is unchanged.
            const uint PreviousSibling = 3; // GW_HWNDPREV
            if (GetWindowRect(handle, out var actual) && IsWindowVisible(handle) &&
                GetWindow(handle, PreviousSibling) == IntPtr.Zero && ToClientBounds(Host, actual) == Area) return;
            const uint NoActivate = 0x0010, ShowWindow = 0x0040;
            if (!SetWindowPos(handle, IntPtr.Zero, Area.X, Area.Y, Area.Width, Area.Height, NoActivate | ShowWindow))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr handle);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr handle, uint command);
        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref NativeRect rect, uint points);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int w, int h, uint flags);
    }
}
