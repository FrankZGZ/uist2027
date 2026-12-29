"""Manual bench test for eTactileKit 604FE0 without the headset. Output starts at 0.

Keys: Up/Down level +-5 (max 450) | Space or 0 = off | A = all 32 / one electrode
      Left/Right = which electrode | V = print voltage readings | Q = quit
`--check` connects, configures and exits without any output.
"""
import msvcrt
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / '5_APIs' / '1_Python_API'))
from api.etactilekit import ETactileKit

HOST, N, STEP, LIMIT = '192.168.1.2', 32, 5, 450
BLINK_S = 0.5


def main():
    kit = ETactileKit()
    host = sys.argv[sys.argv.index('--host') + 1] if '--host' in sys.argv else HOST
    if not kit.connect('wifi', host=host):
        sys.exit('Could not connect. Close the headset app and check the board address.')
    # Same pulse as the study app: 100 us, 50 Hz, monophasic.
    if not kit.configure(N, 0, 100, 50, discharge_time=50):
        sys.exit('Board setup failed.')
    print('HV513 chips:', kit.hv513_num, '| electrodes:', N)
    try:
        if '--check' not in sys.argv:
            run(kit)
    finally:
        kit.disconnect_etactilekit()  # zeroes every amplitude
        print('Output off, disconnected.')


def run(kit):
    print(__doc__)
    level, one, everything, on, flipped = 0, 0, True, False, 0.0
    status = lambda: print(f"level {level:3d} | {'ALL 32' if everything else f'electrode {one}'}", flush=True)
    status()
    while True:
        while msvcrt.kbhit():
            key = msvcrt.getch()
            if key in (b'\x00', b'\xe0'):
                key = msvcrt.getch()
                if key == b'H':
                    level = min(LIMIT, level + STEP)
                elif key == b'P':
                    level = max(0, level - STEP)
                elif key in (b'K', b'M'):
                    one = (one + (1 if key == b'M' else -1)) % N
                    level = 0  # a different pad may feel very different
            elif key in (b' ', b'0'):
                level = 0
            elif key in (b'a', b'A'):
                everything = not everything
                level = 0
            elif key in (b'v', b'V'):
                volts = kit.get_voltage_readings(timeout=0.2)
                print('voltage readings:', volts if everything or volts is None else volts[one])
                continue
            elif key in (b'q', b'Q', b'\x03'):
                return
            status()
        now = time.monotonic()
        if now - flipped >= BLINK_S:
            flipped, on = now, not on
            pattern = [0] * N
            if on:
                if everything:
                    pattern = [level] * N
                else:
                    pattern[one] = level
            if not kit.send_stim_pattern(pattern):
                print('Link failed; the board has zeroed its output.')
                return
        time.sleep(0.005)


if __name__ == '__main__':
    main()
