#nullable enable
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Management;
using Microsoft.Win32;

namespace ShouTech.StDevId;

internal static class Program
{
    private const string TaskName = "ShouTech Device Identity";
    private const string Domain = "SHOUTECH-FP-v1";
    private const int PollSeconds = 30, MinSeconds = 300, MaxSeconds = 86400, DefaultSeconds = 21600;
    private static int _networkReturned = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true, WriteIndented = true };

    private const string VendorKey = """
        -----BEGIN PUBLIC KEY-----
        MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAygrWsQfjPh/wJgE0V6bF
        xHIT4x4kzmQ4WOdI5Rqnl6W28/f2x9p0qJe+BCB0exFzaT3q+I9JcdAAYEtnF0Aq
        Kdh6creSjGjxNphnhJDiPBFShSGSQmmBNi+qGIlnozzRCBmOfAi7I/cIIdxLNZ3s
        u1V8kBBxCCNLIe2mtRHuPsCVvnkDwU9+QDbm311q0J88HJu2JKezE8AeZE1wAeCO
        LkaOVN4zCCmfKDdgqrHoCLPtI3Dvd6i2ssaJBovneTiLAejIj5wO3RQLpPv6FqsE
        yYZMdWnafqbnlaLMwy6KAi6se7PJ6EGRVNK/wPFt+clqwyp0AanJdCqCOQkCOEJU
        0erhV5VEK1Ckt+c1+BbzayzCsD6eMrGvP9aeAUORqYkT7zyBvHA39evZ7HEHYxI5
        BGwEb3lawwrV3iywgGZOIctTe+OhKB+2XWL5sMXZia5/S7NrOn+ayh2xhKaBYrBE
        XFcjpsEo7rc89ZLeSH+H3ZrC2WaUTTTWCHy8753AVEWOZGIy8KxBf29jyP4hfQtN
        hjgHifoC9SCmOBaqPh7hilFW8drWfCD/dCBDHJZiTHVh2+xD89psDFVQlW+cBiPp
        rV5fwSRpepbmmWaciYo6mnJGPisuu8ihzedQFi59EZO99EhmNmbkBktOsIiwta/2
        Yajroc65qRmwP74AS6tOm58CAwEAAQ==
        -----END PUBLIC KEY-----
        """;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var cmd = args.FirstOrDefault()?.ToLowerInvariant() ?? "--help";
            if (cmd is "--help" or "-h") { Help(); return 0; }
            if (cmd == "--self-test") return SelfTest();
            if (cmd == "--uninstall") { TaskCmd("/Delete", "/TN", TaskName, "/F", allowFailure: true); return 0; }
            var home = Path.GetFullPath(Opt(args, "--home") ?? FindHome());
            if (cmd == "--install")
            {
                var exe = Path.Combine(AppContext.BaseDirectory, "StDevId.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException("Run the published StDevId.exe to install the logon task.", exe);
                TaskCmd("/Create", "/SC", "ONLOGON", "/TN", TaskName, "/TR", $"\"{exe}\" --watch --home \"{home}\"", "/RL", "LIMITED", "/F");
                TaskCmd("/Run", "/TN", TaskName);
                return 0;
            }
            if (cmd == "--once") return await CheckAsync(home, true, CancellationToken.None);
            if (cmd == "--watch") { await WatchAsync(home); return 0; }
            throw new ArgumentException("Use --once, --watch, --install, --uninstall, or --self-test.");
        }
        catch (Exception ex) { Log("ERROR", ex.GetType().Name + ": " + ex.Message); return 2; }
    }

    private static void Help() => Console.WriteLine("StDevId --once|--watch|--install|--uninstall [--home ERP-folder] | --self-test");
    private static string? Opt(string[] a, string k) { for (int i=0;i<a.Length-1;i++) if (a[i].Equals(k,StringComparison.OrdinalIgnoreCase)) return a[i+1]; return null; }

    private static string FindHome()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var d = new DirectoryInfo(start);
            for (int i=0; d != null && i<10; i++,d=d.Parent)
                if (File.Exists(Path.Combine(d.FullName,"cfg","appset.json"))) return d.FullName;
        }
        throw new DirectoryNotFoundException("Pass --home with the ERP folder containing cfg/appset.json.");
    }

    private static void TaskCmd(params string[] args) => TaskCmdCore(args, false);
    private static void TaskCmd(string a,string b,string c,string d,bool allowFailure) => TaskCmdCore(new[]{a,b,c,d},allowFailure);
    private static void TaskCmdCore(IEnumerable<string> args,bool allowFailure)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Task Scheduler is Windows-only.");
        using var p = new Process { StartInfo = new ProcessStartInfo("schtasks.exe") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true } };
        foreach(var a in args) p.StartInfo.ArgumentList.Add(a);
        p.Start(); var err=p.StandardError.ReadToEnd(); p.WaitForExit();
        if(p.ExitCode!=0 && !allowFailure) throw new InvalidOperationException("Task Scheduler failed: "+err);
    }

    private static async Task WatchAsync(string home)
    {
        using var mutex = new Mutex(false, @"Local\ShouTech.StDevId");
        if (!mutex.WaitOne(0)) { Log("INFO","Another agent instance is already running."); return; }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_,e)=>{e.Cancel=true;stop.Cancel();};
        NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
        try
        {
            Log("INFO","Watcher started.");
            await CheckAsync(home,true,stop.Token);
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(PollSeconds));
            while(await timer.WaitForNextTickAsync(stop.Token))
            {
                var reconnect=Interlocked.Exchange(ref _networkReturned,0)==1;
                if(NetworkInterface.GetIsNetworkAvailable()) await CheckAsync(home,reconnect,stop.Token);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        finally { NetworkChange.NetworkAvailabilityChanged-=NetworkChanged; mutex.ReleaseMutex(); Log("INFO","Watcher stopped."); }
    }

    private static void NetworkChanged(object? sender,NetworkAvailabilityEventArgs e)
    {
        if(e.IsAvailable) { Interlocked.Exchange(ref _networkReturned,1); Log("INFO","Network available; check-in will resume."); }
    }

    private static async Task<int> CheckAsync(string home,bool reconnect,CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("StDevId supports Windows 10/11.");
        var cfg=ReadConfig(Path.Combine(home,"cfg","appset.json"));
        if(string.IsNullOrWhiteSpace(cfg.Server)) return 0;
        if(!SecureUrl(cfg.Server)) throw new InvalidOperationException("Server URL must use HTTPS (loopback allowed for development).");
        if(!NetworkInterface.GetIsNetworkAvailable()) return 0;

        var settings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ShouTech","Data");
        Directory.CreateDirectory(settings);
        var statePath=Path.Combine(settings,"devagt.stc");
        var state=ReadState(statePath);
        if(state.LastSuccessUtc is null) state.NextCheckSeconds=Math.Clamp(cfg.IntervalSeconds,MinSeconds,MaxSeconds);
        var now=DateTimeOffset.UtcNow;
        if(state.NextAttemptUtc is { } next && next>now) return 0;
        if(state.LastSuccessUtc is { } last && now<last.AddSeconds(reconnect?MinSeconds:state.NextCheckSeconds)) return 0;

        try
        {
            var deviceId=DeviceId(settings,home);
            using var key=new InstallKey(Path.Combine(settings,"iky.stc"));
            var fp=Fingerprint.Collect();
            if(fp.Components.Count==0) throw new InvalidOperationException("No hardware fingerprint components available.");
            var report=new DeviceReport(1,deviceId,cfg.AppVersion,Environment.OSVersion.VersionString,fp.Components,fp.Reduced?"reduced":"full",fp.SubstantiveCount,key.PublicPem,key.PublicHash,now);
            var body=JsonSerializer.SerializeToUtf8Bytes(report,Json);
            var reply=await PostAsync(cfg.Server,Endpoint(cfg.Endpoint),deviceId,key,body,ct);
            var ack=VerifyAck(reply,deviceId,state.LastSequence);
            state.LastSuccessUtc=now; state.LastAttemptUtc=now; state.NextAttemptUtc=null; state.FailureCount=0;
            state.LastSequence=ack.Sequence; state.NextCheckSeconds=Math.Clamp(ack.NextCheckSeconds,MinSeconds,MaxSeconds);
            WriteState(statePath,state);
            AtomicWrite(Path.Combine(settings,"device-agent.ack.json"),reply);
            Log("INFO",$"Check-in accepted; status={Safe(ack.Status)}, next interval={state.NextCheckSeconds}s.");
            return 0;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
        catch(Exception ex)
        {
            state.LastAttemptUtc=now; state.FailureCount=Math.Min(state.FailureCount+1,10);
            var delay=Math.Min(3600,30*Math.Pow(2,state.FailureCount-1));
            state.NextAttemptUtc=now.AddSeconds(delay); WriteState(statePath,state);
            Log("WARN",$"Check-in deferred ({ex.GetType().Name}); retry in {delay:0}s."); return 1;
        }
    }

    private static async Task<string> PostAsync(string server,string endpoint,string deviceId,InstallKey key,byte[] body,CancellationToken ct)
    {
        var path="/"+endpoint.TrimStart('/');
        var ts=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var nonce=Guid.NewGuid().ToString("N");
        var hash=Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        var canonical=$"POST\n{path}\n{hash}\n{ts}\n{nonce}";
        using var req=new HttpRequestMessage(HttpMethod.Post,server.TrimEnd('/')+path);
        req.Headers.Add("X-ShouTech-DeviceId",deviceId); req.Headers.Add("X-ShouTech-Timestamp",ts);
        req.Headers.Add("X-ShouTech-Nonce",nonce);
        req.Headers.Add("X-ShouTech-Signature",Convert.ToBase64String(key.Sign(Encoding.UTF8.GetBytes(canonical))));
        req.Content=new ByteArrayContent(body); req.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(12)};
        using var response=await http.SendAsync(req,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static DeviceAck VerifyAck(string json,string deviceId,long lastSeq)
    {
        var env=JsonSerializer.Deserialize<AckEnvelope>(json,Json)??throw new InvalidDataException("Missing server acknowledgement.");
        if(string.IsNullOrWhiteSpace(env.Payload)||string.IsNullOrWhiteSpace(env.Signature)) throw new CryptographicException("Unsigned acknowledgement refused.");
        using var rsa=RSA.Create(); rsa.ImportFromPem(VendorKey);
        if(!rsa.VerifyData(Encoding.UTF8.GetBytes(env.Payload),Convert.FromBase64String(env.Signature),HashAlgorithmName.SHA256,RSASignaturePadding.Pss))
            throw new CryptographicException("Server acknowledgement signature invalid.");
        var ack=JsonSerializer.Deserialize<DeviceAck>(env.Payload,Json)??throw new InvalidDataException("Invalid acknowledgement payload.");
        if(ack.DeviceId!=deviceId||ack.Sequence<=lastSeq||string.IsNullOrWhiteSpace(ack.Status)) throw new CryptographicException("Acknowledgement identity, sequence, or status invalid.");
        if(ack.IssuedAtUtc<DateTimeOffset.UtcNow.AddDays(-1)||ack.IssuedAtUtc>DateTimeOffset.UtcNow.AddMinutes(5)) throw new CryptographicException("Acknowledgement timestamp invalid.");
        return ack;
    }

    private static Config ReadConfig(string path)
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(path)); var root=doc.RootElement;
        var act=Find(Find(root,"Licensing"),"Activation"); var online=Find(root,"OnlineServices"); var app=Find(root,"Application");
        var environment=Str(app,"EnvironmentType")??Str(app,"Environment")??"Development";
        var server=environment.Equals("Development",StringComparison.OrdinalIgnoreCase)?"":Str(act,"ActivationServer")??"";
        return new Config(server,Str(online,"DeviceCheckInEndpoint")??"/devices/checkin",
            Int(online,"DeviceCheckInIntervalSeconds")??DefaultSeconds,Str(app,"Version")??"10.6.0");
    }
    private static JsonElement Find(JsonElement e,string name){if(e.ValueKind==JsonValueKind.Object)foreach(var p in e.EnumerateObject())if(p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))return p.Value;return default;}
    private static string? Str(JsonElement e,string n){var v=Find(e,n);return v.ValueKind==JsonValueKind.String?v.GetString():null;}
    private static int? Int(JsonElement e,string n){var v=Find(e,n);return v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out var x)?x:null;}
    private static bool SecureUrl(string s)=>Uri.TryCreate(s,UriKind.Absolute,out var u)&&(u.Scheme==Uri.UriSchemeHttps||u.IsLoopback);
    private static string Endpoint(string s){var v=string.IsNullOrWhiteSpace(s)?"/devices/checkin":s.Trim();if(!v.StartsWith('/'))v="/"+v;if(v.Contains("..")||v.Contains('\\')||v.Contains('?')||v.Contains('#'))throw new InvalidOperationException("Invalid endpoint.");return v;}

    private static string DeviceId(string settings,string home)
    {
        var p=Path.Combine(settings,"device.id");
        var cache=Path.Combine(settings,"device.json");
        if(File.Exists(cache))
        {
            try{using var doc=JsonDocument.Parse(File.ReadAllText(cache));var cached=Str(doc.RootElement,"DeviceId");if(cached is {Length:>4 and <128}){File.WriteAllText(p,cached);return cached;}}catch{}
        }
        if(File.Exists(p)){var id=File.ReadAllText(p).Trim();if(id.Length is >4 and <128)return id;}
        var legacyJson=Path.Combine(home,"cfg","device.json");
        if(File.Exists(legacyJson))
        {
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(legacyJson));
                var legacyId=Str(doc.RootElement,"DeviceId");
                if(legacyId is {Length:>4 and <128}){File.WriteAllText(p,legacyId);return legacyId;}
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
            { Log("WARN","Legacy device identity cache could not be read."); }
        }
        var legacy=Path.Combine(home,"cfg","device.id");
        if(!File.Exists(legacy))legacy=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ShouTech","ERP","cfg","device.id");
        if(File.Exists(legacy)){var id=File.ReadAllText(legacy).Trim();if(id.Length is >4 and <128){File.WriteAllText(p,id);return id;}}
        var created="ST-"+Guid.NewGuid().ToString("N").ToUpperInvariant();File.WriteAllText(p,created);return created;
    }
    private static AgentState ReadState(string p){try{return File.Exists(p)?JsonSerializer.Deserialize<AgentState>(File.ReadAllText(p),Json)??new():new();}catch{return new();}}
    private static void WriteState(string p,AgentState s)=>AtomicWrite(p,JsonSerializer.Serialize(s,Json));
    private static void AtomicWrite(string p,string value){var t=p+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(t,value);File.Move(t,p,true);}
    private static void Log(string level,string msg)
    {
        var line=$"{DateTimeOffset.UtcNow:O} [{level}] {msg}";Console.WriteLine(line);
        try{var d=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ShouTech","Data");Directory.CreateDirectory(d);var p=Path.Combine(d,"stdevid.log");if(File.Exists(p)&&new FileInfo(p).Length>1048576)File.Move(p,p+".1",true);File.AppendAllText(p,line+Environment.NewLine);}catch{}
    }
    private static string Safe(string s)=>new(s.Where(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_').Take(32).ToArray());

    private static int SelfTest()
    {
        var a=Fingerprint.Hash("MachineGuid","TEST-GUID");
        if(a!="a8e4a4d44ec15e29f56dea2746fdcca2f05eb9f62126450843bd949dc9dddde2"||a!=Fingerprint.Hash("MachineGuid","TEST-GUID"))return 1;
        using var rsa=RSA.Create(2048);var b=Encoding.UTF8.GetBytes("StDevId-self-test");var sig=rsa.SignData(b,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
        if(!rsa.VerifyData(b,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))return 1;
        Console.WriteLine("PASS: fingerprint hash and RSA-PSS request signature primitives.");return 0;
    }

    private sealed record Config(string Server,string Endpoint,int IntervalSeconds,string AppVersion);
    private sealed class AgentState{public DateTimeOffset? LastSuccessUtc{get;set;}public DateTimeOffset? LastAttemptUtc{get;set;}public DateTimeOffset? NextAttemptUtc{get;set;}public int NextCheckSeconds{get;set;}=DefaultSeconds;public int FailureCount{get;set;}public long LastSequence{get;set;}}
    private sealed record DeviceReport(int SchemaVersion,string DeviceId,string AppVersion,string OsVersion,Dictionary<string,string> Fingerprint,string FingerprintQuality,int SubstantiveCount,string InstallationPublicKey,string InstallationPublicKeyFingerprint,DateTimeOffset SentAtUtc);
    private sealed class AckEnvelope{public string Payload{get;set;}="";public string Signature{get;set;}="";}
    private sealed class DeviceAck{public string DeviceId{get;set;}="";public long Sequence{get;set;}public string Status{get;set;}="";public int NextCheckSeconds{get;set;}=DefaultSeconds;public DateTimeOffset IssuedAtUtc{get;set;}}

    private sealed class InstallKey : IDisposable
    {
        private readonly RSA _rsa;
        public InstallKey(string path){Directory.CreateDirectory(Path.GetDirectoryName(path)!);_rsa=Load(path);}
        public string PublicPem=>_rsa.ExportSubjectPublicKeyInfoPem();
        public string PublicHash=>Convert.ToHexString(SHA256.HashData(_rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        public byte[] Sign(byte[] b)=>_rsa.SignData(b,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
        private static RSA Load(string path)
        {
            if(File.Exists(path))return Import(File.ReadAllBytes(path));
            using var gen=RSA.Create(3072);var plain=gen.ExportPkcs8PrivateKey();var enc=ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser);CryptographicOperations.ZeroMemory(plain);
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllBytes(tmp,enc);CryptographicOperations.ZeroMemory(enc);
            try{File.Move(tmp,path,false);return Import(File.ReadAllBytes(path));}
            catch(IOException)when(File.Exists(path)){File.Delete(tmp);return Import(File.ReadAllBytes(path));}
        }
        private static RSA Import(byte[] bytes){var plain=ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);var r=RSA.Create();try{r.ImportPkcs8PrivateKey(plain,out _);return r;}finally{CryptographicOperations.ZeroMemory(plain);}}
        public void Dispose()=>_rsa.Dispose();
    }

    private sealed record Fp(Dictionary<string,string> Components,int SubstantiveCount,bool Reduced);
    private static class Fingerprint
    {
        private static readonly HashSet<string> Substantive=new(StringComparer.Ordinal){"MachineGuid","BaseBoardSerial","BiosSerial","DriveVolumeSerial","PhysicalDiskSerial","NicMac"};
        private static readonly HashSet<string> Placeholders=new(StringComparer.OrdinalIgnoreCase){"","None","N/A","0","To be filled by O.E.M.","To be filled by O.E.M","Default string","Not Applicable","Not Specified","00000000","000000000000","00000000-0000-0000-0000-000000000000","03000200-0400-0500-0006-000700080009"};
        public static string Hash(string type,string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Domain}|{type}|{value}"))).ToLowerInvariant();
        private static string? Normalize(string? value){if(string.IsNullOrWhiteSpace(value))return null;var v=value.Trim().ToUpperInvariant();return Placeholders.Contains(v)||(v.Length>=4&&v.All(c=>c==v[0]))?null:v;}
        public static Fp Collect()
        {
            var raw=new Dictionary<string,string>(StringComparer.Ordinal);
            Read("MachineGuid",()=>{using var k=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");return k?.GetValue("MachineGuid")?.ToString();},raw);
            Read("BaseBoardSerial",()=>Wmi("SELECT SerialNumber FROM Win32_BaseBoard","SerialNumber"),raw);
            Read("BiosSerial",()=>Wmi("SELECT SerialNumber FROM Win32_BIOS","SerialNumber"),raw);
            Read("DriveVolumeSerial",()=>{var root=Path.GetPathRoot(Environment.SystemDirectory)??"C:\\";var id=root.TrimEnd('\\');return Wmi($"SELECT VolumeSerialNumber FROM Win32_LogicalDisk WHERE DeviceID = '{id}'","VolumeSerialNumber");},raw);
            Read("PhysicalDiskSerial",()=>Wmi("SELECT SerialNumber FROM Win32_DiskDrive","SerialNumber"),raw);
            if(raw.TryGetValue("PhysicalDiskSerial",out var disk)&&Normalize(disk)!=null)raw.Remove("DriveVolumeSerial");
            Read("NicMac",()=>NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType is not(NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown)).Select(n=>n.GetPhysicalAddress()?.ToString()).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)&&x.Length==12),raw);
            Read("MachineName",()=>Environment.MachineName,raw);
            var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var (type,value) in raw){var v=Normalize(value);if(v!=null)hashes[type]=Hash(type,v);}
            var count=hashes.Keys.Count(Substantive.Contains);return new Fp(hashes,count,count<3);
        }
        private static string? Wmi(string q,string prop){using var s=new ManagementObjectSearcher(q);foreach(ManagementObject o in s.Get())using(o){var v=o[prop]?.ToString();if(!string.IsNullOrWhiteSpace(v))return v;}return null;}
        private static void Read(string name,Func<string?> fn,Dictionary<string,string> dest){try{var v=fn();if(!string.IsNullOrWhiteSpace(v))dest[name]=v;}catch(Exception ex)when(ex is ManagementException or UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException){Log("WARN","Fingerprint component unavailable: "+name);}}
    }
}
