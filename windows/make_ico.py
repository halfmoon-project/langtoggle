"""assets/design/appicon.png -> windows/assets/LangToggle.ico (exe 아이콘).

Vista 이후의 .ico 는 항목 하나하나가 PNG 파일 그대로여도 된다 — 그래서 sips 로 크기별
PNG 를 굽고 헤더만 씌우면 끝이다. build_icons.py 와 달리 Pillow 가 필요 없다.

    python3 windows/make_ico.py
"""

import struct
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "assets/design/appicon.png"
OUT = ROOT / "windows/assets/LangToggle.ico"

# 탐색기(16·32)·작업 표시줄(24·40)·Alt+Tab(48)·큰 아이콘 보기(256). 사이 크기는 축소로 커버된다.
SIZES = [16, 24, 32, 48, 64, 256]


def main() -> None:
    tmp = ROOT / "windows/assets/.ico-tmp"
    tmp.mkdir(parents=True, exist_ok=True)
    images = []
    for s in SIZES:
        png = tmp / f"{s}.png"
        subprocess.run(["sips", "-z", str(s), str(s), str(SOURCE), "--out", str(png)],
                       check=True, stdout=subprocess.DEVNULL)
        images.append((s, png.read_bytes()))

    # ICONDIR(6) + ICONDIRENTRY(16) * n 다음에 이미지 본문이 그 순서대로 이어진다.
    offset = 6 + 16 * len(images)
    header = struct.pack("<HHH", 0, 1, len(images))  # reserved, type=1(icon), count
    entries, bodies = b"", b""
    for side, data in images:
        # 256 은 한 바이트에 안 들어가서 0 으로 적기로 약속돼 있다.
        entries += struct.pack("<BBBBHHII", side % 256, side % 256, 0, 0, 1, 32, len(data), offset)
        bodies += data
        offset += len(data)

    OUT.write_bytes(header + entries + bodies)
    for _, png in [(s, tmp / f"{s}.png") for s in SIZES]:
        png.unlink()
    tmp.rmdir()
    print(f"{OUT.relative_to(ROOT)}  {OUT.stat().st_size:,} bytes  ({len(images)} sizes)")


if __name__ == "__main__":
    main()
