"""Writes what each thread was doing when a .NET program crashed on Linux: python3 crash.py <file.crashreport.json>..."""
import json,sys
for path in sys.argv[1:]:
    try: threads=json.load(open(path))['payload']['threads']
    except (OSError,KeyError,ValueError) as e: print(path,type(e).__name__); continue
    print('==',path)
    for t in sorted(threads,key=lambda t:str(t.get('crashed')).lower()!='true'):
        frames=[f.get('method_name') or f.get('unmanaged_name') or f"{f.get('native_module') or f.get('filename') or '?'} {f.get('native_address','')}" for f in t.get('stack_frames',[])]
        crashed=str(t.get('crashed')).lower()=='true'
        if crashed or any('Ssl' in f or 'OIDDA' in f for f in frames): print('  CRASHED' if crashed else '  thread',t.get('native_thread_id',''),*('\n      '+f[:200] for f in frames[:40]))
