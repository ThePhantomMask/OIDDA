"""A server (or a host) and four clients on this PC, each a process of the cooked game, with a program in the middle that counts, loses and delays the packets.

    python play.py <the .exe of the cooked game> <a new folder for the results> server|host [seconds at most] [lost, 0-1] [delay each way, ms]

It stops only the processes it started. Windows only: the program in the middle takes 127.0.0.1, and the server is reached at 127.0.0.2.
"""
import os,socket,subprocess,sys,time
exe,d,role=os.path.abspath(sys.argv[1]),os.path.abspath(sys.argv[2]),sys.argv[3]; limit=float(sys.argv[4]) if len(sys.argv)>4 else 240
# Before anything starts, and not shared: a second run at the same time must stop here, or the two would be mixed.
front=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); front.bind(('127.0.0.1',7777)); back={}
os.makedirs(d) # a new folder: the signals of an earlier run would confuse this one
def go(r): return subprocess.Popen([exe,'-headless','-null','-mute','-std'],env=dict(os.environ,OIDDA_RT_ROLE=r,OIDDA_RT_DIR=d),cwd=os.path.dirname(exe),stdout=open(f'{d}/out-{r}.txt','wb'),stderr=subprocess.STDOUT)
loss,delay=(float(sys.argv[5]),float(sys.argv[6])) if len(sys.argv)>6 else (0,0)
t=time.time(); p={role:go(role)}; time.sleep(3)
# Between the clients (127.0.0.1:7777) and the server (the same port on 127.0.0.2): counts, looks for the credentials, and loses or delays packets.
import threading,random,heapq,itertools
lock=threading.Lock(); st=dict(up=0,down=0,upB=0,downB=0,lost=0,big=0); seen=set(); rnd=random.Random(1); q=[]; n=itertools.count(); wake=threading.Condition()
def send(sock,data,to):
    for name,x in (('ASCII',b'ticket.'),('UTF-16','ticket.'.encode('utf-16le'))):
        if x in data: seen.add(name)
    with lock:
        if rnd.random()<loss: st['lost']+=1; return
        w=rnd.uniform(0.5,1.5)*delay/1000
    if delay==0:
        try: sock.sendto(data,to)
        except OSError: pass
        return
    with wake: heapq.heappush(q,(time.perf_counter()+w,next(n),sock,data,to)); wake.notify()
def later():
    while True:
        with wake:
            while not q or q[0][0]>time.perf_counter(): wake.wait(max(0.0005,q[0][0]-time.perf_counter()) if q else 1)
            _,_,s,d2,to=heapq.heappop(q)
        try: s.sendto(d2,to)
        except OSError: pass
def down(sock,c):
    while True:
        try: data,_=sock.recvfrom(65535)
        except OSError: continue
        st['down']+=1; st['downB']+=len(data); st['big']=max(st['big'],len(data)); send(front,data,c)
def up():
    while True:
        try: data,c=front.recvfrom(65535)
        except OSError: continue
        if c not in back:
            k=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); k.bind(('127.0.0.1',0)); back[c]=k; threading.Thread(target=down,args=(k,c),daemon=True).start()
        st['up']+=1; st['upB']+=len(data); send(back[c],data,('127.0.0.2',7777))
threading.Thread(target=up,daemon=True).start(); threading.Thread(target=later,daemon=True).start()
for c in ('c1','c2','c3','c4'): p[c]=go(c); time.sleep(1.1)
killed=False
try:
    while time.time()-t<limit and any(x.poll() is None for x in p.values()):
        if not killed and os.path.exists(d+'/c3-kill-me'): p['c3'].kill(); killed=True
        if p[role].poll() is not None and time.time()-t>20 and all(x.poll() is not None for n,x in p.items() if n!=role): break
        time.sleep(0.05)
finally:
    for n,x in p.items():
        if x.poll() is None: print(f'{n} did not end: stopped'); x.kill()
print(f'{time.time()-t:.0f} s; exit codes',{n:x.wait() for n,x in p.items()})
print(f'loss {loss:.0%} delay {delay} ms each way; datagrams',st,'credential readable in them as:',sorted(seen) or 'not found')
for r in p:
    f=f'{d}/result-{r}.txt'; print(f'== {r}'); print(open(f,encoding='utf-8').read() if os.path.exists(f) else '(nothing)')
