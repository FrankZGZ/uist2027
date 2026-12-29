#!/bin/zsh
cd "${0:A:h}" || exit 1

echo "=================================================="
echo "  eTactileKit (604FE0) 一键修改 Wi-Fi 并刷写工具"
echo "=================================================="
echo "安全提示：请先拔掉电极贴片（严禁贴在皮肤上插 USB），"
echo "         再用 USB-C 线把板子连接到 Mac。"
echo ""

# 1. 查找 PlatformIO (pio)
PIO=""
for cand in \
  "$(command -v pio 2>/dev/null)" \
  "$HOME/.platformio/penv/bin/pio" \
  "/opt/homebrew/bin/pio" \
  "/usr/local/bin/pio" \
  "$HOME/miniconda3/bin/pio" \
  "$HOME/.local/bin/pio"
do
  if [[ -n "$cand" && -x "$cand" ]]; then
    PIO="$cand"
    break
  fi
done

if [[ -z "$PIO" ]]; then
  echo "未找到 PlatformIO (pio)。请确认已安装 PlatformIO 后重试。"
  read -r "reply?按回车关闭窗口。"
  exit 1
fi

# 2. 查找固件源码目录（优先当前仓库，其次 v040 备份）
FW_DIR=""
for cand in \
  "${0:A:h}/../../1_eTactileKit_Firmware" \
  "/Users/gzha0016/Documents/ele/1_eTactileKit_Firmware" \
  "/Users/gzha0016/Documents/Codex/2026-12-24/users-gzha0016-documents-codex-2026-12/work/v040/firmware"
do
  if [[ -f "$cand/platformio.ini" && -f "$cand/lib/Configuration/configuration.h" ]]; then
    FW_DIR="$cand"
    break
  fi
done

if [[ -z "$FW_DIR" ]]; then
  echo "未找到固件源码目录（缺少 platformio.ini 或 configuration.h）。"
  read -r "reply?按回车关闭窗口。"
  exit 1
fi

CFG="$FW_DIR/lib/Configuration/configuration.h"
echo "固件目录：$FW_DIR"
echo "使用工具：$PIO"
echo ""

# 读取当前 SSID
CUR_SSID=$(python3 -c '
import re, sys
txt = open(sys.argv[1], encoding="utf-8").read()
m = re.search(r"#define\s+WIFI_STA_SSID\s+\"([^\"]*)\"", txt)
print(m.group(1) if m else "")
' "$CFG")

echo "当前配置 Wi-Fi 名称：${CUR_SSID:-（未设置）}"
echo "提示：iPhone 热点请在手机上打开「个人热点 → 最大兼容性（2.4GHz）」并停留在热点页面。"
echo ""

read -r "NEW_SSID?请输入新的 Wi-Fi 名称（直接回车保留当前）："
if [[ -z "$NEW_SSID" ]]; then
  NEW_SSID="$CUR_SSID"
fi

read -r "NEW_PASS?请输入 Wi-Fi 密码（直接回车保留当前）："

# 3. 更新 configuration.h（同时把 STA 等待超时延长到 15000ms，减少连不上热点掉进 AP 模式）
python3 - "$CFG" "$NEW_SSID" "$NEW_PASS" <<'PY'
import re, sys
from pathlib import Path

cfg_path = Path(sys.argv[1])
ssid = sys.argv[2]
pwd = sys.argv[3]
txt = cfg_path.read_text(encoding='utf-8')

def esc(s):
    return s.replace('\\', '\\\\').replace('"', '\\"')

if ssid:
    txt = re.sub(
        r'(#define\s+WIFI_STA_SSID\s+)"[^"]*"',
        lambda m: f'{m.group(1)}"{esc(ssid)}"',
        txt,
        count=1,
    )
if pwd:
    txt = re.sub(
        r'(#define\s+WIFI_STA_PASS\s+)"[^"]*"',
        lambda m: f'{m.group(1)}"{esc(pwd)}"',
        txt,
        count=1,
    )
txt = re.sub(
    r'(#define\s+WIFI_STA_TIMEOUT_MS\s+)\d+',
    lambda m: f'{m.group(1)}15000',
    txt,
    count=1,
)
cfg_path.write_text(txt, encoding='utf-8')
print(f"已写入配置：SSID={ssid!r}，开机搜网超时=15000ms")
PY

echo ""
echo "开始编译并刷写到板子（约 10 秒，请勿拔线）..."
echo ""

(cd "$FW_DIR" && "$PIO" run -t upload)
STATUS=$?

echo ""
if [[ $STATUS -eq 0 ]]; then
  echo "刷写成功！"
  echo "现在请："
  echo "  1. 拔掉 USB-C 线；"
  echo "  2. 确认手机热点/路由器已开，重启板子开关；"
  echo "  3. 等 5 秒按回车，自动扫描板子新 IP。"
  read -r "reply?拔线重启板子后按回车扫描 Wi-Fi 连接..."
  python3 "${0:A:h}/board_status.py"
else
  echo "刷写失败（退出码 $STATUS）。"
  echo "常见原因：USB 线只支持充电不支持数据、板子没开机，或串口正被其他程序占用。"
fi

echo ""
read -r "reply?按回车关闭窗口。"
