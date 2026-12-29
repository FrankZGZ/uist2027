#!/bin/zsh
cd "${0:A:h}" || exit 1
echo "正在检查 604FE0 的 Wi-Fi 连接，最多需要约 10 秒……"
python3 board_status.py
result=$?
if [[ -t 0 ]]; then
  echo
  read -r "reply?按回车关闭窗口。"
fi
exit $result
