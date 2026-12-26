#!/bin/bash
# 打包 macOS 版：发布 .NET 应用 → 组装 Qingyao.app → 生成图标
set -e
cd "$(dirname "$0")"

ARCH="$(uname -m)"
case "$ARCH" in
  arm64) RID="osx-arm64" ;;
  x86_64) RID="osx-x64" ;;
  *) echo "不支持的架构：$ARCH"; exit 1 ;;
esac

OUT="dist/macos"
APP="dist/Qingyao.app"

echo "==> 清理旧产物"
rm -rf "$OUT" "$APP"
mkdir -p "$OUT"

echo "==> dotnet publish ($RID)"
dotnet publish -c Release -r "$RID" --self-contained true -o "$OUT" -v q

echo "==> 组装 .app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT"/. "$APP/Contents/MacOS/"
cp AppBundle/Info.plist "$APP/Contents/Info.plist"

# 生成 .icns（有素材就生成，没有就跳过，不影响启动）
if [ -f Images/logo_head.png ]; then
  rm -rf /tmp/qingyao_icon.iconset && mkdir -p /tmp/qingyao_icon.iconset
  for size in 16 32 64 128 256 512; do
    sips -z $size $size Images/logo_head.png --out "/tmp/qingyao_icon.iconset/icon_${size}x${size}.png" >/dev/null 2>&1 || true
    double=$((size * 2))
    sips -z $double $double Images/logo_head.png --out "/tmp/qingyao_icon.iconset/icon_${size}x${size}@2x.png" >/dev/null 2>&1 || true
  done
  iconutil -c icns /tmp/qingyao_icon.iconset -o "$APP/Contents/Resources/Qingyao.icns" 2>/dev/null || true
fi

chmod +x "$APP/Contents/MacOS/Qingyao"
echo "==> 完成：$APP"
