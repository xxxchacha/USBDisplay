using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

namespace UsbDisplay {
    // Per-user placement and preferences. Nothing here selects hardware.
    // The only managed adapter is the fixed, verified PnP instance.
    internal sealed class ScreenLayout {
        public bool Resume,Keep;
        public Rectangle Bounds=new Rectangle(0,0,1960,1288);
        public int Hz=120;
        static string FileName {get{return Path.Combine(Tools.Data,"screen-layout.txt");}}
        public static ScreenLayout Parse(string text){
            var values=(text??"").Trim().Split(',');
            int[] n=new int[7];
            if(values.Length!=n.Length)return new ScreenLayout();
            for(int i=0;i<n.Length;i++)
                if(!int.TryParse(values[i],NumberStyles.Integer,CultureInfo.InvariantCulture,out n[i]))return new ScreenLayout();
            if(n[0]<0||n[0]>1||n[1]<0||n[1]>1||n[2]<-100000||n[2]>100000||n[3]<-100000||n[3]>100000||
                n[4]<320||n[4]>8192||n[5]<320||n[5]>8192||n[6]<20||n[6]>500)return new ScreenLayout();
            return new ScreenLayout{Resume=n[0]==1,Keep=n[1]==1,Bounds=new Rectangle(n[2],n[3],n[4],n[5]),Hz=n[6]};
        }
        public string Encode(){
            return string.Join(",",new[]{Resume?1:0,Keep?1:0,Bounds.X,Bounds.Y,Bounds.Width,Bounds.Height,Hz}
                .Select(i=>i.ToString(CultureInfo.InvariantCulture)));
        }
        public static ScreenLayout Load(){
            try{if(File.Exists(FileName)&&new FileInfo(FileName).Length<256)return Parse(File.ReadAllText(FileName));}
            catch(IOException){}catch(UnauthorizedAccessException){}
            return new ScreenLayout();
        }
        public bool Save(){
            try{File.WriteAllText(FileName,Encode());return true;}
            catch(IOException){}catch(UnauthorizedAccessException){}
            Tools.Log("Cannot save virtual screen preferences");return false;
        }
        public Point Position(Rectangle[] desktops){
            if(desktops.Length==0)return Point.Empty;
            // Keep the previous position if the monitor still touches the desktop.
            if(!desktops.Any(r=>r.IntersectsWith(Bounds))&&desktops.Any(r=>
                (r.Right==Bounds.Left||r.Left==Bounds.Right)&&r.Top<Bounds.Bottom&&Bounds.Top<r.Bottom||
                (r.Bottom==Bounds.Top||r.Top==Bounds.Bottom)&&r.Left<Bounds.Right&&Bounds.Left<r.Right))
                return Bounds.Location;
            var right=desktops.OrderByDescending(r=>r.Right).First();
            return new Point(right.Right,right.Top);
        }
    }
}
