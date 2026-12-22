using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace UsbDisplay {
    // One backup belongs to a single USB session. A model name, guessed IP,
    // or cached endpoint alone must never authorize sending the desktop.
    internal sealed class WifiHandoff:IDisposable {
        string serial,identity;
        PadConnection standby;
        public PadConnection Cable {get;private set;}
        public bool Ready {get{return standby!=null;}}
        internal static bool Attached(string devices,string id){
            foreach(string row in devices.Split('\n')){
                var f=Regex.Split(row.Trim(),@"\s+");
                if(f.Length>=2&&f[0]==id&&f[1]=="device")return true;
            }
            return false;
        }
        internal static bool SameDevice(string expected,string actual){
            string normalized=actual.Replace("\r","").Trim();
            if(String.IsNullOrEmpty(expected)||expected.Replace("\r","").Trim()!=normalized)return false;
            var parts=normalized.Split('\n');
            if(parts.Length!=2||parts[0].Length==0||parts[1].Length<5||
               Regex.IsMatch(parts[1],@"(?i)^(unknown|null|none|0+|1234567890abcdef)$"))return false;
            return true;
        }
        static string Identity(PadConnection p){
            return p.Cmd("shell \"getprop ro.product.device; getprop ro.serialno\"",2200);
        }
        bool Verify(PadConnection p){
            try{return SameDevice(identity,Identity(p));}
            catch(IOException){return false;}
        }
        internal static string Candidate(string usbNetwork,string devices,string cached){
            var match=Regex.Match(usbNetwork,@"\A1\r?\n[\s\S]*?\b(?:wlan|wifi|swlan)\d+\s+inet\s+([0-9.]+)/");
            if(!match.Success)return null;
            string prefix=match.Groups[1].Value+":";
            foreach(string line in devices.Split('\n')){
                if(!line.StartsWith(prefix,StringComparison.Ordinal))continue;
                string active=PadConnection.Existing(line);
                if(active!=null)return active;
            }
            foreach(string entry in (cached??"").Split('\n')){
                if(!entry.StartsWith(prefix,StringComparison.Ordinal))continue;
                try{return PadConnection.Wifi(entry).Endpoint;}catch(ArgumentException){}
            }
            return null;
        }
        public void Prepare(PadConnection selected=null){
            Cable=selected??PadConnection.Usb;
            try{
                string id=Cable.Cmd("get-serialno",2200);
                var target=PadConnection.ForUsb(id);
                if(Cable.Id!=null&&id!=Cable.Id)return;
                Cable=target;
                identity=Identity(Cable);
                if(!SameDevice(identity,identity))return;
                serial=id;
                string network=Cable.Cmd("shell \"settings get global adb_wifi_enabled; ip -o -4 addr show\"",2200);
                string devices=PadConnection.Devices();
                string cached=string.Join("\n",WifiHistory.Load().Select(x=>x.Address));
                string candidate=Candidate(network,devices,cached);
                if(candidate==null)return;
                var wifi=PadConnection.Wifi(candidate);
                if(!Attached(devices,candidate))wifi.Connect(true);
                if(!Verify(wifi)){wifi.DisconnectOwned();return;}
                standby=wifi;
                WifiHistory.Remember(wifi);
                Tools.Log("Wi-Fi backup verified for this USB session");
            }catch(IOException){}catch(ArgumentException){}catch(System.ComponentModel.Win32Exception){}
        }
        public PadConnection AfterDisconnect(Func<bool> cancelled){
            if(serial==null||cancelled())return null;
            // Forwarded sockets can close just before adb updates its list.
            string devices=PadConnection.Devices();
            for(int i=0;Attached(devices,serial)&&i<3&&!cancelled();i++){
                Thread.Sleep(140);devices=PadConnection.Devices();
            }
            if(Attached(devices,serial)||cancelled())return null;
            if(standby==null){
                var found=PadConnection.Existing(devices);
                if(found!=null)standby=PadConnection.Wifi(found);
            }
            if(standby==null)throw new IOException("USB 已断开。请在同一 Wi-Fi 下开启无线调试，先用「Wi-Fi 连接」连接一次。");
            if(!Attached(devices,standby.Endpoint))standby.Connect(true);
            if(cancelled())return null;
            if(!Verify(standby))throw new IOException("无法确认是原来的设备，已停止自动切换。");
            Mirror.ValidateScreen(standby);
            if(cancelled()||Attached(PadConnection.Devices(),serial))return null;
            return standby;
        }
        public void TransferOwnership(){standby=null;}
        public void Dispose(){if(standby!=null)standby.DisconnectOwned();}
    }
}
