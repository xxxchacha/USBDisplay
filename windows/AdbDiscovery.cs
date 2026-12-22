using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace UsbDisplay {
    // Legacy-unicast mDNS requests avoid competing with the system resolver
    // or an existing vendor ADB server for UDP 5353.
    internal sealed class AdbService {
        public readonly string Instance,Host,Address,DeviceKey;
        public readonly bool Pairing;
        public AdbService(string instance,string host,int port,bool pairing,string key=null){
            Instance=instance;Host=host;Pairing=pairing;
            DeviceKey=key;
            Address=PadConnection.Wifi(host+":"+port).Endpoint;
        }
    }
    internal static class AdbDiscovery {
        const string Pair="_adb-tls-pairing._tcp.local",Connect="_adb-tls-connect._tcp.local";
        // Some Android builds advertise pairing only via multicast, even
        // when connection discovery worked over a unicast mDNS socket.
        // Correlate the live registration with its creation record, never
        // pick the last logged port (it can belong to an expired ticket).
        internal static List<AdbService> ParseUsb(string report,string ticket){
            var result=new List<AdbService>();
            string host=Regex.Match(report,@"\b(?:wlan|wifi|swlan)\d+\s+inet\s+([0-9.]+)/").Groups[1].Value;
            if(host=="")return result;
            string key=WifiEntry.Fingerprint(report.Split('\n')[0].Trim());
            foreach(Match m in Regex.Matches(report,@"Advertiser:\s*serviceFullName=([^,\r\n]+?)\._adb-tls-pairing\._tcp[^\r\n]*?\{(\d+),")){
                string name=m.Groups[1].Value;
                if(ticket!=null?name!=ticket:!name.StartsWith("adb-",StringComparison.Ordinal))continue;
                var logged=Regex.Match(report,@"Adding service name:\s*"+Regex.Escape(name)+
                    @", type: _adb-tls-pairing\._tcp[^\r\n]*?\bport:\s*(\d+),[^\r\n]*?with ID "+m.Groups[2].Value+@"\b");
                int port;
                if(logged.Success&&int.TryParse(logged.Groups[1].Value,out port)&&port>0&&port<=65535)
                    result.Add(new AdbService(name,host,port,true,key));
            }
            return result;
        }
        static List<AdbService> UsbPairs(string ticket){
            var found=new List<AdbService>();
            try{
                var cables=AndroidTarget.List(PadConnection.Devices()).Where(x=>!x.Connection.Wireless).ToList();
                if(cables.Count!=1)return found;
                var report=cables[0].Connection.Cmd("shell \"getprop ro.serialno; ip -o -4 addr show; dumpsys servicediscovery | grep -F '_adb-tls-pairing._tcp' | head -20\"",2600);
                found.AddRange(ParseUsb(report,ticket));
            }catch(IOException){}catch(ArgumentException){}catch(System.ComponentModel.Win32Exception){}
            return found;
        }
        internal static List<AdbService> ForPairing(string ticket){
            var cable=Task.Run(()=>UsbPairs(ticket));
            var network=Find(850,true);
            var result=cable.Result;
            foreach(var item in network){
                if(!result.Any(x=>x.Instance==item.Instance&&x.Address==item.Address&&x.Pairing==item.Pairing))
                    result.Add(item);
            }
            return result;
        }
        static byte[] Query(string name,int id){
            var bytes=new List<byte>{(byte)(id>>8),(byte)id,0,0,0,1,0,0,0,0,0,0};
            foreach(var part in name.Split('.')){bytes.Add((byte)part.Length);bytes.AddRange(Encoding.ASCII.GetBytes(part));}
            bytes.AddRange(new byte[]{0,0,12,0,1});return bytes.ToArray();
        }
        static int U16(byte[] b,int p){
            if(p<0||p+2>b.Length)throw new InvalidDataException();
            return b[p]*256+b[p+1];
        }
        static string Name(byte[] b,ref int pos){
            int p=pos,end=-1;
            var parts=new List<string>();
            for(int i=0;i<64&&p<b.Length;i++){
                int len=b[p++];
                if(len==0){pos=end<0?p:end;return String.Join(".",parts);}
                if((len&192)==192){
                    if(end<0)end=p+1;
                    int offset=U16(b,p-1)&16383;
                    if(offset>=p-1)throw new InvalidDataException();
                    p=offset;continue;
                }
                if(len>63||p+len>b.Length)throw new InvalidDataException();
                parts.Add(Encoding.UTF8.GetString(b,p,len));p+=len;
            }
            throw new InvalidDataException();
        }
        internal static List<AdbService> Parse(byte[] b,IPAddress source,int id){
            var result=new List<AdbService>();
            try{
                if(b.Length<12||b.Length>8192||U16(b,0)!=id||(b[2]&128)==0)return result;
                int p=12,records=U16(b,6)+U16(b,8)+U16(b,10);
                if(records>96||U16(b,4)>8)return result;
                for(int i=0;i<U16(b,4);i++){Name(b,ref p);p+=4;}
                for(int i=0;i<records;i++){
                    string name=Name(b,ref p);
                    int type=U16(b,p),len=U16(b,p+8);
                    bool valid=(U16(b,p+2)&32767)==1&&(U16(b,p+4)!=0||U16(b,p+6)!=0);
                    p+=10;
                    if(p+len>b.Length)throw new InvalidDataException();
                    if(valid&&type==33&&len>=7){
                        bool pairing=name.EndsWith("."+Pair,StringComparison.OrdinalIgnoreCase);
                        string suffix=pairing?Pair:Connect;
                        int port=U16(b,p+4);
                        if(port!=0&&name.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase)){
                            var key=name.Substring(0,name.Length-suffix.Length-1);
                            if(key.Length>0&&key.Length<=63)result.Add(new AdbService(key,source.ToString(),port,pairing));
                        }
                    }
                    p+=len;
                }
            }catch(InvalidDataException){result.Clear();}catch(ArgumentException){result.Clear();}
            return result;
        }
        static Socket Multicast(){
            Socket listener=null;
            try{
                listener=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                listener.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
                listener.Bind(new IPEndPoint(IPAddress.Any,5353));
                return listener;
            }catch(SocketException){if(listener!=null)listener.Dispose();return null;}
        }
        public static List<AdbService> Find(int milliseconds=800,bool pairing=false){
            var result=new List<AdbService>();
            var sockets=new List<Socket>();
            var listener=pairing?Multicast():null;
            if(listener!=null)sockets.Add(listener);
            int id=new Random().Next(1,65536);
            try{
                foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                    if(nic.OperationalStatus!=OperationalStatus.Up||!nic.SupportsMulticast||
                        (nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211&&nic.NetworkInterfaceType!=NetworkInterfaceType.Ethernet))continue;
                    foreach(var ip in nic.GetIPProperties().UnicastAddresses){
                        if(ip.Address.AddressFamily!=AddressFamily.InterNetwork||IPAddress.IsLoopback(ip.Address))continue;
                        if(listener!=null)try{
                            IPAddress group=IPAddress.Parse("224.0.0.251");
                            listener.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(group,ip.Address));
                            listener.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,ip.Address.GetAddressBytes());
                            listener.SendTo(Query(Pair,0),new IPEndPoint(group,5353));
                        }catch(SocketException){}
                        Socket s=null;
                        try{
                            s=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                            s.Bind(new IPEndPoint(ip.Address,0));
                            s.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,ip.Address.GetAddressBytes());
                            var dest=new IPEndPoint(IPAddress.Parse("224.0.0.251"),5353);
                            foreach(string name in new[]{Pair,Connect})s.SendTo(Query(name,id),dest);
                            sockets.Add(s);s=null;
                        }catch(SocketException){}finally{if(s!=null)s.Dispose();}
                    }
                }
                var watch=Stopwatch.StartNew();var buf=new byte[8192];
                while(sockets.Count!=0&&watch.ElapsedMilliseconds<milliseconds){
                    var ready=new List<Socket>(sockets);Socket.Select(ready,null,null,80000);
                    foreach(var s in ready){
                        EndPoint src=new IPEndPoint(IPAddress.Any,0);
                        int n;
                        try{n=s.ReceiveFrom(buf,ref src);}catch(SocketException){continue;}
                        var ep=(IPEndPoint)src;
                        if(ep.Port!=5353)continue;
                        foreach(var item in Parse(buf.Take(n).ToArray(),ep.Address,s==listener?0:id))
                            if(!result.Any(x=>x.Instance==item.Instance&&x.Address==item.Address&&x.Pairing==item.Pairing))result.Add(item);
                    }
                }
            }catch(SocketException){}catch(NetworkInformationException){}
            finally{foreach(var s in sockets)s.Dispose();}
            return result;
        }
        public static string Connection(IEnumerable<AdbService> found,string host,string guid){
            var matches=found.Where(x=>!x.Pairing&&x.Host==host).ToList();
            var exact=matches.FirstOrDefault(x=>!String.IsNullOrEmpty(guid)&&x.Instance==guid);
            return exact!=null?exact.Address:matches.Count==1?matches[0].Address:null;
        }
    }
}
