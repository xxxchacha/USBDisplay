"""Replay synthetic video over a temporary ADB echo on the tablet's loopback."""
from pathlib import Path
import os,time,statistics,random,socket,subprocess as sp,struct,threading
root=Path(__file__).resolve().parent
adb=[r'C:\software\vivo\pcsuite\adb_41\adb.exe','-d']
def call(*a):
    return sp.check_output(adb+list(a),timeout=5).decode().strip()
assert call('shell','getprop ro.product.device')=='DPD2305'
video=(Path(os.environ['LOCALAPPDATA'])/'USBDisplay/synthetic.ud').read_bytes()
packets=[]
pos=0
while pos<len(video):
    n,seq=struct.unpack_from('>II',video,pos)
    assert seq==len(packets) and 0<n<=4194304
    packets.append(video[pos:pos+8+n])
    pos+=8+n
assert len(packets)==121 and pos==len(video)
port=random.randrange(34000,53000)
local=call('forward','tcp:0','tcp:'+str(port))
proc=None
try:
    proc=sp.Popen(adb+['shell','-T','toybox nc -s 127.0.0.1 -p %d -w 5 -W 5 -l cat'%port],stdin=sp.DEVNULL,stdout=sp.PIPE)
    time.sleep(.4)
    sent=[]
    returned=[]
    buf=bytearray()
    with socket.create_connection(('127.0.0.1',int(local)),timeout=5) as s:
        s.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
        def receive():
            for expected in packets:
                need=len(expected)
                while need:
                    block=s.recv(need)
                    if not block:raise EOFError()
                    buf.extend(block)
                    need-=len(block)
                returned.append(time.perf_counter())
        worker=threading.Thread(target=receive)
        worker.start()
        start=time.perf_counter()
        for idx,packet in enumerate(packets):
            time.sleep(max(0,start+(idx-1)/60-time.perf_counter()))
            sent.append(time.perf_counter())
            s.sendall(packet)
        worker.join(timeout=7)
        assert buf==video and len(returned)==len(sent)
    times=[(r-t)*1000 for t,r in zip(sent[1:],returned[1:])]
    data=b''.join(p[8:] for p in packets)
    res=sp.run([str(root/'build/components/ffmpeg.exe'),'-v','error','-xerror','-r','120','-f','h264','-i','pipe:0','-fps_mode','passthrough','-f','framehash','pipe:1'],input=data,stdout=sp.PIPE,check=True)
    frames=sum(line.startswith(b'0,') for line in res.stdout.splitlines())
    assert frames==120
    report=('QSV 2400x1576 test video, paced at 60 fps after encoding.\n'
            f'ADB USB echo verified {len(video)} bytes, returned exact match; {frames} frames decoded on PC.\n'
            f'Per-frame round-trip: median {statistics.median(times):.2f} ms, p95 {sorted(times)[113]:.2f} ms.\n'
            'Excludes encoding, Android decoding and display. Not glass-to-glass latency.\n')
    print(report)
    (root/'build/usb-test.txt').write_text(report,encoding='utf8')
finally:
    call('forward','--remove','tcp:'+local)
    if proc:
        try:proc.wait(timeout=2)
        except sp.TimeoutExpired:proc.terminate()

