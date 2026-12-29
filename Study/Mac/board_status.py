"""Read-only eTactileKit discovery. No TCP connection or output."""
import socket, time, datetime, ipaddress
from pathlib import Path
# Discovery only. A lease for a host conveys no electrode information.
# iPhone 个人热点固定为 172.20.10.0/28（主机 .2~.14），广播常被热点丢弃且重启后 DHCP 可能换 IP，因此全段单播探测
KNOWN_IPS = tuple(f'172.20.10.{i}' for i in range(2, 16)) + ('192.168.1.2', '192.168.1.6', '192.168.4.1')
def discover():
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.setsockopt(socket.SOL_SOCKET,socket.SO_BROADCAST,1)
        for _ in range(12):
            for host in ('255.255.255.255',)+KNOWN_IPS:
                try: s.sendto(b'ETK?',(host,8888))
                except OSError: pass
            end=time.monotonic()+.4
            while time.monotonic()<end:
                s.settimeout(max(.001,end-time.monotonic()))
                try: data,addr=s.recvfrom(512)
                except socket.timeout:break
                if not data.startswith(b'ETK!;id=604FE0;'): continue
                fields=dict(x.split('=',1) for x in data.decode('ascii','ignore').split(';')[1:] if '=' in x)
                if fields.get('ip')!=addr[0] or fields.get('mode') not in ('STA','AP'):continue
                if not fields.get('port','').isdigit():continue
                return str(ipaddress.ip_address(addr[0])),fields
if __name__=='__main__':
    result=discover()
    if not result: raise SystemExit('604FE0 未响应。请检查 Wi-Fi、USB 串口占用和局域网权限。')
    ip,info=result
    status=f"604FE0 · {datetime.datetime.now().astimezone().isoformat(timespec='seconds')}\n{info['mode']} · {ip}:{int(info['port'])} · "+('无通信主机' if info.get('busy')=='0' else '通信占用或未知')+' · 未测量电极输出'
    print(status)
    out=Path(__file__).parent/'Sessions'
    out.mkdir(mode=0o700,exist_ok=True)
    (out/'604FE0-status.txt').write_text(status+'\n')
