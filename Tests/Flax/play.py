"""A server (or a host) and four clients on this PC, each a process of the cooked game, with a program in the middle that counts, loses and delays the packets.

    python play.py <the program of the cooked game> <a new folder for the results> server|host [seconds at most] [lost, 0-1] [delay each way, ms] [--tls | --clear | --competitive]

--tls: the game was cooked with OIDDA.Network.OIDDATlsDriver in the Network Settings. The program in the middle carries TCP: it can delay it, and it does not lose packets (on Linux the system can: see README.md).
--competitive: the game was cooked with the default driver, and is told when it starts that it is a competitive one: it must end by itself.
--clear: the short scenario of a default driver where protection is required: a server and one client.

The exit code is 0 if every check passed. It stops only the processes it started. For Windows and Linux: the program in the middle takes 127.0.0.1, and the server is reached at 127.0.0.2.
"""
import os,socket,subprocess,sys,time
tls,clear,competitive=('--'+x in sys.argv for x in ('tls','clear','competitive')); sys.argv=[a for a in sys.argv if not a.startswith('--')]; roles=('c1',) if clear else ('c1','c2','c3','c4')
exe,d,role=os.path.abspath(sys.argv[1]),os.path.abspath(sys.argv[2]),sys.argv[3]; limit=float(sys.argv[4]) if len(sys.argv)>4 else 240
# Before anything starts, and not shared: a second run at the same time must stop here, or the two would be mixed.
front=socket.socket(socket.AF_INET,socket.SOCK_STREAM if tls else socket.SOCK_DGRAM); front.bind(('127.0.0.1',7777)); back={}
home={} if os.name=='nt' else {'XDG_DATA_HOME':d+'/data'}
def logs(): # the logs of the game of this run: on Linux also what it writes to the console
    for f,_,names in os.walk(os.path.join(os.environ['LOCALAPPDATA'],'OIDDA Scratch') if os.name=='nt' else d+'/data'):
        for x in names:
            if x.startswith('Log_') and os.path.getmtime(os.path.join(f,x))>=t-1: yield os.path.join(f,x)
def keep(): # next to the results, as plain text
    for i,x in enumerate(sorted(logs())):
        b=open(x,'rb').read(); open(f'{d}/log-{i}.txt','wb').write(b.decode('utf-16' if b[:2]==b'\xff\xfe' else 'utf-8','replace').encode())
    for x in os.listdir(d):
        if x.startswith('out'): open(f'{d}/log-{x}','wb').write(open(f'{d}/{x}','rb').read())
if competitive:
    os.makedirs(d); t=time.time(); p=subprocess.Popen([exe,'-headless','-null','-mute','-std'],env=dict(os.environ,OIDDA_RT_ROLE='server',OIDDA_RT_DIR=d,OIDDA_RT_SCENARIO='competitive',**home),cwd=os.path.dirname(exe),stdout=open(f'{d}/out.txt','wb'),stderr=subprocess.STDOUT)
    try: code=p.wait(60)
    except subprocess.TimeoutExpired: p.kill(); code='none: it did not end, and was stopped'
    # It must be OIDDA that ended it, and not a crash: the reason is in the log of the game. On Windows the exit code does not tell: it is 0, whatever OIDDA asks.
    keep(); said=any(b'The game ends here' in open(f'{d}/{x}','rb').read() for x in os.listdir(d) if x.startswith('log-'))
    ok=isinstance(code,int) and said and not os.path.exists(d+'/up')
    print('PASS' if ok else 'FAIL',f'a competitive game with the default driver ends before the network starts :: exit code {code} after {time.time()-t:.1f} s, the reason is {"" if said else "NOT "}in the log, the server {"started" if os.path.exists(d+"/up") else "never started"}'); print('ALL GOOD' if ok else 'something is wrong'); sys.exit(not ok)
os.makedirs(d) # a new folder: the signals of an earlier run would confuse this one
def go(r): return subprocess.Popen([exe,'-headless','-null','-mute','-std'],env=dict(os.environ,OIDDA_RT_ROLE=r,OIDDA_RT_DIR=d,OIDDA_RT_DRIVER='tls' if tls else 'enet',OIDDA_RT_SCENARIO='clear' if clear else '',**home),cwd=os.path.dirname(exe),stdout=open(f'{d}/out-{r}.txt','wb'),stderr=subprocess.STDOUT)
loss,delay=(float(sys.argv[5]),float(sys.argv[6])) if len(sys.argv)>6 else (0,0)
t=time.time(); p={role:go(role)}; time.sleep(3)
# Between the clients (127.0.0.1:7777) and the server (the same port on 127.0.0.2): counts, looks for the credentials, and loses or delays packets.
import threading,random,heapq,itertools,queue
lock=threading.Lock(); st=dict(up=0,down=0,upB=0,downB=0,lost=0,big=0); seen=set(); rnd=random.Random(1); q=[]; n=itertools.count(); wake=threading.Condition()
early=[] # the ticket was there before the scenario wanted it to be
def look(data):
    for name,x in (('ASCII',b'ticket.'),('UTF-16','ticket.'.encode('utf-16le'))):
        if x in data:
            seen.add(name)
            if clear and not os.path.exists(d+'/ticket-in-clear'): early.append(name)
def send(sock,data,to):
    look(data)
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
first=[]
def carry(a,b,way):
    tail=b''; line=queue.Queue(1000)
    def out():
        try:
            while data:=line.get():
                at,data=data
                if (w:=at-time.perf_counter())>0: time.sleep(w)
                b.sendall(data)
        except OSError: pass
        for s in (a,b):
            try: s.shutdown(socket.SHUT_RDWR)
            except OSError: pass
    sender=threading.Thread(target=out,daemon=True); sender.start()
    try:
        while data:=a.recv(65536):
            if way=='up' and not tail: first.append(data[:3].hex()) # 16 03 0x: a TLS handshake
            look(tail+data); tail=(tail+data)[-32:]
            with lock: st[way]+=1; st[way+'B']+=len(data); st['big']=max(st['big'],len(data))
            line.put((time.perf_counter()+delay/1000,data))
    except OSError: pass
    line.put(None)
def streams():
    front.listen(64)
    while True:
        a,_=front.accept(); b=socket.socket()
        try: b.connect(('127.0.0.2',7777))
        except OSError: a.close(); continue
        for x in (a,b): x.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
        threading.Thread(target=carry,args=(a,b,'up'),daemon=True).start(); threading.Thread(target=carry,args=(b,a,'down'),daemon=True).start()
if tls: threading.Thread(target=streams,daemon=True).start()
else: threading.Thread(target=up,daemon=True).start(); threading.Thread(target=later,daemon=True).start()
for c in roles: p[c]=go(c); time.sleep(1.1)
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
keep()
print(f'TCP, delay {delay} ms each way, in pieces' if tls else f'loss {loss:.0%} delay {delay} ms each way; datagrams',st,'credential readable in them as:',sorted(seen) or 'not found')
if tls: print('connections',len(first),'; first bytes of each:',sorted(set(first)))
if clear: print('credential readable before it was meant to be:',early or 'never')
bad=0
for r in p:
    f=f'{d}/result-{r}.txt'; text=open(f,encoding='utf-8').read() if os.path.exists(f) else '(nothing)'; print(f'== {r}'); print(text); bad+=text.count('FAIL ')+(' passed, 0 failed' not in text)
# What was seen in the traffic: with the protected driver every connection is TLS, and the ticket is nowhere.
if tls and (seen or not first or any(x[:4]!='1603' for x in first)): bad+=1; print('FAIL the traffic is not what it should be')
if clear and (early or not seen): bad+=1; print('FAIL the ticket was there too early, or was never found')
print('ALL GOOD' if not bad else f'{bad} things are wrong'); sys.exit(bool(bad))
