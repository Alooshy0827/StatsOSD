using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WF = System.Windows.Forms;

namespace StatsOSD
{
    internal sealed class TaskbarDisplays
    {
        internal sealed record Display(string Id, string DeviceName, string Label, bool IsPrimary, bool HasTaskbar)
        {
            internal bool Matches(string id) => string.Equals(id, Id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, DeviceName, StringComparison.OrdinalIgnoreCase);
        }

        private string _selectedId;
        private Display _selectedDisplay;
        private IntPtr _secondary;
        private long _nextDisplayCheck, _nextHostCheck;

        public static IReadOnlyList<Display> List()
        {
            var displays = new List<Display>();
            foreach (var screen in WF.Screen.AllScreens)
            {
                string device = screen.DeviceName;
                string number = device.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
                    ? device.Substring(@"\\.\DISPLAY".Length) : device;
                string label = $"显示器 {number}（{screen.Bounds.Width} × {screen.Bounds.Height}）";
                bool hasTaskbar = screen.Primary ? TaskbarLayout.CurrentTaskbar() != IntPtr.Zero : SecondaryTaskbar(device) != IntPtr.Zero;
                displays.Add(new Display(MonitorId(device), device, label, screen.Primary, hasTaskbar));
            }
            return displays;
        }

        // A device-interface lookup is only needed after topology changes or a periodic identity
        // check. Secondary taskbar creation/destruction can also happen independently in Explorer.
        internal IntPtr Resolve(string id)
        {
            IntPtr primary = TaskbarLayout.CurrentTaskbar();
            if (string.IsNullOrEmpty(id)) return primary;
            long now = Environment.TickCount64;
            if (_nextDisplayCheck == 0 || now >= _nextDisplayCheck ||
                !string.Equals(id, _selectedId, StringComparison.OrdinalIgnoreCase))
            {
                _selectedId = id;
                _selectedDisplay = null;
                foreach (var display in List())
                    if (display.Matches(id))
                    {
                        _selectedDisplay = display;
                        break;
                    }
                _nextDisplayCheck = now + (_selectedDisplay == null ? 15000 : 60000);
                _nextHostCheck = 0;
            }
            if (_selectedDisplay == null || _selectedDisplay.IsPrimary) return primary;
            if (now >= _nextHostCheck || (_secondary != IntPtr.Zero && !IsWindowVisible(_secondary)))
            {
                _secondary = SecondaryTaskbar(_selectedDisplay.DeviceName);
                _nextHostCheck = now + 3000;
            }
            return _secondary != IntPtr.Zero ? _secondary : primary;
        }

        internal void Invalidate() => _nextDisplayCheck = 0;

        private static IntPtr SecondaryTaskbar(string device)
        {
            IntPtr host = IntPtr.Zero;
            while ((host = FindWindowEx(IntPtr.Zero, host, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                if (!IsWindowVisible(host)) continue;
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(MonitorFromWindow(host, 0), ref info) &&
                    string.Equals(info.Device, device, StringComparison.OrdinalIgnoreCase)) return host;
            }
            return IntPtr.Zero;
        }

        private static string MonitorId(string device)
        {
            // The interface path identifies the monitor when Windows renumbers DISPLAY1/DISPLAY2.
            const uint GetDeviceInterfaceName = 1, Active = 1;
            var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevices(device, i, ref monitor, GetDeviceInterfaceName); i++)
                if ((monitor.State & Active) != 0 && !string.IsNullOrEmpty(monitor.Id)) return monitor.Id;
            return device; // Some virtual/remote monitors have no device interface path.
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfo
        {
            public int Size;
            public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint State;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    }
}
