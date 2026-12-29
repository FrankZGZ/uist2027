"""Non-VR desktop electrotactile threshold calibrator backend for eTactileKit (604FE0).

Used directly by the unified Mac console (console.py / Start.command) so you can
calibrate sensory & discomfort thresholds without wearing Quest 3, then release the
board and sync the 4 thresholds directly into the live Quest 3 experiment.
"""
from datetime import datetime
import json
from pathlib import Path
import sys
import threading
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / '5_APIs' / '1_Python_API'))
sys.path.insert(0, str(Path(__file__).resolve().parent))

from api.etactilekit import ETactileKit  # noqa: E402
import board_status  # noqa: E402

ELECTRODES = 32
PULSE_WIDTH_US = 100
PULSE_FREQ_HZ = 50
DISCHARGE_US = 50
HARD_CAP = 450
STEP = 5
BLINK_S = 0.5
# 1.1-guard1 固件有 100ms 死人开关（OutputDeadline::windowUs = 100000），非零输出期间必须每 <=30ms 续期一次
REFRESH_S = 0.03
IDLE_KEEPALIVE_S = 0.45
BROWSER_TIMEOUT_S = 4.0
CAL_DIR = Path(__file__).resolve().parent / 'Calibration'


class Calibrator:
    def __init__(self):
        self.lock = threading.Lock()
        self.kit = None
        self.connected = False
        self.host = ''
        self.fw = ''
        self.board_id = ''
        self.level = 0
        self.output = 0
        self.active = False
        self.blink = True
        self.blink_on = True
        self.next_blink = 0.0
        self.last_poll = time.monotonic()
        self.last_error = ''
        self.slots = {'t_low': 0, 't_high': 0, 'd_low': 0, 'd_high': 0}
        self._stop_evt = threading.Event()
        self._thread = threading.Thread(target=self._loop, daemon=True)
        self._thread.start()

    def snapshot(self):
        with self.lock:
            return {
                'connected': self.connected,
                'host': self.host,
                'fw': self.fw,
                'board_id': self.board_id,
                'level': self.level,
                'output': self.output,
                'active': self.active,
                'blink': self.blink,
                'error': self.last_error,
                'slots': dict(self.slots),
            }

    def touch(self):
        with self.lock:
            self.last_poll = time.monotonic()

    def discover_board(self):
        res = board_status.discover()
        if not res:
            raise RuntimeError('未发现 604FE0，请确认板子已上电且和 Mac 在同一 Wi-Fi（热点 zgz）。')
        ip, info = res
        with self.lock:
            if not self.connected:
                self.host = ip
                self.fw = info.get('fw', '')
                self.board_id = info.get('id', '604FE0')
        return ip, info

    def connect(self, host=''):
        with self.lock:
            already = self.connected and self.kit is not None and (not host or host == self.host)
            had_old = self.kit is not None
        if already:
            return
        if had_old:
            self.disconnect()
            time.sleep(0.45)
        fw, board_id, busy = '', '604FE0', False
        if not host:
            host, info = self.discover_board()
            fw = info.get('fw', '')
            board_id = info.get('id', '604FE0')
            busy = str(info.get('busy', '0')) == '1'
        else:
            try:
                res = board_status.discover()
                if res and res[0] == host:
                    fw = res[1].get('fw', '')
                    board_id = res[1].get('id', '604FE0')
                    busy = str(res[1].get('busy', '0')) == '1'
            except Exception:
                pass
        if busy:
            raise RuntimeError(f'板子 {host} 正被头显占用（busy=1）。请先关闭头显端旧 App 或点下方断开板子，等 1 秒再连。')
        kit = ETactileKit()
        ok = kit.connect('wifi', host=host)
        if not ok:
            time.sleep(0.5)
            kit = ETactileKit()
            ok = kit.connect('wifi', host=host)
        if not ok:
            raise RuntimeError(f'无法连接 {host}:8080。请确认头显没有占用板子、板子已连上热点 zgz 且绿灯常亮。')
        if not kit.configure(ELECTRODES, 0, PULSE_WIDTH_US, PULSE_FREQ_HZ, discharge_time=DISCHARGE_US):
            try:
                kit.disconnect_etactilekit()
            except Exception:
                pass
            raise RuntimeError('板子初始化配置失败。')
        kit.send_stim_pattern([0] * ELECTRODES)
        with self.lock:
            self.kit = kit
            self.connected = True
            self.host = host
            self.fw = fw or 'connected'
            self.board_id = board_id
            self.level = 0
            self.output = 0
            self.active = False
            self.last_error = ''
            self.last_poll = time.monotonic()

    def _send_zero_unlocked(self):
        self.active = False
        self.output = 0
        if self.kit and self.connected:
            try:
                self.kit.send_stim_pattern([0] * ELECTRODES)
            except Exception:
                pass

    def stop_output(self, reset_level=True):
        with self.lock:
            if reset_level:
                self.level = 0
            self._send_zero_unlocked()

    def disconnect(self):
        with self.lock:
            kit = self.kit
            self.kit = None
            self.connected = False
            self.active = False
            self.level = 0
            self.output = 0
            self.last_error = ''
        if kit is not None:
            try:
                kit.send_stim_pattern([0] * ELECTRODES)
            except Exception:
                pass
            try:
                kit.disconnect_etactilekit()
            except Exception:
                pass

    def toggle(self):
        with self.lock:
            if not self.connected:
                raise RuntimeError('请先连接板子。')
            self.active = not self.active
            self.blink_on = True
            self.next_blink = time.monotonic() + BLINK_S
            if not self.active:
                self._send_zero_unlocked()

    def step(self, delta):
        with self.lock:
            if not self.connected:
                raise RuntimeError('请先连接板子。')
            self.level = max(0, min(HARD_CAP, self.level + int(delta)))
            if self.level == 0:
                self._send_zero_unlocked()

    def set_blink(self, blink):
        with self.lock:
            self.blink = bool(blink)
            self.blink_on = True
            self.next_blink = time.monotonic() + BLINK_S

    def record(self, slot):
        with self.lock:
            if slot not in self.slots:
                raise ValueError('无效槽位')
            self.slots[slot] = self.level
            if slot == 'd_high':
                self.level = 0
                self._send_zero_unlocked()

    def save(self, participant):
        with self.lock:
            self._send_zero_unlocked()
            s = dict(self.slots)
            if not (0 < s['t_low'] < s['t_high'] < s['d_low'] < s['d_high'] <= HARD_CAP):
                raise ValueError(
                    f"请保证 0 < T low ({s['t_low']}) < T high ({s['t_high']}) < D low ({s['d_low']}) < D high ({s['d_high']}) <= {HARD_CAP}"
                )
            safe_pid = ''.join(c for c in participant if c.isalnum() or c in ('_', '-')) or 'P9007'
            record = {
                'participant': safe_pid,
                'saved_at': datetime.now().astimezone().isoformat(timespec='seconds'),
                'source': 'unified_mac_console_calib',
                'boardId': self.board_id or '604FE0',
                'boardIp': self.host,
                'boardFw': self.fw,
                'electrodes': ELECTRODES,
                'pulse_width_us': PULSE_WIDTH_US,
                'pulse_freq_hz': PULSE_FREQ_HZ,
                'discharge_us': DISCHARGE_US,
                'hard_cap': HARD_CAP,
                't0': s['t_low'],
                't1': s['t_high'],
                'p0': s['d_low'],
                'p1': s['d_high'],
            }
        CAL_DIR.mkdir(parents=True, exist_ok=True, mode=0o700)
        fname = f"{safe_pid}_thresholds_{datetime.now().strftime('%Y%m%d_%H%M%S')}.json"
        (CAL_DIR / fname).write_text(json.dumps(record, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
        return fname

    def _loop(self):
        last_sent_at = 0.0
        fail_count = 0
        first_fail_note = ''
        while not self._stop_evt.is_set():
            time.sleep(0.005 if self.active else 0.02)
            now = time.monotonic()
            with self.lock:
                if not self.connected or self.kit is None:
                    fail_count = 0
                    first_fail_note = ''
                    continue
                if now - self.last_poll > BROWSER_TIMEOUT_S and self.active:
                    self._send_zero_unlocked()
                    continue
                if not self.active:
                    if now - last_sent_at >= IDLE_KEEPALIVE_S:
                        err = ''
                        try:
                            ok = self.kit.send_stim_pattern([0] * ELECTRODES)
                        except Exception as exc:
                            ok = False
                            err = f'{type(exc).__name__}: {exc}'
                        if ok:
                            fail_count = 0
                            first_fail_note = ''
                            last_sent_at = now
                        else:
                            fail_count += 1
                            last_sent_at = now
                            print(f'[board] idle keepalive failed ({fail_count}/3): {err or "returned False"}', flush=True)
                            if fail_count >= 3:
                                self.connected = False
                                self.kit = None
                                self.output = 0
                                self.last_error = f'板子空闲保活失败并断开（{err or "send_stim_pattern 返回 False"}）。'
                    continue
                if self.blink and now >= self.next_blink:
                    self.blink_on = not self.blink_on
                    self.next_blink = now + BLINK_S
                want = self.level if (not self.blink or self.blink_on) else 0
                if want != self.output or (want > 0 and now - last_sent_at >= REFRESH_S) or (want == 0 and now - last_sent_at >= IDLE_KEEPALIVE_S):
                    err = ''
                    try:
                        ok = self.kit.send_stim_pattern([want] * ELECTRODES)
                    except Exception as exc:
                        ok = False
                        err = f'{type(exc).__name__}: {exc}'
                    if not ok:
                        fail_count += 1
                        if fail_count == 1:
                            first_fail_note = f'level={want} ({err or "returned False"})'
                        last_sent_at = now
                        print(f'[board] send_stim_pattern(level={want}) failed ({fail_count}/3): {err or "returned False"}', flush=True)
                        if fail_count >= 3:
                            self._send_zero_unlocked()
                            self.connected = False
                            self.kit = None
                            self.last_error = f'脉冲输出中断（首次失败 {first_fail_note}）。'
                        continue
                    fail_count = 0
                    first_fail_note = ''
                    self.output = want
                    last_sent_at = now

    def shutdown(self):
        self._stop_evt.set()
        self.disconnect()
