"""Build the shared Lucide icon collection (src/DesktopAgent/WebUI/icons.js).

The same file is used by the web pages (window.UiIcons) and by the WPF app
(Appearance/Icons.cs reads the JSON between the /*icons:begin*/ and /*icons:end*/ markers).
Design rules: docs/features/menu-redesign.md chapter 2-1 (Lucide only, 24 grid, stroke 1.75, round ends).

Usage (lucide-static is not a project dependency; download its npm tarball and extract it first):
    python scripts/build-icons.py <path to extracted lucide-static/package>

To add an icon, add its Lucide name to ICONS below and run the script again.
Every element (path, circle, rect, line, polyline, polygon, ellipse) is converted to one
normalized path string that both SVG and WPF Geometry.Parse accept.
"""
import json
import re
import sys
from pathlib import Path

# Lucide name -> where it is used (chapter 2-1 sheet labels).
ICONS = {
    "plus": "추가",
    "x": "닫기",
    "minus": "최소화",
    "square": "최대화",
    "search": "검색",
    "ellipsis": "더보기",
    "calendar": "캘린더",
    "list-todo": "할 일",
    "chart-gantt": "간트",
    "calendar-plus": "일정 등록",
    "message-circle": "채팅",
    "send": "보내기",
    "mic": "녹음",
    "sticky-note": "스티커 메모",
    "archive": "펫 창고",
    "clipboard-list": "클립보드",
    "timer": "타이머",
    "settings": "설정",
    "trash": "삭제",
    "copy": "복사",
    "refresh-cw": "새로 읽기",
    "pin": "고정",
    "inbox": "보관함",
    "arrow-up-down": "정렬",
    "chevron-left": "이전",
    "chevron-right": "다음",
    "chevron-down": "펼치기",
    "check": "완료",
    "play": "시작",
    "pause": "멈춤",
    "file-text": "문서",
    "folder": "폴더",
    "image": "이미지",
    "bell": "알림",
    "info": "정보",
    "triangle-exclamation-point": "주의",
    "circle-x": "오류",
    "eraser": "지우기",
    "link": "링크",
    "terminal": "명령어",
    "code": "코드",
    "text-align-start": "텍스트",
    "clipboard-paste": "붙여 보관",
    "external-link": "링크 열기",
    "file": "파일",
    "file-headphone": "음성",
    "folder-open": "폴더 위치",
    "tag": "분류",
    "chevron-up": "올리기",
    "rotate-ccw": "초기화",
    "log-out": "앱 종료",
    "layout-list": "메뉴 표시",
    "face-slightly-smiling": "캐릭터",
    "cloud-sun": "날씨",
    "captions": "자막",
    "sparkles": "AI",
    "palette": "모양",
    "map-pin": "map-pin",
    "sun": "sun",
    "cloud": "cloud",
    "cloud-rain": "cloud-rain",
    "cloud-snow": "cloud-snow",
    "cloud-off": "cloud-off",
    "list-checks": "list-checks",
    "cpu": "cpu",
    "gift": "gift",
    "link-2": "link-2",
    "newspaper": "newspaper",
    "pencil": "pencil",
    "memory-stick": "memory-stick",
    "hard-drive": "hard-drive",
    "battery": "battery",
    "battery-charging": "battery-charging",
    "coffee": "coffee",
    "party-popper": "party-popper",
    "download": "download",
    "loader-circle": "loader-circle",
    "save": "save",
    "move": "move",
    "alarm-clock-plus": "alarm-clock-plus",
}

# App-drawn icons (rule 2-1 exception, 2026-11-15): Lucide "square" (18 wide) looks larger than the
# title bar's close (12) and minimize (14), so the window buttons use 12-wide shapes on the same 24 grid.
# Drawn with the same stroke and round ends as Lucide; not part of Lucide.
APP_ICONS = {
    # 최대화: 12 wide square, corner 1.5.
    "window-maximize": "M7.5,6 h9 a1.5,1.5 0 0 1 1.5,1.5 v9 a1.5,1.5 0 0 1 -1.5,1.5 h-9 a1.5,1.5 0 0 1 -1.5,-1.5 v-9 a1.5,1.5 0 0 1 1.5,-1.5 z",
    # 이전 크기: front square 10 wide + the top and right edges of the square behind it.
    "window-restore": "M7.5,8 h7 a1.5,1.5 0 0 1 1.5,1.5 v7 a1.5,1.5 0 0 1 -1.5,1.5 h-7 a1.5,1.5 0 0 1 -1.5,-1.5 v-7 a1.5,1.5 0 0 1 1.5,-1.5 z M9,6 h7.5 a1.5,1.5 0 0 1 1.5,1.5 v7.5",
}

ROOT = Path(__file__).resolve().parent.parent
OUTPUT = ROOT / "src" / "DesktopAgent" / "WebUI" / "icons.js"
LICENSE = ROOT / "src" / "DesktopAgent" / "Assets" / "Icons" / "LICENSE-Lucide.txt"

NUMBER = r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?"
ARGS = {"M": 2, "L": 2, "H": 1, "V": 1, "C": 6, "S": 4, "Q": 4, "T": 2, "A": 7, "Z": 0}


def fmt(value: float) -> str:
    text = f"{value:.4f}".rstrip("0").rstrip(".")
    return "0" if text in ("-0", "") else text


def normalize_path(d: str) -> str:
    """Re-emit SVG path data with an explicit command per segment and separated numbers.
    Lucide compresses arc flags ("a2 2 0 00-2-2"), which WPF's parser does not accept."""
    out = []
    i = 0
    command = None
    while i < len(d):
        ch = d[i]
        if ch in " ,\t\r\n":
            i += 1
            continue
        if ch.upper() in ARGS:
            command = ch
            i += 1
            if command.upper() == "Z":
                out.append(command)
            continue
        if command is None:
            raise ValueError(f"path data without command: {d}")
        upper = command.upper()
        values = []
        for index in range(ARGS[upper]):
            while i < len(d) and d[i] in " ,\t\r\n":
                i += 1
            if upper == "A" and index in (3, 4):
                values.append(d[i])  # single-digit flag, may be glued to the next number
                i += 1
                continue
            match = re.compile(NUMBER).match(d, i)
            if not match:
                raise ValueError(f"bad number at {i} in {d}")
            values.append(fmt(float(match.group())))
            i = match.end()
        # A leading "m" is absolute. Once elements are joined into one path it would become
        # relative to the previous element's end point, so write it as "M".
        if command == "m" and not out:
            emitted, command = "M", "l"
        else:
            emitted = command
        if upper == "A":
            seg = f"{emitted}{values[0]},{values[1]} {values[2]} {values[3]} {values[4]} {values[5]},{values[6]}"
        elif upper in ("H", "V"):
            seg = f"{emitted}{values[0]}"
        else:
            pairs = [f"{values[k]},{values[k + 1]}" for k in range(0, len(values), 2)]
            seg = emitted + " ".join(pairs)
        out.append(seg)
        # Extra coordinate pairs after M/m are implicit L/l.
        if command == "M":
            command = "L"
        elif command == "m":
            command = "l"
    return " ".join(out)


def num(attrs, key, default=0.0):
    return float(attrs.get(key, default))


def element_path(tag: str, attrs: dict) -> str:
    if tag == "path":
        return normalize_path(attrs["d"])
    if tag in ("circle", "ellipse"):
        cx, cy = num(attrs, "cx"), num(attrs, "cy")
        rx = num(attrs, "r") if tag == "circle" else num(attrs, "rx")
        ry = num(attrs, "r") if tag == "circle" else num(attrs, "ry")
        return (f"M{fmt(cx - rx)},{fmt(cy)} a{fmt(rx)},{fmt(ry)} 0 1 0 {fmt(2 * rx)},0 "
                f"a{fmt(rx)},{fmt(ry)} 0 1 0 {fmt(-2 * rx)},0 z")
    if tag == "rect":
        x, y, w, h = num(attrs, "x"), num(attrs, "y"), num(attrs, "width"), num(attrs, "height")
        rx = float(attrs.get("rx", attrs.get("ry", 0)))
        ry = float(attrs.get("ry", attrs.get("rx", 0)))
        rx, ry = min(rx, w / 2), min(ry, h / 2)
        if rx == 0 or ry == 0:
            return f"M{fmt(x)},{fmt(y)} h{fmt(w)} v{fmt(h)} h{fmt(-w)} z"
        r = f"{fmt(rx)},{fmt(ry)}"
        return (f"M{fmt(x + rx)},{fmt(y)} h{fmt(w - 2 * rx)} a{r} 0 0 1 {fmt(rx)},{fmt(ry)} "
                f"v{fmt(h - 2 * ry)} a{r} 0 0 1 {fmt(-rx)},{fmt(ry)} h{fmt(-(w - 2 * rx))} "
                f"a{r} 0 0 1 {fmt(-rx)},{fmt(-ry)} v{fmt(-(h - 2 * ry))} a{r} 0 0 1 {fmt(rx)},{fmt(-ry)} z")
    if tag == "line":
        return f"M{fmt(num(attrs, 'x1'))},{fmt(num(attrs, 'y1'))} L{fmt(num(attrs, 'x2'))},{fmt(num(attrs, 'y2'))}"
    if tag in ("polyline", "polygon"):
        values = [fmt(float(v)) for v in re.findall(NUMBER, attrs["points"])]
        pairs = [f"{values[k]},{values[k + 1]}" for k in range(0, len(values), 2)]
        return "M" + pairs[0] + "".join(" L" + p for p in pairs[1:]) + (" z" if tag == "polygon" else "")
    raise ValueError(f"unsupported element {tag}")


TEMPLATE = """// Lucide icons (lucide-static {version}, ISC; license: Assets/Icons/LICENSE-Lucide.txt)
// plus the app's own window-maximize / window-restore (APP_ICONS in the script).
// Generated by scripts/build-icons.py. Do not edit by hand: change the list in the script and run it again.
// The JSON between the icons markers is also read by the WPF app (Appearance/Icons.cs).
// Usage: <span class="ui-icon" data-icon="plus"></span> (UiIcons.render fills it on load),
//        UiIcons.svg('plus', 20) for script-built elements. Sizes: 16 (buttons, lists) or 20 (empty states).
'use strict';
window.UiIcons=(()=>{{
const paths=/*icons:begin*/{data}/*icons:end*/;
const NS='http://www.w3.org/2000/svg';
function svg(name,size=16){{
  const d=paths[name];if(!d)throw new Error('unknown icon: '+name);
  const el=document.createElementNS(NS,'svg');
  el.setAttribute('viewBox','0 0 24 24');el.setAttribute('width',size);el.setAttribute('height',size);
  el.setAttribute('aria-hidden','true');el.setAttribute('focusable','false');el.classList.add('ui-icon-svg');
  const path=document.createElementNS(NS,'path');path.setAttribute('d',d);el.appendChild(path);
  return el;
}}
function render(root=document){{
  for(const host of root.querySelectorAll('[data-icon]')){{
    if(host.firstElementChild?.classList.contains('ui-icon-svg'))continue;
    host.prepend(svg(host.dataset.icon,host.dataset.iconSize==='20'?20:16));
  }}
}}
if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',()=>render());else render();
return Object.freeze({{names:Object.keys(paths),svg,render}});
}})();
"""


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    package = Path(sys.argv[1])
    nodes = json.loads((package / "icon-nodes.json").read_text(encoding="utf-8"))
    version = json.loads((package / "package.json").read_text(encoding="utf-8"))["version"]
    data = {}
    for name in ICONS:
        if name not in nodes:
            sys.exit(f"missing icon in lucide-static {version}: {name}")
        data[name] = " ".join(element_path(tag, attrs) for tag, attrs in nodes[name])
    for name, d in APP_ICONS.items():
        data[name] = normalize_path(d)
    body = "{\n" + ",\n".join(f"{json.dumps(k)}:{json.dumps(v)}" for k, v in data.items()) + "\n}"
    OUTPUT.write_text(TEMPLATE.format(version=version, data=body), encoding="utf-8", newline="\n")
    LICENSE.parent.mkdir(parents=True, exist_ok=True)
    LICENSE.write_text(
        f"Lucide icons (lucide-static {version}) used in WebUI/icons.js. Path data converted to plain paths; shapes unchanged.\n"
        "Source: https://lucide.dev  https://github.com/lucide-icons/lucide\n\n"
        + (package / "LICENSE").read_text(encoding="utf-8"),
        encoding="utf-8", newline="\n")
    print(f"{len(ICONS)} icons from lucide-static {version} + {len(APP_ICONS)} app icons -> {OUTPUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
