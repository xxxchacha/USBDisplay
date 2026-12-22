import subprocess as sp, socket,struct,time,statistics,random,pathlib,hashlib
adb=[r'C:\software\vivo\pcsuite\adb_41\adb.exe','-d']
port=random.randrange(34000,53000)
def call(*a):
 return sp.check_output(adb+list(a),timeout=5).decode().strip()
assert call('shell','getprop ro.product.device')=='DPD2305'
local=call('forward','tcp:0','tcp:'+str(port))
try:
 p=sp.Popen(adb+['shell','-T','toybox nc -s 127.0.0.1 -p %d -w 5 -W 5 -l cat'%port],stdin=sp.DEVNULL,stdout=sp.PIPE)
 time.sleep(.4)
 out=[]
 with socket.create_connection(('127.0.0.1',int(local)),timeout=3) as s:
  s.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
  for n in [16,50000,75000,100000,160000]:
   samples=[]
   for k in range(66):
    data=random.randbytes(n)
    t=time.perf_counter_ns()
    s.sendall(data)
    buf=bytearray()
    while len(buf)<n:
     block=s.recv(n-len(buf))
     if not block:raise EOFError()
     buf.extend(block)
    duration=(time.perf_counter_ns()-t)/1e6
    assert data==buf
    if k>=6:samples.append(duration)
   out.append([n,len(samples),round(statistics.median(samples),3),round(sorted(samples)[56],3)])
   print(out[-1])
 pathlib.Path('build/usb.csv').write_text('bytes,roundtrips,median_ms,p95_ms\n'+''.join(','.join(map(str,a))+'\n' for a in out))
finally:
 call('forward','--remove','tcp:'+local)
 try:p.wait(timeout=2)
 except sp.TimeoutExpired:p.terminate()
