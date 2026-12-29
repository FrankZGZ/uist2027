"""Unified local operator UI: desktop eTactileKit threshold calibration + Quest 3 study console."""
import atexit, base64, binascii, hashlib, hmac, ipaddress, json, os, re, secrets, socket
import threading, time, webbrowser, zipfile, io, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent
FILES = ('frames','trials','questionnaire','events')
DATA = ROOT / 'Sessions'
sys.path.insert(0, str(ROOT.parent))
sys.path.insert(0, str(ROOT))
from kit_setup import PROTOCOL as SETUP, allow_setup, reference, save_draft
from standalone_calib import Calibrator
TOKEN = secrets.token_hex(24)
PILOTS = ('pilot_dry_v2', 'pilot_dry_v3')
SERVICE = 'ta-ring-setup-v1'
PORT = 62997
lock = threading.Lock()
active = None
BOARD = Calibrator()
atexit.register(BOARD.shutdown)

def check_command(state, cmd):
    if cmd == 'stop':
        return
    protocol = state.get('protocol')
    if protocol == SETUP:
        return allow_setup(state,cmd)
    if protocol == 'ring_wire_v1':
        if re.fullmatch(
            r'start-[1-9][0-9]{0,3}|go|auto|next|resume|zero|rom|length'
            r'|connect|cal-on|cal-off|up|down|drop|t-low|t-high|p-low|p-high'
            r'|pulse|rate-(10|[0-9])'
            r'|apply-levels-[1-9][0-9]{0,2}-[1-9][0-9]{0,2}-[1-9][0-9]{0,2}-[1-9][0-9]{0,2}',
            cmd,
        ):
            return
        raise ValueError('Unsupported command for ring_wire_v1')
    if (state.get('dry') is not True or state.get('outputLocked') is not True or
            state.get('kit') is not False or state.get('output') != 0 or state.get('target') != 0):
        raise ValueError('Expected an output-locked headset with no kit')
    if protocol == 'pilot_dry_v3' and state.get('build') == '0.4.0':
        if cmd in ('start-9007', 'resume'):
            return
    raise ValueError('Unsupported build or command for this console')


def mac(key, body):
    return base64.b64encode(hmac.digest(key, body, hashlib.sha256))

class Connection:
    def __init__(self, host, code):
        self.host = host
        self.key = code.encode()
        self.stop = threading.Event()
        self.pending = ''
        self.info = {}
        self.message = 'Pairing…'
        self.stem = ''
        self.sizes = {}
        self.final_files = set()
        self.quality = None
        self.last = self.ui = time.monotonic()
        self.connected = False
        self.sock = None

    def summarize(self, stem):
        try:
            from pilot40 import summarize_pilot
            result = summarize_pilot(DATA / (stem + '_trials.csv'))
        except Exception as exc:
            print('Pilot quality check failed:', exc, flush=True)
            result = {'error': 'Check raw CSVs and console log.'}
        with lock:
            if stem == self.stem:
                self.quality = result

    def run(self):
        try:
            with socket.create_connection((self.host,47931),timeout=1.6) as sock:
                self.sock = sock
                sock.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
                with sock.makefile('rb') as reader:
                    nonce = reader.readline(64).strip()
                    if not re.fullmatch(b'[a-f0-9]{32}', nonce):
                        raise ValueError('Pairing handshake failed')
                    seq = 0
                    while not self.stop.is_set():
                        with lock:
                            if time.monotonic()-self.ui>4:
                                raise ValueError('Console not responding, disconnected')
                            cmd, self.pending = self.pending, ''
                        # Frames grow fastest. Poll them every other exchange for the pilot.
                        pilot = self.info.get('protocol') in PILOTS
                        i = (0, 1, 0, 2, 0, 3)[seq % 6] if pilot else seq % 4
                        final = self.info.get('phase') == 'Done'
                        path = DATA / (self.stem+'_'+FILES[i]+'.csv')
                        offset = path.stat().st_size if self.stem and path.exists() else 0
                        body = f'{cmd}|{i}|{offset}|{self.stem}'.encode()
                        ctx = nonce + f':{seq}:'.encode()
                        sock.sendall(mac(self.key,ctx+b'M:'+body)+b' '+body+b'\n')
                        sig, _, answer = reader.readline(65536).rstrip(b'\n').partition(b' ')
                        if not hmac.compare_digest(sig,mac(self.key,ctx+b'Q:'+answer)):
                            raise ValueError('Wrong code or connection lost')
                        name,size,chunk,status = answer.split(b'|',3)
                        name = name.decode('ascii')
                        state=json.loads(status)
                        if name and not re.fullmatch(r'study_(DRY_)?P[0-9]{2,4}_[0-9]{8}_[0-9]{6}_[0-9]{3}',name):
                            raise ValueError('Unknown study file name')
                        if name and name==self.stem:
                            DATA.mkdir(exist_ok=True,mode=0o700)
                            raw=base64.b64decode(chunk,validate=True)
                            if offset+len(raw)>int(size):
                                raise ValueError('Local file length mismatch; sync stopped, file kept')
                            with path.open('ab') as f:
                                if f.tell()!=offset: raise ValueError('File changed by another process')
                                f.write(raw)
                            with lock:
                                self.sizes[FILES[i]]=(offset+len(raw),int(size))
                                if final and offset+len(raw)==int(size):
                                    self.final_files.add(FILES[i])
                                else:
                                    self.final_files.discard(FILES[i])
                        elif name!=self.stem:
                            with lock:
                                self.sizes={}
                                self.final_files.clear()
                                self.stem=name
                                self.quality=None
                        with lock:
                            if pilot and len(self.final_files)==len(FILES) and self.quality is None:
                                self.quality = {'pending': True}
                                threading.Thread(target=self.summarize, args=(self.stem,), daemon=True).start()
                            self.info=state
                            self.last=time.monotonic()
                            self.connected=True
                            self.message='Connected'
                        seq+=1
                        self.stop.wait(.05 if pilot else .08)
        except (OSError,ValueError,binascii.Error) as e:
            self.message=str(e)
        finally:
            with lock:
                self.connected=False
                if self.stop.is_set(): self.message='Disconnected'
                elif self.message=='Connected': self.message='Connection lost'

    def view(self):
        self.ui=time.monotonic()
        return dict(online=self.connected and self.ui-self.last<1.5, message=self.message,
                    state=self.info,stem=self.stem,quality=self.quality,sizes=self.sizes.copy(),finalSynced=len(self.final_files)==len(FILES))

class Handler(BaseHTTPRequestHandler):
    def log_message(self,*a): pass
    def reply(self, data, kind='application/json', code=200):
        if not isinstance(data,bytes): data=json.dumps(data,ensure_ascii=False).encode()
        self.send_response(code)
        self.send_header('Content-Type',kind)
        self.send_header('Content-Length',str(len(data)))
        self.send_header('Cache-Control','no-store')
        self.send_header('X-Frame-Options','DENY')
        self.send_header('X-Content-Type-Options','nosniff')
        self.end_headers()
        self.wfile.write(data)
    def do_GET(self):
        if self.headers.get('Host')!=self.server.addr: return self.send_error(403)
        if self.path=='/health':
            return self.reply(dict(service=SERVICE))
        if self.path=='/':
            return self.reply((ROOT/'index.html').read_bytes().replace(b'__TOKEN__',TOKEN.encode()),'text/html; charset=utf-8')
        if self.headers.get('X-Study')!=TOKEN: return self.send_error(403)
        if self.path=='/status':
            BOARD.touch()
            with lock: view=active.view() if active else dict(online=False,message='Waiting to pair',state={})
            view['baseline']=reference()
            view['board']=BOARD.snapshot()
            return self.reply(view)
        if self.path=='/export' and active and active.stem:
            if active.info.get("protocol") in PILOTS and len(active.final_files) != len(FILES):
                return self.reply({"error":"Waiting for final file sync"},code=409)
            stem=active.stem
            out=io.BytesIO()
            with zipfile.ZipFile(out,'w',zipfile.ZIP_DEFLATED) as z:
                for suffix in FILES:
                    p=DATA/(stem+'_'+suffix+'.csv')
                    if not p.exists(): return self.reply({'error':'Waiting for all four files'},code=409)
                    z.writestr(p.name,p.read_bytes())
            return self.reply(out.getvalue(),'application/zip')
        self.send_error(404)
    def _handle_board(self, body):
        BOARD.touch()
        p = self.path
        if p == '/board/discover':
            ip, info = BOARD.discover_board()
            busy = ' · 正被头显占用' if str(info.get('busy', '0')) == '1' else ''
            return self.reply({'host': ip, 'note': f"发现 {info.get('id','604FE0')} · {ip} · fw={info.get('fw','?')}{busy}", 'board': BOARD.snapshot()})
        if p == '/board/connect':
            BOARD.connect(str(body.get('host', '')).strip())
            return self.reply({'note': '板子已连接（当前输出 0，点「开始输出脉冲」才会出电）。', 'board': BOARD.snapshot()})
        if p == '/board/disconnect':
            BOARD.disconnect()
            return self.reply({'note': '已断电并释放板子，现在可以让头显连接。', 'board': BOARD.snapshot()})
        if p == '/board/stop':
            BOARD.stop_output(reset_level=True)
            return self.reply({'note': '板子已急停归零。', 'board': BOARD.snapshot()})
        if p == '/board/zero':
            BOARD.stop_output(reset_level=True)
            return self.reply({'note': '强度已归零。', 'board': BOARD.snapshot()})
        if p == '/board/toggle':
            BOARD.toggle()
            return self.reply({'board': BOARD.snapshot()})
        if p == '/board/step':
            BOARD.step(body.get('delta', 0))
            return self.reply({'board': BOARD.snapshot()})
        if p == '/board/blink':
            BOARD.set_blink(body.get('blink', True))
            return self.reply({'board': BOARD.snapshot()})
        if p == '/board/record':
            slot = body.get('slot', '')
            BOARD.record(slot)
            note = f'已记录 {slot}' + ('（已自动断电归零）' if slot == 'd_high' else '')
            return self.reply({'note': note, 'board': BOARD.snapshot()})
        if p == '/board/save':
            fname = BOARD.save(str(body.get('participant', 'P9007')))
            return self.reply({'file': fname, 'note': f'已保存到 Calibration/{fname}', 'board': BOARD.snapshot()})
        return self.send_error(404)

    def do_POST(self):
        global active
        if self.headers.get('Host')!=self.server.addr or self.headers.get('X-Study')!=TOKEN:
            return self.send_error(403)
        try:
            n=int(self.headers.get('Content-Length','0'))
            if n<0 or n>1024: raise ValueError('Bad request length')
            data=json.loads(self.rfile.read(n)) if n else {}
            if self.path.startswith('/board/'):
                return self._handle_board(data)
            cmd=data['cmd']
            if cmd=='stop':
                BOARD.stop_output(reset_level=True)
            if cmd=='connect' or cmd.startswith('apply-levels-'):
                if BOARD.connected:
                    BOARD.disconnect()
                    time.sleep(0.45)
            with lock:
                if cmd=='pair':
                    ip=ipaddress.IPv4Address(data['ip'])
                    if not any(ip in ipaddress.ip_network(s) for s in ('10.0.0.0/8','172.16.0.0/12','192.168.0.0/16','127.0.0.1/32')):
                        raise ValueError('Enter a local network IPv4 address')
                    key='000000'
                    if active and active.connected: raise ValueError('Disconnect the current headset first')
                    if active: active.stop.set()
                    active=Connection(str(ip),key)
                    threading.Thread(target=active.run,daemon=True).start()
                elif cmd=='disconnect' and active:
                    active.stop.set()
                elif cmd=='stop':
                    if active and active.connected: active.pending='stop'
                elif not active or not active.connected: raise ValueError('Headset not connected')
                elif cmd=='save-settings':
                    if active.pending or time.monotonic()-active.last>1.5:
                        raise ValueError('Waiting for fresh setup status.')
                    return self.reply({'ok':True,'saved':save_draft(active.info)})
                else:
                    if time.monotonic()-active.last>1.5:
                        raise ValueError('Headset status is stale.')
                    if active.pending and cmd not in ('release','cal-off','drop'):
                        raise ValueError('Previous command still pending')
                    check_command(active.info,cmd)
                    if data.get('phase')!=active.info.get('phase') or data.get('block')!=active.info.get('block'):
                        raise ValueError('Phase changed, try again')
                    active.pending=f"{cmd}:{data['phase']}:{data['block']}"
            self.reply({'ok':True})
        except (ValueError,KeyError,TypeError,AttributeError,RuntimeError) as exc:
            self.reply({'error':str(exc)},code=400)

if __name__=='__main__':
    os.umask(0o077)
    try:
        srv=ThreadingHTTPServer(('127.0.0.1',PORT),Handler)
    except OSError:
        # Only reuse our own loopback service. Never start a second writer.
        import http.client
        other = http.client.HTTPConnection('127.0.0.1',PORT,timeout=1)
        try:
            other.request('GET','/health')
            response=other.getresponse()
            if response.status!=200 or json.loads(response.read(256)).get('service')!=SERVICE:
                raise SystemExit('Port already occupied by a different application.')
        finally:
            other.close()
        url=f'http://127.0.0.1:{PORT}/'
        print('Reusing console',url,flush=True)
        if '--no-browser' not in sys.argv: webbrowser.open(url)
        sys.exit(0)
    srv.addr='127.0.0.1:'+str(srv.server_port)
    url='http://'+srv.addr+'/'
    print('Operator console',url,'\nCSV:',DATA,flush=True)
    if '--no-browser' not in sys.argv: webbrowser.open(url)
    try: srv.serve_forever()
    except KeyboardInterrupt: pass
    finally:
        if active: active.stop.set()
        srv.server_close()
