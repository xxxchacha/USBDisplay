"""Short 120 Hz timing check. Windows x64, Pad Air receiver 0.3."""
from pathlib import Path
import argparse,csv,json,os,shutil,statistics,subprocess as sp,threading,time,math
import screen as l
from motion import motion

def analyze(base,kind,rows,events,prs,before,after):
    moving=kind=='motion'
    first,last=(min(events.values()),max(events.values())) if moving else (events[0][0],events[-1][0])
    def offset(t):
        k=(t-first)/(last-first)
        return (sum(before)*(1-k)+sum(after)*k)/2
    found=set()
    result=[]
    def emit(key,i,t,a):
        if key in found or i not in prs:return
        show=prs[i]+offset(a)
        if show<t-3:return
        found.add(key)
        result.append([key,i,round(t-a,3),round(show-t,3),round(show-a,3)])
    if moving:
        for i,t,k in rows:
            if k in events and 0<=t-events[k]<500:emit(k,i,t,events[k])
    else:
        for j,(a,b) in enumerate(events):
            until=events[j+1][0] if j+1<len(events) else a+260
            for i,t,k in rows:
                if a<=t<until and k==(5*(j+1))%8:emit(j+1,i,t,a)
    if not result:raise RuntimeError("No matched frames, check layer and frame rate")
    with base.with_suffix('.csv').open('w',newline='') as f:
        w=csv.writer(f)
        w.writerow(['code' if moving else 'update','frame','draw_to_send_ms','send_to_present_ms','total_ms'])
        w.writerows(result)
    print('Report',base,'events',len(events),'matched',len(result))
    if moving: print('distinct fps',round(len(result)/6,2))
    for col,title in enumerate(['PC','USB+decode+present','total'],start=2):
        d=[row[col] for row in result]
        print(title,'mean,median,p95,max',*[round(x,2) for x in (statistics.mean(d),statistics.median(d),sorted(d)[math.ceil(len(d)*.95)-1],max(d))])

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('display',type=int,help="number of the 1960x1288 or 1920x1080 120 Hz MttVDD secondary display")
    parser.add_argument('kind',choices=['motion','single'])
    parser.add_argument('--mode',choices=['direct','compat'],default='direct')
    parser.add_argument('--rate',type=int,choices=range(12,97,12),default=48)
    args=parser.parse_args()
    os.chdir(Path(__file__).resolve().parents[1])
    l.user=l.c.windll.user32
    l.user.SetProcessDpiAwarenessContext(l.c.c_void_p(-4))
    l.target=str(args.display)
    rect=l.monitor()
    if rect[2:] not in ((1920,1080),(1960,1288)) or l.shell('getprop ro.product.device').strip()!='DPD2305':
        raise RuntimeError("Expected a supported 120 Hz display and the vivo Pad Air")
    if 'Awake' not in l.shell('dumpsys power | grep mWakefulness=') or 'showing=false' not in l.shell('dumpsys window policy | grep -m1 showing='):
        raise RuntimeError('Unlock the tablet first')
    prs={}
    stop=threading.Event()
    errors=[]
    def poll():
        try:
            while not stop.is_set():
                lines=l.shell("dumpsys SurfaceFlinger --latency '"+l.layer+"'")
                for line in lines.splitlines():
                    if len(line.split())!=3:continue
                    a,b,c=map(int,line.split())
                    if a>0 and 0<b<2**62 and a%8333000==0:prs[a//8333000]=b/1e6
                stop.wait(.42)
        except Exception as e:errors.append(e)
    base=Path('build')/('-'.join([args.mode,args.kind,str(rect[2]),str(args.rate),time.strftime('%H%M%S')]))
    with base.with_suffix('.txt').open('wb') as f:
        p=sp.Popen(['build/bench/Timing.exe',args.kind,l.target,str(args.rate),args.mode],stdin=sp.PIPE,stdout=f,stderr=f)
        thread=threading.Thread(target=poll,daemon=True)
        try:
            time.sleep(2.5)
            if p.poll()!=None:raise RuntimeError('Sender unavailable. See '+str(base)+'.txt')
            l.layer,=[x for x in l.shell('dumpsys SurfaceFlinger --list | grep local.usbdisplay.pad').splitlines() if x.startswith('SurfaceView[') and '(BLAST)#' in x]
            before=l.sync()
            thread.start()
            events=motion(*rect) if args.kind=='motion' else l.run()[0]
            time.sleep(.52)
            stop.set()
            thread.join(5)
            if errors:raise errors[0]
            after=l.sync()
        finally:
            stop.set()
            try:p.stdin.close()
            except BrokenPipeError:pass
            p.wait(timeout=34)
    if p.returncode:raise RuntimeError('Sender failed, see '+str(base)+'.txt')
    rows=[(int(i),float(t),int(k)) for i,t,k in csv.reader(Path('build/markers.csv').open())]
    shutil.copyfile('build/stages.csv',str(base)+'-stages.csv')
    base.with_suffix('.json').write_text(json.dumps(dict(times=events,present=prs,frames=rows,start=before,end=after)))
    analyze(base,args.kind,rows,events,prs,before,after)
if __name__=='__main__':main()
