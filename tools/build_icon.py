"""런처 아이콘(app.ico)과 원본 도형(app-icon.svg)을 만든다. 개발용이며 빌드·배포에는 필요 없다.

도형: 모서리가 접힌 문서 + 자물쇠("저장 형식 고정"). 한컴 로고나 상표 도형은 쓰지 않는다.
작은 크기는 큰 그림을 줄이지 않고 굵기와 여백을 따로 맞춘 도형을 쓴다.

사용: python tools/build_icon.py   (Pillow 필요)
"""
from __future__ import annotations

import io
import struct
from pathlib import Path

from PIL import Image, ImageDraw

ASSETS = Path(__file__).resolve().parent.parent / "private/save-hook/gui/Assets"
PAGE, FOLD, LOCK = "#2B6BE4", "#A9C7FA", "#FFFFFF"
SCALE = 16

# 64x64 좌표. page: 왼쪽·위·오른쪽·아래·모서리 반지름·접힘 크기,
# body: 자물쇠 몸통(왼쪽·위·오른쪽·아래·반지름), shackle: 고리(왼쪽·위·오른쪽·굵기), hole: 열쇠 구멍 반지름(0이면 생략)
LARGE = dict(page=(9, 3, 55, 61, 6, 16), body=(20, 33, 44, 51, 3.5), shackle=(24, 21, 40, 4.5), hole=2.6)
SMALL = dict(page=(6, 0, 58, 64, 6, 18), body=(16, 32, 48, 54, 3), shackle=(20, 17, 44, 6.5), hole=0)
SIZES = {16: SMALL, 20: SMALL, 24: SMALL, 32: LARGE, 40: LARGE, 48: LARGE, 64: LARGE, 128: LARGE, 256: LARGE}


def render(size: int, shape: dict) -> Image.Image:
    canvas = size * SCALE
    unit = canvas / 64
    image = Image.new("RGBA", (canvas, canvas), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)

    def box(*values: float) -> tuple[float, ...]:
        return tuple(value * unit for value in values)

    left, top, right, bottom, radius, fold = shape["page"]
    draw.rounded_rectangle(box(left, top, right, bottom), radius * unit, fill=PAGE)
    draw.polygon([box(right - fold - 1, top - 1), box(right + 1, top - 1), box(right + 1, top + fold + 1)], fill=(0, 0, 0, 0))
    draw.polygon([box(right - fold, top), box(right, top + fold), box(right - fold, top + fold)], fill=FOLD)

    s_left, s_top, s_right, width = shape["shackle"]
    b_left, b_top, b_right, b_bottom, b_radius = shape["body"]
    span = s_right - s_left
    draw.arc(box(s_left, s_top, s_right, s_top + span), 180, 360, fill=LOCK, width=round(width * unit))
    for x in (s_left, s_right - width):
        draw.rectangle(box(x, s_top + span / 2, x + width, b_top + 1), fill=LOCK)
    draw.rounded_rectangle(box(b_left, b_top, b_right, b_bottom), b_radius * unit, fill=LOCK)
    if shape["hole"]:
        x, y, r = (b_left + b_right) / 2, (b_top + b_bottom) / 2, shape["hole"]
        draw.ellipse(box(x - r, y - r, x + r, y + r), fill=PAGE)
    return image.resize((size, size), Image.Resampling.LANCZOS)


def svg(shape: dict) -> str:
    left, top, right, bottom, r, fold = shape["page"]
    s_left, s_top, s_right, w = shape["shackle"]
    b_left, b_top, b_right, b_bottom, b_radius = shape["body"]
    arc = (s_right - s_left - w) / 2
    page = (f"M{left + r} {top}H{right - fold}L{right} {top + fold}V{bottom - r}A{r} {r} 0 0 1 {right - r} {bottom}"
            f"H{left + r}A{r} {r} 0 0 1 {left} {bottom - r}V{top + r}A{r} {r} 0 0 1 {left + r} {top}Z")
    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" role="img" aria-label="한글 HWP 저장 런처">
  <path fill="{PAGE}" d="{page}"/>
  <path fill="{FOLD}" d="M{right - fold} {top}L{right} {top + fold}H{right - fold}Z"/>
  <path fill="none" stroke="{LOCK}" stroke-width="{w}" d="M{s_left + w / 2} {b_top + 1}V{s_top + w / 2 + arc}a{arc} {arc} 0 0 1 {2 * arc} 0V{b_top + 1}"/>
  <rect fill="{LOCK}" x="{b_left}" y="{b_top}" width="{b_right - b_left}" height="{b_bottom - b_top}" rx="{b_radius}"/>
  <circle fill="{PAGE}" cx="{(b_left + b_right) / 2}" cy="{(b_top + b_bottom) / 2}" r="{shape['hole']}"/>
</svg>
"""


def main() -> None:
    ASSETS.mkdir(parents=True, exist_ok=True)
    frames = []
    for size, shape in SIZES.items():
        buffer = io.BytesIO()
        render(size, shape).save(buffer, "PNG", optimize=True)
        frames.append((size, buffer.getvalue()))
    # Pillow의 ICO 저장은 한 원본을 줄여 쓰므로, 크기별 그림을 그대로 담도록 직접 기록한다.
    offset = 6 + 16 * len(frames)
    header = struct.pack("<HHH", 0, 1, len(frames))
    body = b""
    for size, png in frames:
        header += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(png), offset + len(body))
        body += png
    (ASSETS / "app.ico").write_bytes(header + body)
    (ASSETS / "app-icon.svg").write_text(svg(LARGE), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
