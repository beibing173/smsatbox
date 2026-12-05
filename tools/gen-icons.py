"""
从 E:\\logo.png 生成所有平台所需的图标。

原图特征（实测）：
  · 1254 × 1254 PNG，圆角方形设计，四角透明
  · 内容实际范围 (48,67) → (1197,1200)，四周有 48-67px 的透明边距
  · getbbox() 返回几乎全图，因为边缘有零散噪点像素 —— 不能直接用

产物：
  1. Windows .ico（16/24/32/48/64/128/256 全尺寸）
  2. Android mipmap PNG（5 档密度 × 方形/圆形）
  3. Android adaptive icon 前景层 + 背景色
  4. Server favicon / icon PNG
  5. docs/images/logo.png
"""

import os
from PIL import Image, ImageDraw

SRC = r"E:\logo.png"
ROOT = r"E:\git(hub)-dsh\smsatbox"


def load_clean() -> Image.Image:
    """
    读入并精确裁切到内容边界。

    不用 getbbox()，因为它被边缘噪点干扰会返回几乎全图。
    改用「扫描中心十字线找稳定边界」的方式：
      · 水平方向取中间行的非透明范围
      · 垂直方向取中间列的非透明范围
    这比逐像素扫描抗噪。
    """
    img = Image.open(SRC).convert("RGBA")
    w, h = img.size

    def line_bounds(horizontal: bool, fixed: int):
        """扫描一条线的非透明范围（alpha > 30 才算实体）。"""
        if horizontal:
            coords = [(x, fixed) for x in range(w)]
        else:
            coords = [(fixed, y) for y in range(h)]

        valid = [x if horizontal else y for (x, y) in coords
                 if img.getpixel((x, y))[3] > 30]

        return (min(valid), max(valid)) if valid else None

    # 交叉验证：中间行 + 1/4 行，取并集
    hbounds = []
    for y in (h // 2, h // 4, h * 3 // 4):
        b = line_bounds(True, y)
        if b:
            hbounds.append(b)

    vbounds = []
    for x in (w // 2, w // 4, w * 3 // 4):
        b = line_bounds(False, x)
        if b:
            vbounds.append(b)

    if hbounds and vbounds:
        x0 = min(b[0] for b in hbounds)
        x1 = max(b[1] for b in hbounds)
        y0 = min(b[0] for b in vbounds)
        y1 = max(b[1] for b in vbounds)

        # 稍微内缩，去掉抗锯齿边缘
        pad = 2
        img = img.crop((x0 + pad, y0 + pad, x1 - pad, y1 - pad))
        print(f"  裁切: ({x0},{y0}) → ({x1},{y1})  得到 {img.width} × {img.height}")
    else:
        print("  ⚠ 未探测到内容边界，使用原图")

    return img


def fit_square(img: Image.Image, size: int) -> Image.Image:
    """缩放到指定尺寸的正方形（保持比例，透明填充）。"""
    if img.width != img.height:
        side = max(img.width, img.height)
        canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
        canvas.paste(img, ((side - img.width) // 2, (side - img.height) // 2))
        img = canvas

    return img.resize((size, size), Image.LANCZOS)


def fit_round(img: Image.Image, size: int) -> Image.Image:
    """
    圆形版本。

    ★ 关键：原图是圆角方形，直接套圆形蒙版会出现「圆里有方角」。
      做法是先把内容放大到铺满圆形（裁掉四角），再套圆蒙版。
      放大倍数 1.0 时圆内切正方形，四角会露出空白；
      放大到 √2 ≈ 1.414 时才能铺满，但那会切掉太多内容。
      折中取 1.12，让圆角刚好被圆形盖住。
    """
    zoom = 1.12
    side = int(size * zoom)

    big = fit_square(img, side)

    # 居中裁回 size（这样四角被裁掉，圆内无空白）
    off = (side - size) // 2
    big = big.crop((off, off, off + size, off + size))

    # 4 倍蒙版做抗锯齿
    ss = 4
    mask = Image.new("L", (size * ss, size * ss), 0)
    ImageDraw.Draw(mask).ellipse(
        (0, 0, size * ss - 1, size * ss - 1), fill=255
    )
    mask = mask.resize((size, size), Image.LANCZOS)

    out = big.copy()
    out.putalpha(mask)

    return out


def gen_windows_ico(img: Image.Image) -> None:
    path = os.path.join(ROOT, "src", "SmsatBox.Ui", "app.ico")
    sizes = [16, 24, 32, 48, 64, 128, 256]
    frames = [fit_square(img, s) for s in sizes]

    frames[-1].save(
        path, format="ICO",
        sizes=[(s, s) for s in sizes],
        append_images=frames[:-1],
    )
    print(f"  ✓ app.ico  {os.path.getsize(path)/1024:.1f} KB")


def gen_android(img: Image.Image) -> None:
    densities = {"mdpi": 48, "hdpi": 72, "xhdpi": 96, "xxhdpi": 144, "xxxhdpi": 192}
    res = os.path.join(ROOT, "legacy", "android", "app", "src", "main", "res")

    for dens, size in densities.items():
        d = os.path.join(res, f"mipmap-{dens}")
        os.makedirs(d, exist_ok=True)

        fit_square(img, size).save(
            os.path.join(d, "ic_launcher.png"), format="PNG", optimize=True)

        fit_round(img, size).save(
            os.path.join(d, "ic_launcher_round.png"), format="PNG", optimize=True)

        # adaptive 前景层：108dp = 图标尺寸 × 1.5，内容占中间 66%
        fg = int(size * 1.5)
        inner = int(fg * 0.66)
        canvas = Image.new("RGBA", (fg, fg), (0, 0, 0, 0))
        logo = fit_square(img, inner)
        o = (fg - inner) // 2
        canvas.paste(logo, (o, o), logo)
        canvas.save(os.path.join(d, "ic_launcher_foreground.png"),
                    format="PNG", optimize=True)

        print(f"  ✓ {dens} {size}px")

    # adaptive icon XML
    anydpi = os.path.join(res, "mipmap-anydpi-v26", "ic_launcher.xml")
    os.makedirs(os.path.dirname(anydpi), exist_ok=True)
    with open(anydpi, "w", encoding="utf-8", newline="\n") as f:
        f.write('''<?xml version="1.0" encoding="utf-8"?>
<!--
  Adaptive Icon（Android 8.0 / API 26+）
  background 纯色 + foreground 图形，系统按设备形状裁切
-->
<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">
    <background android:drawable="@color/ic_launcher_background" />
    <foreground android:drawable="@mipmap/ic_launcher_foreground" />
    <monochrome android:drawable="@mipmap/ic_launcher_foreground" />
</adaptive-icon>
''')

    # 背景色：取原图左上角往内 20% 处的颜色（圆角内的实心区域）
    w, h = img.size
    px = img.getpixel((int(w * 0.2), int(h * 0.2)))
    bg = f"#{px[0]:02X}{px[1]:02X}{px[2]:02X}"

    colors = os.path.join(res, "values", "colors_launcher.xml")
    with open(colors, "w", encoding="utf-8", newline="\n") as f:
        f.write(f'''<?xml version="1.0" encoding="utf-8"?>
<!-- 启动图标背景色（tools/gen-icons.py 自动生成） -->
<resources>
    <color name="ic_launcher_background">{bg}</color>
</resources>
''')
    print(f"  ✓ adaptive XML + 背景色 {bg}")


def gen_server(img: Image.Image) -> None:
    static = os.path.join(ROOT, "server", "app", "static")

    for size in (32, 180, 192, 512):
        fit_square(img, size).save(
            os.path.join(static, f"icon-{size}.png"), format="PNG", optimize=True)
        print(f"  ✓ icon-{size}.png")

    fit_square(img, 180).save(
        os.path.join(static, "apple-touch-icon.png"), format="PNG", optimize=True)
    print(f"  ✓ apple-touch-icon.png")

    frames = [fit_square(img, s) for s in (16, 32, 48)]
    frames[-1].save(
        os.path.join(static, "favicon.ico"), format="ICO",
        sizes=[(16, 16), (32, 32), (48, 48)],
        append_images=frames[:-1])
    print(f"  ✓ favicon.ico")


def gen_docs(img: Image.Image) -> None:
    d = os.path.join(ROOT, "docs", "images")
    os.makedirs(d, exist_ok=True)
    fit_square(img, 512).save(os.path.join(d, "logo.png"), format="PNG", optimize=True)
    print(f"  ✓ docs/images/logo.png")


def main():
    print("读入原图…")
    img = load_clean()

    print("\nWindows 图标…")
    gen_windows_ico(img)

    print("\nAndroid 图标…")
    gen_android(img)

    print("\n服务端图标…")
    gen_server(img)

    print("\n文档用图…")
    gen_docs(img)

    print("\n完成。")


if __name__ == "__main__":
    main()
