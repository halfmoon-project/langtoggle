#!/bin/bash
# LangToggle.exe 를 빌드한다. 맥에서 돈다 — 윈도 기계도, 비주얼 스튜디오도 필요 없다.
#
#   ./windows/make_exe.sh        빌드만. build/LangToggle.exe 에 나온다.
#   ./windows/make_exe.sh dist   빌드 -> EdDSA 서명 -> appcast 항목 출력.
#
# 서명 키는 맥 앱과 같은 것을 쓴다(make_app.sh 의 SPARKLE_PUBKEY / 키체인의 개인키).
# 그래서 윈도 쪽에 키를 따로 두거나 옮길 일이 없다.
#
# 이건 업데이트 서명이지 Authenticode 가 아니다 — 코드 서명 인증서가 없으면 사용자가
# 처음 받을 때 SmartScreen 경고를 본다. 그건 인증서를 사고 signtool 을 붙이는 별개의 일이다.
set -euo pipefail
cd "$(dirname "$0")/.."

# 버전은 여기 한 곳만 고친다. 맥 앱(make_app.sh 의 VERSION)과 따로 간다 —
# appcast 도 릴리스 태그도 별개라, 맥만 고친 릴리스에 윈도를 끌려 올릴 이유가 없다.
VERSION=1.0.0

MODE="${1:-local}"
OUT=build/windows
EXE="LangToggle-$VERSION-win-x64.exe"
TAG="win-v$VERSION"

command -v dotnet >/dev/null || { echo ".NET SDK 가 없다: brew install dotnet" >&2; exit 1; }

# 이미 나간 버전이면 빌드 전에 멈춘다. 태그는 gh 가 서버에 만들어서 로컬엔 없을 수 있다.
if [ "$MODE" = "dist" ] && { git rev-parse -q --verify "refs/tags/$TAG" >/dev/null \
    || git ls-remote --tags origin "$TAG" 2>/dev/null | grep -q .; }; then
  echo "$TAG 은 이미 나간 버전이다. windows/make_exe.sh 의 VERSION 을 올렸는지 확인." >&2
  exit 1
fi

rm -rf "$OUT"
# 트리밍이 되는 건 UI 프레임워크를 안 써서다 — WPF/WinForms 는 SDK 가 트리밍을 막는다(NETSDK1168/1175).
# 압축까지 하면 12MB 대로 떨어진다. 런타임을 따로 깔 필요가 없는 파일 하나가 배포물이다.
dotnet publish windows/LangToggle.csproj -c Release \
  -p:Version="$VERSION" \
  -p:PublishSingleFile=true \
  -p:PublishTrimmed=true \
  -p:EnableCompressionInSingleFile=true \
  -o "$OUT"
rm -f "$OUT/LangToggle.pdb"
mv "$OUT/LangToggle.exe" "$OUT/$EXE"

SIZE=$(stat -f%z "$OUT/$EXE")
echo
echo "빌드 완료: $OUT/$EXE  ($((SIZE / 1024 / 1024))MB)"

if [ "$MODE" != "dist" ]; then
  echo "윈도 기계로 옮겨서 실행하면 된다. 먼저 확인할 것:"
  echo "  LangToggle.exe --selftest    전환·소리·에셋 검사"
  echo "  LangToggle.exe --click       소리 프리셋 이어 듣기"
  echo "  LangToggle.exe --dump        표시 크기 렌더를 PNG 로"
  exit 0
fi

# --- 배포 모드 ----------------------------------------------------------------
SIGN=vendor/bin/sign_update
if [ ! -x "$SIGN" ]; then
  echo "$SIGN 이 없다. 맥 앱을 한 번 빌드하면 받아진다: ./make_app.sh" >&2
  exit 1
fi

# 맥 릴리스와 똑같은 도구·똑같은 키다. 개인키는 키체인에 있어서 대화상자가 뜰 수 있다 —
# "항상 허용" 을 눌러야 다음부터 안 묻는다.
echo
echo "서명 중..."
SIGNATURE=$("$SIGN" "$OUT/$EXE")

cat <<ITEM

appcast-win.xml 의 <channel> 맨 위에 이 항목을 넣는다 — 릴리스가 올라간 뒤에:

        <item>
            <title>$VERSION</title>
            <pubDate>$(LC_ALL=C date "+%a, %d %b %Y %H:%M:%S %z")</pubDate>
            <link>https://github.com/halfmoon-project/langtoggle</link>
            <sparkle:version>$VERSION</sparkle:version>
            <sparkle:shortVersionString>$VERSION</sparkle:shortVersionString>
            <enclosure url="https://github.com/halfmoon-project/langtoggle/releases/download/$TAG/$EXE"
                       sparkle:os="windows-x64" $SIGNATURE type="application/octet-stream"/>
        </item>

남은 순서 — appcast-win.xml 은 exe 가 올라간 뒤에 커밋한다:
  gh release create $TAG "$OUT/$EXE" --title "LangToggle for Windows $VERSION"
  git add appcast-win.xml && git commit -m 'appcast-win: $VERSION' && git push
ITEM
