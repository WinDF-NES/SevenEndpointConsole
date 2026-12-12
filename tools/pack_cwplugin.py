#!/usr/bin/env python3
"""把 Class Widgets 2 插件目录打成 .cwplugin 与 .zip 两份发布包。

官方做法是 `pip install class-widgets-sdk` 后用 `cw-plugin-pack`。CI 里优先
用官方 CLI（保证跟插件广场的校验一致），这个脚本是 PyPI 抽风时的兜底：

    python tools/pack_cwplugin.py <插件目录> <输出目录>

产物与官方 CLI 一致——同一个目录全量递归、剔除缓存与旧产物、两种格式内容
完全相同（cwplugin 本身就是 zip，只是扩展名不同）。
"""

import json
import sys
import zipfile
from pathlib import Path

# 不参与打包的东西：编辑器/系统垃圾、上一轮产物、Python 缓存
SKIP_DIRS = {"__pycache__", ".git", ".idea", ".vscode"}
SKIP_SUFFIX = {".pyc", ".pyo", ".cwplugin", ".zip"}
SKIP_NAMES = {".DS_Store", "Thumbs.db", "desktop.ini"}


def collect(src: Path):
    files = []
    for path in sorted(src.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(src)
        if any(part in SKIP_DIRS for part in rel.parts):
            continue
        if path.suffix.lower() in SKIP_SUFFIX or path.name in SKIP_NAMES:
            continue
        files.append(rel)
    return files


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__)
        return 2

    src = Path(sys.argv[1]).resolve()
    out_dir = Path(sys.argv[2]).resolve()
    manifest = src / "cwplugin.json"
    if not manifest.is_file():
        print("找不到 cwplugin.json：%s" % src)
        return 1

    meta = json.loads(manifest.read_text(encoding="utf-8"))
    for key in ("id", "version", "entry"):
        if not meta.get(key):
            print("cwplugin.json 缺少字段 %s" % key)
            return 1
    if not (src / meta["entry"]).is_file():
        print("entry 指向的 %s 不存在" % meta["entry"])
        return 1

    files = collect(src)
    out_dir.mkdir(parents=True, exist_ok=True)
    stem = "sevenendpoint-classwidgets2"

    for ext in (".cwplugin", ".zip"):
        target = out_dir / (stem + ext)
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zf:
            for rel in files:
                zf.write(src / rel, rel.as_posix())
        print("%-8s %8d bytes  %2d files  -> %s"
              % (ext, target.stat().st_size, len(files), target))

    print("插件 %s v%s，%d 个文件" % (meta["id"], meta["version"], len(files)))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
