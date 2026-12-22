"""Time a complete USB upload plus a tiny acknowledgement. No APK or video required."""
from pathlib import Path
import csv,random,socket,statistics,subprocess,time,threading,argparse
adb=[r'C:\software\vivo\pcsuite\adb_41\adb.exe','-d']
def call(*args):
    return subprocess.check_output(adb+list(args),timeout=6).decode().strip()
def load_test(sock):
    """Bound unacknowledged packets just as the sender does. No video decoding."""
    dest=Path('build')
    dest.mkdir(exist_ok=True)
    report=dest/('usb120-'+time.strftime('%H%M%S')+'.csv')
    with report.open('w',newline='') as f:
        w=csv.writer(f)
        w.writerow(['target_mbps','payload_bytes','count','ack_per_second','median_ms','p95_ms','max_ms','over_8_33_ms'])
        for rate in [48,72,96]:
            n=rate*1000000//8//120
            sent,received,errors=[],[],[]
            count=384
            room=threading.Semaphore(3)
            def receive():
                try:
                    for i in range(count):
                        buf=b''
                        while len(buf)<4:
                            block=sock.recv(4-len(buf))
                            if not block:raise EOFError()
                            buf+=block
                        if buf!=('%04d'%i).encode('ascii'):raise RuntimeError('Out of sequence')
                        received.append(time.perf_counter())
                        room.release()
                except Exception as ex:errors.append(ex)
            reader=threading.Thread(target=receive,daemon=True)
            reader.start()
            payload=b'x'*(n-4)
            start=time.perf_counter()
            for i in range(count):
                if not room.acquire(timeout=4):raise TimeoutError('No acknowledgement')
                packet=payload+('%04d'%i).encode('ascii')
                wait=start+i/120-time.perf_counter()
                if wait>0:time.sleep(wait)
                sent.append(time.perf_counter())
                sock.sendall(packet)
            reader.join(5)
            if errors:raise errors[0]
            if len(received)!=count:raise TimeoutError('Incomplete transfer')
            times=[(r-s)*1000 for s,r in zip(sent[24:],received[24:])]
            row=[rate,n,len(times),round(len(times)/(received[-1]-received[23]),2),
                 round(statistics.median(times),3),round(sorted(times)[341],3),
                 round(max(times),3),sum(t>1000/120 for t in times)]
            print(row,flush=True)
            w.writerow(row)
    print(report)
def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--paced',action='store_true',help='120 packets/s with at most three in flight')
    args=parser.parse_args()
    if call('shell','getprop ro.product.device')!='DPD2305':
        raise RuntimeError("Please connect the Pad Air over USB")
    port=random.SystemRandom().randrange(34000,53000)
    local=call('forward','tcp:0','tcp:'+str(port))
    proc=None
    try:
        # Strip the payload on Android. Only the end marker returns to the PC.
        # tr processes this byte stream in one persistent process.
        proc=subprocess.Popen(adb+['shell','-T','toybox nc -s 127.0.0.1 -p %d -w 5 -W 5 -l toybox tr -d x'%port],
            stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL)
        time.sleep(.35)
        sizes=[16,4096,16000,50000,75000,100000,160000]
        results={n:[] for n in sizes}
        schedule=sizes*68
        random.Random(52).shuffle(schedule)
        packets={n:b'x'*(n-4) for n in sizes}
        with socket.create_connection(('127.0.0.1',int(local)),timeout=4) as sock:
            sock.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
            if args.paced:return load_test(sock)
            for i,n in enumerate(schedule):
                marker=('%04d'%i).encode('ascii')
                packet=packets[n]+marker
                a=time.perf_counter_ns()
                sock.sendall(packet)
                buf=b''
                while len(buf)<4:
                    block=sock.recv(4-len(buf))
                    if not block:raise EOFError('no ACK')
                    buf+=block
                dt=(time.perf_counter_ns()-a)/1e6
                if buf!=marker:raise RuntimeError('wrong ACK')
                results[n].append(dt)
        dest=Path('build')
        dest.mkdir(exist_ok=True)
        out=dest/('uplink-'+time.strftime('%H%M%S')+'.csv')
        with out.open('w',newline='') as f:
            w=csv.writer(f)
            w.writerow(['bytes_sent','bytes_returned','samples','median_ms','p95_ms','max_ms'])
            for n in sizes:
                times=results[n][8:]
                row=[n,4,len(times),round(statistics.median(times),3),round(sorted(times)[56],3),round(max(times),3)]
                w.writerow(row)
                print(row)
        print(out)
    finally:
        if proc:
            try:proc.wait(timeout=1)
            except subprocess.TimeoutExpired:proc.terminate()
        # ADB itself removes a forward when the USB transport disappears.
        subprocess.run(adb+['forward','--remove','tcp:'+local],timeout=6,stderr=subprocess.DEVNULL)
if __name__=='__main__':main()
