using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed class Mirror {
    internal enum Tab { Usb, Wifi }
    internal sealed class UsbDevice {
        public string Serial;
        public string State;
        public string Model;
    }
    const string DownloadPage="https://f-droid.org/packages/info.dvkr.screenstream/";
    const string ScrcpyPage="https://github.com/Genymobile/scrcpy/releases/latest";
    static readonly Regex SerialPattern=new Regex(@"\A[A-Za-z0-9._:-]+\z",RegexOptions.CultureInvariant);
    static readonly Regex TcpSerialPattern=new Regex(@"\A\d{1,3}(?:\.\d{1,3}){3}:\d+\z",RegexOptions.CultureInvariant);
    readonly Window window;
    Tab activeTab;
    bool connecting, usbChecking;
    string scrcpyPath, adbPath, wingetPath, scrcpyVersion="", lastUsbSerial, lastScrcpyError="";
    int scrcpyMajor;
    Process scrcpyProc;
    UsbDevice[] lastUsbDevices=new UsbDevice[0];
    readonly System.Windows.Threading.DispatcherTimer usbPoll;
    static Stream Asset(string name) {return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);}
    T Get<T>(string id) where T:class {return (T)window.FindName(id);}
    static Brush ColorOf(string hex) {return (Brush)new BrushConverter().ConvertFromString(hex);}
    static BitmapImage Icon(string name) {
        using (var f=Asset(name)) {
            var bmp=new BitmapImage(); bmp.BeginInit();
            bmp.CacheOption=BitmapCacheOption.OnLoad; bmp.StreamSource=f; bmp.EndInit();
            bmp.Freeze(); return bmp;
        }
    }
    void ShowTab(Tab tab) {
        activeTab=tab;
        Get<Grid>("LanPane").Visibility=tab==Tab.Wifi ? Visibility.Visible:Visibility.Collapsed;
        Get<Grid>("UsbPane").Visibility=tab==Tab.Usb ? Visibility.Visible:Visibility.Collapsed;
        SetTabStyle("UsbTab",tab==Tab.Usb);
        SetTabStyle("LanTab",tab==Tab.Wifi);
        if(tab==Tab.Wifi) {
            Get<TextBlock>("Tip").Text="本地画面未经加密。只在可信的家庭 Wi-Fi 或个人热点使用，勿在公共网络共享。";
            usbPoll.Stop();
        } else {
            Get<TextBlock>("Tip").Text="画面走数据线直传，不依赖 Wi-Fi。只看画面只需「USB 调试」；反控需再开「USB 调试（安全设置）」。";
            if(window.IsLoaded) {
                RefreshUsbAsync(false);
                usbPoll.Start();
            }
        }
        Get<Button>("Connect").IsDefault=tab==Tab.Wifi;
        Get<Button>("UsbAction").IsDefault=tab==Tab.Usb;
        if(tab==Tab.Wifi) Get<TextBox>("Address").Focus();
    }
    void SetTabStyle(string id,bool active) {
        Button tab=Get<Button>(id);
        tab.Background=ColorOf(active?"#FFFFFF":"Transparent");
        tab.Foreground=ColorOf(active?"#0F172A":"#475569");
        tab.BorderBrush=ColorOf(active?"#D8E1EC":"Transparent");
        tab.FontWeight=active ? FontWeights.SemiBold:FontWeights.Normal;
    }
    static void Open(string address) {
        Process.Start(new ProcessStartInfo(address){UseShellExecute=true});
    }
    // Accept only literal RFC 1918 IPv4 endpoints. No credentials, custom schemes, paths or commands.
    internal static Uri Endpoint(string raw) {
        var m=Regex.Match(raw.Trim(),@"\A(?:http://)?([0-9]{1,3}(?:\.[0-9]{1,3}){3})(?::([0-9]{1,5}))?/?\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!m.Success)return null;
        string[] parts=m.Groups[1].Value.Split('.');
        var b=new byte[4];
        for(int i=0;i<4;i++) {
            if(parts[i].Length>1 && parts[i][0]=='0')return null;
            if(!byte.TryParse(parts[i],out b[i])) return null;
        }
        if(!(b[0]==10 || (b[0]==192 && b[1]==168) || (b[0]==172 && b[1]>=16 && b[1]<=31)))return null;
        int port=m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : raw.Trim().StartsWith("http://",StringComparison.OrdinalIgnoreCase) ? 80:8080;
        if(port<1 || port>65535)return null;
        return new UriBuilder(Uri.UriSchemeHttp,new IPAddress(b).ToString(),port).Uri;
    }
    static async Task<bool> Reachable(Uri dest) {
        using(var tcp=new TcpClient(AddressFamily.InterNetwork)) {
            try {
                var dial=tcp.ConnectAsync(IPAddress.Parse(dest.Host),dest.Port);
                if(await Task.WhenAny(dial,Task.Delay(4200))!=dial) return false;
                await dial;
                return tcp.Connected;
            }catch(SocketException){return false;}
        }
    }
    static void OpenViewer(Uri dest) {
        var edge=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Microsoft\Edge\Application\msedge.exe");
        if(File.Exists(edge)) {
            try {Process.Start(new ProcessStartInfo(edge,"--app="+dest.AbsoluteUri){UseShellExecute=false});return;}
            catch(Win32Exception){}
        }
        Open(dest.AbsoluteUri);
    }
    void Transfer(object sender,RoutedEventArgs args) {
        var status=Get<TextBlock>("LanStatus");
        var py=@"D:\Program Files\Python\python.exe";
        var helper=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"transfer.py");
        if(!File.Exists(py)||!File.Exists(helper)) {status.Text="缺少本机传输工具。可从安装包目录把 APK 传到平板。";return;}
        foreach(var card in NetworkInterface.GetAllNetworkInterfaces()) {
            if(card.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211 || card.OperationalStatus!=OperationalStatus.Up)continue;
            foreach(var addr in card.GetIPProperties().UnicastAddresses) {
                if(addr.Address.AddressFamily!=AddressFamily.InterNetwork || Endpoint(addr.Address.ToString())==null)continue;
                int prefix=0;
                foreach(byte n in addr.IPv4Mask.GetAddressBytes())for(int bit=0;bit<8;bit++)prefix+=(n>>bit)&1;
                if(MessageBox.Show(window,"将在当前 Wi-Fi 上提供已校验的 ScreenStream 安装包，最长 10 分钟。请只在可信网络使用。继续吗？","传送安装包",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                Process.Start(new ProcessStartInfo(py,"-I -B \""+helper+"\" "+addr.Address+" "+prefix){UseShellExecute=false,CreateNoWindow=true});
                status.Text="请在平板浏览器输入传输窗口里的地址。安装后关闭传输窗口，再填写平板上显示的投屏地址。";
                return;
            }
        }
        status.Text="请将两台设备连到同一可信的家庭 Wi-Fi 或个人热点后，再点「从电脑传安装包」。";
    }
    async void Connect(object sender,RoutedEventArgs args) {
        if(connecting || activeTab!=Tab.Wifi) return;
        var tip=Get<TextBlock>("LanStatus");
        var input=Get<TextBox>("Address");
        var dest=Endpoint(input.Text);
        if(dest==null) {
            tip.Text="请填写平板显示的局域网 IPv4 地址和端口，例如 192.168.1.25:8080。若是公网地址，请改用个人热点。";
            return;
        }
        connecting=true; input.IsEnabled=Get<Button>("Connect").IsEnabled=false;
        tip.Text="正在连接 "+dest.Authority+" …";
        try {
            if(!await Reachable(dest)) {tip.Text="连接超时或被拒绝。请核对平板地址、端口和共享状态。若 Wi-Fi 隔离了设备，请改用个人热点。";return;}
            if(activeTab!=Tab.Wifi || !window.IsVisible) return;
            OpenViewer(dest);
            tip.Text="已打开接收页。按提示输入平板上的 PIN，按 F11 切换全屏。结束后请在平板上停止共享。";
        } finally {connecting=false; input.IsEnabled=Get<Button>("Connect").IsEnabled=true;}
    }
    static string ToolsScrcpyDir {
        get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools","scrcpy");}
    }
    static string FindOnPath(string fileName) {
        var pathEnv=Environment.GetEnvironmentVariable("PATH");
        if(string.IsNullOrEmpty(pathEnv)) return null;
        foreach(var raw in pathEnv.Split(Path.PathSeparator)) {
            var dir=raw.Trim().Trim('"');
            if(dir.Length==0) continue;
            try {
                var full=Path.Combine(dir,fileName);
                if(File.Exists(full)) return full;
            } catch(ArgumentException) {}
        }
        return null;
    }
    static string FindInWinGet(string packagePrefix,string fileName) {
        var localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrEmpty(localApp)) return null;
        var pkgs=Path.Combine(localApp,"Microsoft","WinGet","Packages");
        if(Directory.Exists(pkgs)) {
            try {
                foreach(var pkgDir in Directory.GetDirectories(pkgs,packagePrefix+"*")) {
                    var direct=Path.Combine(pkgDir,fileName);
                    if(File.Exists(direct)) return direct;
                    foreach(var sub in Directory.GetDirectories(pkgDir)) {
                        var nested=Path.Combine(sub,fileName);
                        if(File.Exists(nested)) return nested;
                    }
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        var link=Path.Combine(localApp,"Microsoft","WinGet","Links",fileName);
        if(File.Exists(link)) return link;
        return null;
    }
    static string FindScrcpy() {
        var baseDir=AppDomain.CurrentDomain.BaseDirectory;
        foreach(var candidate in new[]{
            Path.Combine(baseDir,"tools","scrcpy","scrcpy.exe"),
            Path.Combine(baseDir,"scrcpy","scrcpy.exe"),
            Path.Combine(baseDir,"scrcpy.exe")
        }) if(File.Exists(candidate)) return candidate;
        var toolsDir=Path.Combine(baseDir,"tools");
        if(Directory.Exists(toolsDir)) {
            try {
                foreach(var sub in Directory.GetDirectories(toolsDir)) {
                    var nested=Path.Combine(sub,"scrcpy.exe");
                    if(File.Exists(nested)) return nested;
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        var wg=FindInWinGet("Genymobile.scrcpy","scrcpy.exe");
        if(wg!=null) return wg;
        return FindOnPath("scrcpy.exe");
    }
    static string FindAdb(string scrcpyExe) {
        if(!string.IsNullOrEmpty(scrcpyExe)) {
            var beside=Path.Combine(Path.GetDirectoryName(scrcpyExe),"adb.exe");
            if(File.Exists(beside)) return beside;
        }
        var baseDir=AppDomain.CurrentDomain.BaseDirectory;
        var bundled=Path.Combine(baseDir,"tools","platform-tools","adb.exe");
        if(File.Exists(bundled)) return bundled;
        var localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!string.IsNullOrEmpty(localApp)) {
            var sdk=Path.Combine(localApp,"Android","Sdk","platform-tools","adb.exe");
            if(File.Exists(sdk)) return sdk;
        }
        var wgAdb=FindInWinGet("Genymobile.scrcpy","adb.exe");
        if(wgAdb!=null) return wgAdb;
        return FindOnPath("adb.exe");
    }
    static string FindWinget() {
        var onPath=FindOnPath("winget.exe");
        if(onPath!=null) return onPath;
        var localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!string.IsNullOrEmpty(localApp)) {
            var alias=Path.Combine(localApp,"Microsoft","WindowsApps","winget.exe");
            if(File.Exists(alias)) return alias;
        }
        return null;
    }
    internal static string ParseScrcpyVersion(string output) {
        if(string.IsNullOrEmpty(output)) return "";
        var m=Regex.Match(output,@"scrcpy\s+([0-9]+(?:\.[0-9]+)*)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value:"";
    }
    internal static int ParseScrcpyMajor(string output) {
        var ver=ParseScrcpyVersion(output);
        if(ver.Length==0) return 0;
        int dot=ver.IndexOf('.');
        int major;
        return int.TryParse(dot>0?ver.Substring(0,dot):ver,out major) ? major:0;
    }
    internal static bool IsUsbSerial(string serial) {
        if(string.IsNullOrEmpty(serial) || !SerialPattern.IsMatch(serial)) return false;
        if(serial.StartsWith("[",StringComparison.Ordinal)) return false;
        if(TcpSerialPattern.IsMatch(serial)) return false;
        if(serial.IndexOf("._adb-tls-connect._tcp",StringComparison.OrdinalIgnoreCase)>=0) return false;
        if(serial.IndexOf("._adb._tcp",StringComparison.OrdinalIgnoreCase)>=0) return false;
        return true;
    }
    internal static UsbDevice[] ParseUsbDevices(string output) {
        var list=new List<UsbDevice>();
        if(string.IsNullOrEmpty(output)) return list.ToArray();
        foreach(var raw in output.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
            var line=raw.Trim();
            if(line.Length==0 || line.StartsWith("List of devices",StringComparison.OrdinalIgnoreCase) || line.StartsWith("*",StringComparison.Ordinal)) continue;
            var parts=Regex.Split(line,@"\s+");
            if(parts.Length<2) continue;
            var serial=parts[0];
            var state=parts[1].ToLowerInvariant();
            if(!IsUsbSerial(serial)) continue;
            if(state!="device" && state!="unauthorized" && state!="offline" && state!="recovery" && state!="sideload") continue;
            string model=null;
            for(int i=2;i<parts.Length;i++) {
                if(parts[i].StartsWith("model:",StringComparison.OrdinalIgnoreCase)) {
                    model=parts[i].Substring(6).Replace('_',' ').Trim();
                    break;
                }
            }
            list.Add(new UsbDevice{Serial=serial,State=state,Model=model});
        }
        return list.ToArray();
    }
    internal static string BuildScrcpyArgs(string serial,bool readOnly,bool audio,bool stayAwake,int qualityIndex,int majorVersion) {
        if(!IsUsbSerial(serial)) return null;
        var args=new List<string>();
        args.Add("-s "+serial);
        if(readOnly) args.Add("--no-control");
        else if(stayAwake) args.Add("--stay-awake");
        if(!audio && majorVersion>=2) args.Add("--no-audio");
        if(qualityIndex==1) args.Add("-b 16M");
        else if(qualityIndex==2) {args.Add("-m 1280"); args.Add("-b 4M");}
        else {args.Add("-m 1920"); args.Add("-b 8M");}
        args.Add("--window-title=\"小米平板有线投屏\"");
        return string.Join(" ",args.ToArray());
    }
    static void EnsureAdbServer(string adbExe) {
        try {
            var psi=new ProcessStartInfo(adbExe,"start-server"){
                UseShellExecute=false,
                CreateNoWindow=true
            };
            using(var p=Process.Start(psi)) {
                if(p!=null && !p.WaitForExit(6000)) {
                    try {p.Kill();} catch(Exception) {}
                }
            }
        } catch(Exception) {}
    }
    internal static string RunToolText(string exe,string arguments,int timeoutMs) {
        var psi=new ProcessStartInfo(exe,arguments){
            UseShellExecute=false,
            CreateNoWindow=true,
            RedirectStandardOutput=true,
            RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,
            StandardErrorEncoding=Encoding.UTF8
        };
        using(var p=Process.Start(psi)) {
            if(p==null) return null;
            var stdout=new StringBuilder();
            var outDone=new System.Threading.ManualResetEvent(false);
            var errDone=new System.Threading.ManualResetEvent(false);
            var doneLock=new object();
            bool doneClosed=false;
            p.OutputDataReceived+=delegate(object s,DataReceivedEventArgs e){
                if(e.Data==null) {lock(doneLock) if(!doneClosed) outDone.Set();}
                else lock(stdout) stdout.AppendLine(e.Data);
            };
            p.ErrorDataReceived+=delegate(object s,DataReceivedEventArgs e){
                if(e.Data==null) {lock(doneLock) if(!doneClosed) errDone.Set();}
            };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            bool exited=p.WaitForExit(timeoutMs);
            if(!exited) {
                try {p.Kill();} catch(Exception) {}
            } else {
                // Bounded wait avoids deadlock if a spawned background daemon (e.g. adb server) inherits pipe handles.
                outDone.WaitOne(300);
                errDone.WaitOne(100);
            }
            try {p.CancelOutputRead(); p.CancelErrorRead();} catch(Exception) {}
            lock(doneLock) {
                doneClosed=true;
                outDone.Close();
                errDone.Close();
            }
            if(!exited) return null;
            lock(stdout) return stdout.ToString();
        }
    }
    bool IsScrcpyRunning {
        get {
            try {return scrcpyProc!=null && !scrcpyProc.HasExited;}
            catch(Exception) {return false;}
        }
    }
    void UpdateUsbOptionsEnabled() {
        bool readOnly=Get<CheckBox>("UsbReadOnly").IsChecked==true;
        var stay=Get<CheckBox>("UsbStayAwake");
        if(readOnly) {stay.IsChecked=false; stay.IsEnabled=false;}
        else stay.IsEnabled=true;
        bool hasScrcpy=!string.IsNullOrEmpty(scrcpyPath);
        Get<CheckBox>("UsbAudio").IsEnabled=!hasScrcpy || scrcpyMajor==0 || scrcpyMajor>=2;
    }
    void SetUsbTone(string bg,string border,string dot,string headFg,string subFg,string badgeBg,string badgeFg,string badgeText) {
        var banner=Get<Border>("UsbBanner");
        banner.Background=ColorOf(bg);
        banner.BorderBrush=ColorOf(border);
        Get<System.Windows.Shapes.Ellipse>("UsbDot").Fill=ColorOf(dot);
        Get<TextBlock>("UsbHeadline").Foreground=ColorOf(headFg);
        Get<TextBlock>("UsbStatus").Foreground=ColorOf(subFg);
        var badge=Get<Border>("UsbBadge");
        if(string.IsNullOrEmpty(badgeText)) {
            badge.Visibility=Visibility.Collapsed;
        } else {
            badge.Background=ColorOf(badgeBg);
            Get<TextBlock>("UsbBadgeText").Foreground=ColorOf(badgeFg);
            Get<TextBlock>("UsbBadgeText").Text=badgeText;
            badge.Visibility=Visibility.Visible;
        }
    }
    void RenderUsbState(string errorOverride) {
        UpdateUsbOptionsEnabled();
        var head=Get<TextBlock>("UsbHeadline");
        var status=Get<TextBlock>("UsbStatus");
        var action=Get<Button>("UsbAction");
        string verText=scrcpyVersion.Length>0 ? ("scrcpy "+scrcpyVersion) : (scrcpyMajor>0 ? ("scrcpy "+scrcpyMajor+".x") : "scrcpy");
        if(IsScrcpyRunning) {
            SetUsbTone("#EFF6FF","#BFDBFE","#2563EB","#1E40AF","#1E3A8A","#DBEAFE","#1D4ED8","投屏中");
            head.Text="正在有线投屏…";
            status.Text="设备："+(string.IsNullOrEmpty(lastUsbSerial)?"USB 平板":lastUsbSerial)+"。点击「停止投屏」或直接关闭画面窗口即可结束。";
            action.Content="停止投屏";
            action.Background=ColorOf("#DC2626");
            action.IsEnabled=true;
            return;
        }
        action.Background=ColorOf("#2563EB");
        if(string.IsNullOrEmpty(scrcpyPath)) {
            SetUsbTone("#FFF7ED","#FED7AA","#F97316","#9A3412","#7C2D12","#FFEDD5","#C2410C","缺少组件");
            head.Text="未检测到 scrcpy 组件";
            status.Text=wingetPath!=null
                ?"点击「安装 scrcpy」通过 Winget 安装，或解压官方压缩包到 tools\\scrcpy\\ 后点「刷新设备」。"
                :"点击「下载 scrcpy」获取官方压缩包，解压到 tools\\scrcpy\\ 后点「刷新设备」。";
            action.Content=wingetPath!=null?"安装 scrcpy":"打开下载页";
            action.IsEnabled=true;
            return;
        }
        if(string.IsNullOrEmpty(adbPath)) {
            SetUsbTone("#FEF2F2","#FECACA","#EF4444","#991B1B","#7F1D1D","#FEE2E2","#B91C1C","缺少 adb");
            head.Text="未检测到 adb.exe";
            status.Text="已找到 "+verText+"，但同目录缺少 adb.exe。请使用完整的官方 scrcpy 压缩包。";
            action.Content="开始有线投屏";
            action.IsEnabled=false;
            return;
        }
        var ready=new List<UsbDevice>();
        var unauth=new List<UsbDevice>();
        var offline=new List<UsbDevice>();
        foreach(var d in lastUsbDevices) {
            if(d.State=="device") ready.Add(d);
            else if(d.State=="unauthorized") unauth.Add(d);
            else offline.Add(d);
        }
        if(ready.Count==1) {
            var dev=ready[0];
            lastUsbSerial=dev.Serial;
            if(!string.IsNullOrEmpty(errorOverride)) SetUsbTone("#FEF2F2","#FECACA","#EF4444","#991B1B","#7F1D1D","#FEE2E2","#B91C1C",verText);
            else SetUsbTone("#ECFDF5","#A7F3D0","#10B981","#065F46","#047857","#D1FAE5","#047857",verText);
            head.Text="已连接："+(string.IsNullOrEmpty(dev.Model)?dev.Serial:dev.Model);
            status.Text=errorOverride ?? ("序列号 "+dev.Serial+" · 画面走 USB 数据线直传，不依赖 Wi-Fi。");
            action.Content="开始有线投屏";
            action.IsEnabled=true;
        } else if(ready.Count>1) {
            lastUsbSerial=null;
            SetUsbTone("#FFFBEB","#FDE68A","#F59E0B","#92400E","#78350F","#FEF3C7","#B45309",ready.Count+" 台设备");
            head.Text="检测到 "+ready.Count+" 台 USB 设备";
            status.Text=errorOverride ?? "为避免连错设备，请先拔掉其他手机或平板，只保留目标小米平板。";
            action.Content="开始有线投屏";
            action.IsEnabled=false;
        } else if(unauth.Count>0) {
            lastUsbSerial=null;
            SetUsbTone("#FFFBEB","#FDE68A","#F59E0B","#92400E","#78350F","#FEF3C7","#B45309","待授权");
            head.Text="请在平板上允许 USB 调试";
            status.Text=errorOverride ?? "已识别到数据线设备，请在平板弹窗勾选「一律允许」并点确定。若未弹窗，可撤销授权后重插。";
            action.Content="开始有线投屏";
            action.IsEnabled=false;
        } else if(offline.Count>0) {
            lastUsbSerial=null;
            SetUsbTone("#FEF2F2","#FECACA","#EF4444","#991B1B","#7F1D1D","#FEE2E2","#B91C1C","连接异常");
            head.Text="USB 设备状态异常（offline）";
            status.Text=errorOverride ?? "请重新插拔数据线，或关闭再打开平板的「USB 调试」后点「刷新设备」。";
            action.Content="开始有线投屏";
            action.IsEnabled=false;
        } else {
            lastUsbSerial=null;
            SetUsbTone("#F5F8FC","#E2E8F0","#94A3B8","#1E293B","#475569","#E2E8F0","#334155",verText);
            head.Text="未检测到 USB 平板";
            status.Text=errorOverride ?? ("已就绪，请用可传输数据的数据线连接平板，并确认平板已开启「USB 调试」。");
            action.Content="开始有线投屏";
            action.IsEnabled=false;
        }
    }
    void RefreshUsbAsync(bool manual) {
        if(usbChecking || IsScrcpyRunning) {
            if(IsScrcpyRunning) RenderUsbState(null);
            return;
        }
        usbChecking=true;
        var refreshBtn=Get<Button>("UsbRefresh");
        if(manual) {
            refreshBtn.IsEnabled=false;
            refreshBtn.Content="刷新中…";
        }
        var disp=window.Dispatcher;
        Task.Run(delegate {
            var sPath=FindScrcpy();
            var aPath=FindAdb(sPath);
            var wPath=FindWinget();
            var ver="";
            int major=0;
            if(!string.IsNullOrEmpty(sPath)) {
                try {
                    var vRaw=RunToolText(sPath,"--version",4000);
                    ver=ParseScrcpyVersion(vRaw);
                    major=ParseScrcpyMajor(vRaw);
                } catch(Exception) {}
            }
            var devs=new UsbDevice[0];
            string err=null;
            if(!string.IsNullOrEmpty(sPath) && !string.IsNullOrEmpty(aPath)) {
                try {
                    EnsureAdbServer(aPath);
                    var raw=RunToolText(aPath,"devices -l",5000);
                    if(raw==null) err="检测 USB 设备超时。请重新插拔数据线后再点「刷新设备」。";
                    else devs=ParseUsbDevices(raw);
                } catch(Exception) {err="无法启动 adb 检测设备，请检查 tools\\scrcpy 目录是否完整。";}
            }
            return Tuple.Create(sPath,aPath,wPath,ver,major,devs,err);
        }).ContinueWith(delegate(Task<Tuple<string,string,string,string,int,UsbDevice[],string>> t) {
            if(disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            try {
                disp.BeginInvoke(new Action(delegate {
                    try {
                        if(t.IsFaulted || t.IsCanceled) {
                            RenderUsbState("检测 USB 设备时发生异常，请点「刷新设备」重试。");
                            return;
                        }
                        var result=t.Result;
                        scrcpyPath=result.Item1;
                        adbPath=result.Item2;
                        wingetPath=result.Item3;
                        scrcpyVersion=result.Item4;
                        scrcpyMajor=result.Item5;
                        lastUsbDevices=result.Item6;
                        RenderUsbState(result.Item7 ?? (lastScrcpyError.Length>0?lastScrcpyError:null));
                    } finally {
                        usbChecking=false;
                        if(manual) {
                            refreshBtn.Content="刷新设备";
                            refreshBtn.IsEnabled=true;
                        }
                    }
                }));
            } catch(InvalidOperationException) {}
        });
    }
    void StopScrcpy() {
        var p=scrcpyProc;
        scrcpyProc=null;
        if(p==null) return;
        try {
            if(!p.HasExited) {
                p.CloseMainWindow();
                if(!p.WaitForExit(1500)) p.Kill();
            }
        } catch(Exception) {}
        try {p.Dispose();} catch(Exception) {}
        RenderUsbState(null);
    }
    void InstallScrcpy() {
        if(string.IsNullOrEmpty(wingetPath)) {Open(ScrcpyPage); return;}
        if(MessageBox.Show(window,"将打开命令窗口并运行 Winget 安装官方 scrcpy（内含 adb 工具），从 GitHub 下载。\n\n安装完成后回到本窗口点「刷新设备」即可。是否继续？",
            "安装 scrcpy",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK) return;
        try {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                "/k winget install --exact --id Genymobile.scrcpy"){UseShellExecute=true});
            Get<TextBlock>("UsbStatus").Text="已打开安装窗口。安装完成后，请回到这里点「刷新设备」。";
        } catch(Win32Exception) {
            Open(ScrcpyPage);
        }
    }
    void OpenToolsFolder() {
        try {
            var target=!string.IsNullOrEmpty(scrcpyPath) ? Path.GetDirectoryName(scrcpyPath) : ToolsScrcpyDir;
            Directory.CreateDirectory(target);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                "\""+target+"\""){UseShellExecute=false});
        } catch(Exception) {
            Get<TextBlock>("UsbStatus").Text="无法打开工具目录，请手动检查程序所在文件夹。";
        }
    }
    void UsbActionClick(object sender,RoutedEventArgs args) {
        if(IsScrcpyRunning) {StopScrcpy(); return;}
        if(string.IsNullOrEmpty(scrcpyPath)) {InstallScrcpy(); return;}
        if(string.IsNullOrEmpty(lastUsbSerial)) {RefreshUsbAsync(true); return;}
        bool readOnly=Get<CheckBox>("UsbReadOnly").IsChecked==true;
        bool audio=Get<CheckBox>("UsbAudio").IsChecked==true;
        bool stayAwake=Get<CheckBox>("UsbStayAwake").IsChecked==true;
        int quality=Get<ComboBox>("UsbQuality").SelectedIndex;
        var launchArgs=BuildScrcpyArgs(lastUsbSerial,readOnly,audio,stayAwake,quality,scrcpyMajor);
        if(launchArgs==null) {RefreshUsbAsync(true); return;}
        lastScrcpyError="";
        try {
            var psi=new ProcessStartInfo(scrcpyPath,launchArgs){
                WorkingDirectory=Path.GetDirectoryName(scrcpyPath),
                UseShellExecute=false,
                CreateNoWindow=true,
                RedirectStandardOutput=true,
                RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,
                StandardErrorEncoding=Encoding.UTF8
            };
            var proc=new Process{StartInfo=psi,EnableRaisingEvents=true};
            var errLines=new List<string>();
            DataReceivedEventHandler capture=delegate(object s,DataReceivedEventArgs e) {
                if(string.IsNullOrWhiteSpace(e.Data)) return;
                lock(errLines) {
                    if(e.Data.IndexOf("ERROR:",StringComparison.OrdinalIgnoreCase)>=0 || e.Data.IndexOf("WARN:",StringComparison.OrdinalIgnoreCase)>=0 || errLines.Count<4) {
                        if(errLines.Count>12) errLines.RemoveAt(0);
                        errLines.Add(e.Data.Trim());
                    }
                }
            };
            proc.OutputDataReceived+=capture;
            proc.ErrorDataReceived+=capture;
            proc.Exited+=delegate {
                int code=-1;
                try {code=proc.ExitCode;} catch(Exception) {}
                string errMsg=null;
                if(code!=0) {
                    lock(errLines) {
                        for(int i=errLines.Count-1;i>=0;i--) {
                            if(errLines[i].IndexOf("ERROR:",StringComparison.OrdinalIgnoreCase)>=0){errMsg=errLines[i];break;}
                        }
                        if(errMsg==null && errLines.Count>0) errMsg=errLines[errLines.Count-1];
                    }
                }
                if(window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished) {
                    try {proc.Dispose();} catch(Exception) {}
                    return;
                }
                try {
                    window.Dispatcher.BeginInvoke(new Action(delegate {
                        if(ReferenceEquals(scrcpyProc,proc)) scrcpyProc=null;
                        try {proc.Dispose();} catch(Exception) {}
                        lastScrcpyError=code!=0 ? ("投屏已退出（代码 "+code+"）"+(string.IsNullOrEmpty(errMsg)?"。":"："+errMsg)) : "";
                        RenderUsbState(lastScrcpyError.Length>0?lastScrcpyError:null);
                    }));
                } catch(InvalidOperationException) {
                    try {proc.Dispose();} catch(Exception) {}
                }
            };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            scrcpyProc=proc;
            RenderUsbState(null);
        } catch(Exception ex) {
            scrcpyProc=null;
            lastScrcpyError="启动 scrcpy 失败："+ex.Message;
            RenderUsbState(lastScrcpyError);
        }
    }
    Mirror() {
        using(var f=Asset("home.xaml")) window=(Window)XamlReader.Load(f);
        window.Height=Math.Min(window.Height,SystemParameters.WorkArea.Height-12);
        window.Width=Math.Min(window.Width,SystemParameters.WorkArea.Width-12);
        window.Icon=Get<Image>("AppMark").Source=Icon("app.ico");
        Get<Image>("QR").Source=Icon("qr.png");
        Get<Button>("UsbTab").Click+=delegate{ShowTab(Tab.Usb);};
        Get<Button>("LanTab").Click+=delegate{ShowTab(Tab.Wifi);};
        Get<Button>("Download").Click+=delegate{Open(DownloadPage);};
        Get<Button>("Transfer").Click+=Transfer;
        Get<Button>("UsbAction").Click+=UsbActionClick;
        Get<Button>("UsbRefresh").Click+=delegate{lastScrcpyError=""; RefreshUsbAsync(true);};
        Get<Button>("UsbFolder").Click+=delegate{OpenToolsFolder();};
        Get<Button>("UsbDownload").Click+=delegate{Open(ScrcpyPage);};
        Get<CheckBox>("UsbReadOnly").Click+=delegate{UpdateUsbOptionsEnabled();};
        bool useNju=false;
        Get<Button>("SwitchQR").Click+=delegate{
            useNju=!useNju;
            Get<Image>("QR").Source=Icon(useNju?"nju.png":"qr.png");
            Get<Button>("SwitchQR").Content=useNju?"南大镜像 · 换清华":"清华镜像 · 换南大";
        };
        Get<Button>("LocalAPK").Click+=delegate{
            var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ScreenStream-4.5.4.apk");
            if(!File.Exists(file)){Get<TextBlock>("LanStatus").Text="未找到安装包。请用平板浏览器扫描右侧二维码。"; return;}
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                "/select,\""+file+"\""){UseShellExecute=false});
        };
        Get<TextBox>("Address").TextChanged+=delegate{
            Get<TextBlock>("Placeholder").Visibility=Get<TextBox>("Address").Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        };
        Get<Button>("Connect").Click+=Connect;
        usbPoll=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};
        usbPoll.Tick+=delegate{
            if(activeTab==Tab.Usb && !IsScrcpyRunning && !string.IsNullOrEmpty(scrcpyPath)) RefreshUsbAsync(false);
        };
        window.Loaded+=delegate{
            if(activeTab==Tab.Usb) {
                RefreshUsbAsync(false);
                usbPoll.Start();
            }
        };
        window.Closed+=delegate{usbPoll.Stop();};
        ShowTab(Tab.Usb);
    }
    [STAThread] static int Main(string[] args) {
        var app=new Application();
        if(args.Length==1 && args[0]=="--self-test"){
            var ui=new Mirror();
            foreach(string s in new[]{"localhost","http://127.0.0.1","https://192.168.1.2/","1.2.3.4","192.168.2.4:0","172.32.1.2","10.0.0.2:65536","192.168.1.2 --test","10.0.0.2/user","010.0.0.1","10.0.0.1@evil.net"}) if(Endpoint(s)!=null)return 2;
            foreach(string s in new[]{"http://192.168.1.2:8080/","172.31.255.2:8888","10.0.0.1","192.168.0.8:8080"}) if(Endpoint(s)==null)return 3;
            if(Endpoint("10.0.0.1").Port!=8080 || Endpoint("http://10.0.0.1").Port!=80) return 4;
            if(!ui.TestLayout(Tab.Usb) || !ui.TestLayout(Tab.Wifi))return 5;
            if(ParseScrcpyMajor("scrcpy 3.0 <https://github.com/Genymobile/scrcpy>")!=3 || ParseScrcpyVersion("scrcpy 5.1 <https://github.com/Genymobile/scrcpy>")!="5.1") return 6;
            if(ParseScrcpyMajor("scrcpy 1.25")!=1 || ParseScrcpyMajor("unknown")!=0) return 7;
            var parsed=ParseUsbDevices("List of devices attached\r\n* daemon started successfully\r\nabc123\tdevice product:nabu model:21051182C device:nabu transport_id:1\r\n192.168.1.25:5555\tdevice product:nabu model:wifi\r\nadb-abc._adb-tls-connect._tcp\tdevice model:tls\r\nxyz789\tunauthorized transport_id:2\r\n");
            if(parsed.Length!=2 || parsed[0].Serial!="abc123" || parsed[0].Model!="21051182C" || parsed[1].State!="unauthorized") return 8;
            var roArgs=BuildScrcpyArgs("abc123",true,false,true,0,3);
            if(roArgs==null || !roArgs.Contains("--no-control") || roArgs.Contains("--stay-awake") || !roArgs.Contains("--no-audio") || !roArgs.Contains("-m 1920")) return 9;
            var ctrlArgs=BuildScrcpyArgs("abc123",false,true,true,1,3);
            if(ctrlArgs==null || ctrlArgs.Contains("--no-control") || !ctrlArgs.Contains("--stay-awake") || ctrlArgs.Contains("--no-audio") || !ctrlArgs.Contains("-b 16M")) return 10;
            var v1Args=BuildScrcpyArgs("abc123",true,false,false,2,1);
            if(v1Args==null || v1Args.Contains("--no-audio") || !v1Args.Contains("-m 1280")) return 11;
            if(BuildScrcpyArgs("192.168.1.5:5555",true,false,false,0,3)!=null || BuildScrcpyArgs("abc;whoami",true,false,false,0,3)!=null) return 12;
            var cmdText=RunToolText(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/c echo pipe-ok",3000);
            if(cmdText==null || cmdText.IndexOf("pipe-ok",StringComparison.Ordinal)<0) return 13;
            return 0;
        }
        app.DispatcherUnhandledException+=delegate(object sender,System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e) {
            MessageBox.Show("无法打开指定功能。"+e.Exception.Message,"小米平板投屏",MessageBoxButton.OK,MessageBoxImage.Warning);
            e.Handled=true;
        };
        return app.Run(new Mirror().window);
    }
    bool TestLayout(Tab tab) {
        ShowTab(tab);
        if(tab==Tab.Usb) {
            wingetPath=FindWinget();
            if(scrcpyPath==null) {scrcpyPath="C:\\demo\\scrcpy.exe"; adbPath="C:\\demo\\adb.exe"; scrcpyVersion="5.1"; scrcpyMajor=5; lastUsbDevices=new[]{new UsbDevice{Serial="e6aad1bc",State="device",Model="Xiaomi Pad 5"}};}
            RenderUsbState(null);
            scrcpyPath=null; adbPath=null; scrcpyVersion=""; scrcpyMajor=0; lastUsbDevices=new UsbDevice[0];
        }
        var v=(FrameworkElement)window.Content;
        var sz=new Size(744,529);
        v.Measure(sz);v.Arrange(new Rect(sz));v.UpdateLayout();
        var shot=new RenderTargetBitmap(1116,794,144,144,PixelFormats.Pbgra32);
        shot.Render(v);
        var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(shot));
        string name=tab==Tab.Wifi?"wifi":"usb";
        using(var f=File.Create(Path.Combine(Path.GetTempPath(),"PadMirror_"+name+".png")))enc.Save(f);
        string pane=tab==Tab.Wifi?"LanPane":"UsbPane";
        return Get<Grid>(pane).ActualWidth>0;
    }
}
