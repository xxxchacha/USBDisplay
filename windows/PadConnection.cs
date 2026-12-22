using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace UsbDisplay {
    // Each session and its clock/guard/cleanup tasks keep the same target.
    // In particular a Wi-Fi failure must never fall through to a USB device.
    internal sealed class PadConnection {
        public static readonly PadConnection Usb=new PadConnection(null);
        public readonly string Endpoint,Id;
        public bool Wireless {get{return Endpoint!=null;}}
        public string Name {get{return Wireless?"Wi-Fi":"USB";}}
        public string Label {get{return Wireless?"Wi-Fi  ·  "+Endpoint:"USB";}}
        readonly string selector;
        bool owned;
        PadConnection(string endpoint,string serial=null){
            Endpoint=endpoint;Id=endpoint??serial;
            selector=endpoint==null&&serial==null?"-d ":"-s "+(endpoint??serial)+" ";
        }
        internal static PadConnection ForUsb(string serial){
            if(!Regex.IsMatch(serial??"",@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z") || serial.Equals("unknown",StringComparison.OrdinalIgnoreCase) || serial.Trim('0').Length==0||serial.IndexOf("._adb",StringComparison.OrdinalIgnoreCase)>=0)
                throw new ArgumentException("USB 序列号无效。");
            return new PadConnection(null,serial);
        }
        internal static string Devices(){return Host("devices -l",2200);}
        internal static string Services(){
            try{return Host("mdns services",2400);}catch(IOException){return "";}
        }
        public ProcessStartInfo Info(string command){return Tools.Info(Tools.Adb,selector+command);}
        public string Cmd(string command,int timeout=6000){return Run(Info(command),timeout,null);}
        static string Host(string command,int timeout,string code=null){
            return Run(Tools.Info(Tools.Adb,command),timeout,code);
        }
        static string Run(ProcessStartInfo start,int timeout,string code){
            start.RedirectStandardInput=code!=null;start.StandardOutputEncoding=Encoding.UTF8;
            using(Process p=Process.Start(start)){
                var output=p.StandardOutput.ReadToEndAsync();
                var error=p.StandardError.ReadToEndAsync();
                if(code!=null){
                    // adb pair reads one line from stdin. Do not put the OTP
                    // in process arguments, diagnostic text or settings.
                    using(var input=p.StandardInput.BaseStream){
                        byte[] bytes=Encoding.ASCII.GetBytes(code+"\n");
                        input.Write(bytes,0,bytes.Length);
                    }
                }
                if(!p.WaitForExit(timeout)){
                    try{p.Kill();}catch{}
                    throw new IOException("ADB 操作超时，请检查连接和授权提示。");
                }
                string r=output.Result.Trim(),err=error.Result.Trim();
                if(p.ExitCode!=0||r.Contains("Error:")||err.Contains("Error:")||r.Contains("Failure ["))
                    throw new IOException(code!=null?PairFailure(err+" "+r):("ADB "+err+" "+r).Trim());
                return code==null?r:r+" "+err;
            }
        }
        public void RequireAndroid(){
            int api;
            if(!int.TryParse(Cmd("shell getprop ro.build.version.sdk"),out api)||api<30)
                throw new IOException("此版本需要 Android 11 或以上的手机或平板。");
        }
        // Package Manager may enumerate private/clone profiles if --user is
        // omitted. Scope every operation to Android's foreground user.
        internal const string ReceiverQuery="shell pm list packages --user current --show-versioncode local.usbdisplay.pad";
        internal const string ReceiverStart="shell am start --user current -n local.usbdisplay.pad/.Main";
        internal const string ReceiverUnknown="接收端状态未知";
        internal static string ReceiverState(string listing,bool require,bool portrait=false){
            // The pm filter is a substring search; only accept our exact package.
            var match=Regex.Match(listing,@"(?m)^package:local\.usbdisplay\.pad(?:[ \t]+versionCode:(\d+))?[ \t]*\r?$");
            if(!match.Success){
                if(require)throw new IOException("请先点击「安装接收端」，并在设备上确认。");
                return "未安装接收端";
            }
            int code;
            if(!int.TryParse(match.Groups[1].Value,out code)||code<4){
                if(require)throw new IOException("请点击「安装接收端」更新应用。");
                return "接收端需更新";
            }
            if(require&&portrait&&code<7)
                throw new IOException("竖屏需接收端 0.5.0，请先点击「安装接收端」升级。");
            return code>=8?"接收端已就绪":"接收端可升级";
        }
        public string Check(bool require,bool portrait=false){
            RequireAndroid();
            string listing;
            try{listing=Cmd(ReceiverQuery);}
            catch(IOException ex){
                if(require)throw new IOException("无法检查当前 Android 用户的接收端。请解锁设备，确认已安装接收端后重试。",ex);
                // Receiver installation is not a prerequisite for mirroring.
                // Only treat the package probe as optional if ADB still works.
                RequireAndroid();
                Tools.Log("Receiver query failed: "+ex.Message);
                return ReceiverUnknown;
            }
            return ReceiverState(listing,require,portrait);
        }
        public void Install(){
            RequireAndroid();
            if(!File.Exists(Tools.Apk))throw new IOException("缺少接收端，请重新打开程序修复组件。");
            if(!Cmd("install --no-incremental -r --user current \""+Tools.Apk+"\"",180000).Contains("Success"))throw new IOException("安装失败，请检查设备提示。");
        }
        static string Port(string text){
            int n;
            if(!Regex.IsMatch(text,@"\A[0-9]{1,5}\z")||!int.TryParse(text,out n)||n<1||n>65535)
                throw new ArgumentException("请填写设备显示的端口号（1 至 65535）。");
            return n.ToString();
        }
        public static PadConnection Wifi(string text){
            var parts=(text??"").Trim().Replace('：',':').Split(':');
            IPAddress ip;
            if(parts.Length!=2||!Regex.IsMatch(parts[0],@"\A[0-9]{1,3}(\.[0-9]{1,3}){3}\z")||
               !IPAddress.TryParse(parts[0],out ip)||ip.ToString()!=parts[0]||
               ip.GetAddressBytes()[0]==0||IPAddress.IsLoopback(ip)||ip.GetAddressBytes()[0]>=224)
                throw new ArgumentException("请填写无线调试主页的 IPv4 地址和连接端口，例如 192.168.1.20:38275。");
            return new PadConnection(parts[0]+":"+Port(parts[1]));
        }
        public string PairEndpoint(string port,string code){
            if(!Wireless)throw new InvalidOperationException();
            string addr=Endpoint.Split(':')[0]+":"+Port(port);
            if(addr==Endpoint)throw new ArgumentException("配对端口和连接端口不同，请对照设备上的两个页面。");
            if(!Regex.IsMatch(code??"",@"\A[0-9]{6}\z"))throw new ArgumentException("请输入设备当前显示的 6 位配对码。");
            return addr;
        }
        static string PairFailure(string text){
            if(Regex.IsMatch(text,@"(?i)refused|10061|拒绝|unreachable|timed out|10060|超时|failed to connect"))
                return "配对端口无法访问。请保持手机配对窗口打开，重新检测地址和端口。";
            if(Regex.IsMatch(text,@"(?i)unknown host service|not supported"))
                return "当前 ADB 服务不支持无线配对。请退出其他手机助手后重试。";
            return "设备未确认配对。请重新打开手机的配对窗口，使用新配对码或改用二维码。";
        }
        public string Pair(string port,string code){
            return PairService(PairEndpoint(port,code),code);
        }
        internal static string PairService(string endpoint,string secret){
            string result=Host("pair "+Wifi(endpoint).Endpoint,18000,secret);
            if(result.IndexOf("Successfully paired",StringComparison.OrdinalIgnoreCase)<0)
                throw new IOException(PairFailure(result));
            return Regex.Match(result,@"\[guid=([^\]]+)\]").Groups[1].Value;
        }
        public static string Existing(string devices){
            string match=null;
            foreach(var line in devices.Split('\n')){
                var fields=Regex.Split(line.Trim(),@"\s+");
                if(fields.Length<2||fields[1]!="device")continue;
                try{
                    string found=Wifi(fields[0]).Endpoint;
                    if(match!=null && match!=found)return null;
                    match=found;
                }catch(ArgumentException){}
            }
            return match;
        }
        public static string Suggest(){
            try{return Existing(Host("devices -l",2500));}catch{return null;}
        }
        public void Connect(bool quick=false){
            if(!Wireless)throw new InvalidOperationException();
            try{
                string response=Host("connect "+Endpoint,quick?2500:12000);
                if(response.StartsWith("connected to ",StringComparison.OrdinalIgnoreCase))owned=true;
                else if(!response.StartsWith("already connected to ",StringComparison.OrdinalIgnoreCase))
                    throw new IOException();
                // An adb host request may complete before authentication does.
                for(int i=0;i<(quick?3:7);i++){
                    try{if(Cmd("get-state",2000)=="device")break;}catch(IOException){}
                    Thread.Sleep(220);
                }
                if(Cmd("get-state",2500)!="device")throw new IOException();
            }catch(IOException){
                DisconnectOwned();
                throw new IOException("无线连接失败。核对同一局域网和主页连接端口，未配对时请先配对。");
            }
            try{RequireAndroid();}catch{DisconnectOwned();throw;}
        }
        public void DisconnectOwned(){
            if(!owned)return;
            try{Host("disconnect "+Endpoint,3000);owned=false;}
            catch{Tools.Log("Unable to close this Wi-Fi connection.");}
        }
    }
}
