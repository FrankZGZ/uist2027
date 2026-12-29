#!/bin/zsh
set -eu
cd "${0:A:h}"
unity_root="${UNITY_ROOT:-/Applications/Unity/Hub/Editor/6000.0.46f1}"
editor="$unity_root/Unity.app/Contents/MacOS/Unity"
project="${PWD:h:h}/5_APIs/2_Unity_API"
if [[ ! -x "$editor" || ! -x "$unity_root/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb" ]]; then
    echo "请在 Unity Hub 安装 6000.0.46f1 和 Android Build Support（含 SDK、NDK 和 OpenJDK）。"
    exit 1
fi
echo "开始构建 TA Ring Setup 校准应用。首次解析依赖可能需要几分钟。"
echo "构建记录 $PWD/KitSetup.log"
if ! "$editor" -batchmode -nographics -quit -projectPath "$project" -buildTarget Android \
    -executeMethod QuestProElbowSetup.BuildKitSetupBatch -elbowApk "$PWD/KitSetup.apk" -logFile "$PWD/KitSetup.log" ||
    ! grep -q 'KIT_SETUP_APK_BUILD_SUCCEEDED' KitSetup.log || [[ ! -s KitSetup.apk ]]; then
    tail -n 18 KitSetup.log
    if grep -qi 'no valid unity editor license' KitSetup.log; then
        echo "请打开 Unity Hub，登录并激活可用许可证，再重新构建。"
    fi
    echo "构建失败。请检查 KitSetup.log，切勿安装旧文件。"
    exit 1
fi
shasum -a 256 KitSetup.apk > KitSetup.sha256
echo "构建成功 $PWD/KitSetup.apk"
echo "通过 USB 连接已启用开发者模式的 Quest 3，再双击 InstallKitSetup.command。"
