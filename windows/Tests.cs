using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
namespace UsbDisplay {
    static class Tests {
        static void Assert(bool b,string reason){if(!b)throw new Exception(reason);}
        static void TestScreenLayout(){
            var saved=new ScreenLayout{Resume=true,Keep=false,Bounds=new Rectangle(-1960,40,1960,1288),Hz=120};
            var loaded=ScreenLayout.Parse(saved.Encode());
            Assert(loaded.Resume&&!loaded.Keep&&loaded.Bounds==saved.Bounds&&loaded.Hz==120,"Virtual screen round trip");
            Assert(!ScreenLayout.Parse("1,0,0,0,0,0,0").Resume&&!ScreenLayout.Parse("corrupt").Resume,"Broken settings must not activate a monitor");
            var monitors=new[]{new Rectangle(0,0,3840,2160),new Rectangle(3840,-100,3840,2160)};
            Assert(loaded.Position(monitors)==saved.Bounds.Location,"Restore negative virtual screen position");
            loaded.Bounds=new Rectangle(0,0,864,1920);
            Assert(loaded.Position(monitors)==new Point(7680,-100),"Overlap recovery");
            loaded.Bounds=new Rectangle(28000,0,1960,1288);
            Assert(loaded.Position(monitors)==new Point(7680,-100),"Missing adjacent physical display");
            byte[] on=MonitorMode.Request(saved.Bounds,120),off=MonitorMode.Request(Rectangle.Empty,0);
            Assert(BitConverter.ToInt32(on,76)==-1960&&BitConverter.ToInt32(on,80)==40&&
                BitConverter.ToInt32(on,172)==1960&&BitConverter.ToInt32(on,176)==1288&&BitConverter.ToInt32(on,184)==120,"Resume DEVMODE");
            Assert(BitConverter.ToInt32(off,72)==0x180020&&BitConverter.ToInt32(off,172)==0&&BitConverter.ToInt32(off,176)==0,"Detach DEVMODE");
            Assert(System.Runtime.InteropServices.Marshal.SizeOf(typeof(DisplayPaths.Path))==72&&
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(DisplayPaths.Mode))==64,"Windows display ABI");
            var original=new DisplayPaths.Path{sourceAdapter=1,targetAdapter=1,flags=1,sourceMode=1,available=1};
            var spare=new DisplayPaths.Path{sourceAdapter=2,targetAdapter=2,available=1};
            var vdd=new DisplayPaths.Path{sourceAdapter=3,targetAdapter=3,available=1,targetId=256};
            var paths=new[]{original,spare,vdd};
            var modes=new[]{new DisplayPaths.Mode{type=2,rest7=42},new DisplayPaths.Mode{type=1,width=3840}};
            Func<DisplayPaths.Path,string> lookup=p=>p.sourceAdapter==3?"virtual":"other";
            Assert(DisplayPaths.Append(ref paths,ref modes,lookup,"virtual",saved.Bounds,120)&&
                paths.Length==2&&paths[0].Equals(original)&&paths[1].targetId==256&&paths[1].sourceMode==2&&
                paths[1].numerator==120&&modes.Length==3&&modes[0].rest7==42&&modes[1].width==3840&&
                modes[2].x==-1960&&modes[2].height==1288,"Restore only owned path while preserving active timings");
            paths=new[]{original,vdd,vdd};
            Assert(!DisplayPaths.Append(ref paths,ref modes,lookup,"virtual",saved.Bounds,120),"Refuse ambiguous inactive paths");
            paths=new[]{original,vdd};
            Assert(!DisplayPaths.Append(ref paths,ref modes,lookup,"virtual",new Rectangle(0,0,1960,1288),120),"Never replace primary");
            string cls="{4D36E968-E325-11CE-BFC1-08002BE10318}";
            var ids=new[]{@"Root\MttVDD","MttVDD"};
            Assert(RootMonitor.Matches(RootMonitor.Instance,cls,ids),"Own hardware");
            Assert(!RootMonitor.Matches(@"ROOT\ANOTHER\0000",cls,ids)&&!RootMonitor.Matches(RootMonitor.Instance,cls,new[]{"physical"})&&
                !RootMonitor.Matches(RootMonitor.Instance,"other",ids),"Refuse unrelated adapter");
        }
        static void TestReceiver(){
            Assert(PadConnection.ReceiverQuery.Contains("--user current")&&PadConnection.ReceiverStart.Contains("--user current"),"Restrict package and activity operations to active Android user");
            const string name="package:local.usbdisplay.pad";
            Assert(PadConnection.ReceiverState(name+" versionCode:8",true,true)=="接收端已就绪","Current audio receiver");
            Assert(PadConnection.ReceiverState(name+" versionCode:7",true,true)=="接收端可升级","Legacy video compatible");
            Assert(PadConnection.ReceiverState(name+".other versionCode:7",false)=="未安装接收端","No substring matches");
            Assert(PadConnection.ReceiverState(name+".other versionCode:6\r\n"+name+" versionCode:8\r\n",true)=="接收端已就绪","Exact listing with CRLF");
            Assert(PadConnection.ReceiverState("",false)=="未安装接收端","Mirror without receiver");
            Assert(PadConnection.ReceiverState(name+" versionCode:6",true)=="接收端可升级","Existing landscape receiver");
            bool blocked=false;
            try{PadConnection.ReceiverState(name+" versionCode:6",true,true);}catch(IOException){blocked=true;}
            Assert(blocked,"Require portrait support");
            blocked=false;
            try{PadConnection.ReceiverState("",true);}catch(IOException){blocked=true;}
            Assert(blocked,"Missing receiver cannot start PC cast");
        }
        static void TestAudio(){
            var input=new NAudio.Wave.BufferedWaveProvider(new NAudio.Wave.WaveFormat(48000,16,2)){ReadFully=true};
            using(var gain=new MirrorVolume(input,null)){
                var samplesIn=new byte[1920];
                for(int i=0;i<samplesIn.Length;i+=4){samplesIn[i+1]=64;samplesIn[i+3]=192;}
                var output=new byte[1928];
                Action check=()=>{
                    input.AddSamples(samplesIn,0,samplesIn.Length);
                    Assert(gain.Read(output,4,1920)==1920,"Stereo length");
                };
                check();Assert(output.All(x=>x==0),"No burst before Android volume arrives");
                Assert(gain.Update("[V] volume is 5 in range [0..15]"),"Volume response");
                check();Assert(BitConverter.ToInt16(output,1920)==5461&&BitConverter.ToInt16(output,1922)==-5461,"Scale both channels");
                Assert(gain.Update("volume is 25 in range [0..25]"),"Different devices have different volume steps");
                check();Assert(BitConverter.ToInt16(output,1920)==16384,"Full gain");
                Assert(gain.Update("volume is 0 in range [0..15]")&&!gain.Update("volume is 40 in range [0..15]")&&
                    !gain.Update("volume is 0 in range [0..0]")&&!gain.Update("ADB connection lost"),"Reject invalid volume data");
                check();Assert(output.All(x=>x==0),"Silent after mute and bad response");
            }
            float[] samples={-1.4f,-.5f,0,.5f,1,1.4f};
            var data=new byte[samples.Length*4];
            Buffer.BlockCopy(samples,0,data,0,data.Length);
            byte[] mono=Sound.Stereo(data,data.Length,NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,1));
            Assert(mono.Length==24&&BitConverter.ToInt16(mono,0)==-32768&&BitConverter.ToInt16(mono,6)==-16384&&
                BitConverter.ToInt16(mono,12)==16384&&BitConverter.ToInt16(mono,22)==32767,"PCM clipping / mono expansion");
            Assert(Sound.Stereo(mono,mono.Length,new NAudio.Wave.WaveFormat(48000,16,2)).SequenceEqual(mono),"PCM16 passthrough");
            using(var stream=new MemoryStream()){
                Sound.Send(stream,mono,0x1122334455667788);
                var bytes=stream.ToArray();
                Assert(Avc.BE(bytes,0,4)==24&&Avc.BE(bytes,4,4)==0x11223344&&Avc.BE(bytes,8,4)==0x55667788&&
                    bytes.Skip(12).SequenceEqual(mono),"Audio timestamp and payload");
            }
        }
        static void TestWifiHistory(){
            var ticket=new PairTicket();
            string report="PHONE123\n42: wlan0 inet 10.0.0.5/24\n8: Advertiser: serviceFullName="+ticket.Instance+
                "._adb-tls-pairing._tcp, net=null {27, startTime 65342}\n";
            string log="[MdnsAdvertiser] Adding service name: "+ticket.Instance+
                ", type: _adb-tls-pairing._tcp, network: null, port: 34567, txtRecord: {} with ID ";
            Assert(AdbDiscovery.ParseUsb(report+log+"26",ticket.Instance).Count==0,"Expired USB port must be ignored");
            Assert(AdbDiscovery.ParseUsb(log+"27",ticket.Instance).Count==0,"Registration must still be active");
            Assert(AdbDiscovery.ParseUsb(report+log+"27",new PairTicket().Instance).Count==0,"Different QR must never match");
            var pair=AdbDiscovery.ParseUsb(report+log+"26\n"+log+"27",ticket.Instance).Single();
            Assert(pair.Address=="10.0.0.5:34567"&&pair.DeviceKey==WifiEntry.Fingerprint("PHONE123"),"Live wireless pairing via USB");
            Assert(AdbDiscovery.ParseUsb((report+log+"27").Replace(ticket.Instance,"adb-PHONE123-abc"),null).Count==1,"Six digit pairing via USB");
            Assert(ticket.Instance.StartsWith("studio-")&&ticket.Instance.Length==17&&ticket.Secret.Length==10,"Android pairing ticket");
            using(var code=ticket.Render(284))Assert(code.Width>=220&&code.Width<=284&&code.Height==code.Width,"Offline QR generation");
            var scan=new AdbService(ticket.Instance,"192.168.1.2",34567,true);
            var stale=new AdbService("adb-PHONE-123-abc","192.168.1.2",31567,false);
            var live=new AdbService(stale.Instance+" (2)",stale.Host,31568,false);
            var otherPhone=new AdbService(stale.Instance,"192.168.1.3",31569,false);
            var records=new[]{stale,live,otherPhone,scan};
            Assert(ticket.Match(records)==scan&&new PairTicket().Match(records)==null,"QR ticket isolation");
            Assert(Pairing.Ports(records,scan.Host,stale.Instance).SequenceEqual(new[]{live,stale}),"Limit fallback to matching device");
            var entries=WifiHistory.Parse(new[]{"192.168.1.10:36000","invalid","192.168.1.10:36000","10.1.2.3:40000\tbad\tX\t10"});
            Assert(entries.Count==1&&entries[0].Key==""&&entries[0].Seen.Ticks==0,"Import legacy addresses safely");
            string key=WifiEntry.Fingerprint("PHONE-123"),other=WifiEntry.Fingerprint("PHONE-345");
            var a=new WifiEntry("192.168.1.10:36000","vivo Pad Air",key,DateTime.UtcNow);
            var b=new WifiEntry("192.168.1.20:37890",a.Name,other,DateTime.UtcNow);
            var moved=new WifiEntry("192.168.1.21:36001",a.Name,key,DateTime.UtcNow);
            WifiHistory.Insert(entries,a);WifiHistory.Insert(entries,b);WifiHistory.Insert(entries,moved);
            Assert(entries.Count==2&&entries[0]==moved&&entries[1]==b,"Distinct same-model devices, refresh address and MRU");
            var lines=entries.Select(e=>e.Encode()).ToArray();
            var saved=WifiHistory.Parse(lines);
            Assert(!lines[0].Contains("PHONE-123")&&saved[0].Name==a.Name&&saved[0].Seen==moved.Seen&&
                WifiHistory.Accepts(a,saved[0])&&!WifiHistory.Accepts(a,b),"Persist device fingerprint and reject other phones");
            var services="adb-PHONE-123-abc _adb-tls-pairing._tcp 192.168.1.21:40000\n"+
                "adb-PHONE-345-abc _adb-tls-connect._tcp 192.168.1.20:37890\n"+
                "adb-PHONE-123-abc\t_adb-tls-connect._tcp.\t192.168.1.21:36001";
            Assert(WifiHistory.Discover(services,key).Single()==moved.Address,"Only rediscover matching TLS connection ports");
            for(int i=1;i<=10;i++)WifiHistory.Insert(entries,new WifiEntry("10.0.0."+i+":33000","","",DateTime.UtcNow));
            Assert(entries.Count==8&&entries.Last().Address=="10.0.0.3:33000","Limit Wi-Fi history");
        }
        static void TestConnections(){
            var wifi=PadConnection.Wifi(" 192.168.0.7：38321 ");
            Assert(wifi.Info("shell id").Arguments=="-s 192.168.0.7:38321 shell id","Select exact Wi-Fi endpoint");
            Assert(PadConnection.Usb.Info("shell id").Arguments=="-d shell id","Independent USB route");
            Assert(wifi.PairEndpoint("37321","012345")=="192.168.0.7:37321","Pair address");
            foreach(string invalid in new[]{"10.0.0.2:0","10.0.0.2:65536","192.168.1.7:88 shell id","127.0.0.1:5037","fe80:::5555","300.2.3.4:55","1.3:456","a.b.c.d:12","10.0.1.2"}){
                bool bad=false;
                try{PadConnection.Wifi(invalid);}catch(ArgumentException){bad=true;}
                Assert(bad,"Invalid address rejected");
            }
            foreach(string pair in new[]{"38321:123456","37321:12","37321:abcdef","123123:123456"}){
                bool bad=false;
                try{wifi.PairEndpoint(pair.Split(':')[0],pair.Split(':')[1]);}catch(ArgumentException){bad=true;}
                Assert(bad,"Invalid pair fields");
            }
            var listing="USB1 device product:unknown device:DPD2305\n192.168.0.8:33333 offline device:DPD2305\n"+
                "192.168.0.1:30001 unauthorized device:OTHER\n192.168.0.7:38321 device product:vivo device:DPD2305 transport_id:2";
            Assert(PadConnection.Existing(listing)==wifi.Endpoint,"Known pad");
            Assert(PadConnection.Existing(listing+"\n192.168.0.10:30000 device device:OTHER")==null,"No ambiguous selection");
            Assert(WifiHandoff.Attached(listing,"USB1")&&!WifiHandoff.Attached(listing,"USB"),"Exact USB presence");
            Assert(!WifiHandoff.Attached("USB1 offline\nUSB2 device","USB1"),"Offline USB is detached");
            Assert(PadConnection.ForUsb("USB123").Info("get-state").Arguments=="-s USB123 get-state","Pinned cable");
            Assert(WifiHandoff.SameDevice("DPD2305\nUSB123","DPD2305\r\nUSB123")&&!WifiHandoff.SameDevice("DPD2305\nUSB123","DPD2305\nUSB124"),"Serial match");
            Assert(!WifiHandoff.SameDevice("DPD2305\nUSB123","OTHER\nUSB123"),"Model mismatch");
            string network="1\n12: wlan0    inet 192.168.0.7/24 brd 192.168.0.255";
            Assert(WifiHandoff.Candidate(network,listing,"192.168.0.7:35000")==wifi.Endpoint,"Active Wi-Fi wins");
            Assert(WifiHandoff.Candidate(network,"",wifi.Endpoint)==wifi.Endpoint,"Reuse authorized endpoint");
            Assert(WifiHandoff.Candidate(network,"","192.168.0.70:38321")==null,"Reject changed IP");
            Assert(WifiHandoff.Candidate(network,"","192.168.0.7:bad")==null,"Reject invalid port");
            Assert(WifiHandoff.Candidate("0"+network.Substring(1),listing,wifi.Endpoint)==null,"Wireless debugging off");
            Assert(WifiHandoff.SameDevice("generic\nPHONE123","generic\r\nPHONE123"),"Cross-brand handoff");
            Assert(!WifiHandoff.SameDevice("generic\nunknown","generic\nunknown"),"Never hand off unknown identity");
            var list=AndroidTarget.List("ABC-123 device model:Phone_15 device:test1\nABC-456 device model:Phone_15 device:test1\n"+
                "192.168.0.45:34567 device model:Tablet_A device:other\nXYZ offline\nZZZ unauthorized\nemulator-5554 device\nbad&host device\n");
            Assert(list.Count==3&&list[0].ToString()!=list[1].ToString()&&list[2].Connection.Wireless,"USB/wireless picker");
            Assert(AndroidTarget.Select(list,PadConnection.Usb)==null,"Never auto-select among multiple USB devices");
            Assert(AndroidTarget.Select(list,PadConnection.ForUsb("ABC-456"))==list[1],"Use selected serial");
            Assert(AndroidTarget.Select(list,PadConnection.ForUsb("ABSENT"))==null,"Do not silently substitute a second phone");
            Assert(list[1].Connection.Info("shell id").Arguments=="-s ABC-456 shell id","Commands pinned");
            var phone=AndroidProfile.Parse("34\nphone\nExample\nPhone 15","Physical size: 1080x2400\nfps=60.0 fps=90.0");
            Assert(phone.Fps==90&&phone.DisplaySize(1920,false)==new Size(1920,864)&&phone.DisplaySize(1920,true)==new Size(864,1920),"20:9 phone");
            var tablet=AndroidProfile.Parse("33\nslate\nExample\nTablet","Physical size: 2560x1600\nfps=59.94");
            Assert(tablet.Fps==60&&tablet.DisplaySize(1920,false)==new Size(1728,1080),"16:10 tablet");
            var square=AndroidProfile.Parse("35\nslate\nVendor\nTablet","Physical size: 2048x1536\nfps=119.98");
            Assert(square.Fps==120&&square.DisplaySize(1920,false)==new Size(1440,1080),"4:3 tablet");
            var vivo=AndroidProfile.Parse("34\nDPD2305\nvivo\nPA2353","Physical size: 1840x2800\nfps=144.0");
            Assert(vivo.Fps==120&&vivo.DisplaySize(1960,false)==new Size(1960,1288),"Pad Air regression");
            var small=AndroidProfile.Parse("30\nsmall\nsample\nsample compact","Physical size: 1080x2340\nOverride size: 720x1560");
            Assert(small.Fps==60&&small.RecommendedSize==1600&&small.RecommendedRate==24&&small.Name=="sample compact","Override and fallback");
            bool tooOld=false;
            try{AndroidProfile.Parse("29\nlegacy\nX\nY","");}catch(IOException){tooOld=true;}
            Assert(tooOld,"Unsupported Android version");
            Assert(PadModes.Build(864,1920).Contains("864,1920,90")&&PadModes.Build(864,1920).Contains("1920,864,60")&&!PadModes.Allowed(-1,640),"Virtual screen modes");
            using(var dialog=new WifiWindow(PadConnection.Usb)){
                dialog.CreateControl();
                foreach(Control c in dialog.Controls)Assert(dialog.ClientRectangle.Contains(c.Bounds),"Wi-Fi field out of bounds "+c.Bounds);
            }
        }
        static void TestPadInput(){
            var window=new Size(3840,2160);
            var video=new Size(2800,1840);
            Point p;
            Assert(!PadInput.Map(window,video,new Point(0,1080),false,out p),"Ignore black bars");
            Assert(PadInput.Map(window,video,new Point(1920,1080),false,out p)&&p==new Point(1400,920),"DPI mapping");
            Assert(PadInput.Map(window,video,new Point(4000,-11),true,out p)&&p==new Point(2799,0),"Clamp drag");
            Assert(!PadInput.Map(Size.Empty,video,Point.Empty,true,out p),"Ignore minimized view");
            Assert(PadInput.Map(window,new Size(1840,2800),new Point(1920,1080),false,out p)&&p==new Point(920,1400),"Portrait");
            var sent=new List<byte[]>();
            var pad=new PadInput(sent.Add);
            pad.Touch(0,p,video);pad.Touch(2,new Point(921,1410),video);
            pad.Keyboard(new KeyEventArgs(Keys.Control|Keys.A),true);
            pad.Release();pad.Release();
            Assert(sent.Count==5&&!pad.Pressed,"Cancel stuck buttons");
            byte[] b=sent[0];
            Assert(b.Length==32&&b[0]==2&&b[1]==0&&Avc.BE(b,2,4)==-1&&Avc.BE(b,6,4)==-2,"Touch");
            Assert(Avc.BE(b,10,4)==920&&Avc.BE(b,14,4)==1400&&Avc.BE(b,18,2)==2800&&Avc.BE(b,20,2)==1840&&Avc.BE(b,22,2)==65535,"Coordinates");
            Assert(sent[1][1]==2&&sent[3][1]==1&&Avc.BE(sent[3],22,2)==0,"Drag ended");
            Assert(sent[2].Length==14&&sent[2][0]==0&&Avc.BE(sent[2],2,4)==29&&Avc.BE(sent[2],10,4)==4096&&sent[4][1]==1,"Ctrl A");
            pad.Wheel(p,video,-120,false);pad.Wheel(p,video,240,true);
            Assert(sent[5].Length==21&&sent[5][0]==3&&Avc.BE(sent[5],15,2)==63488&&Avc.BE(sent[6],13,2)==4096,"Scroll");
            pad.Tap(187);Assert(Avc.BE(sent[7],2,4)==187&&sent[8][1]==1,"Recent apps");
            pad.Touch(0,p,video);pad.Touch(2,p,new Size(1840,2800));
            Assert(!pad.Pressed && sent.Count==11 && sent[10][1]==1,"Release on rotate");
            Assert(!pad.Keyboard(new KeyEventArgs(Keys.Alt|Keys.F4),true),"Leave system shortcuts local");
        }
        static void TestMirrorDecoder(){
            Mirror.Verify();
            using(var decoder=new MirrorDecoder(IntPtr.Zero)){
                byte[] frame=new byte[4194304];
                foreach(Size size in new[]{new Size(1960,1288),new Size(840,1280),new Size(864,1920)}){
                    Source source=new Source(null){Area=new Rectangle(Point.Empty,size)};
                    using(var encoder=new FastCapture(new Options(source,Math.Max(size.Width,size.Height),120,48,true))){
                        byte[] data;
                        int extra=encoder.Packet(0,out data)-8;
                        Buffer.BlockCopy(data,8,frame,0,extra);
                        for(int n=1;n<=12;n++){
                            if(n==7)encoder.RequestKeyFrame();
                            int len=encoder.Packet(n,out data)-8;
                            if(n==7){
                                bool idr=false;
                                for(int k=10;k<7+len;k++)
                                    if(data[k-2]==0&&data[k-1]==0&&data[k]==1&&(data[k+1]&31)==5){idr=true;break;}
                                Assert(idr,"In-place keyframe on resume");
                            }
                            Buffer.BlockCopy(data,8,frame,extra,len);
                            int w,h;
                            long pts=9100000000L+n*8333;
                            Assert(decoder.Decode(frame,extra+len,pts,out w,out h)==pts&&w==size.Width&&h==size.Height,"Mirror H.264 dimensions / timestamp");
                            extra=0;
                        }
                    }
                }
            }
        }
        public static int Run(){
            string log=Path.Combine(Tools.Data,"self-test.txt");
            try{
                File.WriteAllText(log,DateTime.Now.ToString("s")+Environment.NewLine);
                using(Dashboard form=new Dashboard()){
                    form.CreateControl();
                    File.AppendAllText(log,"Window "+form.ClientSize+" DPI layout"+Environment.NewLine);
                    foreach(Control c in form.Controls)Assert(form.ClientRectangle.Contains(c.Bounds),"Widget bounds "+c.Text+" "+c.Bounds);
                }
                Virtual.VerifyFiles();
#if PORTABLE
                Assert(Path.GetDirectoryName(Tools.Adb)==Tools.Root,"Bundled ADB");
                using(var adb=Process.Start(Tools.Info(Tools.Adb,"version"))){
                    var info=adb.StandardOutput.ReadToEnd();
                    Assert(adb.WaitForExit(5000)&&adb.ExitCode==0&&info.Contains("Android Debug Bridge"),"ADB version");
                }
                Assert(File.Exists(Tools.Apk)&&File.Exists(Path.Combine(Tools.Root,"TimeEcho.jar")),"Android assets");
                File.AppendAllText(log,"Portable: embedded ADB, APK, driver and clock verified in "+Tools.Root+Environment.NewLine);
#endif
                Assert(Source.DisplayLabel(3,false,true,1960,1288,120)=="屏幕 3  虚拟扩展屏   1960 × 1288   120 Hz","Consecutive pad display name");
                TestScreenLayout();
                File.AppendAllText(log,"Virtual screen: ownership checks, layout persistence, reconnect and detach requests passed"+Environment.NewLine);
                TestReceiver();
                TestAudio();
                File.AppendAllText(log,"Audio: float and PCM16 conversion, clipping, stereo, timestamp framing passed"+Environment.NewLine);
                TestWifiHistory();
                File.AppendAllText(log,"Wi-Fi history: import, MRU, model collisions, identity checks and mDNS passed"+Environment.NewLine);
                File.AppendAllText(log,"Receiver: current Android user, exact package name, supported versions and missing receiver passed"+Environment.NewLine);
                TestConnections();
                File.AppendAllText(log,"Android: multiple targets, exact USB, Wi-Fi identity, phone/tablet dimensions, refresh rates and rotation passed"+Environment.NewLine);
                TestPadInput();
                File.AppendAllText(log,"PadInput: position, bars, rotation, drag, wheel, key and release passed"+Environment.NewLine);
                TestMirrorDecoder();
                File.AppendAllText(log,"MirrorVideo: 36 synthetic H.264 frames with rotation and PTS passed"+Environment.NewLine);
                foreach(Screen sc in Screen.AllScreens)
                    File.AppendAllText(log,sc.DeviceName+" "+sc.Bounds+" DXGI index "+Dxgi.Find(sc.DeviceName)+Environment.NewLine);
                Assert(UsbSpeed.Describe(2,0,0).Label.Contains("480 Mbps"),"High Speed");
                Assert(UsbSpeed.Describe(2,2,12).Label.Contains("480 Mbps"),"Capability is not negotiated speed");
                Assert(UsbSpeed.Describe(2,3,0).Label.Contains("5 Gbps"),"SuperSpeed");
                Assert(UsbSpeed.Describe(3,15,0).Label.Contains("10 Gbps"),"SuperSpeedPlus");
                Assert(System.Runtime.InteropServices.Marshal.SizeOf(typeof(TouchBridge.Touch))==144,"Win64 touch layout");
                var area=new System.Drawing.Rectangle(-1960,2160,1960,1288);
                Assert(TouchBridge.Map(area,0,0)==area.Location,"Top left");
                Assert(TouchBridge.Map(area,65535,65535)==new System.Drawing.Point(-1,3447),"Bottom right");
                Assert(TouchBridge.Map(area,32768,32768)==new System.Drawing.Point(-980,2804),"Center");
                bool rejected=false;
                try{TouchBridge.Map(area,-1,3500);}catch(InvalidDataException){rejected=true;}
                Assert(rejected,"Prevent out-of-display touch");
                foreach(string mode in new[]{"QSV","CPU","Native","Scaled","PadRecovery"}){
                    bool soft=mode!="QSV",direct=mode=="Native"||mode=="Scaled";
                    bool recovery=mode=="PadRecovery";
                    direct|=recovery;
                    Source input=new Source(null);
                    if(mode=="Native")input.Area=new System.Drawing.Rectangle(0,0,1920,1080);
                    if(recovery)input.Area=area;
                    Options opts=new Options(input,recovery?1960:soft?1920:2400,120,recovery?96:48,soft);
                    string cmd=opts.Args(opts.Inputs().First()).Replace("-re ","").Replace("pipe:1","-frames:v 120 pipe:1");
                    using(var wire=new MemoryStream()){
                        Stopwatch timer=Stopwatch.StartNew();
                        if(direct)using(var capture=new FastCapture(opts)){
                            for(int seq=0;seq<=120;seq++){
                                if(recovery && seq==61)capture.Reopen();
                                byte[] packet;
                                int size=capture.Packet(seq,out packet);
                                Assert(size>8,"Missing native packet");
                                wire.Write(packet,0,size);
                            }
                        }
                        else using(Process e=Process.Start(Tools.Info(Tools.FF,cmd))){
                            var err=e.StandardError.ReadToEndAsync();
                            int count=Avc.Relay(e.StandardOutput.BaseStream,wire,()=>false,n=>{});
                            e.WaitForExit();Assert(e.ExitCode==0 && count==120,"Encode "+count+err.Result);
                        }
                        double elapsed=timer.Elapsed.TotalSeconds;
                        if(!soft && Environment.GetEnvironmentVariable("UD_SAVE_TEST")=="1")
                            File.WriteAllBytes(Path.Combine(Tools.Data,"synthetic.ud"),wire.ToArray());
                        wire.Position=0;
                        ProcessStartInfo start=Tools.Info(Tools.FF,"-hide_banner -loglevel error -xerror -r 120 -f h264 -i pipe:0 -fps_mode passthrough -f framehash pipe:1");
                        start.RedirectStandardInput=true;
                        using(Process p=Process.Start(start)){
                            var output=p.StandardOutput.ReadToEndAsync();var err=p.StandardError.ReadToEndAsync();
                            byte[] b=new byte[4194304];
                            int seq=0;
                            while(wire.Position<wire.Length){
                                Avc.Read(wire,b,0,8);
                                int len=Avc.BE(b,0,4),id=Avc.BE(b,4,4);
                                Assert(id==seq++,"Sequence");
                                Avc.Read(wire,b,0,len);
                                Assert(Avc.BE(b,0,4)==1,"Start code");
                                p.StandardInput.BaseStream.Write(b,0,len);
                            }
                            p.StandardInput.Close();p.WaitForExit();
                            int frames=output.Result.Split('\n').Count(l=>l.StartsWith("0,"));
                            Assert(p.ExitCode==0 && frames==120,"Decode "+frames+err.Result);
                            File.AppendAllText(log,mode+" "+opts.Width+"x"+opts.Height+" 120 frames, "+wire.Length+" bytes, encoded in "+elapsed.ToString("F3")+" s, "+frames+" decoded"+Environment.NewLine);
                        }
                    }
                }
                File.AppendAllText(log,"PASS (local only, no tablet or desktop capture)"+Environment.NewLine);return 0;
            }catch(Exception ex){File.AppendAllText(log,"FAIL "+ex+Environment.NewLine);return 1;}
        }
    }
}

