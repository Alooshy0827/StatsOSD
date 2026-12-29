using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace StatsOSD
{
    internal sealed record GpuDevice(string Id, string Name, string Vendor);

    // Publish device identity alongside its readings. UI code never reads a driver object.
    internal sealed record SensorDevices(string CpuName, string CpuVendor, string Memory,
        GpuDevice[] Gpus, GpuDevice Gpu)
    {
        internal static int SelectGpu(GpuDevice[] choices, string preferred)
        {
            if (choices.Length == 0) return -1;
            for (int i = 0; i < choices.Length; i++)
                if (string.Equals(choices[i].Id, preferred, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }
    }

    public sealed class Sample
    {
        internal long CollectedAt;
        internal int IntervalMs = 1000;
        internal SensorDevices Devices;
        public double? CpuTemp;
        public double? CpuLoad;
        public double? CpuPower;
        public double? CpuClock;
        public double? GpuTemp;
        public double? GpuLoad;
        public double? GpuPower;
        public double? GpuHotspot;
        public double? GpuClock;
        public double? GpuVram;
        public double? GpuFan;
        public double? MemPercent;
        public double? MemUsedGb;
        public double? MemTotalGb;
        public string Warn;

        public bool HasAny
        {
            get
            {
                return CpuTemp.HasValue || GpuTemp.HasValue || CpuLoad.HasValue || GpuLoad.HasValue
                    || CpuPower.HasValue || GpuPower.HasValue || CpuClock.HasValue || GpuHotspot.HasValue
                    || GpuClock.HasValue || GpuVram.HasValue || GpuFan.HasValue || MemPercent.HasValue || MemUsedGb.HasValue;
            }
        }

        /// <summary>浅拷贝（UI 侧要在不改动采样缓存的前提下附加提示文字）</summary>
        public Sample Clone()
        {
            return (Sample)MemberwiseClone();
        }
    }

    public sealed class Sensors
    {
        private Computer _computer;
        private IHardware _cpu;
        private IHardware _gpu;
        private IHardware[] _gpus = Array.Empty<IHardware>();
        private SensorDevices _devices;
        private string _requestedGpu;
        private volatile bool _hardwareChanged;
        private volatile bool _opened;
        public bool IsOpen => _opened;

        /// <summary>硬件厂商（用于分组配色）：Intel / AMD / NVIDIA / 空</summary>
        public string CpuVendor { get; private set; } = "";
        public string GpuVendor { get; private set; } = "";

        /// <summary>硬件型号（显示在色块内）</summary>
        public string CpuName { get; private set; } = "";
        public string GpuName { get; private set; } = "";
        public string MemType { get; private set; } = "";

        /// <summary>型号精简：去品牌前缀（Intel/AMD/NVIDIA）、Intel 的 "Core"、显卡结尾的 "GPU"；笔记本显卡保留 Laptop</summary>
        public static string ShortModel(string name, bool isGpu)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string s = name.Replace("(R)", "").Replace("(r)", "").Replace("(TM)", "").Replace("(tm)", "").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");

            string[] prefixes = { "Intel Core ", "Intel ", "AMD ", "NVIDIA " };
            foreach (string p in prefixes)
            {
                if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { s = s.Substring(p.Length).Trim(); break; }
            }

            if (isGpu)
            {
                if (s.StartsWith("GeForce ", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8).Trim();
                if (s.EndsWith(" GPU", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4).Trim();
            }

            return s;
        }

        // ---------- SMBIOS：内存代数与频率（如 "DDR5 5600"） ----------

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[] buffer, uint size);

        /// <summary>内存型号文本："DDR5 5600"（读 SMBIOS Type 17，无需管理员权限）</summary>
        public static string ReadMemoryType()
        {
            try
            {
                const uint RSMB = 0x52534D42;   // 'RSMB' 原始 SMBIOS 表
                uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
                if (size < 16) return "";
                var buf = new byte[size];
                uint got = GetSystemFirmwareTable(RSMB, 0, buf, size);
                if (got < 16) return "";

                int end = (int)got;
                int pos = 8;   // 前 8 字节：签名 + 表长度
                while (pos + 4 <= end)
                {
                    byte type = buf[pos];
                    byte len = buf[pos + 1];
                    if (type == 127 || len < 4) break;

                    if (type == 17 && len > 0x16 && pos + len <= end)
                    {
                        int sizeKb = buf[pos + 0x0C] | (buf[pos + 0x0D] << 8);
                        if (sizeKb != 0)   // 该插槽已安装内存
                        {
                            byte memType = buf[pos + 0x12];
                            int speed = 0;
                            if (len > 0x21) speed = buf[pos + 0x20] | (buf[pos + 0x21] << 8);   // ConfiguredMemorySpeed
                            if (speed == 0) speed = buf[pos + 0x15] | (buf[pos + 0x16] << 8);   // Speed
                            string name = MemTypeName(memType);
                            string txt = (name + " " + (speed > 0 ? speed.ToString() : "")).Trim();
                            if (txt != "") return txt;
                        }
                    }

                    // 跳过格式化区 + 字符串区（以双 0 结束）
                    int next = pos + len;
                    while (next + 1 < end && !(buf[next] == 0 && buf[next + 1] == 0)) next++;
                    pos = next + 2;
                }
            }
            catch { }
            return "";
        }

        /// <summary>SMBIOS 7.18.2 Memory Device Type（与 dmidecode 一致；0x15-0x17 为 Reserved）</summary>
        private static string MemTypeName(byte t)
        {
            switch (t)
            {
                case 0x12: return "DDR";
                case 0x13: return "DDR2";
                case 0x14: return "DDR2 FB-DIMM";
                case 0x18: return "DDR3";
                case 0x19: return "FBD2";
                case 0x1A: return "DDR4";
                case 0x1B: return "LPDDR";
                case 0x1C: return "LPDDR2";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4";
                case 0x1F: return "NVDIMM";
                case 0x20: return "HBM";
                case 0x21: return "HBM2";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5";
                case 0x24: return "HBM3";
                default: return "";
            }
        }

        private static string DetectCpuVendor(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0) return "Intel";
            if (name.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD";
            return "";
        }

        public void Open()
        {
            if (_opened) return;
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = false,
                    IsMotherboardEnabled = false,
                    IsControllerEnabled = false,
                    IsNetworkEnabled = false,
                    IsStorageEnabled = false
                };
                _computer.Open();
                _computer.HardwareAdded += OnHardwareChanged;
                _computer.HardwareRemoved += OnHardwareChanged;
                MemType = ReadMemoryType();
                RefreshDevices("");
                _opened = true;
                App.Log("sensors open ok: cpuVendor=" + (CpuVendor == "" ? "?" : CpuVendor)
                        + ", gpuVendor=" + (GpuVendor == "" ? "?" : GpuVendor)
                        + ", mem=" + (MemType == "" ? "?" : MemType));
            }
            catch (Exception ex)
            {
                Close();
                App.Log("sensors open error: " + ex.Message);
            }
        }

        private void OnHardwareChanged(IHardware hardware) => _hardwareChanged = true;

        private void RefreshDevices(string preferred)
        {
            _hardwareChanged = false;
            IHardware cpu = null;
            var gpus = new List<IHardware>();
            var choices = new List<GpuDevice>();
            // Build the hardware and descriptor lists together. A removal during enumeration
            // must not leave a partial list paired with the previous sensor snapshot.
            try
            {
                foreach (IHardware hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType == HardwareType.Cpu) cpu ??= hardware;
                    string vendor = hardware.HardwareType switch
                    {
                        HardwareType.GpuNvidia => "NVIDIA",
                        HardwareType.GpuAmd => "AMD",
                        HardwareType.GpuIntel => "Intel",
                        _ => null
                    };
                    if (vendor == null) continue;
                    gpus.Add(hardware);
                    choices.Add(new GpuDevice(hardware.Identifier.ToString(), hardware.Name, vendor));
                }
                CpuName = cpu?.Name ?? "";
            }
            catch
            {
                _hardwareChanged = true;
                throw;
            }
            _cpu = cpu;
            _gpus = gpus.ToArray();
            CpuVendor = DetectCpuVendor(CpuName);
            SelectGpu(choices.ToArray(), preferred);
        }

        private void SelectGpu(GpuDevice[] choices, string preferred)
        {
            int index = SensorDevices.SelectGpu(choices, preferred);
            _gpu = index < 0 ? null : _gpus[index];
            var selected = index < 0 ? null : choices[index];
            GpuName = selected?.Name ?? "";
            GpuVendor = selected?.Vendor ?? "";
            _devices = new SensorDevices(CpuName, CpuVendor, MemType, choices, selected);
            _requestedGpu = preferred;
        }

        public Sample Sample() => Sample("");

        internal Sample Sample(string preferredGpu)
        {
            var r = new Sample();
            ReadMemory(r);
            if (!_opened || _computer == null)
            {
                r.Warn = "传感器初始化中…";
                return r;
            }

            if (_hardwareChanged) RefreshDevices(preferredGpu);
            else if (preferredGpu != _requestedGpu) SelectGpu(_devices.Gpus, preferredGpu);
            r.Devices = _devices;
            ISensor[] cpu = ReadDevice(_cpu, r);
            r.CpuTemp = Pick(cpu, SensorType.Temperature, CpuTemps) ?? HottestCpuTemperature(cpu);
            r.CpuLoad = Pick(cpu, SensorType.Load, CpuLoads, maximumFallback: true);
            r.CpuPower = Pick(cpu, SensorType.Power, CpuPowers, maximumFallback: true);
            r.CpuClock = Pick(cpu, SensorType.Clock, CpuClocks, maximumFallback: true);

            ISensor[] gpu = ReadDevice(_gpu, r);
            r.GpuTemp = Pick(gpu, SensorType.Temperature, GpuTemps, exact: true);
            r.GpuLoad = Pick(gpu, SensorType.Load, GpuLoads, exact: true);
            r.GpuPower = Pick(gpu, SensorType.Power, GpuPowers, exact: true);
            r.GpuClock = Pick(gpu, SensorType.Clock, GpuClocks, exact: true);
            r.GpuHotspot = Pick(gpu, SensorType.Temperature, GpuHotspots);
            r.GpuVram = Pick(gpu, SensorType.SmallData, GpuMemory);
            r.GpuFan = Pick(gpu, SensorType.Control, GpuFans) ?? Pick(gpu, SensorType.Load, GpuFans);

            if (r.Warn != null) return r;
            if (!r.HasAny)
            {
                r.Warn = App.IsAdmin()
                    ? "等待传感器数据…"
                    : "未读到传感器：请以管理员身份重启";
            }
            else if (!r.CpuTemp.HasValue && !App.IsAdmin())
            {
                r.Warn = "CPU 温度需管理员权限（托盘重启）";
            }

            return r;
        }

        // ---------- 刷新 ----------

        private void RefreshAll()
        {
            foreach (IHardware hw in _computer.Hardware)
                RefreshHardware(hw);
        }

        private static void RefreshHardware(IHardware hw)
        {
            hw.Update();
            foreach (IHardware sub in hw.SubHardware)
                RefreshHardware(sub);
        }

        // ---------- 选择逻辑 ----------

        private static readonly string[] CpuTemps = { "Package", "Tctl", "Average", "Core Max" };
        private static readonly string[] CpuPowers = { "Package", "Total", "Cores" };
        private static readonly string[] CpuClocks = { "CPU Core", "Cores", "Core #", "Core" };
        private static readonly string[] CpuLoads = { "Total", "Max", "Core" };
        private static readonly string[] GpuTemps = { "GPU Core", "GPU", "GPU Temperature" };
        private static readonly string[] GpuLoads = { "GPU Core", "GPU", "D3D 3D", "Core" };
        private static readonly string[] GpuPowers = { "GPU Board Power", "GPU Power", "GPU Package", "GPU PPT", "GPU", "Total", "GPU Core" };
        private static readonly string[] GpuClocks = { "GPU Core", "GPU", "Core" };
        private static readonly string[] GpuHotspots = { "Hot Spot", "Hotspot" };
        private static readonly string[] GpuMemory = { "GPU Memory Used", "D3D Dedicated Memory Used" };
        private static readonly string[] GpuFans = { "GPU Fan", "Fan" };

        private static double? HottestCpuTemperature(ISensor[] sensors)
        {
            double? core = null, any = null;
            foreach (ISensor sensor in sensors)
            {
                if (sensor.SensorType != SensorType.Temperature || sensor.Value is not float value || !float.IsFinite(value))
                    continue;
                any = Math.Max(any ?? value, value);
                if (sensor.Name.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
                    core = Math.Max(core ?? value, value);
            }
            return core ?? any;
        }

        private static ISensor[] ReadDevice(IHardware device, Sample sample)
        {
            if (device == null) return Array.Empty<ISensor>();
            try
            {
                RefreshHardware(device);
                return device.Sensors;
            }
            catch (Exception ex)
            {
                sample.Warn ??= device.Name + " 读取失败：" + ex.Message;
                return Array.Empty<ISensor>();
            }
        }

        // Read the device's current sensor snapshot once per tick. Sensors may appear after startup.
        private static double? Pick(ISensor[] sensors, SensorType type, string[] priorities,
                                    bool exact = false, bool maximumFallback = false)
        {
            double? best = null, maximum = null;
            int rank = priorities.Length;
            foreach (ISensor sensor in sensors)
            {
                if (sensor.SensorType != type || sensor.Value is not float value || !float.IsFinite(value)) continue;
                if (maximumFallback && (!maximum.HasValue || value > maximum.Value)) maximum = value;
                for (int i = 0; i < rank; i++)
                {
                    bool matches = exact ? sensor.Name.Equals(priorities[i], StringComparison.OrdinalIgnoreCase)
                                         : sensor.Name.Contains(priorities[i], StringComparison.OrdinalIgnoreCase);
                    if (!matches) continue;
                    if (i == 0) return value;
                    rank = i;
                    best = value;
                    break;
                }
            }
            return best ?? maximum;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile;
            public ulong ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

        private static void ReadMemory(Sample sample)
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref status)) return;
            const double bytesPerGiB = 1024.0 * 1024 * 1024;
            sample.MemPercent = status.dwMemoryLoad;
            sample.MemUsedGb = Math.Round((status.ullTotalPhys - status.ullAvailPhys) / bytesPerGiB, 1);
            sample.MemTotalGb = Math.Round(status.ullTotalPhys / bytesPerGiB, 1);
        }

        /// <summary>导出全部硬件与传感器（排查"有没有功耗/每核心数据"用）</summary>
        public string DumpAll()
        {
            var sb = new System.Text.StringBuilder();
            if (_computer == null) return "(未初始化)";
            try { RefreshAll(); } catch { }
            sb.AppendLine("admin=" + App.IsAdmin());
            foreach (IHardware hw in _computer.Hardware) DumpHardware(hw, 0, sb);
            return sb.ToString();
        }

        private static void DumpHardware(IHardware hw, int depth, System.Text.StringBuilder sb)
        {
            string pad = new string(' ', depth * 2);
            sb.AppendLine(pad + "[" + hw.HardwareType + "] " + hw.Name);
            foreach (ISensor s in hw.Sensors)
            {
                string val = s.Value.HasValue ? s.Value.Value.ToString("0.##") : "n/a";
                sb.AppendLine(pad + "   " + s.SensorType + " / " + s.Name + " = " + val);
            }
            foreach (IHardware sub in hw.SubHardware) DumpHardware(sub, depth + 1, sb);
        }

        public void Close()
        {
            _opened = false;
            if (_computer != null)
            {
                _computer.HardwareAdded -= OnHardwareChanged;
                _computer.HardwareRemoved -= OnHardwareChanged;
            }
            try { _computer?.Close(); } catch (Exception ex) { App.Log("close error: " + ex.Message); }
            _computer = null;
            _cpu = _gpu = null;
            _gpus = Array.Empty<IHardware>();
            _devices = null;
            _requestedGpu = null;
            CpuVendor = GpuVendor = CpuName = GpuName = MemType = "";
        }
    }
}
