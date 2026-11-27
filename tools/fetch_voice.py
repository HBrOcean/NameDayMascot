#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""从 UTTU 抓角色语音，存进桌宠的素材目录。

用法
----
    python tools/fetch_voice.py 311801                 # 给 6 位素材 ID，自动反查角色
    python tools/fetch_voice.py necrologist            # 也可以直接给角色 slug
    python tools/fetch_voice.py necrologist --id 303701 --lang en,zh
    python tools/fetch_voice.py 311801 --dry-run       # 只看会下什么，不落盘

产物
----
    Assets/characters/{ID}/voice/en/xxx.ogg
    Assets/characters/{ID}/voice/zh/xxx.ogg
    ...（jp / kr 同理）

关于「无损择优」
----------------
源站只提供一种格式：Ogg Vorbis，24kHz 单声道（实测 ~58kbps）。
没有 wav / flac / 更高码率的版本可挑，所以这里的选择是：

  * 原样保存 .ogg，一个字节都不改；
  * 运行时由 NVorbis 解码成 float PCM 直接送声卡；
  * 全程不做 ogg→wav→mp3 这类转码（那是解码后又重编码，纯亏）。

换句话说，链路里没有第二次编码，这就是这个素材能拿到的最高保真。

依赖：只用到 Python 标准库 + 系统自带的 curl（Win10+ 自带；Linux/macOS 也有）。
为什么用 curl 而不是 urllib：merui 这套 CDN 对 Python 的默认连接会直接断连，
curl 带浏览器 UA + Referer 才能稳定拿到文件。
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from collections import Counter

SITE = "https://uttu.merui.net"
VOICE_HOST = "https://voice.merui.net"
SITEMAP = f"{SITE}/sitemap-0.xml"

LANGS = ["en", "zh", "jp", "kr"]
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/120.0 Safari/537.36")

RE_AUDIO = re.compile(r"audio-path=([^\s>\"']+)")
RE_ID = re.compile(r"\b(3\d{5})\b")
RE_CHIBI = re.compile(r"chibi/(\d{6})\.webp")
RE_LINE_BLOCK = re.compile(r"(?=<div[^>]*voice-line-row)")


# ---------------------------------------------------------------- 网络

def curl(url: str, out: str | None = None, timeout: int = 40) -> tuple[bool, str]:
    """跑一次 curl。out 为空时返回文本（放在返回值的第二项）。"""
    cmd = [
        "curl", "-sSL", "--compressed", "--max-time", str(timeout),
        "-A", UA, "-e", SITE + "/",
    ]
    if out:
        cmd += ["-o", out, "-w", "%{http_code}"]
    cmd.append(url)

    try:
        r = subprocess.run(cmd, capture_output=True)
    except FileNotFoundError:
        sys.exit("找不到 curl，请先安装（Windows 10+ 自带）")

    if out:
        code = r.stdout.decode("ascii", "ignore").strip()
        return code == "200", code
    if r.returncode != 0:
        return False, ""
    return True, r.stdout.decode("utf-8", "ignore")


def all_slugs() -> list[str]:
    ok, xml = curl(SITEMAP)
    if not ok:
        sys.exit("拉 sitemap 失败，检查网络")
    slugs = sorted(set(re.findall(r"profiles/([a-z0-9_.\-]+)", xml)))
    if not slugs:
        sys.exit("sitemap 里没解析到角色")
    return slugs


def fetch_profile(slug: str) -> str:
    ok, html = curl(f"{SITE}/profiles/{slug}/", timeout=60)
    return html if ok else ""


# ---------------------------------------------------------------- 解析

def guess_ids(html: str) -> Counter:
    """页面里出现的 6 位素材 ID 统计。素材图链接里的 ID 权重更高。"""
    c: Counter = Counter()
    for m in RE_CHIBI.findall(html):
        c[m] += 10
    for m in RE_ID.findall(html):
        c[m] += 1
    return c


def find_slug_by_id(target: str, slugs: list[str], jobs: int) -> str | None:
    """反查：哪个角色页里出现了这个素材 ID。"""
    prefix = target[:4]          # 语音目录按前 4 位归组，这里放宽一点
    print(f"反查 {target} 对应的角色页（共 {len(slugs)} 个候选，并发 {jobs}）…")

    def probe(slug: str) -> str | None:
        html = fetch_profile(slug)
        if not html:
            return None
        # 先看有没有语音条目：道具页（如 items）里也会出现 3118xx 这类编号，
        # 不带这个判断会误命中。
        if "audio-path=" not in html:
            return None
        ids = guess_ids(html)
        if target in ids:
            return slug
        # 装束 ID 不同但同属一个角色（前 4 位一致）也算
        for cid in ids:
            if cid[:4] == prefix:
                return slug
        return None

    with ThreadPoolExecutor(max_workers=jobs) as ex:
        for i, found in enumerate(ex.map(probe, slugs), 1):
            if found:
                print(f"  命中 {found}（已扫 {i} 个）")
                return found
            if i % 20 == 0:
                print(f"  …已扫 {i}/{len(slugs)}")
    return None


def parse_audio_paths(html: str) -> list[str]:
    seen, out = set(), []
    for p in RE_AUDIO.findall(html):
        p = p.strip().strip('"').strip("'")
        if p and p not in seen:
            seen.add(p)
            out.append(p)
    return out


def parse_voice_lines(html: str) -> dict[str, dict[str, str]]:
    """解析台词文本，返回 {audio_path: {lang: text}}。

    页面结构：每个 voice-line-row 块里有一个 voice-line-text 元素，
    它的 data-en / data-zh / data-jp / data-kr 属性分别存四语台词；
    同一个块里的播放按钮带 data-audio-path，两者一一对应。
    """
    import html as html_mod

    result: dict[str, dict[str, str]] = {}
    for block in RE_LINE_BLOCK.split(html)[1:]:
        chunk = block[:4000]
        paths = re.findall(r"data-audio-path=([^\s>\"']+)", chunk)
        if not paths:
            continue

        texts: dict[str, str] = {}
        for lang in LANGS:
            m = re.search(r'data-%s="([^"]*)"' % lang, chunk)
            if m:
                text = html_mod.unescape(m.group(1))
                text = text.replace(r"\n", "\n").replace("<br>", "\n").replace("<br/>", "\n")
                text = re.sub(r"\s+", " ", text).strip()   # 气泡里单行显示
                if text:
                    texts[lang] = text

        if texts:
            for p in paths:
                result[p.strip()] = texts
    return result


# ---------------------------------------------------------------- 下载

def download_one(path: str, lang: str, dest_dir: str, line: str = "") -> tuple[str, str]:
    """返回 (状态, 文件名)。状态：saved / skip / fail"""
    name = os.path.basename(path) + ".ogg"
    dest = os.path.join(dest_dir, name)
    if os.path.exists(dest):
        if os.path.getsize(dest) > 1024:
            _write_line(dest, line)      # 音频在就跳过，但台词可能后来才抓到
            return "skip", name
        os.remove(dest)          # 空文件 / 半截文件，清掉重下

    url = f"{VOICE_HOST}/{lang}/{path}.ogg"
    ok, code = curl(url, out=dest, timeout=60)
    if not ok or not os.path.exists(dest) or os.path.getsize(dest) < 1024:
        if os.path.exists(dest):
            os.remove(dest)
        return "fail", f"{name}({code})"

    with open(dest, "rb") as f:
        head = f.read(4)
    if head != b"OggS":
        os.remove(dest)
        return "fail", f"{name}(非 Ogg)"

    _write_line(dest, line)
    return "saved", name


def _write_line(ogg_path: str, line: str) -> None:
    """把台词写到同名 .txt（UTF-8），供桌宠气泡读取。没台词就不写。"""
    if not line:
        return
    txt = os.path.splitext(ogg_path)[0] + ".txt"
    try:
        with open(txt, "w", encoding="utf-8") as f:
            f.write(line)
    except OSError:
        pass


def main() -> None:
    ap = argparse.ArgumentParser(
        description="从 UTTU 抓角色语音到 Assets/characters/{ID}/voice/{lang}/",
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("who", help="角色 slug（如 necrologist）或 6 位素材 ID（如 311801）")
    ap.add_argument("--id", dest="force_id", default="",
                    help="强制指定目标目录名（默认用反查到的 ID）")
    ap.add_argument("--lang", default=",".join(LANGS),
                    help=f"要下的语言，逗号分隔，默认全部：{','.join(LANGS)}")
    ap.add_argument("--out", default="", help="素材根目录，默认 <项目>/Assets/characters")
    ap.add_argument("--jobs", type=int, default=6, help="并发数，默认 6")
    ap.add_argument("--prune", action="store_true",
                    help="删掉不在 --lang 列表里的语言目录（只留常用语言，省空间）")
    ap.add_argument("--dry-run", action="store_true", help="只列出，不下载")
    args = ap.parse_args()

    langs = [x.strip() for x in args.lang.split(",") if x.strip()]
    bad = [x for x in langs if x not in LANGS]
    if bad:
        sys.exit(f"不支持的语言 {bad}，可选 {LANGS}")

    who = args.who.strip()
    slugs = all_slugs()

    # 1) 定位角色页
    if re.fullmatch(r"\d{6}", who):
        slug = find_slug_by_id(who, slugs, args.jobs)
        if not slug:
            sys.exit(f"没找到包含 {who} 的角色页。可以改用 slug：python {sys.argv[0]} <slug>")
    else:
        slug = who
        if slug not in slugs:
            near = [s for s in slugs if who.lower() in s][:8]
            hint = f"，相近的有：{', '.join(near)}" if near else ""
            sys.exit(f"未知角色 {slug}{hint}")

    html = fetch_profile(slug)
    if not html:
        sys.exit(f"抓角色页失败：{slug}")

    paths = parse_audio_paths(html)
    if not paths:
        sys.exit(f"{slug} 的页面里没有语音条目（该角色可能未收录语音）")

    lines = parse_voice_lines(html)
    print(f"其中 {len(lines)} 条带台词文本，会写成同名 .txt 供桌宠气泡显示")

    ids = guess_ids(html)
    guessed = ids.most_common(1)[0][0] if ids else ""
    target_id = args.force_id or (who if re.fullmatch(r"\d{6}", who) else guessed)
    if not target_id:
        sys.exit("无法确定目标 ID，请用 --id 指定")

    print(f"\n角色页 : {SITE}/profiles/{slug}/")
    print(f"目标目录: Assets/characters/{target_id}/voice/{{{'|'.join(langs)}}}/")
    print(f"语音条数: {len(paths)} 条 × {len(langs)} 语言 = {len(paths) * len(langs)} 个文件\n")

    # 2) 下载
    root = args.out or os.path.join(
        os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
        "Assets", "characters")
    base = os.path.join(root, target_id, "voice")

    total = {"saved": 0, "skip": 0, "fail": 0}

    for lang in langs:
        dest_dir = os.path.join(base, lang)
        if not args.dry_run:
            os.makedirs(dest_dir, exist_ok=True)

        if args.dry_run:
            print(f"[{lang}] 将下载 {len(paths)} 个文件 → {dest_dir}")
            for p in paths[:3]:
                print(f"    {VOICE_HOST}/{lang}/{p}.ogg")
            if len(paths) > 3:
                print(f"    …以及另外 {len(paths) - 3} 个")
            continue

        print(f"[{lang}] 下载 {len(paths)} 个…")
        with ThreadPoolExecutor(max_workers=args.jobs) as ex:
            results = list(ex.map(
                lambda p: download_one(p, lang, dest_dir, lines.get(p, {}).get(lang, "")),
                paths))

        s = sum(1 for r in results if r[0] == "saved")
        k = sum(1 for r in results if r[0] == "skip")
        f = sum(1 for r in results if r[0] == "fail")
        total["saved"] += s
        total["skip"] += k
        total["fail"] += f
        print(f"    新增 {s}，已存在 {k}，失败 {f}")
        for st, name in results:
            if st == "fail":
                print(f"    失败: {name}")

    if args.dry_run:
        print("\n（dry-run，没有写任何文件）")
        return

    # —— 可选：清掉没要的语言目录 ——
    pruned = []
    if args.prune and os.path.isdir(base):
        for name in sorted(os.listdir(base)):
            full = os.path.join(base, name)
            if not os.path.isdir(full):
                continue
            if name in langs:
                continue
            try:
                shutil.rmtree(full)
                pruned.append(name)
            except OSError as ex:
                print(f"  清理 {name} 失败：{ex}")

    print(f"\n完成：新增 {total['saved']}，跳过 {total['skip']}，失败 {total['fail']}")
    if pruned:
        print(f"已清理语言目录：{', '.join(pruned)}（保留 {', '.join(langs)}）")
    print(f"目录：{base}")
    if total["fail"]:
        print("有失败项，直接重跑本脚本即可续传（已存在的会跳过）。")
    print("\n下次启动桌宠，设置面板 →「语音」里就能选语言、试听、开定时语音。")


if __name__ == "__main__":
    main()
