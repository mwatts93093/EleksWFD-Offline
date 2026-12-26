// Independent WFD2 7x7 matrix renderer and local upload tool.
// Uses the stock web UI's observed animation packets; no firmware changes,
// DNS override, weather-provider requests, or vendor executable.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal static class Wfd2Matrix {
    const int MaxFrames=150, PackageFrames=50, Speed=3;
    const string Blank="00000000000000";
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer {MaxJsonLength=131072,RecursionLimit=32};
    static readonly string Cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"EleksWFD2Offline","weather","current.txt");
    static readonly string State=Path.Combine(Path.GetDirectoryName(Cache),"matrix-state.txt");
    static readonly string[] Conditions={"CLEAR","PART CLOUD","CLOUDY","RAIN","TSTORM","SNOW","ICE","FOG","HAZE","WINDY","WEATHER"};
    static readonly Dictionary<char,string[]> Font=new Dictionary<char,string[]> {
        {'0',new[]{"111","101","101","101","111"}},{'1',new[]{"010","110","010","010","111"}},
        {'2',new[]{"111","001","111","100","111"}},{'3',new[]{"111","001","111","001","111"}},
        {'4',new[]{"101","101","111","001","001"}},{'5',new[]{"111","100","111","001","111"}},
        {'6',new[]{"111","100","111","101","111"}},{'7',new[]{"111","001","010","010","010"}},
        {'8',new[]{"111","101","111","101","111"}},{'9',new[]{"111","101","111","001","111"}},
        {'-',new[]{"000","000","111","000","000"}},{'F',new[]{"111","100","110","100","100"}}
    };
    sealed class Animation {
        public List<string> Frames=new List<string>();
        public int Speed,On;
    }
    struct Observation {
        public int Fahrenheit;public string Condition;public DateTimeOffset Time;
    }
    static string Frame(params string[] rows) {
        if(rows.Length!=7)throw new FormatException("Expected 7 matrix rows.");
        var b=new StringBuilder();
        foreach(string row in rows) {
            if(row.Length!=7||!Regex.IsMatch(row,@"^[01]{7}$"))throw new FormatException("Expected seven binary pixels per row.");
            b.Append(Convert.ToInt32(row,2).ToString("X2",Inv));
        }
        return b.ToString();
    }
    static string Icon(string condition) {
        // Original 7x7 monochrome glyphs: the small matrix cannot faithfully
        // encode every NWS condition; related conditions share simple icons.
        switch(condition) {
            case "CLEAR":return Frame("1001001","0100010","0011100","1011101","0011100","0100010","1001001");
            case "PART CLOUD":return Frame("0101000","0011000","0100110","0001001","0010001","0011110","0000000");
            case "CLOUDY":return Frame("0000000","0011000","0100110","1000001","1000001","0111110","0000000");
            case "RAIN":return Frame("0011000","0100110","1000001","0111110","0010100","0101000","1010100");
            case "TSTORM":return Frame("0011000","0100110","1000001","0111110","0001100","0011000","0001000");
            case "SNOW":case "ICE":return Frame("1001001","0101010","0011100","1111111","0011100","0101010","1001001");
            case "FOG":case "HAZE":return Frame("0000000","1111000","0000111","0111110","1110000","0001111","0000000");
            case "WINDY":return Frame("0011100","0000010","1111100","0000000","1111110","0000001","0011110");
            default:return Frame("0011100","0100010","0000010","0000100","0001000","0000000","0001000");
        }
    }
    static void Repeat(List<string> frames,string frame,int count){for(int i=0;i<count;i++)frames.Add(frame);}
    static string TextWindow(string text,int left) {
        int width=text.Length*4-1;
        string[] rows=new string[7];rows[0]=rows[6]="0000000";
        for(int y=0;y<5;y++){
            var line=new StringBuilder();
            for(int x=0;x<7;x++) {
                int col=left+x;char v='0';
                if(col>=0&&col<width&&col%4<3)v=Font[text[col/4]][y][col%4];
                line.Append(v);
            }
            rows[y+1]=line.ToString();
        }
        return Frame(rows);
    }
    static Animation WeatherAnimation(Observation obs) {
        if(obs.Fahrenheit < -130 || obs.Fahrenheit > 149 || Array.IndexOf(Conditions,obs.Condition)<0)throw new FormatException("Weather value outside supported range.");
        var a=new Animation { Speed=Speed,On=1 };
        string number=obs.Fahrenheit.ToString(Inv);
        int width=number.Length*4-1;
        if(width<=7)Repeat(a.Frames,TextWindow(number,-(7-width)/2),5);
        else {
            // Scroll a signed or 3-digit number without truncating it.
            for(int x=-7;x<=width;x++)a.Frames.Add(TextWindow(number,x));
        }
        // Degree symbol and F are a separate readable tile.
        Repeat(a.Frames,Frame("1100000","1101110","0001000","0001100","0001000","0001000","0000000"),2);
        Repeat(a.Frames,Icon(obs.Condition),5);
        a.Frames.Add(Blank);
        return a;
    }
    static Observation ReadCache(string path,DateTimeOffset now) {
        if(!File.Exists(path)||new FileInfo(path).Length>512)throw new IOException("NOAA cache missing or oversized: "+path);
        var lines=File.ReadAllLines(path);
        DateTimeOffset when;
        if(lines.Length!=3||lines[0]!="EWFD1"||!DateTimeOffset.TryParseExact(lines[1],"o",Inv,DateTimeStyles.None,out when)||when>now.AddMinutes(10)||when<now.AddHours(-2))
            throw new FormatException("Missing, malformed or stale NOAA observation; no matrix write.");
        var m=Regex.Match(lines[2],@"^(-?\d{1,3})F ([A-Z ]{1,12})$");
        int temp;
        if(!m.Success||!Int32.TryParse(m.Groups[1].Value,NumberStyles.Integer,Inv,out temp)||temp < -130||temp > 149||Array.IndexOf(Conditions,m.Groups[2].Value)<0)
            throw new FormatException("Invalid NOAA temperature or condition.");
        return new Observation{Fahrenheit=temp,Condition=m.Groups[2].Value,Time=when};
    }
    static Animation StaleAnimation() {
        var a=new Animation{Speed=Speed,On=1};
        Repeat(a.Frames,TextWindow("--",0),5);Repeat(a.Frames,Icon("WEATHER"),4);
        return a;
    }
    static bool SkipUpdate(string path,string ip,string signature,DateTimeOffset now) {
        if(!File.Exists(path))return false;
        if(new FileInfo(path).Length>512)throw new FormatException("Invalid local matrix state size.");
        string[] lines=File.ReadAllLines(path);DateTimeOffset last;
        if(lines.Length!=4||lines[0]!="EWFD2M1"||lines[1]!=ip||!DateTimeOffset.TryParseExact(lines[2],"o",Inv,DateTimeStyles.None,out last))
            throw new FormatException("Invalid matrix state; do not overwrite it until inspected.");
        if(lines[3]==signature){Console.WriteLine("No rounded weather change; no animation write.");return true;}
        if(now-last<TimeSpan.FromMinutes(110)){
            Console.WriteLine("Matrix write rate limited (minimum 110 minutes between automatic uploads).");return true;
        }
        return false;
    }
    static void WriteState(string path,string ip,string signature,DateTimeOffset now) {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllLines(tmp,new[]{"EWFD2M1",ip,now.ToString("o",Inv),signature},Encoding.ASCII);
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    static bool ValidFrame(string value) {
        if(value==null||!Regex.IsMatch(value,@"^[0-7][0-9A-F](?:[0-7][0-9A-F]){6}$",RegexOptions.IgnoreCase))return false;
        return true;
    }
    static Dictionary<string,object> Export(Animation a) {
        if(a.Frames.Count<1||a.Frames.Count>MaxFrames||a.Speed<1||a.Speed>9||(a.On!=0&&a.On!=1))throw new FormatException("Invalid grid animation metadata.");
        var d=new Dictionary<string,object>{{"EM_API",36},{"GRID_FRAME",a.Frames.Count},{"GRID_SPEED",a.Speed},{"GRID_ONOFF",a.On}};
        for(int i=0;i<MaxFrames;i++){
            string frame=i<a.Frames.Count?a.Frames[i]:Blank;
            if(!ValidFrame(frame))throw new FormatException("Invalid matrix frame.");
            d.Add("F"+(i+1),frame.ToUpperInvariant());
        }
        return d;
    }
    static int Number(Dictionary<string,object> d,string key) {
        object value;
        if(!d.TryGetValue(key,out value)||value==null)throw new FormatException("Missing matrix field "+key);
        int v;if(!Int32.TryParse(Convert.ToString(value,Inv),NumberStyles.Integer,Inv,out v))throw new FormatException("Invalid matrix field "+key);
        return v;
    }
    static string Text(Dictionary<string,object> d,string key) {
        object value; return d.TryGetValue(key,out value)&&value!=null?Convert.ToString(value,Inv):"";
    }
    static Animation Import(Dictionary<string,object> d) {
        if(Number(d,"EM_API")!=36)throw new FormatException("Not a WFD2 animation export.");
        int count=Number(d,"GRID_FRAME");
        var a=new Animation{Speed=Number(d,"GRID_SPEED"),On=Number(d,"GRID_ONOFF")};
        if(count<1||count>MaxFrames)throw new FormatException("Invalid animation length.");
        for(int i=1;i<=count;i++){string f=Text(d,"F"+i);if(!ValidFrame(f))throw new FormatException("Invalid backup frame "+i);a.Frames.Add(f);}
        Export(a);return a;
    }
    static void Save(string path,Animation a) {
        // Never overwrite the owner's existing export or backup.
        byte[] data=Encoding.UTF8.GetBytes(Json.Serialize(Export(a)));
        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {f.Write(data,0,data.Length);f.Flush();}
    }
    static Animation Load(string path) {
        if(!File.Exists(path)||new FileInfo(path).Length>64*1024)throw new IOException("Missing or oversized grid backup.");
        return Import(Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(path)));
    }
    static List<string> Packets(Animation a) {
        var exported=Export(a);var packets=new List<string>();
        for(int i=0;i<3;i++){
            var p=new Dictionary<string,object>{{"EM_API",36},{"PACKAGE",i+1},{"GRID_FRAME",a.Frames.Count},{"GRID_SPEED",a.Speed}};
            for(int j=1;j<=PackageFrames;j++)p.Add("F"+j,exported["F"+(i*PackageFrames+j)]);
            packets.Add(Json.Serialize(p));
        }
        packets.Add(Json.Serialize(new Dictionary<string,object>{{"EM_API",37},{"GRID_ONOFF",a.On}}));
        return packets;
    }
    static Uri Endpoint(string text) {
        IPAddress ip;
        if(!IPAddress.TryParse(text,out ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||ip.ToString()!=text)throw new ArgumentException("Specify a literal clock private IPv4 address.");
        byte[] b=ip.GetAddressBytes();
        if(!(b[0]==10||(b[0]==172&&b[1]>=16&&b[1]<=31)||(b[0]==192&&b[1]==168)))throw new ArgumentException("Only private IPv4 clock addresses are permitted.");
        return new Uri("ws://"+ip+"/ws");
    }
    static ClientWebSocket Connect(Uri uri) {
        var ws=new ClientWebSocket();
        try{ws.Options.Proxy=new WebProxy();ws.Options.SetRequestHeader("Origin","http://"+uri.Host);
            using(var c=new CancellationTokenSource(7000))ws.ConnectAsync(uri,c.Token).GetAwaiter().GetResult();return ws;
        }catch{ws.Dispose();throw;}
    }
    static void Send(ClientWebSocket ws,string s) {
        using(var c=new CancellationTokenSource(4000))ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(s)),WebSocketMessageType.Text,true,c.Token).GetAwaiter().GetResult();
    }
    static Dictionary<string,object> Receive(ClientWebSocket ws,CancellationToken token) {
        using(var data=new MemoryStream()){
            byte[] buf=new byte[4096];
            WebSocketReceiveResult r;
            do{
                r=ws.ReceiveAsync(new ArraySegment<byte>(buf),token).GetAwaiter().GetResult();
                if(r.MessageType==WebSocketMessageType.Close)throw new IOException("Clock closed the WebSocket.");
                if(data.Length+r.Count>131072)throw new IOException("Oversized clock reply.");
                data.Write(buf,0,r.Count);
            }while(!r.EndOfMessage);
            if(r.MessageType!=WebSocketMessageType.Text)return null;
            try{return Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(data.ToArray()));}catch{return null;}
        }
    }
    static void Close(ClientWebSocket ws) {
        try{if(ws.State==WebSocketState.Open)using(var c=new CancellationTokenSource(1000))ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",c.Token).GetAwaiter().GetResult();}catch{}
    }
    static Animation ReadOriginal(ClientWebSocket ws) {
        // Read only. The config response may contain a password/API key:
        // only the grid enabled flag is read, never serialize the config.
        int on=-1,count=-1,speed=-1;string[] frames=new string[MaxFrames];
        Send(ws,"{\"EM_API\":20}");
        using(var c=new CancellationTokenSource(7000)){
            for(int i=0;i<16;i++){
                var d=Receive(ws,c.Token);
                if(d==null||Text(d,"EM_API")!="21"||!d.ContainsKey("GRID_ONOFF"))continue;
                on=Number(d,"GRID_ONOFF");break;
            }
        }
        if(on!=0&&on!=1)throw new FormatException("Could not establish original grid on/off state.");
        Send(ws,"{\"EM_API\":21}");
        using(var c=new CancellationTokenSource(12000)){
            for(int i=0;i<24;i++){
                var d=Receive(ws,c.Token);
                if(d==null||Text(d,"EM_API")!="GRID_DATA")continue;
                int package=Number(d,"PACKAGE");
                if(package<1||package>3)throw new FormatException("Invalid stored grid package.");
                int n=Number(d,d.ContainsKey("SAVED_GRID_FRAME")?"SAVED_GRID_FRAME":"GRID_FRAME");
                int s=Number(d,d.ContainsKey("SAVED_GRID_SPEED")?"SAVED_GRID_SPEED":"GRID_SPEED");
                if(n<1||n>MaxFrames||s<1||s>9||(count!=-1&&count!=n)||(speed!=-1&&speed!=s))throw new FormatException("Unexpected saved grid metadata.");
                count=n;speed=s;
                int offset=(package-1)*PackageFrames;
                for(int j=0;j<Math.Min(PackageFrames,count-offset);j++){
                    string f=Text(d,"F"+(j+1));
                    if(!ValidFrame(f))throw new FormatException("Invalid saved grid frame.");
                    frames[offset+j]=f;
                }
                bool complete=true;for(int j=0;j<count;j++)if(frames[j]==null)complete=false;
                if(complete){
                    var a=new Animation{On=on,Speed=speed};
                    for(int j=0;j<count;j++)a.Frames.Add(frames[j]);
                    return a;
                }
            }
        }
        throw new IOException("Complete original animation could not be read; no upload performed.");
    }
    static void Upload(ClientWebSocket ws,Animation a) {
        var packets=Packets(a);
        for(int i=0;i<3;i++){Send(ws,packets[i]);Console.WriteLine("Sent animation package "+(i+1)+"/3");Thread.Sleep(i==2?300:100);}
        Send(ws,packets[3]);Thread.Sleep(500);
        Console.WriteLine("Matrix packets sent. Physical display confirmation required; no firmware change.");
    }
    static void Preview(Animation a) {
        string last=null;
        foreach(string f in a.Frames){
            if(f==last)continue;last=f;
            for(int y=0;y<7;y++)Console.WriteLine(Convert.ToString(Convert.ToInt32(f.Substring(y*2,2),16),2).PadLeft(7,'0').Replace('0','.').Replace('1','#'));
            Console.WriteLine();
        }
    }
    static void SelfTest() {
        if(Frame("1000001","0000000","0000000","0001000","0000000","0000000","1000001")!="41000008000041")throw new Exception("7-bit frame test failed.");
        var obs=new Observation{Fahrenheit=54,Condition="CLOUDY",Time=DateTimeOffset.UtcNow};
        var a=WeatherAnimation(obs);var p=Packets(a);
        if(p.Count!=4||a.Frames.Count!=13||Import(Export(a)).Frames.Count!=a.Frames.Count)throw new Exception("Animation test failed.");
        for(int i=0;i<3;i++){
            var d=Json.Deserialize<Dictionary<string,object>>(p[i]);
            if(d.Count!=54||Number(d,"EM_API")!=36||Number(d,"PACKAGE")!=i+1||Number(d,"GRID_FRAME")!=13||!ValidFrame(Text(d,"F50")))throw new Exception("Packet layout failed.");
        }
        if(Text(Json.Deserialize<Dictionary<string,object>>(p[2]),"F50")!=Blank)throw new Exception("Padding failed.");
        foreach(int temp in new[]{-130,-5,0,54,105,149})foreach(string condition in Conditions)Packets(WeatherAnimation(new Observation{Fahrenheit=temp,Condition=condition}));
        string file=Path.Combine(Path.GetTempPath(),"wfd2-matrix-"+Guid.NewGuid().ToString("N")+".json");
        try{
            Save(file,a);if(Load(file).Frames[0]!=a.Frames[0])throw new Exception("Backup round trip failed.");
            bool refused=false;try{Save(file,a);}catch(IOException){refused=true;}if(!refused)throw new Exception("Backup overwrite was not prevented.");
        }finally{if(File.Exists(file))File.Delete(file);}
        string cache=Path.Combine(Path.GetTempPath(),"wfd2-matrix-cache-"+Guid.NewGuid().ToString("N")+".txt"),state=cache+".state";
        try{
            var now=DateTimeOffset.UtcNow;
            File.WriteAllLines(cache,new[]{"EWFD1",now.AddMinutes(-10).ToString("o",Inv),"-5F SNOW"});
            if(ReadCache(cache,now).Fahrenheit!=-5)throw new Exception("Cache parsing failed.");
            bool rejected=false;try{ReadCache(cache,now.AddHours(3));}catch(FormatException){rejected=true;}
            if(!rejected)throw new Exception("Stale observation accepted.");
            WriteState(state,"192.168.1.50","54F CLOUDY",now);
            if(!SkipUpdate(state,"192.168.1.50","54F CLOUDY",now.AddHours(3))||!SkipUpdate(state,"192.168.1.50","55F CLOUDY",now.AddMinutes(60))||SkipUpdate(state,"192.168.1.50","55F CLOUDY",now.AddHours(2)))throw new Exception("Write throttle/de-duplication failed.");
        }finally{if(File.Exists(cache))File.Delete(cache);if(File.Exists(state))File.Delete(state);}
        Console.WriteLine("PASS: 7x7 bit order, signed/three-digit temperatures, weather glyphs, three 50-frame packets, padding, backup, stale cache and rate limiting.");
    }
    static int Main(string[] args) {
        try{
            if(args.Length==1&&args[0]=="--self-test"){SelfTest();return 0;}
            if(args.Length==0)throw new ArgumentException("Use --preview, --export-demo --output FILE, --backup|--demo|--restore|--weather|--weather-if-changed --ip CLOCK_IP --backup-file FILE.");
            string mode=args[0],ip=null,backup=null,output=null,animationFile=null;
            for(int i=1;i<args.Length;i++){
                if(args[i]=="--ip"&&i+1<args.Length)ip=args[++i];
                else if(args[i]=="--backup-file"&&i+1<args.Length)backup=args[++i];
                else if(args[i]=="--output"&&i+1<args.Length)output=args[++i];
                else if(args[i]=="--animation-file"&&i+1<args.Length)animationFile=args[++i];
                else throw new ArgumentException("Unknown or incomplete argument: "+args[i]);
            }
            var sample=new Observation{Fahrenheit=54,Condition="CLOUDY",Time=DateTimeOffset.UtcNow};
            if(mode=="--preview"){Console.WriteLine("Demo: 54 F, cloudy (# = lit pixel)");Preview(WeatherAnimation(sample));return 0;}
            if(mode=="--export-demo"){if(String.IsNullOrWhiteSpace(output))throw new ArgumentException("Specify a new --output JSON file.");Save(output,WeatherAnimation(sample));Console.WriteLine("Demo animation export: "+Path.GetFullPath(output));return 0;}
            if(mode=="--validate-backup"){var saved=Load(backup);Console.WriteLine("PASS: original grid backup contains "+saved.Frames.Count+" valid frames, on="+saved.On+", speed="+saved.Speed);return 0;}
            if(mode!="--backup"&&mode!="--demo"&&mode!="--restore"&&mode!="--weather"&&mode!="--weather-if-changed"&&mode!="--apply-animation")throw new ArgumentException("Unknown mode.");
            var endpoint=Endpoint(ip);
            if(String.IsNullOrWhiteSpace(backup))throw new ArgumentException("Specify --backup-file to preserve the original grid animation.");
            if(mode=="--backup"||mode=="--demo"){
                if(File.Exists(backup))throw new IOException("Backup already exists. Choose a new path, or use --restore/--weather with the existing backup.");
                using(var ws=Connect(endpoint)){
                    var old=ReadOriginal(ws);Save(backup,old);Console.WriteLine("Saved original grid animation: "+Path.GetFullPath(backup)+" ("+old.Frames.Count+" frames, on="+old.On+")");
                    if(mode=="--demo"){
                        Console.WriteLine("Uploading fixed 54F CLOUDY test animation; this replaces only the dot-matrix animation.");
                        Upload(ws,WeatherAnimation(sample));
                    }
                    Close(ws);
                }
                return 0;
            }
            // Restore or update only after a complete original animation backup exists.
            var original=Load(backup);
            Animation target=original;
            if(mode=="--apply-animation"){
                if(String.IsNullOrWhiteSpace(animationFile))throw new ArgumentException("Specify --animation-file with a valid WFD2 animation export.");
                target=Load(animationFile);
                Console.WriteLine("Uploading custom animation: "+target.Frames.Count+" frames, speed "+target.Speed+". Original backup will be retained.");
            }
            string signature=null;
            if(mode=="--weather"||mode=="--weather-if-changed"){
                try{
                    var current=ReadCache(Cache,DateTimeOffset.UtcNow);
                    signature=current.Fahrenheit+"F "+current.Condition;
                    Console.WriteLine("NOAA cache: "+signature+" observed "+current.Time.ToString("o",Inv));
                    target=WeatherAnimation(current);
                }catch(Exception e){
                    if(mode=="--weather"||!File.Exists(State))throw;
                    Console.WriteLine("No valid fresh observation; using unavailable icon instead of displaying old weather. "+e.GetType().Name);
                    signature="UNAVAILABLE";target=StaleAnimation();
                }
                if(mode=="--weather-if-changed"&&SkipUpdate(State,endpoint.Host,signature,DateTimeOffset.UtcNow))return 0;
            }
            using(var ws=Connect(endpoint)){Upload(ws,target);Close(ws);}
            if(mode=="--weather-if-changed")WriteState(State,endpoint.Host,signature,DateTimeOffset.UtcNow);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+": "+e.Message+" If an upload was interrupted, retain the original backup and use --restore when the clock is reachable.");return 1;}
    }
}
