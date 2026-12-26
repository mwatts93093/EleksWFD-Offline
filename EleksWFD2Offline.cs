// Independent WFD2 monitor transport. Uses only a caller-selected private LAN IP.
// No vendor binaries, cloud APIs, login, discovery, updater or firmware commands.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.ServiceProcess;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static class Wfd2Program {
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static Uri Endpoint(string text) {
        IPAddress ip;
        if(String.IsNullOrEmpty(text) || !IPAddress.TryParse(text,out ip) || ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork || ip.ToString()!=text)
            throw new ArgumentException("Specify the verified clock's literal private IPv4 address with --ip.");
        byte[] b=ip.GetAddressBytes();
        if(!(b[0]==10 || (b[0]==172 && b[1]>=16 && b[1]<=31) || (b[0]==192 && b[1]==168))) throw new ArgumentException("Only private RFC1918 IPv4 addresses are permitted.");
        return new Uri("ws://"+ip.ToString()+"/ws");
    }
    static string Percent(double x) {
        if(Double.IsNaN(x)||Double.IsInfinity(x))throw new ArgumentException("Invalid hardware metric.");
        return ((int)Math.Round(Math.Max(0,Math.Min(100,x)))).ToString(Inv);
    }
    static string NormalizeName(string name,string fallback) {
        if(String.IsNullOrWhiteSpace(name))return fallback;
        name=name.Trim().Replace(" (Windows GPU Engine)","").Replace(" (AMD ADL)","");
        if(name.Length>96)name=name.Substring(0,96);
        return name;
    }
    static string CpuName() {
        try{return NormalizeName(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string,"CPU");}
        catch{return "CPU";}
    }
    // Observed stock EM NEXUS 26.1116.02 text protocol: percentages are whole
    // number strings, names are strings; EM_API is the number 101.
    static string Encode(Program.Reading r,string cpuName,string gpuName) {
        return Json.Serialize(new Dictionary<string,object>{{"EM_API",101},{"EM_SYS_DATA4",NormalizeName(cpuName,"CPU")},{"EM_SYS_DATA5",NormalizeName(gpuName,"GPU")},{"EM_SYS_DATA1",Percent(r.Cpu)},{"EM_SYS_DATA2",Percent(r.Gpu)},{"EM_SYS_DATA3",Percent(r.Ram)}});
    }
    // The stock WFD2 web UI's explicit "sync local time" command, captured
    // from firmware v2.3.06. NTP_ONOFF is zero and the UI sends NTP_UTC=8
    // alongside the browser's LOCAL calendar fields. Preserve that exact
    // manual-mode wire format, rather than guessing at timezone semantics.
    static string EncodeClockTime(DateTimeOffset local) {
        return Json.Serialize(new Dictionary<string,object>{
            {"EM_API",35},{"NTP_ONOFF",0},{"NTP_UTC",8},
            {"SYNC_DATA",local.Day},{"SYNC_HOUR",local.Hour},{"SYNC_MINUTE",local.Minute},
            {"SYNC_MONTH",local.Month},{"SYNC_SECOND",local.Second},
            {"SYNC_WDAY",(int)local.DayOfWeek},{"SYNC_YEAR",local.Year}
        });
    }
    static void SelfTest() {
        var fields=Json.DeserializeObject(Encode(new Program.Reading(25,50,75),"Test CPU","AMD Radeon Test GPU")) as Dictionary<string,object>;
        if(fields==null||fields.Count!=6||Convert.ToInt32(fields["EM_API"],Inv)!=101||(string)fields["EM_SYS_DATA1"]!="25"||(string)fields["EM_SYS_DATA2"]!="50"||(string)fields["EM_SYS_DATA3"]!="75"||(string)fields["EM_SYS_DATA4"]!="Test CPU"||(string)fields["EM_SYS_DATA5"]!="AMD Radeon Test GPU")throw new Exception("WFD2 JSON encoding failed.");
        if(Percent(-5)!="0" || Percent(101)!="100" || Percent(49.6)!="50")throw new Exception("Metric clamping failed.");
        var t=Json.DeserializeObject(EncodeClockTime(new DateTimeOffset(2026,12,25,20,13,42,TimeSpan.FromHours(-6)))) as Dictionary<string,object>;
        if(t==null||t.Count!=10||Convert.ToInt32(t["EM_API"])!=35||Convert.ToInt32(t["NTP_ONOFF"])!=0||Convert.ToInt32(t["NTP_UTC"])!=8||Convert.ToInt32(t["SYNC_DATA"])!=25||Convert.ToInt32(t["SYNC_HOUR"])!=20||Convert.ToInt32(t["SYNC_MINUTE"])!=13||Convert.ToInt32(t["SYNC_MONTH"])!=12||Convert.ToInt32(t["SYNC_SECOND"])!=42||Convert.ToInt32(t["SYNC_WDAY"])!=5||Convert.ToInt32(t["SYNC_YEAR"])!=2026)
            throw new Exception("Manual local time encoding failed.");
        // The UI transmits local wall time, not UTC. Ensure a midnight/DST
        // offset date is not shifted before encoding.
        var summer=Json.DeserializeObject(EncodeClockTime(new DateTimeOffset(2026,7,1,0,1,2,TimeSpan.FromHours(-5)))) as Dictionary<string,object>;
        if(Convert.ToInt32(summer["SYNC_DATA"])!=1||Convert.ToInt32(summer["SYNC_HOUR"])!=0||Convert.ToInt32(summer["SYNC_WDAY"])!=3)throw new Exception("Local/DST time encoding failed.");
        if(Endpoint("192.168.1.50").AbsoluteUri!="ws://192.168.1.50/ws")throw new Exception("Local endpoint validation failed.");
        foreach(string invalid in new string[]{"8.8.8.8","eleksmaker.com","192.168.1.50:80","127.0.0.1","::1","192.168.1.50/other"}) {
            bool rejected=false;try{Endpoint(invalid);}catch(ArgumentException){rejected=true;}if(!rejected)throw new Exception("Unsafe destination accepted: "+invalid);
        }
        Console.WriteLine("PASS: WFD2 EM_API 101 telemetry, EM_API 35 local calendar time, DST/local-date handling, metric bounds and LAN-only destination validation.");
    }
    static ClientWebSocket Connect(Uri endpoint) {
        var ws=new ClientWebSocket();
        try {
            ws.Options.Proxy=new WebProxy();
            ws.Options.KeepAliveInterval=TimeSpan.FromSeconds(20);
            ws.Options.SetRequestHeader("Origin","http://"+endpoint.Host);
            using(var cts=new CancellationTokenSource(7000))ws.ConnectAsync(endpoint,cts.Token).GetAwaiter().GetResult();
            return ws;
        }catch{ws.Dispose();throw;}
    }
    static void Send(ClientWebSocket ws,string payload) {
        var bytes=Encoding.UTF8.GetBytes(payload);
        using(var cts=new CancellationTokenSource(4000))ws.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,cts.Token).GetAwaiter().GetResult();
    }
    static void Close(ClientWebSocket ws) {
        try{if(ws.State==WebSocketState.Open)using(var cts=new CancellationTokenSource(1000))ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",cts.Token).GetAwaiter().GetResult();}catch{}
    }
    // Discard unsolicited messages, including any configuration or credentials.
    sealed class ReceiveDrain : IDisposable {
        readonly ClientWebSocket ws;
        readonly CancellationTokenSource cancel=new CancellationTokenSource();
        readonly Thread worker;
        public ReceiveDrain(ClientWebSocket socket) {
            ws=socket;worker=new Thread(Read);worker.IsBackground=true;worker.Start();
        }
        void Read() {
            try {
                byte[] buffer=new byte[4096];
                while(!cancel.IsCancellationRequested && ws.State==WebSocketState.Open) {
                    var r=ws.ReceiveAsync(new ArraySegment<byte>(buffer),cancel.Token).GetAwaiter().GetResult();
                    if(r.MessageType==WebSocketMessageType.Close)break;
                }
            }catch{}finally{if(!cancel.IsCancellationRequested)try{ws.Abort();}catch{}}
        }
        public void Dispose() {
            cancel.Cancel();try{ws.Abort();}catch{}
            if(worker.Join(2000))cancel.Dispose();
        }
    }
    static string Describe(Program.Reading r) {
        return String.Format(Inv,"CPU {0:F1}% | GPU {1:F1}% | RAM {2:F1}% | sent EM_API 101",r.Cpu,r.Gpu,r.Ram);
    }
    static void SendClockTime(ClientWebSocket ws,DateTimeOffset local,Action<string> log) {
        Send(ws,EncodeClockTime(local));
        log("Sent local time via EM_API 35 (manual mode; clock NTP off): "+local.ToString("yyyy-MM-dd HH:mm:ss zzz",Inv)+". Display confirmation required.");
    }
    static void Monitor(Uri endpoint,string gpu,string backend,int interval,int clockSyncMinutes,ManualResetEvent stop,Action<string> log,bool once,bool service) {
        DateTimeOffset? lastClockSync=null;
        do {
            if(stop.WaitOne(0))break;
            try {
                using(var metrics=new Program.Metrics(gpu,backend)) {
                    if(stop.WaitOne(1200))break;
                    string cpu=CpuName();
                    log("Adapter: "+metrics.AdapterName);
                    using(var ws=Connect(endpoint)) {
                        log("PASS: WebSocket connected to "+endpoint.AbsoluteUri);
                        if(once) {
                            Program.Reading r=metrics.Sample();Send(ws,Encode(r,cpu,metrics.AdapterName));
                            log(Describe(r));stop.WaitOne(interval);Close(ws);return;
                        }
                        using(var drain=new ReceiveDrain(ws)) {
                            bool first=true;DateTime nextLog=DateTime.MinValue;
                            while(!stop.WaitOne(0)) {
                                if(ws.State!=WebSocketState.Open)throw new IOException("Clock WebSocket disconnected.");
                                if(clockSyncMinutes>0) {
                                    var local=DateTimeOffset.Now;
                                    bool due=!lastClockSync.HasValue;
                                    if(lastClockSync.HasValue) {
                                        var elapsed=local.UtcDateTime-lastClockSync.Value.UtcDateTime;
                                        // Also correct after a local timezone/DST change or a
                                        // substantive backward correction of the host clock.
                                        due=local.Offset!=lastClockSync.Value.Offset||elapsed<TimeSpan.FromMinutes(-1)||elapsed>=TimeSpan.FromMinutes(clockSyncMinutes)||(first&&elapsed>=TimeSpan.FromMinutes(10));
                                    }
                                    if(due) {
                                        SendClockTime(ws,local,log);
                                        lastClockSync=local;
                                    }
                                }
                                Program.Reading r=metrics.Sample();Send(ws,Encode(r,cpu,metrics.AdapterName));
                                if(first && service)log("SERVICE_READY pid="+Process.GetCurrentProcess().Id+" | "+Describe(r));
                                if(!service || DateTime.UtcNow>=nextLog) {
                                    log(Describe(r));nextLog=DateTime.UtcNow.AddMinutes(1);
                                }
                                first=false;
                                if(stop.WaitOne(interval))break;
                            }
                            Close(ws);
                        }
                    }
                }
            }catch(Exception ex) {
                if(once)throw;
                if(!stop.WaitOne(0))log("Connection/sampling failed; reconnect in 8 seconds: "+ex.GetType().Name+" (0x"+ex.HResult.ToString("X8",Inv)+")");
                if(!service&&!stop.WaitOne(0))log(ex.Message);
                if(stop.WaitOne(8000))break;
            }
        }while(!stop.WaitOne(0));
    }
    sealed class Wfd2Service : ServiceBase {
        readonly Uri endpoint;readonly string gpu,backend;readonly int interval,clockSyncMinutes;
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        Thread worker;
        public Wfd2Service(Uri ep,string adapter,string gpuBackend,int delay,int syncMinutes) {
            ServiceName="EleksWFD2Offline";CanStop=true;AutoLog=false;endpoint=ep;gpu=adapter;backend=gpuBackend;interval=delay;clockSyncMinutes=syncMinutes;
        }
        static void Log(string message) {
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"EleksWFD2Offline");
            string path=Path.Combine(dir,"monitor.log");
            try {
                if(File.Exists(path)&&new FileInfo(path).Length>1048576) {
                    string old=path+".previous";
                    if(File.Exists(old))File.Delete(old);
                    File.Move(path,old);
                }
                File.AppendAllText(path,DateTime.UtcNow.ToString("o",Inv)+" "+message+Environment.NewLine);
            }catch{}
        }
        protected override void OnStart(string[] args) {
            stop.Reset();
            worker=new Thread(delegate(){Log("Service started; target "+endpoint.AbsoluteUri);Monitor(endpoint,gpu,backend,interval,clockSyncMinutes,stop,Log,false,true);Log("Service stopped.");});
            worker.IsBackground=true;worker.Start();
        }
        protected override void OnStop() {
            stop.Set();
            if(worker!=null)worker.Join(15000);
        }
    }
    static int Main(string[] args) {
        try {
            if(args.Length==1 && args[0]=="--self-test"){SelfTest();return 0;}
            if(args.Length==0)throw new ArgumentException("Use --demo|--once|--run|--service|--sync-clock --ip CLOCK_IP [--gpu RX 9070 XT] [--gpu-backend auto|adl|pdh] [--interval 1500] [--clock-sync-minutes 360], or --gpu-probe.");
            string mode=args[0],ip=null,gpu="RX 9070 XT",backend="auto";int interval=1500,clockSyncMinutes=0;
            for(int i=1;i<args.Length;i++) {if(args[i]=="--ip"&&i+1<args.Length)ip=args[++i];else if(args[i]=="--gpu"&&i+1<args.Length)gpu=args[++i];else if(args[i]=="--gpu-backend"&&i+1<args.Length)backend=args[++i].ToLowerInvariant();else if(args[i]=="--interval"&&i+1<args.Length)interval=Int32.Parse(args[++i],Inv);else if(args[i]=="--clock-sync-minutes"&&i+1<args.Length)clockSyncMinutes=Int32.Parse(args[++i],Inv);else throw new ArgumentException("Unknown argument: "+args[i]);}
            if(backend!="auto"&&backend!="adl"&&backend!="pdh")throw new ArgumentException("GPU backend must be auto, adl or pdh.");
            if(mode!="--demo"&&mode!="--once"&&mode!="--run"&&mode!="--service"&&mode!="--sync-clock"&&mode!="--gpu-probe")throw new ArgumentException("Supported modes: --demo, --once, --run, --service, --sync-clock, --gpu-probe, --self-test.");
            if(interval<1000||interval>30000)throw new ArgumentException("Interval must be 1000 to 30000 ms.");
            if(clockSyncMinutes!=0&&(clockSyncMinutes<60||clockSyncMinutes>1440))throw new ArgumentException("Clock sync interval must be 0 (off) or 60-1440 minutes.");
            if(clockSyncMinutes!=0&&mode!="--run"&&mode!="--service")throw new ArgumentException("Periodic clock sync is only supported with --run or --service.");
            if(mode=="--gpu-probe"){
                // No WebSocket or clock access. Compare native AMD and PDH
                // over the same measurement windows instead of a single sample.
                Program.Metrics adl=null,pdh=null;
                try {
                    try{adl=new Program.Metrics(gpu,"adl");Console.WriteLine(adl.AdapterName);}catch(Exception e){Console.WriteLine("ADL unavailable: "+e.Message);}
                    try{pdh=new Program.Metrics(gpu,"pdh");Console.WriteLine(pdh.AdapterName);}catch(Exception e){Console.WriteLine("PDH unavailable: "+e.Message);}
                    if(adl==null&&pdh==null)return 1;
                    for(int i=0;i<5;i++){
                        Thread.Sleep(interval);
                        string a="n/a",p="n/a";
                        try{if(adl!=null)a=adl.Sample().Gpu.ToString("F1",Inv)+"%";}catch(Exception e){a="error: "+e.Message;}
                        try{if(pdh!=null)p=pdh.Sample().Gpu.ToString("F1",Inv)+"%";}catch(Exception e){p="error: "+e.Message;}
                        Console.WriteLine("Sample "+(i+1)+": AMD ADL "+a+" | Windows PDH "+p);
                    }
                    return 0;
                }finally{if(adl!=null)adl.Dispose();if(pdh!=null)pdh.Dispose();}
            }
            Uri endpoint=Endpoint(ip);Console.WriteLine("Target: "+endpoint.AbsoluteUri+ " (local only)");
            if(mode=="--service"){using(var service=new Wfd2Service(endpoint,gpu,backend,interval,clockSyncMinutes))ServiceBase.Run(service);return 0;}
            if(mode=="--sync-clock"){
                Console.WriteLine("One-time manual clock set from Windows local time. This command requests device NTP off; it does not modify Windows time settings.");
                using(var ws=Connect(endpoint)){
                    SendClockTime(ws,DateTimeOffset.Now,Console.WriteLine);
                    Thread.Sleep(1200);Close(ws);
                }
                return 0;
            }
            if(mode=="--demo") {
                Console.WriteLine("Fixed demonstration: CPU=25%, GPU=50%, RAM=75% (not live readings). Watch the three bars for six seconds.");
                using(var ws=Connect(endpoint)){
                    Console.WriteLine("PASS: WebSocket connected.");
                    string payload=Encode(new Program.Reading(25,50,75),"CPU TEST","GPU TEST");
                    for(int i=0;i<4;i++){Send(ws,payload);Console.WriteLine("PASS: sent EM_API 101 test "+(i+1)+"/4");Thread.Sleep(1500);}
                    Close(ws);
                }
                Console.WriteLine("Transmission completed. Physical display confirmation required.");return 0;
            }
            using(var stop=new ManualResetEvent(false)) {
                Console.CancelKeyPress+=delegate(object sender,ConsoleCancelEventArgs e){e.Cancel=true;stop.Set();};
                Monitor(endpoint,gpu,backend,interval,clockSyncMinutes,stop,Console.WriteLine,mode=="--once",false);
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+": "+e.Message);return 1;}
    }
}
