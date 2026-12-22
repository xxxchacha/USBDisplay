using System;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Windows.Forms;
using System.Threading.Tasks;
using QRCoder;

namespace UsbDisplay {
    internal sealed class PairTicket {
        public readonly string Instance,Secret;
        public PairTicket(){Instance="studio-"+Token();Secret=Token();}
        static string Token(){
            const string alphabet="0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            using(var rng=RandomNumberGenerator.Create()){
                byte[] bytes=new byte[24];
                string s="";
                while(s.Length<10){
                    rng.GetBytes(bytes);
                    foreach(byte b in bytes)if(b<248&&s.Length<10)s+=alphabet[b%62];
                }
                return s;
            }
        }
        public Bitmap Render(int width){
            string data="WIFI:T:ADB;S:"+Instance+";P:"+Secret+";;";
            using(var generator=new QRCodeGenerator())
            using(var qr=generator.CreateQrCode(data,QRCodeGenerator.ECCLevel.M))
            using(var code=new QRCode(qr))
                return code.GetGraphic(Math.Max(1,width/qr.ModuleMatrix.Count));
        }
        public AdbService Match(IEnumerable<AdbService> items){
            var matches=items.Where(s=>s.Pairing&&s.Instance==Instance).ToArray();
            return matches.Length==1?matches[0]:null;
        }
    }
    internal static class Pairing {
        internal static string BaseName(string name){return Regex.Replace(name,@" \(\d+\)$","");}
        internal static IEnumerable<AdbService> Ports(IEnumerable<AdbService> list,string ip,string guid){
            return list.Where(x=>!x.Pairing&&x.Host==ip&&(String.IsNullOrEmpty(guid)||BaseName(x.Instance)==BaseName(guid)))
                .OrderByDescending(x=>x.Instance.EndsWith(")")).Take(5);
        }
        internal static string ConnectAfterPair(string ip,string guid,string fallback,PadConnection previous,string expectedKey,out PadConnection selected){
            selected=null;
            for(int i=0;i<3;i++){
                var ports=Ports(AdbDiscovery.Find(690),ip,guid).ToList();
                var candidates=ports.Select(x=>x.Address).ToList();
                if(fallback!=null&&fallback.StartsWith(ip+":")&&!candidates.Contains(fallback))candidates.Add(fallback);
                foreach(var address in candidates){
                    var target=previous.Endpoint==address?previous:PadConnection.Wifi(address);
                    try{
                        target.Connect(true);
                        var entry=WifiEntry.Inspect(target);
                        if(!String.IsNullOrEmpty(expectedKey)&&entry.Key!=expectedKey)
                            throw new IOException("无线设备与扫码的 USB 设备不一致。");
                        var m=Regex.Match(BaseName(guid??""),@"^adb-(.+)-[a-zA-Z0-9]+$");
                        if(m.Success&&entry.Key!=""&&WifiEntry.Fingerprint(m.Groups[1].Value)!=entry.Key)
                            throw new IOException("设备标识不匹配。");
                        WifiHistory.Save(entry);selected=target;return address;
                    }catch(IOException){if(target!=previous)target.DisconnectOwned();}
                }
                if(candidates.Count>0&&i>=1)return candidates.First();
            }
            return null;
        }
        public static PadConnection Finish(string ip,string guid,string fallback,PadConnection previous,string expectedKey=null){
            PadConnection result;
            var address=ConnectAfterPair(ip,guid,fallback,previous,expectedKey,out result);
            if(result==null){
                if(address!=null)WifiHistory.Save(new WifiEntry(address,"","",DateTime.UtcNow));
                throw new IOException("配对已成功。请确认无线调试仍开启，在手动连接页填写手机主页的连接地址，无需再次配对。");
            }
            return result;
        }
    }
    internal sealed class QrPairWindow:Form {
        readonly PictureBox picture=new PictureBox();
        readonly Label status=new Label();
        readonly Button refresh=new Button(),cancel=new Button();
        readonly PadConnection previous;
        public PadConnection Selected {get;private set;}
        bool busy;
        int generation;
        public QrPairWindow(PadConnection old){
            previous=old;
            Text="USBDisplay  ·  二维码配对";BackColor=Color.White;ForeColor=Color.FromArgb(17,37,54);
            AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
            double k;using(var g=CreateGraphics())k=Math.Min(g.DpiX/96.0,(Screen.PrimaryScreen.WorkingArea.Height-75)/518.0);
            Func<int,int> d=n=>(int)Math.Round(k*n);
            ClientSize=new Size(d(460),d(518));Font=new Font("Microsoft YaHei UI",d(15),GraphicsUnit.Pixel);
            var title=new Label{Text="用手机或平板扫码配对",TextAlign=ContentAlignment.MiddleCenter,
                Font=new Font("Microsoft YaHei UI",d(21),FontStyle.Bold,GraphicsUnit.Pixel)};
            title.SetBounds(d(12),d(12),d(436),d(38));
            var help=new Label{Text="连接同一网络，在设备上打开「开发者选项」\n进入「无线调试」，选择「使用二维码配对设备」",TextAlign=ContentAlignment.MiddleCenter};
            help.SetBounds(d(12),d(51),d(436),d(52));
            picture.SetBounds(d(88),d(105),d(284),d(284));picture.SizeMode=PictureBoxSizeMode.CenterImage;
            picture.AccessibleName="无线调试配对二维码";
            status.SetBounds(d(16),d(390),d(428),d(54));status.TextAlign=ContentAlignment.MiddleCenter;
            refresh.Text="刷新二维码";cancel.Text="返回";cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
            refresh.SetBounds(d(186),d(454),d(248),d(44));cancel.SetBounds(d(26),d(454),d(148),d(44));
            var teal=Color.FromArgb(0,113,108);refresh.ForeColor=Color.White;refresh.BackColor=teal;
            cancel.BackColor=Color.FromArgb(228,241,241);cancel.ForeColor=teal;
            foreach(var b in new[]{refresh,cancel}){b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;b.Cursor=Cursors.Hand;}
            Controls.AddRange(new Control[]{title,help,picture,status,cancel,refresh});
            Shown+=async(s,e)=>await Listen();refresh.Click+=async(s,e)=>await Listen();
            FormClosing+=(s,e)=>{if(busy)e.Cancel=true;else{generation++;ClearImage();}};
        }
        void ClearImage(){var image=picture.Image;picture.Image=null;if(image!=null)image.Dispose();}
        async Task Listen(){
            if(busy)return;
            int token=++generation;
            ClearImage();
            var ticket=new PairTicket();
            try{
                picture.Image=ticket.Render(picture.Width);
                var watch=System.Diagnostics.Stopwatch.StartNew();
                status.ForeColor=Color.FromArgb(0,113,108);
                while(watch.Elapsed.TotalSeconds<120){
                    status.Text="等待扫码  ·  "+(120-(int)watch.Elapsed.TotalSeconds)+" 秒后过期";
                    var found=await Task.Run(()=>AdbDiscovery.ForPairing(ticket.Instance));
                    if(IsDisposed||token!=generation)return;
                    var service=ticket.Match(found);
                    if(service==null)continue;
                    busy=true;refresh.Enabled=cancel.Enabled=false;ClearImage();
                    status.Text=service.DeviceKey==null?"已扫码，正在配对…":"已通过 USB 找到扫码设备，正在配对…";
                    Tools.Log("QR device discovered via "+(service.DeviceKey==null?"mDNS":"USB"));
                    string guid=await Task.Run(()=>PadConnection.PairService(service.Address,ticket.Secret));
                    status.Text="配对成功，正在连接设备…";
                    Selected=await Task.Run(()=>Pairing.Finish(service.Host,guid,null,previous,service.DeviceKey));
                    Tools.Log("QR pairing connected and verified");
                    busy=false;DialogResult=DialogResult.OK;return;
                }
                ClearImage();status.Text="二维码已过期，请刷新后重新扫描。";
            }catch(Exception ex){
                if(IsDisposed||token!=generation)return;
                ClearImage();busy=false;refresh.Enabled=cancel.Enabled=true;
                Tools.Log("QR pairing failed: "+ex.GetType().Name);
                status.ForeColor=Color.Firebrick;status.Text=Tools.Short(ex.Message);
            }
        }
    }
}
