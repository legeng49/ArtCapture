using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace ArtCapture
{
    [DataContract]
    sealed class ReleaseAsset
    {
        [DataMember] public string name { get; set; }
        [DataMember] public string browser_download_url { get; set; }
    }

    [DataContract]
    sealed class ReleaseInfo
    {
        [DataMember] public string tag_name { get; set; }
        [DataMember] public string body { get; set; }
        [DataMember] public string html_url { get; set; }
        [DataMember] public bool draft { get; set; }
        [DataMember] public bool prerelease { get; set; }
        [DataMember] public ReleaseAsset[] assets { get; set; }
        public Version Version;
        public Uri Page, Package, Sums;
    }

    static class GitHubUpdater
    {
        const string Api = "https://api.github.com/repos/legeng49/ArtCapture/releases/latest";
        internal const string Releases = "https://github.com/legeng49/ArtCapture/releases";
        internal const string ZipName = "ArtCapture-Win10-x64.zip";
        static readonly string[] Files = { "ArtCapture.exe", "ArtCapture.exe.config", "试机说明.txt" };
        internal static Version Current { get { return typeof(GitHubUpdater).Assembly.GetName().Version; } }
        static Uri Endpoint()
        {
            string value = Environment.GetEnvironmentVariable("ARTCAPTURE_UPDATE_API_URL");
            if (string.IsNullOrEmpty(value)) return new Uri(Api);
            Uri uri = new Uri(value);
            if (uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.UserInfo.Length != 0) throw new InvalidDataException("测试地址仅限本机。");
            return uri;
        }

        static Uri Trusted(Uri uri, Uri endpoint)
        {
            bool ok = endpoint.Scheme == "http" ? uri.Scheme == "http" && uri.Host == endpoint.Host && uri.Port == endpoint.Port :
                uri.Scheme == "https" && uri.IsDefaultPort && (uri.Host == "github.com" ||
                uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase) || uri.AbsoluteUri == Api);
            if (!ok || uri.UserInfo.Length != 0) throw new InvalidDataException("更新地址不受信任。");
            return uri;
        }

        static void Fetch(Uri uri, Stream output, int max, Uri endpoint, int timeout = 6000)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var clock = Stopwatch.StartNew();
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                var request = (HttpWebRequest)WebRequest.Create(Trusted(uri, endpoint));
                request.UserAgent = "ArtCapture/" + Current.ToString(3);
                request.AllowAutoRedirect = false;
                request.Timeout = request.ReadWriteTimeout = Math.Max(1, timeout - (int)clock.ElapsedMilliseconds);
                using (var timer = new System.Threading.Timer(delegate { request.Abort(); }, null, request.Timeout, -1))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        string location = response.Headers["Location"];
                        if (string.IsNullOrWhiteSpace(location)) throw new InvalidDataException("更新重定向缺少目标地址。");
                        uri = new Uri(uri, location);
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > max) throw new InvalidDataException("更新响应异常。");
                    using (var input = response.GetResponseStream())
                    {
                        byte[] buffer = new byte[65536]; int n, count = 0;
                        while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                        { count += n; if (count > max) throw new InvalidDataException("文件过大。"); output.Write(buffer, 0, n); }
                    }
                    return;
                }
            }
            throw new InvalidDataException("更新地址重定向过多。");
        }

        internal static ReleaseInfo Check()
        {
            var endpoint = Endpoint();
            using (var data = new MemoryStream())
            {
                Fetch(endpoint, data, 1048576, endpoint); data.Position = 0;
                var release = (ReleaseInfo)new DataContractJsonSerializer(typeof(ReleaseInfo)).ReadObject(data);
                if (release == null || release.draft || release.prerelease) return null;
                Version v;
                if (!Version.TryParse((release.tag_name ?? "").TrimStart('v'), out v) || v.Build < 0) return null;
                release.Version = new Version(v.Major, v.Minor, v.Build, Math.Max(0,v.Revision));
                if (release.Version <= Current) return null;
                release.Page = Trusted(new Uri(release.html_url), endpoint);
                if (endpoint.Scheme == "https" && !release.Page.AbsoluteUri.StartsWith(Releases + "/", StringComparison.Ordinal))
                    throw new InvalidDataException("发布页面不属于项目。");
                release.Package = AssetUrl(release, ZipName, endpoint);
                release.Sums = AssetUrl(release, "SHA256SUMS.txt", endpoint);
                if(endpoint.Scheme=="https")
                {
                    string prefix=Releases+"/download/"+release.tag_name+"/";
                    if(release.Package.AbsoluteUri!=prefix+ZipName || release.Sums.AbsoluteUri!=prefix+"SHA256SUMS.txt")
                        throw new InvalidDataException("发布附件不属于此版本。");
                }
                return release;
            }
        }
        static Uri AssetUrl(ReleaseInfo release, string name, Uri endpoint)
        {
            var matches = (release.assets ?? new ReleaseAsset[0]).Where(a => a != null && a.name == name).ToArray();
            Uri uri;
            if (matches.Length != 1 || !Uri.TryCreate(matches[0].browser_download_url, UriKind.Absolute, out uri))
                throw new InvalidDataException("请检查正式版 " + release.tag_name + " 的附件 " + name + " 是否已正确上传。");
            return Trusted(uri, endpoint);
        }

        internal static string Stage(ReleaseInfo release, string root)
        {
            var dir = Path.Combine(root, release.Version.ToString(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var endpoint = Endpoint();
                using (var sums = File.Create(Path.Combine(dir,"SHA256SUMS.txt"))) Fetch(release.Sums, sums, 65536, endpoint);
                using (var zip = File.Create(Path.Combine(dir,ZipName))) Fetch(release.Package, zip, 32*1024*1024, endpoint, 180000);
                Extract(dir, release.Version, Path.Combine(dir,"checked"));
                return dir;
            }
            catch { Directory.Delete(dir,true); throw; }
        }

        internal static void Extract(string dir, Version version, string dest)
        {
            ExtractForStation(dir,version,dest,Path.GetDirectoryName(typeof(GitHubUpdater).Assembly.Location));
        }

        static void ExtractForStation(string dir,Version version,string dest,string installedDirectory)
        {
            ExtractPackage(dir,version,dest);
            VerifyInstalledPolicy(Path.Combine(dest,Files[0]),installedDirectory);
        }

        static void ExtractPackage(string dir,Version version,string dest)
        {
            var sums = File.ReadAllLines(Path.Combine(dir,"SHA256SUMS.txt"));
            var matches = sums.Select(s => Regex.Match(s, @"^([a-fA-F0-9]{64})[ \t]+\*?ArtCapture-Win10-x64\.zip[ \t]*$")).Where(m=>m.Success).ToArray();
            using (var stream = File.OpenRead(Path.Combine(dir,ZipName)))
            using (var hash = SHA256.Create())
            {
                if (matches.Length != 1 || !string.Equals(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-",""),matches[0].Groups[1].Value,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包 SHA-256 不匹配。");
                stream.Position = 0;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    if (!Files.OrderBy(s=>s,StringComparer.Ordinal).SequenceEqual(zip.Entries.Select(e=>e.FullName).OrderBy(s=>s,StringComparer.Ordinal)))
                        throw new InvalidDataException("更新包文件清单或路径不合法。");
                    Directory.CreateDirectory(dest);
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.Length > 32*1024*1024) throw new InvalidDataException("解压文件过大。");
                        using (var target = new FileStream(Path.Combine(dest,entry.Name),FileMode.CreateNew))
                        using (var input = entry.Open())
                        {
                            var block=new byte[65536]; int count;
                            while((count=input.Read(block,0,block.Length))>0)
                            {
                                if(target.Length+count>entry.Length) throw new InvalidDataException("解压长度异常。");
                                target.Write(block,0,count);
                            }
                            if(target.Length!=entry.Length) throw new InvalidDataException("解压文件不完整。");
                        }
                    }
                }
            }
            var exe = Path.Combine(dest, Files[0]);
            var assembly = AssemblyName.GetAssemblyName(exe);
            var file = FileVersionInfo.GetVersionInfo(exe);
            var fileVersion = new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart, file.FilePrivatePart);
            if (assembly.ProcessorArchitecture != ProcessorArchitecture.Amd64 ||
                assembly.Version != version || fileVersion != version)
                throw new InvalidDataException("更新文件架构或版本不匹配。");
        }

        // The installed config is authoritative at both checkpoints. A malformed
        // policy must never silently downgrade verification to the default.
        static void VerifyInstalledPolicy(string exe,string installedDirectory)
        {
            XmlDocument config;
            try { config=LoadConfig(Path.Combine(installedDirectory,Files[1])); }
            catch(FileNotFoundException) { return; }
            bool require=false;
            var pins=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(XmlElement entry in config.SelectNodes("/configuration/appSettings/add")){
                string key=entry.GetAttribute("key"),value=entry.GetAttribute("value");
                bool required=string.Equals(key,"Station.UpdateRequireSigned",StringComparison.OrdinalIgnoreCase);
                if(!required && !string.Equals(key,"Station.UpdateSignerThumbprints",StringComparison.OrdinalIgnoreCase))continue;
                if(!seen.Add(key))throw new InvalidDataException("重复的更新签名策略："+key);
                if(required){
                    if(!bool.TryParse(value.Trim(),out require))throw new InvalidDataException("更新签名策略应为 true 或 false。");
                }else if(!string.IsNullOrWhiteSpace(value)){
                    foreach(string part in value.Split(';',',')){
                        string pin=Regex.Replace(part,@"\s","");
                        if(!Regex.IsMatch(pin,@"\A(?:[a-fA-F0-9]{40}|[a-fA-F0-9]{64})\z"))
                            throw new InvalidDataException("更新签名证书指纹格式不正确。");
                        pins.Add(pin);
                    }
                }
            }
            if(require || pins.Count!=0)VerifySignature(exe,require,pins);
        }

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct TrustFile {
            internal uint Size; internal string Path; internal IntPtr Handle,Subject;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData {
            internal uint Size; internal IntPtr Policy,Sip;
            internal uint UI,Revocation,Choice; internal IntPtr File;
            internal uint Action; internal IntPtr State,Url; internal uint Flags,Context;
            internal IntPtr SignatureSettings;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProviderCertificate {
            internal uint Size;
            internal IntPtr Certificate;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProviderSigner {
            internal uint Size,TimeLow,TimeHigh,Count;
            internal IntPtr Certificates; internal uint Type; internal IntPtr Info;
            internal uint Error,CounterSigners; internal IntPtr Counters,ChainContext;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainHeader { internal uint Size,Errors,Information; }

        [DllImport("wintrust.dll",ExactSpelling=true)]
        static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider,uint signer,int countersigner,uint index);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);

        static void VerifySignature(string exe,bool require,HashSet<string> pins)
        {
            var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var file=new TrustFile{Size=(uint)Marshal.SizeOf(typeof(TrustFile)),Path=exe};
            IntPtr pointer=Marshal.AllocHGlobal((int)file.Size);
            // WTD_UI_NONE, WTD_CHOICE_FILE, WTD_STATEACTION_VERIFY.
            var trust=new TrustData{Size=(uint)Marshal.SizeOf(typeof(TrustData)),UI=2,Choice=1,File=pointer,Action=1};
            Marshal.StructureToPtr(file,pointer,false);
            try{
                int status=WinVerifyTrust(new IntPtr(-1),ref action,ref trust);
                const int UntrustedRoot=unchecked((int)0x800B0109);
                if(status!=0 && (require || pins.Count==0 || status!=UntrustedRoot))
                    throw new InvalidDataException("更新签名验证失败，Windows 状态 0x"+status.ToString("X8") +"。");
                if(pins.Count==0)return;
                // Pin the primary signer selected by this verification, never a
                // timestamp counter-signer or an unrelated embedded certificate.
                IntPtr provider=WTHelperProvDataFromStateData(trust.State);
                IntPtr signer=provider==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvSignerFromChain(provider,0,0,0);
                IntPtr chain=signer==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvCertFromChain(signer,0);
                if(chain==IntPtr.Zero)throw new InvalidDataException("未取得已验证的签名证书。");
                if(status==UntrustedRoot){
                    var verified=(ProviderSigner)Marshal.PtrToStructure(signer,typeof(ProviderSigner));
                    const uint RootNotTrusted=0x20;
                    if(verified.ChainContext==IntPtr.Zero ||
                        ((ChainHeader)Marshal.PtrToStructure(verified.ChainContext,typeof(ChainHeader))).Errors!=RootNotTrusted)
                        throw new InvalidDataException("签名证书链除未受信根之外还存在验证错误。");
                }
                var leaf=(ProviderCertificate)Marshal.PtrToStructure(chain,typeof(ProviderCertificate));
                using(var cert=new X509Certificate2(leaf.Certificate))
                using(var sha=SHA256.Create()){
                    string fingerprint=BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-","");
                    if(!pins.Contains(cert.Thumbprint) && !pins.Contains(fingerprint))
                        throw new InvalidDataException("更新发布者证书不在本机指纹名单内。");
                }
            }finally{
                trust.Action=2; // WTD_STATEACTION_CLOSE also releases failed verification state.
                WinVerifyTrust(new IntPtr(-1),ref action,ref trust);
                Marshal.DestroyStructure(pointer,typeof(TrustFile));Marshal.FreeHGlobal(pointer);
            }
        }

        static XmlDocument LoadConfig(string path)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader=XmlReader.Create(path,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit })) doc.Load(reader);
            return doc;
        }

        internal static void Install(string stage, string target, Version version)
        {
            InstallAndLaunch(stage, target, version, null);
        }

        static void InstallAndLaunch(string stage, string target, Version version, Action<string> launch)
        {
            // Extract again from the hashed ZIP. Replace from the same volume, keeping each previous file.
            string work = Path.Combine(target, ".update-" + Guid.NewGuid().ToString("N"));
            var changed = new List<string>();
            Directory.CreateDirectory(work);
            try
            {
                ExtractPackage(stage,version,work);
                string config = Files[1], old = Path.Combine(target,config);
                if (File.Exists(old))
                {
                    var previous=LoadConfig(old); var next=LoadConfig(Path.Combine(work,config));
                    var settings=next.SelectSingleNode("/configuration/appSettings");
                    if(settings==null) throw new InvalidDataException("更新配置缺少 appSettings。");
                    foreach(XmlElement entry in previous.SelectNodes("/configuration/appSettings/add"))
                    {
                        string key=entry.GetAttribute("key");
                        if(!key.StartsWith("Station.",StringComparison.OrdinalIgnoreCase)) continue;
                        foreach(XmlElement item in settings.SelectNodes("add"))
                            if(string.Equals(item.GetAttribute("key"),key,StringComparison.OrdinalIgnoreCase)) settings.RemoveChild(item);
                        settings.AppendChild(next.ImportNode(entry,true));
                    }
                    next.Save(Path.Combine(work,config));
                }
                VerifyInstalledPolicy(Path.Combine(work,Files[0]),target);
                foreach(string file in Files)
                {
                    string from=Path.Combine(work,file), to=Path.Combine(target,file);
                    if(File.Exists(to)) File.Replace(from,to,Path.Combine(work,file+".bak"));
                    else File.Move(from,to);
                    changed.Add(file);
                }
                if (launch != null) launch(Path.Combine(target, Files[0]));
            }
            catch (Exception failure)
            {
                var errors = new List<string>();
                changed.Reverse();
                foreach(string file in changed)
                {
                    string backup=Path.Combine(work,file+".bak"), to=Path.Combine(target,file);
                    try
                    {
                        if (File.Exists(backup)) File.Replace(backup, to, null);
                        else File.Delete(to);
                    }
                    catch (Exception e) { errors.Add(file + "：" + e.Message); }
                }
                if (errors.Count != 0)
                    throw new IOException(failure.Message + "。部分文件恢复失败，备份目录：" + work + "。" + string.Join("；", errors), failure);
                TryCleanWork(work);
                throw;
            }
            TryCleanWork(work);
        }

        static void TryCleanWork(string work)
        {
            try { Directory.Delete(work, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void LaunchInstalled(string exe)
        {
            try
            {
                using (var app = Process.Start(new ProcessStartInfo(exe) {
                    WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false }))
                {
                    if (app == null) throw new IOException("未创建新版程序进程。");
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new IOException("Windows 无法启动新版程序（错误 " + ex.NativeErrorCode + "）：" + ex.Message, ex);
            }
        }

        internal static int Worker(string[] args)
        {
            try
            {
                if(args.Length!=5) throw new ArgumentException("更新参数不完整。");
                string dir=AppDomain.CurrentDomain.BaseDirectory, target=Path.GetFullPath(args[3]);
                using(var old=Process.GetProcessById(int.Parse(args[1],CultureInfo.InvariantCulture)))
                {
                    if(old.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)!=args[2] ||
                       !string.Equals(old.MainModule.FileName,Path.Combine(target,Files[0]),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("原进程身份不匹配。");
                    File.WriteAllText(Path.Combine(dir,"worker.ready"),"ready");
                    if(!old.WaitForExit(60000)) throw new TimeoutException("原程序尚未关闭，更新已取消。");
                }
                var version=new Version(args[4]);
                if(version<=Current) throw new InvalidOperationException("目标版本未提升。");
                InstallAndLaunch(dir, target, version, LaunchInstalled);
                return 0;
            }
            catch(Exception ex)
            {
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"worker-error.txt"),ex.Message);
                if(Environment.GetEnvironmentVariable("ARTCAPTURE_NO_PREFS")!="1")
                    System.Windows.Forms.MessageBox.Show("更新未完成："+ex.Message+"\n可从 GitHub Release 手动下载。","ArtCapture");
                return 1;
            }
        }
    }
}
