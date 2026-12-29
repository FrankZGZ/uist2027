#!/bin/zsh
cd "${0:A:h}" || exit 1
finish() {
  echo "$1"
  if [[ -t 0 ]]; then read -r "reply?按回车关闭窗口。"; fi
  exit 1
}
adb="${UNITY_ROOT:-/Applications/Unity/Hub/Editor/6000.0.46f1}/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb"
if [[ ! -s Quest3-SIID.apk ]] || ! grep -q ELBOW_APK_BUILD_SUCCEEDED Build.log || [[ -n "$(find ../../5_APIs/2_Unity_API/Assets ../../5_APIs/2_Unity_API/ProjectSettings ../../5_APIs/2_Unity_API/Packages -type f -newer Quest3-SIID.apk -print -quit)" ]]; then
  if ! ./Build.command; then
    if grep -qi "no valid unity editor license" Build.log; then
      open -a "Unity Hub"
      finish "请在 Unity Hub 登录并激活可用许可证，然后重新运行 Setup.command。"
    fi
    finish "请查看本目录的 Build.log。"
  fi
fi
echo "APK 已就绪。请戴上 Quest 3，在头显中允许 USB 调试。"
for n in {1..60}; do
  if [[ "$("$adb" -d get-state 2>/dev/null)" == device ]]; then
    ./Install.command || finish "未能安装，请查看上方信息。"
    exec ./Start.command
  fi
  if [[ $n == 1 && "$("$adb" devices | awk 'NR>1 && NF{print $1,$2}')" == '2G0YC1ZF8B0L4P unauthorized' ]]; then "$adb" reconnect offline; fi
  sleep 2
done
finish "APK 已保存。请让头显管理员授权这台 Mac，再次运行本脚本即可继续安装。"
