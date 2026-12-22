using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace UsbDisplay {
    internal sealed class WifiEntry {
        public readonly string Address,Name,Key;
        public readonly DateTime Seen;
        public WifiEntry(string address,string name,string key,DateTime seen){
            Address=PadConnection.Wifi(address).Endpoint;
            Name=Regex.Replace(name??"",@"[\p{C}\s]+"," ").Trim();
            if(Name.Length>80)Name=Name.Substring(0,80);
            Key=key;Seen=seen;
        }
        public string Title {get{return Name.Length==0?"已配对设备":Name;}}
        public override string ToString(){return Title+"   "+Address;}
        public string Encode(){return String.Join("\t",Address,Key,Name,Seen.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));}
        public static string Fingerprint(string serial){
            if(!Regex.IsMatch(serial??"",@"\A[A-Za-z0-9_.-]{5,128}\z")||
               !WifiHandoff.SameDevice("x\n"+serial,"x\n"+serial))return "";
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(serial))).Replace("-","");
        }
        public static WifiEntry Inspect(PadConnection target){
            var fields=target.Cmd("shell \"getprop ro.product.device; getprop ro.product.brand; getprop ro.product.model; getprop ro.serialno\"",3000)
                .Replace("\r","").Split('\n');
            if(fields.Length<3)throw new IOException("无法读取设备信息，请检查无线调试。");
            string name=AndroidProfile.DeviceName(fields[0].Trim(),fields[1].Trim(),fields[2].Trim());
            return new WifiEntry(target.Endpoint,name,fields.Length>3?Fingerprint(fields[3].Trim()):"",DateTime.UtcNow);
        }
    }

    internal static class WifiHistory {
        static string FileName {get{return Path.Combine(Tools.Data,"last-wifi.txt");}}
        internal static List<WifiEntry> Parse(IEnumerable<string> lines){
            var items=new List<WifiEntry>();
            foreach(var line in lines){
                var f=line.Split('\t');
                long ticks=0;
                if(f.Length!=1&&(f.Length!=4||!Regex.IsMatch(f[1],@"\A(?:[A-F0-9]{64})?\z")||
                    !long.TryParse(f[3],out ticks)||ticks<0||ticks>DateTime.MaxValue.Ticks))continue;
                try{
                    var e=new WifiEntry(f[0],f.Length==1?"":f[2],f.Length==1?"":f[1],new DateTime(ticks,DateTimeKind.Utc));
                    if(!items.Any(x=>Matches(x,e)))items.Add(e);
                }catch(ArgumentException){}
                if(items.Count==8)break;
            }
            return items;
        }
        static bool Matches(WifiEntry x,WifiEntry y){
            return x.Key!=""&&y.Key!=""?x.Key==y.Key:x.Address==y.Address;
        }
        internal static void Insert(List<WifiEntry> items,WifiEntry entry){
            if(entry.Key==""&&items.Any(x=>x.Key!=""&&x.Address==entry.Address))return;
            items.RemoveAll(x=>Matches(x,entry));
            items.Insert(0,entry);
            if(items.Count>8)items.RemoveRange(8,items.Count-8);
        }
        static List<WifiEntry> Read(){
            return File.Exists(FileName)?Parse(File.ReadAllLines(FileName)):new List<WifiEntry>();
        }
        public static List<WifiEntry> Load(){
            try{return Read();}
            catch(IOException){}catch(UnauthorizedAccessException){}
            return new List<WifiEntry>();
        }
        public static bool Save(WifiEntry entry,bool remove=false){
            try{
                using(var gate=new Mutex(false,@"Local\USBDisplay.WifiHistory")){
                    try{if(!gate.WaitOne(1500))return false;}catch(AbandonedMutexException){}
                    string temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{
                        var entries=Read();
                        if(remove)entries.RemoveAll(x=>Matches(x,entry));
                        else Insert(entries,entry);
                        File.WriteAllLines(temp,entries.Select(x=>x.Encode()));
                        if(File.Exists(FileName))File.Replace(temp,FileName,null);
                        else File.Move(temp,FileName);
                        return true;
                    }finally{
                        gate.ReleaseMutex();
                        if(File.Exists(temp))File.Delete(temp);
                    }
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            Tools.Log("Wi-Fi history could not be saved");return false;
        }
        public static void Remember(PadConnection p){
            if(!p.Wireless)return;
            try{Save(WifiEntry.Inspect(p));}
            catch(IOException){}catch(System.ComponentModel.Win32Exception){}
        }
        // Match the serial portion of an ADB TLS connect service. Never use a
        // pairing service or attempt to connect to unrelated advertised hosts.
        internal static IEnumerable<string> Discover(string services,string key){
            if(key=="")yield break;
            foreach(var line in services.Split('\n')){
                var m=Regex.Match(line.Trim(),@"^adb-(.+)-[A-Za-z0-9]+\s+_adb-tls-connect\._tcp\.?\s+([0-9.:]+)$");
                if(!m.Success||WifiEntry.Fingerprint(m.Groups[1].Value)!=key)continue;
                PadConnection candidate;
                try{candidate=PadConnection.Wifi(m.Groups[2].Value);}catch(ArgumentException){continue;}
                yield return candidate.Endpoint;
            }
        }
        static IEnumerable<string> Candidates(WifiEntry entry){
            if(entry.Key!=""){
                string devices="";
                try{devices=PadConnection.Devices();}catch(IOException){}
                if(WifiHandoff.Attached(devices,entry.Address))yield return entry.Address;
                foreach(var item in AndroidTarget.List(devices).Where(x=>x.Connection.Wireless&&x.Connection.Endpoint!=entry.Address).Take(8)){
                    bool same=false;
                    try{same=WifiEntry.Fingerprint(item.Connection.Cmd("shell getprop ro.serialno",1300))==entry.Key;}
                    catch(IOException){}
                    if(same)yield return item.Connection.Endpoint;
                }
                var found=AdbDiscovery.Find();
                var advertised=found.Where(x=>!x.Pairing).Select(s=>Pairing.BaseName(s.Instance)+" _adb-tls-connect._tcp "+s.Address);
                foreach(string endpoint in Discover(String.Join("\n",advertised),entry.Key).Take(3))yield return endpoint;
                if(found.Count==0)foreach(string endpoint in Discover(PadConnection.Services(),entry.Key).Take(2))yield return endpoint;
            }
            yield return entry.Address;
        }
        internal static bool Accepts(WifiEntry entry,WifiEntry actual){
            if(entry.Key!="")return entry.Key==actual.Key;
            return entry.Address==actual.Address&&(entry.Name==""||entry.Name==actual.Name);
        }
        public static PadConnection Reconnect(WifiEntry entry,PadConnection previous){
            bool mismatch=false;
            foreach(string endpoint in Candidates(entry).Distinct()){
                var p=previous.Endpoint==endpoint?previous:PadConnection.Wifi(endpoint);
                bool keep=false;
                try{
                    p.Connect(true);
                    var actual=WifiEntry.Inspect(p);
                    if(!Accepts(entry,actual)){mismatch=true;continue;}
                    Save(actual);keep=true;return p;
                }catch(IOException){}
                finally{if(!keep&&p!=previous)p.DisconnectOwned();}
            }
            throw new IOException(mismatch?"设备身份不匹配，已停止连接。请核对设备后再试。":
                "未连上设备。请开启无线调试并连接同一网络。若端口已变，点「修改地址」，无需重新配对。");
        }
    }
}
