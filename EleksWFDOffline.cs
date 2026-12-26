using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Text;
using System.Text.RegularExpressions;

internal static class Program {
    const string ServiceName = "EleksWFDOffline";
    static readonly string LogFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EleksWFDOffline", "monitor.log");
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly string WeatherCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EleksWFDOffline", "weather", "current.txt");

    static int Main(string[] args) {
        try {
            if (args.Length == 1 && args[0] == "--self-test") {
                SelfTest(); return 0;
            }
            if (args.Length == 1 && args[0] == "--ports") {
                Console.WriteLine(string.Join(" ", SerialPort.GetPortNames())); return 0;
            }
            if (args.Length < 1) return Usage();
            var mode = args[0];
            string port = null;
            string gpu = "RX 9070 XT";
            int interval = 1500;
            bool weather = false, weatherDemo = false;
            for (int i = 1; i < args.Length; i++) {
                if (args[i] == "--port" && i + 1 < args.Length) port = args[++i];
                else if (args[i] == "--gpu" && i + 1 < args.Length) gpu = args[++i];
                else if (args[i] == "--interval" && i + 1 < args.Length) interval = int.Parse(args[++i], Invariant);
                else if (args[i] == "--weather") weather = true;
                else if (args[i] == "--weather-demo") weatherDemo = true;
                else throw new ArgumentException("Unknown or incomplete argument: " + args[i]);
            }
            if (interval < 1000 || interval > 30000) throw new ArgumentException("Interval must be 1000-30000 ms.");
            if (weatherDemo && mode != "--once") throw new ArgumentException("--weather-demo is for --once only.");
            if (mode == "--probe") {
                using (var metrics = new Metrics(gpu)) {
                    Thread.Sleep(1200);
                    Console.WriteLine(metrics.AdapterName); Console.WriteLine(metrics.Sample().ToString());
                }
                return 0;
            }
            if (mode != "--service" && mode != "--run" && mode != "--once" && mode != "--serial-probe") return Usage();
            if (string.IsNullOrWhiteSpace(port) || !System.Text.RegularExpressions.Regex.IsMatch(port, @"^COM[1-9][0-9]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new ArgumentException("Specify the verified clock COM port with --port COMn.");
            if (mode == "--serial-probe") {
                return SerialProbe(port);
            }
            if (mode == "--service") {
                ServiceBase.Run(new MonitorService(port, gpu, interval, weather)); return 0;
            }
            if (mode == "--once") {
                using (var metrics = new Metrics(gpu)) {
                    Thread.Sleep(1200);
                    var sample = metrics.Sample();
                    Console.WriteLine("Opening " + port + " at 115200 8N1...");
                    using (var serial = OpenPort(port)) {
                        Console.WriteLine("Serial port opened successfully.");
                        var frame = Encode(sample);
                        if (weatherDemo || weather) Stage("write CL (clear old ticker)", delegate { ClearTicker(serial); });
                        Stage("write EB AA (hardware bars)", delegate { serial.Write(frame, 0, frame.Length); });
                        Thread.Sleep(100);
                        string message = weatherDemo ? "54F TEST" : weather ? ReadWeather() : null;
                        if (message != null) { Stage("write FA (weather ticker)", delegate { SendTicker(serial, message); }); Console.WriteLine("Weather display: " + message); }
                        Thread.Sleep(100);
                    }
                    Console.WriteLine(sample);
                }
                return 0;
            }
            using (var stop = new ManualResetEvent(false)) {
                Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Set(); };
                RunLoop(port, gpu, interval, weather, stop, Console.WriteLine);
            }
            return 0;
        } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message + " (HRESULT 0x" + e.HResult.ToString("X8", Invariant) + ")"); return 1; }
    }

    static int Usage() {
        Console.WriteLine("EleksWFDOffline --probe [--gpu RX 9070 XT] | --ports | --self-test");
        Console.WriteLine("EleksWFDOffline --run|--once|--service --port COMn [--gpu NAME] [--interval 1500] [--weather]");
        Console.WriteLine("EleksWFDOffline --serial-probe --port COMn (open/read-state only; sends nothing)");
        Console.WriteLine("Add --weather-demo to --once for a fixed display test.");
        return 2;
    }

    sealed class MonitorService : ServiceBase {
        readonly string port, gpu;
        readonly int interval;
        readonly bool weather;
        ManualResetEvent stop;
        Thread worker;
        public MonitorService(string port, string gpu, int interval, bool weather) {
            ServiceName = Program.ServiceName;
            CanStop = true; CanShutdown = true; AutoLog = false;
            this.port = port; this.gpu = gpu; this.interval = interval; this.weather = weather;
        }
        protected override void OnStart(string[] args) {
            stop = new ManualResetEvent(false);
            worker = new Thread(delegate() { RunLoop(port, gpu, interval, weather, stop, Log); });
            worker.IsBackground = true; worker.Start();
        }
        protected override void OnStop() {
            stop.Set();
            if (worker != null && worker.Join(15000)) stop.Dispose();
        }
        protected override void OnShutdown() { OnStop(); }
    }

    static void Log(string message) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 1024 * 1024) {
                string old = LogFile + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(LogFile, old);
            }
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Invariant) + " " + message + Environment.NewLine);
        } catch { /* service cannot use Event Log without a registered event source; no network fallback */ }
    }

    static void Stage(string name, Action test) {
        Console.WriteLine("Testing " + name + "...");
        try { test(); Console.WriteLine("PASS: " + name); }
        catch(Exception e) { throw new IOException(name + " failed: " + e.Message + " (underlying HRESULT 0x" + e.HResult.ToString("X8", Invariant) + ")", e); }
    }

    // Detailed open-only Win32 diagnostics. Does not send application data,
    // flash firmware or change device drivers.
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetCommState(Microsoft.Win32.SafeHandles.SafeFileHandle file, ref NativeDcb dcb);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetCommTimeouts(Microsoft.Win32.SafeHandles.SafeFileHandle file, out NativeTimeouts timeouts);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeDcb {
        public uint length, baud, flags;
        public ushort reserved, xonLim, xoffLim;
        public byte byteSize, parity, stopBits, xonChar, xoffChar, errorChar, eofChar, evtChar;
        public ushort reserved1;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeTimeouts { public uint readInterval, readMultiplier, readConstant, writeMultiplier, writeConstant; }
    static string NativeError(int code) {
        return "Win32 " + code + ": " + new System.ComponentModel.Win32Exception(code).Message;
    }
    static int SerialProbe(string port) {
        Console.WriteLine("Detected ports: " + string.Join(", ",SerialPort.GetPortNames()));
        Console.WriteLine("Opening native handle for " + port + " (no data writes)...");
        using(var handle=CreateFile(@"\\.\"+port,0xC0000000,0,IntPtr.Zero,3,0,IntPtr.Zero)) {
            int error=Marshal.GetLastWin32Error();
            if(handle.IsInvalid) { Console.Error.WriteLine("CreateFile FAILED: "+NativeError(error)); return 1; }
            Console.WriteLine("PASS: CreateFile");
            var dcb=new NativeDcb { length=(uint)Marshal.SizeOf(typeof(NativeDcb)) };
            if(GetCommState(handle,ref dcb)) {
                Console.WriteLine("PASS: GetCommState; baud="+dcb.baud+" data bits="+dcb.byteSize+" parity="+dcb.parity+" stop="+dcb.stopBits);
            } else { error=Marshal.GetLastWin32Error(); Console.Error.WriteLine("GetCommState FAILED: "+NativeError(error)); }
            NativeTimeouts timeouts;
            if(GetCommTimeouts(handle,out timeouts)) Console.WriteLine("PASS: GetCommTimeouts");
            else { error=Marshal.GetLastWin32Error(); Console.Error.WriteLine("GetCommTimeouts FAILED: "+NativeError(error)); }
        }
        Console.WriteLine("Testing .NET SerialPort.Open (115200 8N1, DTR/RTS off; no writes)...");
        try { using(var serial=OpenPort(port)) { Console.WriteLine("PASS: SerialPort.Open"); } }
        catch(Exception e){Console.Error.WriteLine("SerialPort.Open FAILED: "+e.GetType().Name+": "+e.Message+" (HRESULT 0x"+e.HResult.ToString("X8",Invariant)+")"); return 1;}
        return 0;
    }
    static SerialPort OpenPort(string port) {
        var serial = new SerialPort(port, 115200, Parity.None, 8, StopBits.One);
        serial.Handshake = Handshake.None; serial.DtrEnable = false; serial.RtsEnable = false;
        serial.WriteTimeout = 1500; serial.ReadTimeout = 500;
        try { serial.Open(); return serial; } catch { serial.Dispose(); throw; }
    }

    // Stock v3.1 protocol: ASCII CL clears the prior host-driven display.
    // The next EB AA frame resumes CPU/GPU/RAM monitoring without a social ticker.
    static void ClearTicker(SerialPort serial) {
        byte[] clear = { 0x43, 0x4C };
        serial.Write(clear, 0, clear.Length);
        Thread.Sleep(100);
    }

    // No network I/O: this reads a small, strictly validated handoff from the separate NOAA fetcher.
    static string ValidateWeather(string[] lines, DateTimeOffset now) {
        if (lines == null || lines.Length != 3 || lines[0] != "EWFD1") return null;
        DateTimeOffset ts;
        if (!DateTimeOffset.TryParseExact(lines[1], "o", Invariant, DateTimeStyles.None, out ts)) return null;
        if (ts > now.AddMinutes(10) || ts < now.AddHours(-2)) return null;
        if (!Regex.IsMatch(lines[2], @"^-?[0-9]{1,3}F (TSTORM|ICE|SNOW|RAIN|FOG|HAZE|CLOUDY|PART CLOUD|WINDY|CLEAR|WEATHER)$")) return null;
        return lines[2];
    }
    static string ReadWeather() {
        try {
            var file = new FileInfo(WeatherCache);
            if (!file.Exists || file.Length > 1024) return null;
            return ValidateWeather(File.ReadAllLines(WeatherCache, Encoding.ASCII), DateTimeOffset.UtcNow);
        } catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
    static byte[] TickerFrame(string message) {
        if (message == null || message.Length > 24 || !Regex.IsMatch(message, @"^[A-Z0-9 -]+$"))
            throw new ArgumentException("Invalid ticker");
        return Encoding.ASCII.GetBytes("FA" + message);
    }
    static void SendTicker(SerialPort serial, string message) {
        byte[] frame = TickerFrame(message);
        serial.Write(frame, 0, frame.Length);
        // The FA protocol has no terminator; leave a gap before the next serial command.
        Thread.Sleep(100);
    }

    static void RunLoop(string port, string gpu, int interval, bool weather, ManualResetEvent stop, Action<string> log) {
        log("Starting offline monitor: " + port + "; " + gpu);
        while (!stop.WaitOne(0)) {
            SerialPort serial = null;
            try {
                using (var metrics = new Metrics(gpu)) {
                    log("Adapter: " + metrics.AdapterName);
                    if (stop.WaitOne(1200)) break;
                    serial = OpenPort(port);
                    log("Opened " + port + " at 115200 8N1");
                    ClearTicker(serial);
                    log("Cleared prior display ticker.");
                    string lastWeather = null;
                    DateTime nextWeatherCheck = DateTime.MinValue, nextWeatherRefresh = DateTime.MinValue;
                    int n = 0;
                    while (!stop.WaitOne(0)) {
                        Reading sample = metrics.Sample();
                        byte[] frame = Encode(sample);
                        serial.Write(frame, 0, frame.Length);
                        // Refresh the safe local NOAA handoff, not the NOAA network service.
                        if (weather && DateTime.UtcNow >= nextWeatherCheck) {
                            nextWeatherCheck = DateTime.UtcNow.AddSeconds(30);
                            string current = ReadWeather();
                            if (current != null && (current != lastWeather || DateTime.UtcNow >= nextWeatherRefresh)) {
                                Thread.Sleep(100);
                                SendTicker(serial, current);
                                lastWeather = current;
                                nextWeatherRefresh = DateTime.UtcNow.AddMinutes(5);
                                log("Weather ticker: " + current);
                            } else if (current == null && lastWeather != null) {
                                Thread.Sleep(100);
                                ClearTicker(serial);
                                lastWeather = null;
                                log("Weather cache stale or unavailable; removed ticker.");
                            }
                        }
                        // One line initially and about every minute; no network logging.
                        if (n++ % Math.Max(1, 60000 / interval) == 0) log(sample.ToString());
                        if (stop.WaitOne(interval)) break;
                    }
                }
            } catch (Exception e) {
                log("Retrying in 8 seconds: " + e.Message);
            } finally {
                if (serial != null) {
                    try {
                        if (stop.WaitOne(0) && serial.IsOpen) {
                            ClearTicker(serial);
                            byte[] clear = { 0xEB, 0, 0, 0, 0, 0, 0, 0, 0 };
                            serial.Write(clear, 0, clear.Length);
                            Thread.Sleep(50);
                        }
                    } catch { }
                    serial.Dispose();
                }
            }
            if (!stop.WaitOne(0)) stop.WaitOne(8000);
        }
        log("Stopped.");
    }

    internal struct Reading {
        public double Cpu, Gpu, Ram;
        public Reading(double c, double g, double r) { Cpu = c; Gpu = g; Ram = r; }
        public override string ToString() {
            return string.Format(Invariant, "CPU {0:F1}% | GPU {1:F1}% | RAM {2:F1}% | frame {3}", Cpu, Gpu, Ram, BitConverter.ToString(Encode(this)));
        }
    }
    static byte Level(double percent) {
        if (double.IsNaN(percent) || double.IsInfinity(percent)) throw new ArgumentException("Invalid metric");
        return (byte)Math.Max(0, Math.Min(20, Math.Floor(percent / 5)));
    }
    static byte[] Encode(Reading r) { return new byte[] { 0xEB, 0xAA, Level(r.Cpu), Level(r.Gpu), Level(r.Ram), 0, 0, 0, 0 }; }

    static void SelfTest() {
        var frame = Encode(new Reading(50, 75, 100));
        if (BitConverter.ToString(frame) != "EB-AA-0A-0F-14-00-00-00-00") throw new Exception("Frame encoding failed.");
        if (Level(4.99) != 0 || Level(5) != 1 || Level(-1) != 0 || Level(999) != 20) throw new Exception("Quantization failed.");
        var engines = new Dictionary<string, double>();
        Accumulate(engines, "pid_1_luid_0x00000000_0x00001234_phys_0_eng_0_engtype_3D", "luid_0x00000000_0x00001234_", 30);
        Accumulate(engines, "pid_2_luid_0x00000000_0x00001234_phys_0_eng_0_engtype_3D", "luid_0x00000000_0x00001234_", 35);
        Accumulate(engines, "pid_3_luid_0x00000000_0x00001234_phys_0_eng_1_engtype_Copy", "luid_0x00000000_0x00001234_", 50);
        Accumulate(engines, "pid_4_luid_0x00000000_0x00005678_phys_0_eng_0_engtype_3D", "luid_0x00000000_0x00001234_", 99);
        if (Busiest(engines) != 65) throw new Exception("GPU aggregation or adapter filtering failed.");
                var now = DateTimeOffset.Parse("2026-12-25T17:00:00Z", Invariant);
        var lines = new string[] {"EWFD1", now.AddMinutes(-30).ToString("o", Invariant), "54F CLOUDY"};
        if (ValidateWeather(lines, now) != "54F CLOUDY") throw new Exception("Valid weather cache rejected.");
        if (ValidateWeather(lines, now.AddHours(3)) != null) throw new Exception("Stale cache accepted.");
        lines[2] = "EA";
        if (ValidateWeather(lines, now) != null) throw new Exception("Invalid ticker accepted.");
        if (BitConverter.ToString(TickerFrame("54F CLOUDY")) != "46-41-35-34-46-20-43-4C-4F-55-44-59") throw new Exception("Weather ticker framing failed.");
        Console.WriteLine("PASS: packet layout, quantization, LUID filtering, per-engine aggregation, weather cache and FA ticker.");
    }

    static void Accumulate(Dictionary<string, double> engines, string name, string luid, double val) {
        int i = name.IndexOf(luid, StringComparison.OrdinalIgnoreCase);
        if (i < 0 || double.IsNaN(val) || double.IsInfinity(val) || val < 0) return;
        string engine = name.Substring(i + luid.Length);
        double previous;
        engines.TryGetValue(engine, out previous);
        engines[engine] = previous + val;
    }
    static double Busiest(Dictionary<string, double> engines) {
        double max = 0;
        foreach (double val in engines.Values) max = Math.Max(max, val);
        return Math.Min(100, max);
    }

    internal sealed class Metrics : IDisposable {
        readonly IGpuMetric gpu;
        ulong idle, kernel, user;
        public string AdapterName { get { return gpu.AdapterName; } }
        public Metrics(string adapter) : this(adapter,"auto") {}
        public Metrics(string adapter,string backend) {
            ReadCpu(out idle, out kernel, out user);
            if(backend=="adl"){gpu=new AmdCounter(adapter);return;}
            if(backend=="pdh"){gpu=new GpuCounter(adapter);return;}
            if(backend!="auto")throw new ArgumentException("GPU backend must be auto, adl or pdh.");
            // Prefer the physical AMD driver's activity sensor rather than
            // potentially misleading aggregated Windows engine utilization.
            try { gpu = new AmdCounter(adapter); } catch (Exception adl) { try { gpu = new GpuCounter(adapter); } catch (Exception pdh) { throw new Exception("GPU unavailable: AMD driver: " + adl.Message + "; Windows counters: " + pdh.Message); } }
        }
        public Reading Sample() {
            ulong i, k, u; ReadCpu(out i, out k, out u);
            ulong total = (k-kernel)+(u-user), idleDelta=i-idle;
            idle=i; kernel=k; user=u;
            double cpu=total==0 ? 0 : Math.Max(0, Math.Min(100, 100.0 * (total - Math.Min(total,idleDelta)) / total));
            var mem = new MemoryStatus(); mem.length=(uint)Marshal.SizeOf(typeof(MemoryStatus));
            if (!GlobalMemoryStatusEx(ref mem)) throw new Exception("GlobalMemoryStatusEx failed.");
            return new Reading(cpu, gpu.Sample(), mem.memoryLoad);
        }
        public void Dispose() { gpu.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint lo, hi; public ulong Value { get { return ((ulong)hi<<32)|lo; } } }
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    static void ReadCpu(out ulong i,out ulong k,out ulong u) {
        FileTime a,b,c;
        if(!GetSystemTimes(out a,out b,out c)) throw new Exception("GetSystemTimes failed.");
        i=a.Value;k=b.Value;u=c.Value;
    }
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus {
        public uint length,memoryLoad; public ulong totalPhys,availPhys,totalPage,availPage,totalVirtual,availVirtual,extendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus mem);

    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct AdapterDesc1 {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public Luid AdapterLuid; public uint Flags;
    }
    [DllImport("dxgi.dll", PreserveSig=true)] static extern int CreateDXGIFactory1(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);
    // Explicit vtable order, including inherited IDXGIObject/IDXGIFactory slots.
    [ComImport, Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1 {
        [PreserveSig] int SetPrivateData(ref Guid name,uint size,IntPtr data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name,IntPtr unknown);
        [PreserveSig] int GetPrivateData(ref Guid name,ref uint size,IntPtr data);
        [PreserveSig] int GetParent(ref Guid iid,IntPtr parent);
        [PreserveSig] int EnumAdapters(uint adapter,IntPtr result);
        [PreserveSig] int MakeWindowAssociation(IntPtr window,uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr window);
        [PreserveSig] int CreateSwapChain(IntPtr device,IntPtr desc,IntPtr result);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module,IntPtr result);
        [PreserveSig] int EnumAdapters1(uint adapter,[MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 result);
        [PreserveSig] int IsCurrent();
    }
    [ComImport, Guid("29038F61-3839-4626-91FD-086879011A05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1 {
        [PreserveSig] int SetPrivateData(ref Guid name,uint size,IntPtr data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name,IntPtr unknown);
        [PreserveSig] int GetPrivateData(ref Guid name,ref uint size,IntPtr data);
        [PreserveSig] int GetParent(ref Guid iid,IntPtr parent);
        [PreserveSig] int EnumOutputs(uint output,IntPtr result);
        [PreserveSig] int GetDesc(IntPtr desc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid name,IntPtr version);
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);
    }
    static AdapterDesc1 SelectAdapter(string model) {
        Guid iid=typeof(IDXGIFactory1).GUID;
        IDXGIFactory1 factory;
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid,out factory));
        var names=new List<string>();
        AdapterDesc1 found=new AdapterDesc1(); bool matched=false;
        try {
            for(uint i=0;;i++) {
                IDXGIAdapter1 adapter;
                int hr=factory.EnumAdapters1(i,out adapter);
                if(unchecked((uint)hr)==0x887A0002U) break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(hr);
                try {
                    AdapterDesc1 desc; Marshal.ThrowExceptionForHR(adapter.GetDesc1(out desc));
                    names.Add(desc.Description);
                    if ((desc.Flags & 2)==0 && desc.Description.IndexOf(model,StringComparison.OrdinalIgnoreCase)>=0) {
                        if (matched) throw new Exception("Multiple adapters match '" + model + "'. Specify a unique GPU description.");
                        found=desc; matched=true;
                    }
                } finally { Marshal.ReleaseComObject(adapter); }
            }
        } finally { Marshal.ReleaseComObject(factory); }
        if(!matched) throw new Exception("GPU '" + model + "' not found. Detected: " + string.Join("; ",names));
        return found;
    }
    static string LuidPrefix(Luid l) { return string.Format(Invariant,"luid_0x{0:x8}_0x{1:x8}_",unchecked((uint)l.HighPart),l.LowPart); }

    interface IGpuMetric : IDisposable {
        string AdapterName { get; }
        double Sample();
    }

    // Read-only fallback using the AMD display driver's public ADL API.
    // PMLOG activity sensor index 19 is GPU activity percentage.
    sealed class AmdCounter : IGpuMetric {
        IntPtr context;
        int index;
        public string AdapterName { get; private set; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate IntPtr Allocator(int bytes);
        static readonly Allocator Alloc = delegate(int bytes) { return Marshal.AllocHGlobal(bytes); };

        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Ansi)]
        struct AdlAdapter {
            public int size, index;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string udid;
            public int bus, device, function, vendor;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string display;
            public int present, exists;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string driver;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string driverExt;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string pnp;
            public int osDisplay;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Sensor { public int supported,value; }
        [StructLayout(LayoutKind.Sequential)]
        struct Output {
            public int size;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=256)] public Sensor[] sensors;
        }
        const string AdlDll = "atiadlxx.dll";
        [DllImport(AdlDll,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int ADL2_Main_Control_Create(Allocator allocator,int connected,out IntPtr context);
        [DllImport(AdlDll,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int ADL2_Main_Control_Destroy(IntPtr context);
        [DllImport(AdlDll,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context,out int count);
        [DllImport(AdlDll,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context,IntPtr list,int bytes);
        [DllImport(AdlDll,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int ADL2_New_QueryPMLogData_Get(IntPtr context,int index,ref Output output);
        static void Check(int code,string action) { if(code!=0) throw new Exception(action + " returned ADL " + code); }
        public AmdCounter(string model) {
            try {
                Check(ADL2_Main_Control_Create(Alloc,1,out context),"initialize driver");
                int count; Check(ADL2_Adapter_NumberOfAdapters_Get(context,out count),"enumerate AMD adapters");
                if(count<1 || count>128) throw new Exception("No AMD adapters available (count " + count + ").");
                int stride=Marshal.SizeOf(typeof(AdlAdapter)), bytes=checked(stride*count);
                IntPtr list=Marshal.AllocHGlobal(bytes);
                try {
                    Marshal.Copy(new byte[bytes],0,list,bytes);
                    for(int i=0;i<count;i++) Marshal.WriteInt32(list,i*stride,stride);
                    Check(ADL2_Adapter_AdapterInfo_Get(context,list,bytes),"read AMD adapter descriptions");
                    bool matched=false; AdlAdapter chosen=new AdlAdapter();
                    for(int i=0;i<count;i++) {
                        var a=(AdlAdapter)Marshal.PtrToStructure(IntPtr.Add(list,i*stride),typeof(AdlAdapter));
                        if(a.name==null || a.name.IndexOf(model,StringComparison.OrdinalIgnoreCase)<0) continue;
                        if(matched && (chosen.bus!=a.bus || chosen.device!=a.device || chosen.function!=a.function))
                            throw new Exception("Several physical AMD adapters match '"+model+"'.");
                        if(!matched) { chosen=a; matched=true; }
                    }
                    if(!matched) throw new Exception("AMD adapter '"+model+"' not found.");
                    index=chosen.index; AdapterName=chosen.name+" (AMD ADL)";
                } finally { Marshal.FreeHGlobal(list); }
                Sample(); // prove this driver's sensor is supported before selecting it
            } catch { Dispose(); throw; }
        }
        public double Sample() {
            var output=new Output { size=Marshal.SizeOf(typeof(Output)), sensors=new Sensor[256] };
            Check(ADL2_New_QueryPMLogData_Get(context,index,ref output),"read GPU activity");
            var sensor=output.sensors[19];
            if(sensor.supported==0 || sensor.value<0 || sensor.value>100)
                throw new Exception("AMD PMLOG GPU activity sensor unavailable.");
            return sensor.value;
        }
        public void Dispose() {
            if(context!=IntPtr.Zero) { ADL2_Main_Control_Destroy(context); context=IntPtr.Zero; }
        }
    }
    sealed class GpuCounter : IGpuMetric {
        IntPtr query,counter;
        readonly string luid;
        public string AdapterName { get; private set; }
        public GpuCounter(string adapter) {
            var selected=SelectAdapter(adapter);
            AdapterName=selected.Description + " (Windows GPU Engine)";
            luid=LuidPrefix(selected.AdapterLuid);
            try {
                Check(PdhOpenQuery(null,IntPtr.Zero,out query),"open GPU performance query");
                uint status=PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out counter); if(status!=0) { Check(PdhAddCounter(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out counter),"add GPU Engine counter (English lookup also failed: 0x"+status.ToString("X8")+")"); }
                Check(PdhCollectQueryData(query),"initial GPU sample");
            } catch { Dispose(); throw; }
        }
        public double Sample() {
            Check(PdhCollectQueryData(query),"collect GPU counters");
            uint bytes=0, count=0;
            uint rc=PdhGetFormattedCounterArray(counter,0x00000200,ref bytes,ref count,IntPtr.Zero);
            if(rc==0 && count==0) return 0;
            if(rc!=0x800007D2) Check(rc,"size GPU counter array");
            for (int retry=0;retry<3;retry++) {
                IntPtr buffer=Marshal.AllocHGlobal(checked((int)bytes));
                try {
                    rc=PdhGetFormattedCounterArray(counter,0x00000200,ref bytes,ref count,buffer);
                    if(rc==0x800007D2) continue; // process instance list grew; retry
                    Check(rc,"read GPU counter array");
                    var engines=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
                    int stride=Marshal.SizeOf(typeof(CounterItem));
                    for(uint i=0;i<count;i++) {
                        var item=(CounterItem)Marshal.PtrToStructure(IntPtr.Add(buffer,checked((int)i*stride)),typeof(CounterItem));
                        if(item.status==0 || item.status==1)
                            Accumulate(engines,Marshal.PtrToStringUni(item.name) ?? "",luid,item.value);
                    }
                    return Busiest(engines);
                } finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new Exception("GPU counter list changed repeatedly.");
        }
        public void Dispose() { if(query!=IntPtr.Zero) { PdhCloseQuery(query); query=IntPtr.Zero; } }
        static void Check(uint rc,string action) { if(rc!=0) throw new Exception(action + " failed (PDH 0x" + rc.ToString("X8",Invariant) + ")."); }
        [StructLayout(LayoutKind.Sequential)] struct CounterItem { public IntPtr name; public uint status; public double value; }
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhOpenQueryW")] static extern uint PdhOpenQuery(string source,IntPtr data,out IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhAddEnglishCounterW")] static extern uint PdhAddEnglishCounter(IntPtr query,string path,IntPtr data,out IntPtr counter);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhAddCounterW")] static extern uint PdhAddCounter(IntPtr query,string path,IntPtr data,out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhGetFormattedCounterArrayW")] static extern uint PdhGetFormattedCounterArray(IntPtr counter,uint format,ref uint bytes,ref uint count,IntPtr items);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    }
}






