using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace UsbDisplay {
    internal sealed class TouchBridge : IDisposable {
        const int MaxContacts=10;
        const uint Down=0x10000,Update=0x20000,Up=0x40000,Canceled=0x8000,Contact=6;
        [StructLayout(LayoutKind.Sequential)]
        internal struct Pointer {
            public uint type,id,frame,flags;
            public IntPtr source,target;
            public Point pixel,himetric,pixelRaw,himetricRaw;
            public uint time,history;
            public int input;
            public uint keys;
            public ulong performance;
            public uint button;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Bounds { public int l,t,r,b; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Touch {
            public Pointer pointer;
            public uint flags,mask;
            public Bounds rect,raw;
            public uint angle,pressure;
        }
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool InitializeTouchInjection(uint max,uint mode);
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool InjectTouchInput(uint count,[In] Touch[] points);
        static bool initialized;
        readonly Source screen;
        readonly object gate=new object();
        readonly byte[] data=new byte[MaxContacts*12];
        readonly Touch[] points=new Touch[MaxContacts];
        readonly Dictionary<int,Point> active=new Dictionary<int,Point>();
        readonly Dictionary<int,Point> next=new Dictionary<int,Point>();
        readonly Stopwatch clock=Stopwatch.StartNew();
        long lastTouch,lastCheck;
        bool closed,blocked;
        public volatile int Error;
        public volatile int Count;
        public TouchBridge(Source source){
            screen=source;
            lock(typeof(TouchBridge)){
                if(!initialized)initialized=InitializeTouchInjection(MaxContacts,3);
                if(!initialized)Error=Marshal.GetLastWin32Error();
            }
        }
        internal static Point Map(Rectangle r,int x,int y){
            if(x<0||x>65535||y<0||y>65535)throw new InvalidDataException("触控坐标越界");
            return new Point(r.Left+(int)(((long)(r.Width-1)*x+32767)/65535),
                r.Top+(int)(((long)(r.Height-1)*y+32767)/65535));
        }
        Touch Item(int id,Point p,uint flags){
            Rectangle area=screen.Area;
            return new Touch{
                pointer=new Pointer{type=2,id=(uint)id,flags=flags,pixel=p},
                mask=7,angle=90,pressure=512,
                rect=new Bounds{l=Math.Max(area.Left,p.X-3),t=Math.Max(area.Top,p.Y-3),
                    r=Math.Min(area.Right,p.X+4),b=Math.Min(area.Bottom,p.Y+4)}
            };
        }
        bool Inject(int n){
            if(n==0)return true;
            for(int attempt=0;attempt<4;attempt++){
                if(InjectTouchInput((uint)n,points))return true;
                int err=Marshal.GetLastWin32Error();
                if(err!=21 || attempt==3){
                    if(Error==0)Tools.Log("Windows touch injection failed "+err);
                    Error=err;return false;
                }
                Thread.Sleep(1);
            }
            return false;
        }
        void Cancel(){
            int count=0;
            foreach(var p in active)points[count++]=Item(p.Key,p.Value,Canceled|Up);
            if(count>0)Inject(count);
            active.Clear();Count=0;
        }
        public void CheckIdle(){
            lock(gate)if(active.Count!=0 && clock.ElapsedMilliseconds-lastTouch>800){Cancel();blocked=true;}
        }
        public bool RefreshOrigin(){
            lock(gate){
                if(closed)return false;
                if(active.Count>0){Cancel();blocked=true;}
                return screen.RefreshOrigin();
            }
        }
        public void Dispose(){lock(gate){closed=true;Cancel();}}
        public void Receive(Stream s){
            Avc.Read(s,data,0,4);
            int n=Avc.BE(data,0,4);
            if(n< -1||n>MaxContacts)throw new InvalidDataException("触控点数量异常");
            if(n>0)Avc.Read(s,data,0,n*12);
            lock(gate){
                if(closed||!initialized)return;
                if(n<0){Cancel();blocked=false;return;}
                if(blocked){if(n==0)blocked=false;return;}
                lastTouch=clock.ElapsedMilliseconds;
                if(active.Count==0 || lastTouch-lastCheck>=80){
                    lastCheck=lastTouch;
                    if(!Source.Unlocked()||!screen.Valid()||Source.Refresh(screen.Name)!=screen.Hz){
                        Cancel();blocked=n!=0;return;
                    }
                }
                next.Clear();
                for(int i=0;i<n;i++){
                    int k=i*12,id=Avc.BE(data,k,4);
                    if(id<1||id>32||next.ContainsKey(id))throw new InvalidDataException("触控点编号异常");
                    next.Add(id,Map(screen.Area,Avc.BE(data,k+4,4),Avc.BE(data,k+8,4)));
                }
                int idx=0;
                foreach(var pair in active){
                    Point p;
                    // UP always reuses the previous position. Android first sends
                    // an update with the final position of the released finger.
                    points[idx++]=next.TryGetValue(pair.Key,out p)?Item(pair.Key,p,Contact|Update):Item(pair.Key,pair.Value,Up);
                }
                foreach(var pair in next)if(!active.ContainsKey(pair.Key)){
                    if(idx>=MaxContacts){Cancel();blocked=true;return;}
                    points[idx++]=Item(pair.Key,pair.Value,Contact|Down);
                }
                if(!Inject(idx)){Cancel();blocked=n>0;return;}
                Error=0;
                active.Clear();
                foreach(var pair in next)active.Add(pair.Key,pair.Value);
                Count=n;
            }
        }
    }
}
