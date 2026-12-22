"""One short Windows to vivo Pad Air presentation timing run. No screenshots."""
import ctypes as c, ctypes.wintypes as w
import subprocess as sp, time, re, random, statistics, sys, json, pathlib
adb=[r'C:\software\vivo\pcsuite\adb_41\adb.exe','-d','shell']
def shell(cmd):
    return sp.check_output(adb+[cmd], timeout=5, encoding='utf8', errors='replace')
def now():
    return time.perf_counter_ns()/1e6
def coarse(n=10):
    samples=[]
    with sp.Popen(adb+['-T','while read x; do dumpsys power | grep mLastWakeTime=; done'],stdin=sp.PIPE,stdout=sp.PIPE,text=True) as p:
        for _ in range(n):
            a=now()
            p.stdin.write('t\n')
            p.stdin.flush()
            line=p.stdout.readline()
            b=now()
            m=re.search(r'mLastWakeTime=(\d+) \((\d+) ms ago\)',line)
            if not m: raise RuntimeError(line)
            t=sum(map(int,m.groups()))
            samples.append([a-t-1,b-t])
        p.stdin.close()
    lo=max(i[0] for i in samples)
    hi=min(i[1] for i in samples)
    print('clock bracket ms',round(lo,2),round(hi,2), 'width',round(hi-lo,2),flush=True)
    assert hi>=lo
    return lo,hi
def sync(n=100):
    low,high=coarse()
    raw=shell("dumpsys alarm | grep -F 'Runtime uptime ('")
    def parse(t):
        return sum(int(v)*{'d':86400000,'h':3600000,'m':60000,'s':1000,'ms':1}[k] for v,k in re.findall(r'(\d+)(ms|[dhms])',t))
    elapsed,active=map(parse,raw.splitlines())
    delta=elapsed-active
    samples=[]
    with sp.Popen(adb+['-T','while read x; do read t i < /proc/uptime; echo $t; done'],stdin=sp.PIPE,stdout=sp.PIPE,text=True) as p:
        for _ in range(n):
            a=now()
            p.stdin.write('t\n')
            p.stdin.flush()
            line=p.stdout.readline()
            b=now()
            t=round(float(line)*1000)-delta
            samples.append((a-t-10,b-t,b-a))
        p.stdin.close()
    lo=max(i[0] for i in samples)
    hi=min(i[1] for i in samples)
    print('elapsed-active',delta,'offset interval',lo,hi,'median query',statistics.median(i[2] for i in samples),flush=True)
    assert lo<=hi and low-2<=hi and lo<=high+2
    return lo,hi
def frames():
    data=shell("dumpsys SurfaceFlinger --latency '"+layer+"'")
    return [int(x.split()[1])/1e6 for x in data.splitlines() if len(x.split())==3 and 0<int(x.split()[1])<2**62]
def monitor():
    found=[]
    class Info(c.Structure):
        _fields_=[('size',w.DWORD),('rc',w.RECT),('work',w.RECT),('flags',w.DWORD),('device',w.WCHAR*32)]
    @c.WINFUNCTYPE(w.BOOL,w.HANDLE,w.HDC,c.POINTER(w.RECT),w.LPARAM)
    def callback(h,dc,r,l):
        i=Info()
        i.size=c.sizeof(i)
        user.GetMonitorInfoW(w.HANDLE(h),c.byref(i))
        print(i.device,i.flags,i.rc.left,i.rc.top,i.rc.right,i.rc.bottom)
        if i.device==r'\\.\DISPLAY'+target and not i.flags&1:
            found.append((i.rc.left,i.rc.top,i.rc.right-i.rc.left,i.rc.bottom-i.rc.top))
        return True
    user.EnumDisplayMonitors(None,None,callback,0)
    print('test display',found,flush=True)
    assert len(found)==1 and found[0][2]>=1600
    return found[0]
def run():
    import tkinter as tk
    x,y,width,height=monitor()
    root=tk.Tk()
    root.withdraw()
    root.overrideredirect(True)
    root.geometry(f'{width}x{height}+{x}+{y}')
    root.attributes('-topmost',True)
    canvas=tk.Canvas(root,width=width,height=height,bg='#132033',highlightthickness=0)
    canvas.pack()
    cx,cy=width//2,height//2
    canvas.create_text(cx,cy-240,text='USBDisplay    /    扩展屏延迟测试',font=('Microsoft YaHei UI',26),fill='white')
    canvas.create_text(cx,cy+230,text='约 12 秒后自动关闭     ·     按 Esc 退出',font=('Microsoft YaHei UI',17),fill='#aabfd5')
    canvas.create_rectangle(cx-790,cy-134,cx+790,cy+134,fill='#223952',outline='')
    bar=canvas.create_rectangle(cx-790,cy-134,cx-590,cy+134,fill='#4adcc0',outline='')
    label=canvas.create_text(cx-690,cy,text='0',font=('Segoe UI',39,'bold'),fill='#102235')
    def stop(event):
        raise SystemExit
    root.bind('<Escape>',stop)
    root.deiconify()
    root.update()
    print('geometry',root.winfo_geometry(),flush=True)
    assert root.winfo_rootx()==x and root.winfo_rooty()==y
    def wait(t):
        while now()<t:
            root.update()
            time.sleep(.001)
    events=[]
    rng=random.Random(859)
    try:
        wait(now()+1100)
        for k in range(1,33):
            dx=((k*5)%8)*196
            canvas.coords(bar,(410+dx)*width/2400,cy-134,(610+dx)*width/2400,cy+134)
            canvas.coords(label,(510+dx)*width/2400,cy)
            canvas.itemconfig(label,text=str(k))
            a=now()
            root.update()
            b=now()
            events.append([a,b])
            wait(a+rng.uniform(245,415))
        wait(now()+160)
        f=frames()
    finally:
        root.destroy()
    return events,f
