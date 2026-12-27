#!/bin/bash
# 在 dotnet 输出目录里组装一个可直接双击的 Qingyao.app。
# 目的：让 bin 下的产物也是 .app，用户不会误双击命令行二进制（那样 macOS 会用「终端」打开它）。
set -e

OUT="${1%/}"
ROOT="$2"
APP="$OUT/Qingyao.app"

[ -d "$OUT" ] || exit 0
[ -f "$ROOT/AppBundle/Info.plist" ] || exit 0

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# 同步输出内容（排除 app 自己，避免递归）
rsync -a --delete --exclude 'Qingyao.app' "$OUT/" "$APP/Contents/MacOS/"

cp "$ROOT/AppBundle/Info.plist" "$APP/Contents/Info.plist"

# 图标：复用打包脚本生成的 icns，没有就跳过
if [ -f "$ROOT/AppBundle/Qingyao.icns" ]; then
  cp "$ROOT/AppBundle/Qingyao.icns" "$APP/Contents/Resources/Qingyao.icns"
fi

chmod +x "$APP/Contents/MacOS/Qingyao"

# 本地临时签名，避免每次启动被 Gatekeeper 追问（失败也无所谓）
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || true
