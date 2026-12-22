using System;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;
namespace UsbDisplay {
    // Packets are written only by the focused mirror window. Scrcpy v5.1
    // accepts positions in the encoded image, not Windows or panel pixels.
    internal sealed class PadInput {
        readonly Action<byte[]> send;
        readonly Dictionary<Keys,int> held=new Dictionary<Keys,int>();
        Size contactSize;
        Point last;
        public bool Pressed {get;private set;}
        public PadInput(Action<byte[]> write){send=write;}
        internal static bool Map(Size viewport,Size video,Point client,bool clamp,out Point result){
            result=Point.Empty;
            if(viewport.Width<1||viewport.Height<1||video.Width<1||video.Height<1)return false;
            double k=Math.Min((double)viewport.Width/video.Width,(double)viewport.Height/video.Height);
            double x=(client.X+.5-(viewport.Width-k*video.Width)/2)/k;
            double y=(client.Y+.5-(viewport.Height-k*video.Height)/2)/k;
            if(!clamp && (x<0||y<0||x>=video.Width||y>=video.Height))return false;
            result=new Point(Math.Max(0,Math.Min(video.Width-1,(int)x)),Math.Max(0,Math.Min(video.Height-1,(int)y)));
            return true;
        }
        static void Short(byte[] b,int offset,int v){b[offset]=(byte)(v>>8);b[offset+1]=(byte)v;}
        static void Position(byte[] b,int pos,Point p,Size size){
            Avc.Put(b,pos,p.X);Avc.Put(b,pos+4,p.Y);
            Short(b,pos+8,size.Width);Short(b,pos+10,size.Height);
        }
        public void Touch(int action,Point point,Size image){
            if(action==0){
                if(Pressed)ReleasePointer();
                contactSize=image;Pressed=true;
            }else if(!Pressed)return;
            if(image!=contactSize){ReleasePointer();return;}
            if(action==2 && last==point)return;
            byte[] b=new byte[32];b[0]=2;b[1]=(byte)action;
            // -2 is scrcpy's generic finger, zero buttons for Android touch input.
            Avc.Put(b,2,-1);Avc.Put(b,6,-2);Position(b,10,point,image);
            if(action!=1)Short(b,22,65535);
            last=point;Pressed=action!=1;
            send(b);
        }
        public void ReleasePointer(){if(Pressed)Touch(1,last,contactSize);}
        public void Wheel(Point point,Size image,int delta,bool horizontal){
            byte[] b=new byte[21];b[0]=3;Position(b,1,point,image);
            Short(b,horizontal?13:15,(int)Math.Max(-32768,Math.Min(32767,Math.Round(delta*2048.0/120))));
            send(b);
        }
        public void Key(int action,int code,int repeat,int meta){
            byte[] b=new byte[14];b[1]=(byte)action;
            Avc.Put(b,2,code);Avc.Put(b,6,repeat);Avc.Put(b,10,meta);send(b);
        }
        public void Tap(int code){Key(0,code,0,0);Key(1,code,0,0);}
        public static int AndroidKey(Keys k){
            if(k>=Keys.A && k<=Keys.Z)return 29+(int)k-(int)Keys.A;
            if(k>=Keys.D0 && k<=Keys.D9)return 7+(int)k-(int)Keys.D0;
            if(k>=Keys.NumPad0 && k<=Keys.NumPad9)return 7+(int)k-(int)Keys.NumPad0;
            switch(k){
            case Keys.Up:return 19;case Keys.Down:return 20;case Keys.Left:return 21;case Keys.Right:return 22;
            case Keys.ShiftKey:return 59;case Keys.ControlKey:return 113;
            case Keys.Enter:return 66;case Keys.Space:return 62;case Keys.Tab:return 61;
            case Keys.Back:return 67;case Keys.Delete:return 112;case Keys.Home:return 122;case Keys.End:return 123;
            case Keys.PageUp:return 92;case Keys.PageDown:return 93;case Keys.Insert:return 124;
            case Keys.Oemcomma:return 55;case Keys.OemPeriod:return 56;case Keys.Oemtilde:return 68;
            case Keys.OemMinus:return 69;case Keys.Oemplus:return 70;case Keys.OemOpenBrackets:return 71;
            case Keys.OemCloseBrackets:return 72;case Keys.OemPipe:return 73;case Keys.OemSemicolon:return 74;
            case Keys.OemQuotes:return 75;case Keys.OemQuestion:return 76;
            case Keys.Multiply:return 155;case Keys.Add:return 157;case Keys.Subtract:return 156;
            case Keys.Divide:return 154;case Keys.Decimal:return 158;
            default:return -1;
            }
        }
        public bool Keyboard(KeyEventArgs e,bool down){
            if(e.Alt&&down)return false;
            Keys key=e.KeyCode;
            int code=AndroidKey(key);
            if(code<0)return false;
            int meta=(e.Shift?1:0)|(e.Control?4096:0);
            if(down){
                bool repeat=held.ContainsKey(key);
                held[key]=code;Key(0,code,repeat?1:0,meta);
            }else if(held.Remove(key))Key(1,code,0,meta);
            return true;
        }
        public void Release(){
            ReleasePointer();
            foreach(int code in held.Values)Key(1,code,0,0);
            held.Clear();
        }
    }
}
