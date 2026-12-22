using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace UsbDisplay {
    // Only list authorized devices. A choice always carries its exact ADB
    // selector, even when two phones have the same marketing name.
    internal sealed class AndroidTarget {
        public readonly PadConnection Connection;
        public string Model;
        public bool ShowId;
        public AndroidTarget(PadConnection connection,string model){Connection=connection;Model=model;}
        public override string ToString(){
            string id=Connection.Id;
            if(Connection.Wireless)return "Wi-Fi · "+Model+" · "+id;
            return "USB · "+Model+(ShowId?" · "+id:"");
        }
        public static List<AndroidTarget> List(string devices){
            var result=new List<AndroidTarget>();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(string line in devices.Split('\n')){
                string[] parts=Regex.Split(line.Trim(),@"\s+");
                if(parts.Length<2||parts[1]!="device")continue;
                string id=parts[0];
                if(id.StartsWith("emulator-",StringComparison.OrdinalIgnoreCase)||
                    id.IndexOf("._adb",StringComparison.OrdinalIgnoreCase)>=0||!seen.Add(id))continue;
                PadConnection connection;
                try{connection=id.Contains(":")?PadConnection.Wifi(id):PadConnection.ForUsb(id);}
                catch(ArgumentException){continue;}
                string model=parts.FirstOrDefault(p=>p.StartsWith("model:"))??"model:Android";
                result.Add(new AndroidTarget(connection,model.Substring(6).Replace('_',' ')));
            }
            if(result.Count(t=>!t.Connection.Wireless)>1)
                foreach(var item in result)item.ShowId=true;
            return result.OrderBy(p=>p.Connection.Wireless).ToList();
        }
        public static AndroidTarget Select(List<AndroidTarget> items,PadConnection current){
            if(current.Id!=null)return items.FirstOrDefault(p=>p.Connection.Id==current.Id);
            var usb=items.Where(p=>!p.Connection.Wireless).ToList();
            return usb.Count==1?usb[0]:null;
        }
    }
    internal sealed class AndroidProfile {
        public readonly string Name,Code,Version;
        public readonly int Sdk,LongSide,ShortSide,Fps;
        public bool PadAir {get{return Code=="DPD2305";}}
        public int RecommendedSize {get{return PadAir?1960:LongSide>0&&LongSide<=1600?1600:1920;}}
        public int RecommendedRate {get{return PadAir?48:LongSide>0&&LongSide<=1600?24:Fps>=90?48:36;}}
        AndroidProfile(string name,string code,int sdk,int w,int h,int fps,string version){
            Version=version;
            Name=name;Code=code;Sdk=sdk;LongSide=Math.Max(w,h);ShortSide=Math.Min(w,h);Fps=fps;
        }
        internal static string DeviceName(string code,string brand,string model){
            if(code=="DPD2305")return "vivo Pad Air";
            string name=(model.StartsWith(brand,StringComparison.OrdinalIgnoreCase)?model:(brand+" "+model)).Trim();
            return name.Length==0?code:name;
        }
        public static AndroidProfile Parse(string properties,string screen){
            string[] p=properties.Replace("\r","").Split('\n');
            int api;
            if(p.Length<4||!int.TryParse(p[0].Trim(),out api)||api<30)
                throw new IOException("请连接运行 Android 11 或更新版本的手机或平板，并允许 USB 或无线调试。");
            string code=p[1].Trim(),brand=p[2].Trim(),model=p[3].Trim();
            if(code.Length==0)throw new IOException("无法读取 Android 设备信息，请检查授权。");
            string name=DeviceName(code,brand,model);
            int w=0,h=0;
            foreach(Match m in Regex.Matches(screen,@"(?im)^(?:Physical|Override) size:\s*(\d{3,5})x(\d{3,5})")){
                int a=int.Parse(m.Groups[1].Value),b=int.Parse(m.Groups[2].Value);
                if(Math.Min(a,b)>=320&&Math.Max(a,b)<=10000&&Math.Max(a,b)<=3*Math.Min(a,b)){w=a;h=b;}
            }
            double peak=0;
            foreach(Match m in Regex.Matches(screen,@"(?i)\b(?:fps|vsyncRate|refreshRate|renderFrameRate)\s*[= ]\s*([0-9.]+)")){
                double hz;
                if(double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out hz)&&hz<500)peak=Math.Max(peak,hz);
            }
            int fps=peak>=119||peak==0&&code=="DPD2305"?120:peak>=89?90:60;
            return new AndroidProfile(name,code,api,w,h,fps,p.Length>=5&&Regex.IsMatch(p[4],@"^\d{1,2}(\.\d+)*$")?"Android "+p[4]:"Android API "+api);
        }
        public static AndroidProfile Read(PadConnection pad){
            string properties=pad.Cmd("shell \"getprop ro.build.version.sdk; getprop ro.product.device; getprop ro.product.brand; getprop ro.product.model; getprop ro.build.version.release\"");
            string screen="";
            try{screen=pad.Cmd("shell \"wm size; dumpsys display | grep -m 1 'DisplayDeviceInfo{' | cut -c 1-4096\"",3500);}
            catch(IOException){} // Optional. Older vendor builds can block dumpsys.
            return Parse(properties,screen);
        }
        public Size DisplaySize(int limit,bool portrait){
            // Preserve the actual aspect ratio with even dimensions for H.264.
            double ratio=ShortSide==0?9.0/16:(double)ShortSide/LongSide;
            int width=Math.Min(limit,LongSide==0?1920:LongSide);
            if(limit<=1920)width=Math.Min(width,(int)Math.Round(1080/ratio));
            width=Math.Min(width,(int)Math.Floor(1840/ratio));
            width=Math.Max(640,Math.Min(2800,width))&~1;
            int height=Math.Max(320,(int)Math.Round(width*ratio/2)*2);
            return portrait?new Size(height,width):new Size(width,height);
        }
    }
}
