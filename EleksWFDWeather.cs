using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal static class Weather {
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EleksWFDOffline", "weather", "current.txt");
    static readonly string Wfd2Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EleksWFD2Offline", "weather", "current.txt");
    const string Agent = "EleksWFDOffline/3.0 (personal desktop weather client)";
    const int MaxResponse = 256 * 1024;

    static int Main(string[] args) {
        try {
            if(args.Length==1 && args[0]=="--self-test") { SelfTest(); return 0; }
            if(args.Length<1 || (args[0]!="--fetch" && args[0]!="--fetch-wfd2" && args[0]!="--probe")) {
                Console.WriteLine("EleksWFDWeather --fetch|--fetch-wfd2|--probe [--station KSEA] [--fallback KBFI] | --self-test");
                return 2;
            }
            string station="KSEA", fallback="KBFI";
            for(int i=1;i<args.Length;i++) {
                if(args[i]=="--station" && i+1<args.Length) station=args[++i];
                else if(args[i]=="--fallback" && i+1<args.Length) fallback=args[++i];
                else throw new ArgumentException("Unknown or incomplete argument: "+args[i]);
            }
            station=Station(station); fallback=Station(fallback);
            Observation obs;
            try { obs=Fetch(station); }
            catch(Exception first) {
                if(station==fallback) throw;
                Console.Error.WriteLine("Primary station "+station+" unavailable: "+first.Message);
                obs=Fetch(fallback);
            }
            Console.WriteLine(obs.Station+": "+obs.Message+" at "+obs.Time.ToString("o",Inv));
            if(args[0]=="--fetch") WriteCache(Cache,obs);
            if(args[0]=="--fetch-wfd2") WriteCache(Wfd2Cache,obs);
            return 0;
        } catch(Exception e) { Console.Error.WriteLine("Weather: "+e.Message); return 1; }
    }

    static string Station(string input) {
        string station=input.ToUpperInvariant();
        if(!Regex.IsMatch(station,@"^[A-Z0-9]{4}$")) throw new ArgumentException("Use a four-character NWS station ID.");
        return station;
    }
    struct Observation {
        public string Station,Message;
        public DateTimeOffset Time;
        public Observation(string station,string message,DateTimeOffset time) { Station=station; Message=message; Time=time; }
    }
    static Observation Fetch(string station) {
        var uri=new Uri("https://api.weather.gov/stations/"+station+"/observations/latest");
        // Host and path are fixed; redirects, proxy autodetection and plaintext requests are disabled.
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var request=(HttpWebRequest)WebRequest.Create(uri);
        request.Method="GET";
        request.UserAgent=Agent; request.Accept="application/geo+json, application/json";
        request.Timeout=12000; request.ReadWriteTimeout=12000;
        request.AllowAutoRedirect=false; request.Proxy=null; request.KeepAlive=false;
        using(var response=(HttpWebResponse)request.GetResponse()) {
            if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("HTTP status "+(int)response.StatusCode);
            if(response.ResponseUri.Scheme!="https" || response.ResponseUri.Host!="api.weather.gov") throw new IOException("Unexpected response host.");
            if(response.ContentLength>MaxResponse) throw new IOException("Oversized NOAA response.");
            using(var stream=response.GetResponseStream())
            using(var output=new MemoryStream()) {
                byte[] buffer=new byte[4096]; int read;
                while((read=stream.Read(buffer,0,buffer.Length))>0) {
                    if(output.Length+read>MaxResponse) throw new IOException("Oversized NOAA response.");
                    output.Write(buffer,0,read);
                }
                return Parse(station,Encoding.UTF8.GetString(output.ToArray()),DateTimeOffset.UtcNow);
            }
        }
    }
    static Observation Parse(string station,string json,DateTimeOffset now) {
        var parser=new JavaScriptSerializer { MaxJsonLength=MaxResponse, RecursionLimit=32 };
        var root=parser.DeserializeObject(json) as Dictionary<string,object>;
        if(root==null || !root.ContainsKey("properties")) throw new FormatException("Missing observation properties.");
        var p=root["properties"] as Dictionary<string,object>;
        if(p==null || !p.ContainsKey("temperature") || !p.ContainsKey("timestamp")) throw new FormatException("Missing temperature or time.");
        var t=p["temperature"] as Dictionary<string,object>;
        if(t==null || !t.ContainsKey("value") || t["value"]==null || !t.ContainsKey("unitCode") ||
           Convert.ToString(t["unitCode"],Inv)!="wmoUnit:degC") throw new FormatException("Missing or unexpected temperature unit.");
        double c=Convert.ToDouble(t["value"],Inv);
        if(double.IsNaN(c)||double.IsInfinity(c)||c < -90 || c > 65) throw new FormatException("Invalid temperature.");
        DateTimeOffset when;
        if(!DateTimeOffset.TryParse(Convert.ToString(p["timestamp"],Inv),Inv,DateTimeStyles.AssumeUniversal,out when))
            throw new FormatException("Invalid observation timestamp.");
        if(when>now.AddMinutes(10) || when<now.AddHours(-2)) throw new FormatException("Observation is stale or future-dated.");
        string desc=p.ContainsKey("textDescription") ? Convert.ToString(p["textDescription"],Inv) : "";
        int f=(int)Math.Round(c*9/5+32,MidpointRounding.AwayFromZero);
        return new Observation(station,f.ToString(Inv)+"F "+Condition(desc),when.ToUniversalTime());
    }
    // Only emit a short allowlisted vocabulary, never remote raw text or control characters.
    static string Condition(string desc) {
        string d=(desc??"").ToUpperInvariant();
        if(d.Contains("THUNDER")) return "TSTORM";
        if(d.Contains("FREEZING") || d.Contains("ICE PELLETS")) return "ICE";
        if(d.Contains("SNOW") || d.Contains("SLEET")) return "SNOW";
        if(d.Contains("RAIN") || d.Contains("DRIZZLE") || d.Contains("SHOWERS")) return "RAIN";
        if(d.Contains("FOG") || d.Contains("MIST")) return "FOG";
        if(d.Contains("HAZE") || d.Contains("SMOKE") || d.Contains("DUST")) return "HAZE";
        if(d.Contains("OVERCAST") || d.Contains("MOSTLY CLOUDY")) return "CLOUDY";
        if(d.Contains("PARTLY CLOUDY") || d.Contains("PARTLY SUNNY") || d.Contains("FEW CLOUDS")) return "PART CLOUD";
        if(d.Contains("CLOUD")) return "CLOUDY";
        if(d.Contains("WIND")) return "WINDY";
        if(d.Contains("CLEAR") || d.Contains("FAIR") || d.Contains("SUNNY")) return "CLEAR";
        return "WEATHER";
    }
    static void WriteCache(string path,Observation obs) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllLines(temp,new string[] {"EWFD1",obs.Time.ToString("o",Inv),obs.Message},Encoding.ASCII);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {
            if(File.Exists(temp)) File.Delete(temp);
        }
    }
    static void SelfTest() {
        var now=DateTimeOffset.Parse("2026-12-25T17:00:00Z",Inv);
        string json="{\"properties\":{\"temperature\":{\"value\":12,\"unitCode\":\"wmoUnit:degC\"},\"timestamp\":\"2026-12-25T16:40:00Z\",\"textDescription\":\"Mostly Cloudy\"}}";
        var obs=Parse("KSEA",json,now);
        if(obs.Message!="54F CLOUDY" || obs.Station!="KSEA") throw new Exception("Observation parser test failed: "+obs.Message);
        if(Condition("Thunderstorm in vicinity")!="TSTORM" || Condition("PARTLY CLOUDY")!="PART CLOUD" || Condition("FA\r\nmalformed")!="WEATHER") throw new Exception("Condition normalization failed.");
        bool rejected=false;
        try { Parse("KSEA",json,now.AddHours(3)); } catch(FormatException) { rejected=true; }
        if(!rejected) throw new Exception("Stale observation accepted.");
        rejected=false;
        try { Parse("KSEA",json.Replace("\"value\":12","\"value\":null"),now); } catch(FormatException) { rejected=true; }
        if(!rejected) throw new Exception("Missing temperature accepted.");
        rejected=false;
        try { Station("../x"); } catch(ArgumentException) { rejected=true; }
        if(!rejected) throw new Exception("Unsafe station accepted.");
        string file=Path.Combine(Path.GetTempPath(),"ewfd-weather-"+Guid.NewGuid().ToString("N")+".txt");
        try {
            WriteCache(file,obs); WriteCache(file,obs);
            var lines=File.ReadAllLines(file);
            if(lines.Length!=3 || lines[0]!="EWFD1" || lines[2]!="54F CLOUDY") throw new Exception("Cache test failed.");
        } finally { if(File.Exists(file)) File.Delete(file); }
        Console.WriteLine("PASS: NOAA observation parsing, Fahrenheit conversion, condition allowlist, stale/missing data rejection, station validation, cache transaction.");
    }
}
