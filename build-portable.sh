#!/usr/bin/env bash
# Портативная self-contained сборка Anonymizer Portable для Linux / macOS / Windows (кросс-публикация).
#
# Использование:
#   ./build-portable.sh                         # RID текущей ОС
#   ./build-portable.sh linux-x64 osx-arm64     # несколько платформ
#   VERSION=1.5.0 ./build-portable.sh all       # win-x64 linux-x64 osx-x64 osx-arm64
#
# Переменные окружения:
#   VERSION        — версия сборки (по умолчанию из .csproj)
#   CONFIGURATION  — Release (по умолчанию)
#   MANIFEST_URL   — URL update.json (встраивается только в win-* сборки: автообновление — Windows-only)
#   PACKAGE=1      — дополнительно упаковать в dist/*.zip (win) / *.tar.gz (linux, osx) + SHA256SUMS
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$ROOT/src/AnonymizerPortable.Desktop/AnonymizerPortable.Desktop.csproj"
CONFIGURATION="${CONFIGURATION:-Release}"
VERSION="${VERSION:-}"
MANIFEST_URL="${MANIFEST_URL:-}"
PACKAGE="${PACKAGE:-0}"

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1; then
    if [ -x "$HOME/.dotnet/dotnet" ]; then DOTNET="$HOME/.dotnet/dotnet"; else
        echo "dotnet SDK 8 не найден в PATH" >&2; exit 1; fi
fi

detect_rid() {
    local os arch
    case "$(uname -s)" in
        Linux*)  os=linux ;;
        Darwin*) os=osx ;;
        MINGW*|MSYS*|CYGWIN*) os=win ;;
        *) echo "Неизвестная ОС: $(uname -s)" >&2; exit 1 ;;
    esac
    case "$(uname -m)" in
        x86_64|amd64) arch=x64 ;;
        arm64|aarch64) arch=arm64 ;;
        *) echo "Неизвестная архитектура: $(uname -m)" >&2; exit 1 ;;
    esac
    echo "$os-$arch"
}

RIDS=("$@")
if [ ${#RIDS[@]} -eq 0 ]; then RIDS=("$(detect_rid)"); fi
if [ "${RIDS[0]}" = "all" ]; then RIDS=(win-x64 linux-x64 osx-x64 osx-arm64); fi

if [ -z "$VERSION" ]; then
    VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -n1)"
fi

sha256() {
    if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1
    else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

# macOS: упаковка publish-вывода в "Anonymizer Portable.app" + ad-hoc подпись.
# Apple Silicon не запускает неподписанные arm64-бинарники, поэтому подпись обязательна:
#   на macOS — системный codesign, на Linux/Windows — rcodesign (github.com/indygreg/apple-platform-rs).
make_macos_bundle() {
    local out="$1"
    local app="$out/Anonymizer Portable.app"
    local stage="$out.stage"
    rm -rf "$stage"; mv "$out" "$stage"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp -a "$stage/." "$app/Contents/MacOS/"
    rm -rf "$stage"
    chmod +x "$app/Contents/MacOS/AnonymizerPortable"
    if [ -f "$ROOT/src/AnonymizerPortable.Desktop/Assets/app.icns" ]; then
        cp "$ROOT/src/AnonymizerPortable.Desktop/Assets/app.icns" "$app/Contents/Resources/app.icns"
    fi
    cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Anonymizer Portable</string>
    <key>CFBundleDisplayName</key><string>Anonymizer Portable</string>
    <key>CFBundleIdentifier</key><string>com.k7868.anonymizerportable</string>
    <key>CFBundleExecutable</key><string>AnonymizerPortable</string>
    <key>CFBundleIconFile</key><string>app.icns</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleVersion</key><string>$VERSION</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
    <key>LSMinimumSystemVersion</key><string>12.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
</dict>
</plist>
PLIST

    local rcs=""
    if command -v rcodesign >/dev/null 2>&1; then rcs="rcodesign"
    elif [ -x "$HOME/.local/bin/rcodesign" ]; then rcs="$HOME/.local/bin/rcodesign"; fi
    if [ "$(uname -s)" = "Darwin" ] && command -v codesign >/dev/null 2>&1; then
        codesign --force --deep --sign - "$app"
        echo "    signed (ad-hoc, codesign)"
    elif [ -n "$rcs" ]; then
        "$rcs" sign "$app" >/dev/null 2>&1
        echo "    signed (ad-hoc, rcodesign)"
    else
        echo "    ВНИМАНИЕ: нет codesign/rcodesign — osx-arm64 сборка не запустится на Apple Silicon" >&2
    fi
}

mkdir -p "$ROOT/dist"
SUMS="$ROOT/dist/SHA256SUMS-$VERSION.txt"
[ "$PACKAGE" = "1" ] && : > "$SUMS"

for RID in "${RIDS[@]}"; do
    OUT="$ROOT/dist/AnonymizerPortable-$RID"
    rm -rf "$OUT"
    EXTRA=(-p:Version="$VERSION")
    if [[ "$RID" == win-* && -n "$MANIFEST_URL" ]]; then
        EXTRA+=(-p:UpdateManifestUrl="$MANIFEST_URL")
    fi

    echo "==> Publishing $RID (v$VERSION, $CONFIGURATION)"
    "$DOTNET" publish "$PROJECT" \
        -c "$CONFIGURATION" \
        -r "$RID" \
        --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true \
        -p:DebugType=None \
        -p:DebugSymbols=false \
        -o "$OUT" \
        "${EXTRA[@]}" \
        -nologo -v:minimal

    if [[ "$RID" == win-* ]]; then
        if [ -n "$MANIFEST_URL" ]; then
            printf '{"manifestUrl": "%s", "autoCheck": true }' "$MANIFEST_URL" > "$OUT/update-config.json"
        elif [ -f "$ROOT/update-config.json" ]; then
            cp "$ROOT/update-config.json" "$OUT/update-config.json"
        fi
    elif [[ "$RID" == osx-* ]]; then
        make_macos_bundle "$OUT"
    else
        chmod +x "$OUT/AnonymizerPortable"
    fi

    if [ "$PACKAGE" = "1" ]; then
        BASENAME="AnonymizerPortable-$VERSION-$RID"
        if [[ "$RID" == win-* ]]; then
            ARCHIVE="$ROOT/dist/$BASENAME.zip"
            rm -f "$ARCHIVE"
            (cd "$OUT" && zip -q -9 -r "$ARCHIVE" .)
            # Отдельный exe — его скачивает встроенный автообновлятор (update.json)
            cp "$OUT/AnonymizerPortable.exe" "$ROOT/dist/$BASENAME.exe"
            echo "$(sha256 "$ROOT/dist/$BASENAME.exe")  $BASENAME.exe" >> "$SUMS"
        else
            ARCHIVE="$ROOT/dist/$BASENAME.tar.gz"
            # tar сохраняет бит исполнения (zip — нет). Без --transform: совместимо с bsdtar (macOS).
            rm -rf "$ROOT/dist/$BASENAME"
            mv "$OUT" "$ROOT/dist/$BASENAME"
            tar -C "$ROOT/dist" -czf "$ARCHIVE" "$BASENAME"
            mv "$ROOT/dist/$BASENAME" "$OUT"
        fi
        echo "$(sha256 "$ARCHIVE")  $(basename "$ARCHIVE")" >> "$SUMS"
        echo "    packaged: $(basename "$ARCHIVE")"
    fi
    echo "    done: $OUT"
done

[ "$PACKAGE" = "1" ] && { echo; echo "Checksums: $SUMS"; cat "$SUMS"; }
