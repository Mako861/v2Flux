#!/usr/bin/env bash
# Клонирует Xray-core и Mihomo по git-тегам и собирает их локально.
#
# Использование (внутри toolchain-образа или на хосте с Go 1.27+):
#   bash _ai_tmp/fetch-cores.sh
#
# Переменные:
#   V2FL_BIN_DIR   куда положить бинарники (по умолчанию _ai_tmp/bin)
#   V2FL_SRC_DIR   куда клонировать исходники (по умолчанию _ai_tmp/upstream)
#   XRAY_TAG       тег Xray-core (по умолчанию v26.11.9)
#   MIHOMO_TAG     тег Mihomo (по умолчанию v1.19.34)
#   TARGET_OS      linux|darwin|windows (по умолчанию хост)
#   TARGET_ARCH    amd64|arm64 (по умолчанию хост)
#
# Пример кросс-сборки под Windows:
#   TARGET_OS=windows TARGET_ARCH=amd64 V2FL_BIN_DIR=_ai_tmp/bin/windows \
#     bash _ai_tmp/fetch-cores.sh
#
# Скрипт не использует sudo и не трогает системные пути.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_DIR="${V2FL_BIN_DIR:-$SCRIPT_DIR/bin}"
SRC_DIR="${V2FL_SRC_DIR:-$SCRIPT_DIR/upstream}"

XRAY_REPO="${XRAY_REPO:-https://github.com/XTLS/Xray-core}"
XRAY_TAG="${XRAY_TAG:-v26.11.9}"
MIHOMO_REPO="${MIHOMO_REPO:-https://github.com/MetaCubeX/mihomo}"
MIHOMO_TAG="${MIHOMO_TAG:-v1.19.34}"

if ! command -v go >/dev/null 2>&1; then
    echo "ОШИБКА: go не найден. Соберите контейнер из artifacts/container/Dockerfile." >&2
    exit 1
fi

HOST_OS="$(go env GOOS)"
HOST_ARCH="$(go env GOARCH)"
TARGET_OS="${TARGET_OS:-$HOST_OS}"
TARGET_ARCH="${TARGET_ARCH:-$HOST_ARCH}"

case "$TARGET_OS" in
    linux|darwin|windows) ;;
    *) echo "ОШИБКА: TARGET_OS должен быть linux|darwin|windows, получено: $TARGET_OS" >&2; exit 1 ;;
esac
case "$TARGET_ARCH" in
    amd64|arm64) ;;
    *) echo "ОШИБКА: TARGET_ARCH должен быть amd64|arm64, получено: $TARGET_ARCH" >&2; exit 1 ;;
esac

EXT=""
[ "$TARGET_OS" = "windows" ] && EXT=".exe"
BUILD_TIME="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

XRAY_BIN="$BIN_DIR/xray$EXT"
MIHOMO_BIN="$BIN_DIR/mihomo$EXT"

mkdir -p "$BIN_DIR" "$SRC_DIR"
BIN_DIR="$(cd "$BIN_DIR" && pwd)"
SRC_DIR="$(cd "$SRC_DIR" && pwd)"
XRAY_BIN="$BIN_DIR/xray$EXT"
MIHOMO_BIN="$BIN_DIR/mihomo$EXT"

echo "Target: ${TARGET_OS}/${TARGET_ARCH} (host: ${HOST_OS}/${HOST_ARCH})"
echo "Bin:    ${BIN_DIR}"
echo

clone_tag() {
    local repo="$1" tag="$2" dir="$3"
    if [ ! -d "$dir/.git" ]; then
        echo ">>> clone $repo @ $tag"
        git clone --depth 1 --branch "$tag" "$repo" "$dir"
    else
        echo ">>> update $dir @ $tag"
        git -C "$dir" fetch --depth 1 origin tag "$tag"
        git -C "$dir" checkout -f "$tag"
    fi
    git -C "$dir" rev-parse --short HEAD
}

echo "Xray-core:"
clone_tag "$XRAY_REPO" "$XRAY_TAG" "$SRC_DIR/Xray-core"
(
    cd "$SRC_DIR/Xray-core"
    GOOS="$TARGET_OS" GOARCH="$TARGET_ARCH" CGO_ENABLED=0 \
        go build -buildvcs=false -trimpath -ldflags="-s -w" \
        -o "$XRAY_BIN" ./main
)

echo
echo "Mihomo:"
clone_tag "$MIHOMO_REPO" "$MIHOMO_TAG" "$SRC_DIR/mihomo"
(
    cd "$SRC_DIR/mihomo"
    GOOS="$TARGET_OS" GOARCH="$TARGET_ARCH" CGO_ENABLED=0 \
        go build -buildvcs=false -tags with_gvisor -trimpath \
        -ldflags "-s -w -X github.com/metacubex/mihomo/constant.Version=${MIHOMO_TAG} -X github.com/metacubex/mihomo/constant.BuildTime=${BUILD_TIME}" \
        -o "$MIHOMO_BIN" .
)

if [ "$TARGET_OS" = "$HOST_OS" ] && [ "$TARGET_ARCH" = "$HOST_ARCH" ]; then
    echo
    echo "Версии:"
    "$XRAY_BIN" version
    "$MIHOMO_BIN" -v
else
    echo
    echo "Кросс-сборка: бинарники не запускаются на хосте ${HOST_OS}/${HOST_ARCH}."
fi

echo
echo "Готово:"
ls -lh "$XRAY_BIN" "$MIHOMO_BIN"
echo
echo "Проверка конфигов (для нативной сборки):"
echo "  $XRAY_BIN run -test -c <config.json>"
echo "  $MIHOMO_BIN -t -f <configPre.yaml>"
