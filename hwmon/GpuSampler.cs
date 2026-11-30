// X99 控制台 · 显卡采集（GpuSampler）
//
// 为什么单独一份：
//   以前显卡数据只认 nvidia-smi，换 A 卡 / Intel 卡就全空。这里补三条通用通道：
//   1) Intel IGCL（ControlLib.dll）—— Intel 独显 / 核显的温度、风扇转速、核心频率、功耗
//   2) DXGI —— 任何品牌的显存总量 / 使用量、适配器名称（含 NVIDIA / AMD）
//   3) PDH（英文计数器 \GPU Engine(*)\Utilization Percentage）—— 任何品牌的 3D 占用率
//   NVIDIA 的功耗 / 风扇百分比仍由主程序侧的 nvidia-smi 提供，这里不重复。
//
// 输出：GpuSampler.Json() 返回 "gpu":{...},"gpus":[...] 两段，直接拼进 hwmon.json。
// 全部失败时返回 "gpu":null,"gpus":[]，主界面按“不可用”降级，不会崩。

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class GpuSampler
{
    // ================================================================ 数据模型
    public class GpuInfo
    {
        public string Name = "";
        public string Vendor = "";
        public string Luid = "";
        public int PciVendor;
        public float? Temp, Fan, FanPct, Clock, MemClock, Power, Util, VramUsed, VramTotal;
        public string FanUnit = "";
        public bool IgclOk;
    }

    // ================================================================ IGCL 定义
    const string IGCL_DLL = "ControlLib.dll";
    const int CTL_MAX_DEVICE_NAME_LEN = 100;
    const int CTL_MAX_RESERVED_SIZE = 112;
    const int CTL_PSU_COUNT = 5, CTL_FAN_COUNT = 5;

    [StructLayout(LayoutKind.Sequential)] struct ApiHandle { public IntPtr pNext; }
    [StructLayout(LayoutKind.Sequential)] struct DevHandle { public IntPtr pNext; }
    [StructLayout(LayoutKind.Sequential)] struct FanHandle { public IntPtr pNext; }
    [StructLayout(LayoutKind.Sequential)] struct FreqHandle { public IntPtr pNext; }

    [StructLayout(LayoutKind.Sequential)]
    struct AppId { public uint Data1; public ushort Data2; public ushort Data3;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] Data4; }

    [StructLayout(LayoutKind.Sequential)]
    struct InitArgs { public uint Size; public byte Version; public uint AppVersion;
        public uint flags; public uint SupportedVersion; public AppId ApplicationUID; }

    [StructLayout(LayoutKind.Sequential)]
    struct DevProps
    {
        public uint Size; public byte Version; public IntPtr pDeviceID; public uint device_id_size;
        public int device_type; public uint supported_subfunction_flags; public ulong driver_version;
        public ulong fwMajor, fwMinor, fwBuild;
        public uint pci_vendor_id; public uint pci_device_id; public uint rev_id;
        public uint num_eus_per_sub_slice; public uint num_sub_slices_per_slice; public uint num_slices;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CTL_MAX_DEVICE_NAME_LEN)] public string name;
        public uint graphics_adapter_properties; public uint Frequency;
        public ushort pci_subsys_id; public ushort pci_subsys_vendor_id;
        public byte bdf_bus, bdf_device, bdf_function;
        public uint num_xe_cores;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = CTL_MAX_RESERVED_SIZE)] public byte[] reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FreqProps { public uint Size; public byte Version; public int type;
        [MarshalAs(UnmanagedType.U1)] public bool canControl; public double min, max; }

    [StructLayout(LayoutKind.Sequential)]
    struct FreqState { public uint Size; public byte Version; public double currentVoltage, request,
        tdp, efficient, actual; public uint throttleReasons; }

    [StructLayout(LayoutKind.Explicit)]
    struct DataValue
    {
        [FieldOffset(0)] public sbyte data8;
        [FieldOffset(0)] public byte datau8;
        [FieldOffset(0)] public short data16;
        [FieldOffset(0)] public ushort datau16;
        [FieldOffset(0)] public int data32;
        [FieldOffset(0)] public uint datau32;
        [FieldOffset(0)] public long data64;
        [FieldOffset(0)] public ulong datau64;
        [FieldOffset(0)] public float datafloat;
        [FieldOffset(0)] public double datadouble;
        public double AsDouble(int t)
        {
            switch (t)
            {
                case 8: return datafloat;
                case 9: return datadouble;
                case 4: return data32;
                case 5: return datau32;
                case 6: return data64;
                case 7: return datau64;
                case 2: return data16;
                case 3: return datau16;
                case 0: return data8;
                case 1: return datau8;
                default: return double.NaN;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TeleItem { [MarshalAs(UnmanagedType.U1)] public bool bSupported; public int units;
        public int type; public DataValue value; }

    [StructLayout(LayoutKind.Sequential)]
    struct PsuInfo { [MarshalAs(UnmanagedType.U1)] public bool bSupported; public int psuType;
        public TeleItem energyCounter; public TeleItem voltage; }

    [StructLayout(LayoutKind.Sequential)]
    struct Telemetry
    {
        public uint Size; public byte Version;
        public TeleItem timeStamp, gpuEnergyCounter, gpuVoltage, gpuCurrentClockFrequency,
                        gpuCurrentTemperature, globalActivityCounter, renderComputeActivityCounter,
                        mediaActivityCounter;
        [MarshalAs(UnmanagedType.U1)] public bool gpuPowerLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuTemperatureLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuCurrentLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuVoltageLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuUtilizationLimited;
        public TeleItem vramEnergyCounter, vramVoltage, vramCurrentClockFrequency,
                        vramCurrentEffectiveFrequency, vramReadBandwidthCounter,
                        vramWriteBandwidthCounter, vramCurrentTemperature;
        [MarshalAs(UnmanagedType.U1)] public bool vramPowerLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramTemperatureLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramCurrentLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramVoltageLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramUtilizationLimited;
        public TeleItem totalCardEnergyCounter;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = CTL_PSU_COUNT)] public PsuInfo[] psu;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = CTL_FAN_COUNT)] public TeleItem[] fanSpeed;
        public TeleItem gpuVrTemp, vramVrTemp, saVrTemp, gpuEffectiveClock, gpuOverVoltagePercent,
                        gpuPowerPercent, gpuTemperaturePercent, vramReadBandwidth, vramWriteBandwidth;
    }

    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlInit(ref InitArgs args, ref ApiHandle api);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlEnumerateDevices(ApiHandle api, ref uint count, [Out] DevHandle[] devices);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlGetDeviceProperties(DevHandle d, ref DevProps p);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlEnumFans(DevHandle d, ref uint count, [Out] FanHandle[] fans);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlFanGetState(FanHandle f, int units, ref int speed);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlEnumFrequencyDomains(DevHandle d, ref uint count, [Out] FreqHandle[] freqs);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlFrequencyGetProperties(FreqHandle h, ref FreqProps p);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlFrequencyGetState(FreqHandle h, ref FreqState s);
    [DllImport(IGCL_DLL, CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlPowerTelemetryGet(DevHandle d, ref Telemetry t);

    // ================================================================ DXGI 定义
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public Luid AdapterLuid; public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct VideoMemInfo { public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation; }

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDxgiFactory1
    {
        void SetPrivateData(ref Guid g, uint s, IntPtr d);
        void SetPrivateDataInterface(ref Guid g, IntPtr d);
        void GetPrivateData(ref Guid g, ref uint s, IntPtr d);
        void GetParent(ref Guid g, out IntPtr p);
        void EnumAdapters(uint i, out IntPtr a);
        void MakeWindowAssociation(IntPtr h, uint f);
        void GetWindowAssociation(out IntPtr h);
        void CreateSwapChain(IntPtr d, IntPtr desc, out IntPtr sc);
        void CreateSoftwareAdapter(IntPtr m, out IntPtr a);
        void EnumAdapters1(uint i, out IntPtr a);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDxgiAdapter1
    {
        void SetPrivateData(ref Guid g, uint s, IntPtr d);
        void SetPrivateDataInterface(ref Guid g, IntPtr d);
        void GetPrivateData(ref Guid g, ref uint s, IntPtr d);
        void GetParent(ref Guid g, out IntPtr p);
        void EnumOutputs(uint i, out IntPtr o);
        [PreserveSig] int GetDesc(ref AdapterDesc1 d);
        [PreserveSig] int CheckInterfaceSupport(ref Guid g, out long umd);
    }

    [ComImport, Guid("3c8d99d1-4fbf-4181-a82c-af66bf7bd24e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDxgiAdapter3
    {
        // IDXGIObject
        void SetPrivateData(ref Guid g, uint s, IntPtr d);
        void SetPrivateDataInterface(ref Guid g, IntPtr d);
        void GetPrivateData(ref Guid g, ref uint s, IntPtr d);
        void GetParent(ref Guid g, out IntPtr p);
        // IDXGIAdapter
        void EnumOutputs(uint i, out IntPtr o);
        [PreserveSig] int GetDesc(ref AdapterDesc1 d);
        [PreserveSig] int CheckInterfaceSupport(ref Guid g, out long umd);
        // IDXGIAdapter1
        [PreserveSig] int GetDesc1(ref AdapterDesc1 d);
        // IDXGIAdapter2
        [PreserveSig] int GetDesc1B(ref AdapterDesc1 d);
        // IDXGIAdapter3
        void RegisterHardwareContentProtectionTeardownStatusEvent(IntPtr evt, out uint cookie);
        void UnregisterHardwareContentProtectionTeardownStatus(uint cookie);
        [PreserveSig] int QueryVideoMemoryInfo(uint node, int group, ref VideoMemInfo info);
    }

    [DllImport("dxgi.dll", PreserveSig = true)]
    static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    // ================================================================ PDH 定义
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(string src, IntPtr ud, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr ud, out IntPtr c);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint bufSize,
                                                    out uint itemCount, [Out] IntPtr buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr q);

    [StructLayout(LayoutKind.Sequential)]
    struct PdhValue { public uint CStatus; public double doubleValue; }

    [StructLayout(LayoutKind.Sequential)]
    struct PdhItem { public IntPtr szName; public PdhValue value; }

    const uint PDH_FMT_DOUBLE = 0x00000200;

    // ================================================================ 静态状态
    static bool _igclTried, _igclOk;
    static ApiHandle _api;
    static readonly List<DevHandle> _intelDevs = new List<DevHandle>();
    static readonly Dictionary<string, double> _lastEnergy = new Dictionary<string, double>();
    static readonly Dictionary<string, double> _lastTs = new Dictionary<string, double>();
    static readonly Dictionary<string, double> _lastFan = new Dictionary<string, double>();
    static readonly Dictionary<string, string> _lastFanUnit = new Dictionary<string, string>();

    static bool _pdhTried, _pdhOk;
    static IntPtr _pdhQuery, _pdhCounter, _pdhMemCounter;

    // ================================================================ IGCL 初始化
    static void IgclInit()
    {
        if (_igclTried) return;
        _igclTried = true;
        try
        {
            var init = new InitArgs
            {
                Size = (uint)Marshal.SizeOf(typeof(InitArgs)),
                Version = 0,
                AppVersion = (1u << 16) | 1u,
                flags = 1
            };
            var api = new ApiHandle();
            if (ctlInit(ref init, ref api) != 0) return;

            uint n = 0;
            if (ctlEnumerateDevices(api, ref n, null) != 0 || n == 0) return;
            if (n > 16) n = 16;
            var devs = new DevHandle[n];
            if (ctlEnumerateDevices(api, ref n, devs) != 0) return;

            _api = api;
            for (int i = 0; i < n; i++) _intelDevs.Add(devs[i]);
            _igclOk = true;

            // 预热一次：驱动刚初始化时头一次读风机 / 遥测常返回失败，先空跑一遍
            for (int i = 0; i < _intelDevs.Count; i++)
            {
                try
                {
                    uint fc = 0;
                    if (ctlEnumFans(_intelDevs[i], ref fc, null) == 0 && fc > 0)
                    {
                        var fs = new FanHandle[1];
                        uint f2 = 1;
                        if (ctlEnumFans(_intelDevs[i], ref f2, fs) == 0)
                        {
                            int tmp = -1;
                            ctlFanGetState(fs[0], 0, ref tmp);
                            ctlFanGetState(fs[0], 1, ref tmp);
                        }
                    }
                    var warm = new Telemetry
                    {
                        Size = (uint)Marshal.SizeOf(typeof(Telemetry)),
                        Version = 1,
                        psu = new PsuInfo[CTL_PSU_COUNT],
                        fanSpeed = new TeleItem[CTL_FAN_COUNT]
                    };
                    ctlPowerTelemetryGet(_intelDevs[i], ref warm);
                }
                catch { }
            }
        }
        catch { _igclOk = false; }
    }

    // ================================================================ DXGI 枚举
    static List<AdapterDesc1> DxgiAdapters()
    {
        var result = new List<AdapterDesc1>();
        IntPtr pFactory = IntPtr.Zero;
        try
        {
            Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out pFactory) != 0 || pFactory == IntPtr.Zero) return result;

            var fac = (IDxgiFactory1)Marshal.GetObjectForIUnknown(pFactory);
            for (uint i = 0; i < 16; i++)
            {
                IntPtr pAd = IntPtr.Zero;
                try { fac.EnumAdapters1(i, out pAd); }
                catch { break; }
                if (pAd == IntPtr.Zero) break;
                try
                {
                    var ad = (IDxgiAdapter1)Marshal.GetObjectForIUnknown(pAd);
                    var desc = new AdapterDesc1();
                    if (ad.GetDesc(ref desc) == 0 && desc.VendorId != 0x1414)   // 跳过 Microsoft 基础渲染器
                        result.Add(desc);
                }
                catch { }
                finally { if (pAd != IntPtr.Zero) Marshal.Release(pAd); }
            }
        }
        catch { }
        finally { if (pFactory != IntPtr.Zero) Marshal.Release(pFactory); }
        return result;
    }

    // ================================================================ PDH 占用率
    static void PdhInit()
    {
        if (_pdhTried) return;
        _pdhTried = true;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0) return;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*)\Utilization Percentage",
                                      IntPtr.Zero, out _pdhCounter) != 0) return;
            PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage",
                                  IntPtr.Zero, out _pdhMemCounter);
            _pdhOk = true;
        }
        catch { _pdhOk = false; }
    }

    /// 读取一个 PDH 计数器的全部实例值（实例名 → 数值）
    static List<KeyValuePair<string, double>> PdhRead(IntPtr counter)
    {
        var list = new List<KeyValuePair<string, double>>();
        if (!_pdhOk || counter == IntPtr.Zero) return list;
        try
        {
            uint size = 0, cnt = 0;
            PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out cnt, IntPtr.Zero);
            if (cnt == 0 || size == 0) return list;

            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out cnt, buf) != 0)
                    return list;

                int one = Marshal.SizeOf(typeof(PdhItem));
                IntPtr p = buf;
                for (int i = 0; i < cnt; i++)
                {
                    var it = (PdhItem)Marshal.PtrToStructure(p, typeof(PdhItem));
                    string name = it.szName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(it.szName);
                    if (!string.IsNullOrEmpty(name))
                        list.Add(new KeyValuePair<string, double>(name, it.value.doubleValue));
                    p = (IntPtr)(p.ToInt64() + one);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return list;
    }

    /// LUID → 3D 占用率（0..100，同卡多进程/多引擎相加）
    static Dictionary<string, double> PdhUtil()
    {
        var map = new Dictionary<string, double>();
        if (!_pdhOk) return map;
        try
        {
            PdhCollectQueryData(_pdhQuery);
            Thread.Sleep(200);
            PdhCollectQueryData(_pdhQuery);
            foreach (KeyValuePair<string, double> kv in PdhRead(_pdhCounter))
            {
                if (kv.Key.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (kv.Value <= 0) continue;
                string key = LuidOfInstance(kv.Key);
                map[key] = map.ContainsKey(key) ? map[key] + kv.Value : kv.Value;
            }
        }
        catch { }
        return map;
    }

    /// LUID → 显存占用（MB，专用显存）
    static Dictionary<string, double> PdhVram()
    {
        var map = new Dictionary<string, double>();
        if (!_pdhOk) return map;
        try
        {
            foreach (KeyValuePair<string, double> kv in PdhRead(_pdhMemCounter))
            {
                if (kv.Value <= 0) continue;
                string key = LuidOfInstance(kv.Key);
                map[key] = map.ContainsKey(key) ? map[key] + kv.Value : kv.Value;
            }
        }
        catch { }
        return map;
    }

    /// 从实例名 "pid_123_luid_0x00000000_0x0007C54C_phys_0_eng_0_engtype_3D" 取出统一 LUID
    static string LuidOfInstance(string inst)
    {
        int li = inst.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
        if (li < 0) return "";
        string rest = inst.Substring(li + 5);
        int pe = rest.IndexOf("_phys", StringComparison.OrdinalIgnoreCase);
        return NormalizeLuid(pe > 0 ? rest.Substring(0, pe) : rest);
    }

    // ================================================================ Intel IGCL 采集
    static void FillFromIgcl(GpuInfo g, DevHandle dev)
    {
        try
        {
            var t = new Telemetry
            {
                Size = (uint)Marshal.SizeOf(typeof(Telemetry)),
                Version = 1,
                psu = new PsuInfo[CTL_PSU_COUNT],
                fanSpeed = new TeleItem[CTL_FAN_COUNT]
            };
            // 遥测接口偶发返回失败（驱动忙），隔 50ms 再试一次；
            // 仍失败也不整体放弃——风机接口和频率域是独立接口，还能读
            bool tmOk = ctlPowerTelemetryGet(dev, ref t) == 0;
            if (!tmOk)
            {
                System.Threading.Thread.Sleep(50);
                tmOk = ctlPowerTelemetryGet(dev, ref t) == 0;
            }
            if (tmOk) g.IgclOk = true;
            else
            {
                t = new Telemetry
                {
                    Size = (uint)Marshal.SizeOf(typeof(Telemetry)),
                    Version = 1,
                    psu = new PsuInfo[CTL_PSU_COUNT],
                    fanSpeed = new TeleItem[CTL_FAN_COUNT]
                };
            }

            if (t.gpuCurrentTemperature.bSupported)
            {
                double v = t.gpuCurrentTemperature.value.AsDouble(t.gpuCurrentTemperature.type);
                if (!double.IsNaN(v) && v > 0) g.Temp = (float)v;
            }

            // 风扇：优先风机接口的 RPM，其次遥测
            // 风机枚举 / 读取在部分驱动上偶发失败（返回非 0 或 -1），整段最多重试 3 次
            for (int attempt = 0; attempt < 3 && g.Fan == null; attempt++)
            {
                uint fc = 0;
                if (ctlEnumFans(dev, ref fc, null) == 0 && fc > 0)
                {
                    var fans = new FanHandle[Math.Min(fc, 8u)];
                    uint fc2 = (uint)fans.Length;
                    if (ctlEnumFans(dev, ref fc2, fans) == 0)
                    {
                        int rpm = -1;
                        if (ctlFanGetState(fans[0], 0, ref rpm) == 0 && rpm > 0)
                        {
                            g.Fan = rpm;
                            g.FanUnit = "rpm";
                            break;
                        }
                        int pct = -1;
                        if (ctlFanGetState(fans[0], 1, ref pct) == 0 && pct >= 0)
                        {
                            g.FanPct = pct;
                            if (g.Fan == null) { g.Fan = pct; g.FanUnit = "%"; }
                            break;
                        }
                    }
                }
                if (attempt < 2) System.Threading.Thread.Sleep(60);
            }
            if (g.Fan == null)
            {
                for (int k = 0; k < CTL_FAN_COUNT; k++)
                {
                    if (!t.fanSpeed[k].bSupported) continue;
                    double v = t.fanSpeed[k].value.AsDouble(t.fanSpeed[k].type);
                    if (double.IsNaN(v) || v <= 0) continue;
                    g.Fan = (float)v;
                    g.FanUnit = (t.fanSpeed[k].units == 9) ? "rpm" : "%";   // 9 = RPM
                    break;
                }
            }

            // 风扇接口偶发返回失败（无符号 / 驱动忙），沿用同一切上一轮的有效读数，
            // 避免监控面板在某些采样轮次闪成「不可用」
            string fanKey = g.Luid + "|" + g.Name;
            if (g.Fan == null)
            {
                double lf;
                if (_lastFan.TryGetValue(fanKey, out lf))
                {
                    g.Fan = (float)lf;
                    string lu;
                    if (_lastFanUnit.TryGetValue(fanKey, out lu)) g.FanUnit = lu;
                }
            }
            else if (g.Fan > 0)
            {
                _lastFan[fanKey] = g.Fan.Value;
                _lastFanUnit[fanKey] = g.FanUnit;
            }

            // 频率：0 = GPU 域，1 = 显存域
            uint qc = 0;
            if (ctlEnumFrequencyDomains(dev, ref qc, null) == 0 && qc > 0)
            {
                var qs = new FreqHandle[Math.Min(qc, 8u)];
                uint qc2 = (uint)qs.Length;
                if (ctlEnumFrequencyDomains(dev, ref qc2, qs) == 0)
                {
                    for (int k = 0; k < qs.Length; k++)
                    {
                        var pr = new FreqProps { Size = (uint)Marshal.SizeOf(typeof(FreqProps)), Version = 0 };
                        if (ctlFrequencyGetProperties(qs[k], ref pr) != 0) continue;
                        var st = new FreqState { Size = (uint)Marshal.SizeOf(typeof(FreqState)), Version = 0 };
                        if (ctlFrequencyGetState(qs[k], ref st) != 0) continue;
                        if (pr.type == 0 && st.actual > 0) g.Clock = (float)st.actual;
                        else if (pr.type == 1 && st.actual > 0) g.MemClock = (float)st.actual;
                    }
                }
            }
            if (g.Clock == null && t.gpuCurrentClockFrequency.bSupported)
            {
                double v = t.gpuCurrentClockFrequency.value.AsDouble(t.gpuCurrentClockFrequency.type);
                if (!double.IsNaN(v) && v > 0) g.Clock = (float)v;
            }

            // 功耗：能量计数器差分（J / 秒 = W）
            string key = g.Luid + "|" + g.Name;
            if (t.gpuEnergyCounter.bSupported && t.timeStamp.bSupported)
            {
                double e = t.gpuEnergyCounter.value.AsDouble(t.gpuEnergyCounter.type);
                double ts = t.timeStamp.value.AsDouble(t.timeStamp.type);
                if (!double.IsNaN(e) && !double.IsNaN(ts) && _lastEnergy.ContainsKey(key) && _lastTs.ContainsKey(key))
                {
                    double de = e - _lastEnergy[key];
                    double dt = ts - _lastTs[key];
                    if (dt > 0 && de >= 0 && dt < 60)
                    {
                        double w = de / dt;
                        if (w >= 0 && w < 2000) g.Power = (float)w;
                    }
                }
                if (!double.IsNaN(e)) _lastEnergy[key] = e;
                if (!double.IsNaN(ts)) _lastTs[key] = ts;
            }
        }
        catch { }
    }

    // ================================================================ 主采集
    public static List<GpuInfo> Sample()
    {
        var list = new List<GpuInfo>();
        try
        {
            IgclInit();
            PdhInit();

            Dictionary<string, double> util = PdhUtil();
            Dictionary<string, double> vram = PdhVram();
            List<AdapterDesc1> adapters = DxgiAdapters();

            var seen = new HashSet<string>();
            var igclUsed = new HashSet<int>();

            foreach (AdapterDesc1 d in adapters)
            {
                string name = d.Description ?? "";
                if (name == "" || seen.Contains(name)) continue;   // 同名适配器只留一条
                seen.Add(name);

                var g = new GpuInfo();
                g.Name = name;
                g.PciVendor = (int)d.VendorId;
                g.Vendor = VendorName(d.VendorId);
                g.Luid = d.AdapterLuid.HighPart.ToString("X8") + "_" + d.AdapterLuid.LowPart.ToString("X8");
                if (d.DedicatedVideoMemory.ToUInt64() > 0)
                    g.VramTotal = (float)(d.DedicatedVideoMemory.ToUInt64() / 1048576.0);

                string pdhKey = NormalizeLuid(g.Luid);

                // 显存占用（PDH Dedicated Usage，字节 → MB）
                foreach (KeyValuePair<string, double> kv in vram)
                {
                    if (NormalizeLuid(kv.Key) != pdhKey) continue;
                    g.VramUsed = (float)(kv.Value / 1048576.0);
                    break;
                }
                foreach (KeyValuePair<string, double> kv in util)
                {
                    if (NormalizeLuid(kv.Key) == pdhKey) { g.Util = (float)Math.Min(100.0, kv.Value); break; }
                }

                // Intel 卡再叠 IGCL 的温度 / 风扇 / 频率 / 功耗
                if (d.VendorId == 0x8086 && _igclOk)
                {
                    for (int i = 0; i < _intelDevs.Count; i++)
                    {
                        if (igclUsed.Contains(i)) continue;
                        var pr = new DevProps
                        {
                            Size = (uint)Marshal.SizeOf(typeof(DevProps)),
                            Version = 2,
                            reserved = new byte[CTL_MAX_RESERVED_SIZE]
                        };
                        if (ctlGetDeviceProperties(_intelDevs[i], ref pr) != 0) continue;
                        if ((pr.name ?? "") != name) continue;
                        igclUsed.Add(i);
                        FillFromIgcl(g, _intelDevs[i]);
                        break;
                    }
                }

                list.Add(g);
            }
        }
        catch { }
        return list;
    }

    static string VendorName(uint vid)
    {
        switch (vid)
        {
            case 0x10DE: return "NVIDIA";
            case 0x8086: return "Intel";
            case 0x1002: return "AMD";
            default: return "";
        }
    }

    static string NormalizeLuid(string s)
    {
        // 统一成 "0007C54C"（只取低 32 位十六进制），两边格式不同也能对上
        if (string.IsNullOrEmpty(s)) return "";
        string t = s.Replace("0x", "").Replace("0X", "");
        string[] parts = t.Split('_');
        string low = parts.Length >= 2 ? parts[1] : parts[0];
        low = low.TrimStart('0').ToUpperInvariant();
        return low == "" ? "0" : low;
    }

    // ================================================================ JSON 输出
    static string Num(float? v)
    {
        if (!v.HasValue || float.IsNaN(v.Value)) return "null";
        return v.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    static string Esc(string s)
    {
        return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    static void AppendObj(StringBuilder sb, GpuInfo g, bool full)
    {
        sb.Append("{");
        sb.Append("\"name\":\"").Append(Esc(g.Name)).Append("\",");
        sb.Append("\"vendor\":\"").Append(Esc(g.Vendor)).Append("\",");
        if (full)
        {
            sb.Append("\"temp\":").Append(Num(g.Temp)).Append(",");
            sb.Append("\"fan\":").Append(Num(g.Fan)).Append(",");
            sb.Append("\"fan_unit\":\"").Append(Esc(g.FanUnit)).Append("\",");
            sb.Append("\"fan_pct\":").Append(Num(g.FanPct)).Append(",");
            sb.Append("\"clock\":").Append(Num(g.Clock)).Append(",");
            sb.Append("\"mem_clock\":").Append(Num(g.MemClock)).Append(",");
            sb.Append("\"power\":").Append(Num(g.Power)).Append(",");
            sb.Append("\"util\":").Append(Num(g.Util)).Append(",");
            sb.Append("\"vram_used\":").Append(Num(g.VramUsed)).Append(",");
            sb.Append("\"vram_total\":").Append(Num(g.VramTotal));
        }
        else
        {
            sb.Append("\"vram_total\":").Append(Num(g.VramTotal));
        }
        sb.Append("}");
    }

    /// 返回 "gpu":{...},"gpus":[...]，没有任何显卡时 gpu 为 null
    public static string Json()
    {
        List<GpuInfo> list = Sample();
        var sb = new StringBuilder();

        GpuInfo main = null;
        foreach (GpuInfo g in list)
        {
            if (main == null || (g.Temp.HasValue && !main.Temp.HasValue)) main = g;
        }

        sb.Append("\"gpu\":");
        if (main == null) sb.Append("null");
        else AppendObj(sb, main, true);

        sb.Append(",\"gpus\":[");
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(",");
            AppendObj(sb, list[i], true);
        }
        sb.Append("]");
        return sb.ToString();
    }
}
