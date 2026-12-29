#!/bin/zsh
set -eu
cd "${0:A:h}"
adb="${UNITY_ROOT:-/Applications/Unity/Hub/Editor/6000.0.46f1}/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb"
if [[ ! -s KitSetup.apk ]] || ! grep -q 'KIT_SETUP_APK_BUILD_SUCCEEDED' KitSetup.log; then
    echo "请先成功运行 BuildKitSetup.command。"
    exit 1
fi
aapt="${adb:h:h}/build-tools/34.0.0/aapt"
if ! "$aapt" dump badging KitSetup.apk | grep -q "name='com.etactilekit.quest3.taringsetup' versionCode='5' versionName='0.5.0'"; then
    echo "安装包版本不符。请使用 0.5.0 的 KitSetup.apk 和配套控制台。"
    exit 1
fi
if [[ -f KitSetup.sha256 ]]; then shasum -a 256 -c KitSetup.sha256; fi
"$adb" devices
if [[ "$("$adb" -d get-state 2>/dev/null || true)" != device ]]; then
    echo "请仅连接一台 USB 设备，开启开发者模式并在头显中允许此 Mac 调试。"
    exit 1
fi
model=$("$adb" -d shell getprop ro.product.model | tr -d '\r')
case "$model" in
    "Quest 3"|"Meta Quest 3") ;;
    "Quest Pro"|"Meta Quest Pro")
        echo "检测到 Quest Pro：可以试跑流程，但只有低精度身体追踪，肘角误差较大，不能用于正式数据或肘角验证。" ;;
    *)
        echo "未识别为 Quest 3 或 Quest Pro，已停止。设备型号 $model"
        exit 1 ;;
esac
"$adb" -d install -r KitSetup.apk
echo "安装完成。头显打开 TA Ring Setup，在 Mac 双击 Start.command。"
