#!/usr/bin/env python3
"""
Pure-Python 16-bit PSD (Lr16) layer extractor for Cylearun YR Launcher.
Zero third-party dependencies required (uses only stdlib struct/zlib/os).

Extracts artwork layers from:
  - 自定义游戏.psd
  - 联机大厅.psd
  - MOD联合大厅页.psd
  - 战役界面.psd

All 6 Cylearun PSDs are version=1, depth=16, 2070x1230 with layers in Lr16.
Channel compression modes verified in these files:
  - comp == 0: raw big-endian uint16 (high byte gives 8-bit value)
  - comp == 3: zlib-compressed horizontal delta-encoded big-endian uint16
"""
import argparse
import os
from pathlib import Path
import struct
import zlib

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_PSD_DIR = os.environ.get("CYLEARUN_PSD_DIR", str(REPO_ROOT / "design" / "psd"))
DEFAULT_OUT_DIR = str(REPO_ROOT / "src" / "Cylearun.Launcher" / "Assets" / "Extracted")
CY_DIR = DEFAULT_PSD_DIR
OUT_DIR = DEFAULT_OUT_DIR


def write_png_rgba(path, width, height, rgba_bytes):
    """Write 8-bit RGBA raw bytes (width * height * 4) to PNG file."""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    stride = width * 4

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    # Filter byte 0 per scanline
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        raw.extend(rgba_bytes[y * stride:(y + 1) * stride])

    with open(path, "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n")
        out.write(chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)))
        out.write(chunk(b"IDAT", zlib.compress(bytes(raw), 6)))
        out.write(chunk(b"IEND", b""))


def decode_packbits_row(data, expected_bytes):
    out = bytearray()
    i = 0
    n = len(data)
    while i < n and len(out) < expected_bytes:
        b = data[i]
        i += 1
        if b < 128:
            cnt = b + 1
            out.extend(data[i:i + cnt])
            i += cnt
        elif b > 128:
            cnt = 257 - b
            if i < n:
                out.extend(bytes([data[i]]) * cnt)
                i += 1
    return bytes(out[:expected_bytes])


def decode_channel_to_u8(data, lw, lh, depth=16):
    """Decode one PSD layer channel to bytearray of length lw * lh (8-bit)."""
    total = lw * lh
    if lw <= 0 or lh <= 0 or len(data) < 2:
        return bytearray([255] * max(0, total))

    comp = struct.unpack(">H", data[:2])[0]
    payload = data[2:]
    bps = depth // 8

    if comp == 0:
        if bps == 2:
            out = bytearray(payload[0:total * 2:2])
        else:
            out = bytearray(payload[:total])
        if len(out) < total:
            out.extend(b"\x00" * (total - len(out)))
        return out

    if comp == 1:
        # PackBits per scanline
        counts = struct.unpack(">" + "H" * lh, payload[:2 * lh])
        pos = 2 * lh
        out = bytearray()
        row_bytes = lw * bps
        for y in range(lh):
            row = decode_packbits_row(payload[pos:pos + counts[y]], row_bytes)
            pos += counts[y]
            if bps == 2:
                out.extend(row[0:row_bytes:2])
            else:
                out.extend(row[:lw])
        return out

    if comp == 3:
        # ZIP with prediction (horizontal delta per row)
        raw = zlib.decompress(payload)
        out = bytearray(total)
        if bps == 2:
            row_bytes = lw * 2
            for y in range(lh):
                base = y * row_bytes
                obase = y * lw
                acc = 0
                for x in range(lw):
                    idx = base + x * 2
                    w16 = (raw[idx] << 8) | raw[idx + 1]
                    acc = (acc + w16) & 0xFFFF
                    out[obase + x] = acc >> 8
        else:
            for y in range(lh):
                base = y * lw
                acc = 0
                for x in range(lw):
                    acc = (acc + raw[base + x]) & 0xFF
                    out[base + x] = acc
        return out

    if comp == 2:
        # ZIP without prediction
        raw = zlib.decompress(payload)
        if bps == 2:
            return bytearray(raw[0:total * 2:2])
        return bytearray(raw[:total])

    raise ValueError(f"Unsupported PSD compression mode: {comp}")


def composite_rgba_onto_canvas(layer, canvas_w=2070, canvas_h=1230, crop_box=None):
    """
    Place decoded RGBA layer bytes onto a canvas or crop to crop_box=(x0,y0,x1,y1).
    Returns (out_w, out_h, rgba_bytes).
    """
    l, t, r, b = layer["bbox"]
    lw, lh = r - l, b - t
    if crop_box is None:
        # Return layer's native bbox clipped to canvas bounds (or full bbox if small)
        x0, y0, x1, y1 = max(0, l), max(0, t), min(canvas_w, r), min(canvas_h, b)
        if x1 <= x0 or y1 <= y0:
            x0, y0, x1, y1 = l, t, r, b
    else:
        x0, y0, x1, y1 = crop_box

    ow, oh = x1 - x0, y1 - y0
    out = bytearray(ow * oh * 4)

    ch_r = layer["channels"].get(0)
    ch_g = layer["channels"].get(1)
    ch_b = layer["channels"].get(2)
    ch_a = layer["channels"].get(-1)

    if ch_r is None or ch_g is None or ch_b is None:
        return ow, oh, bytes(out)

    ix0 = max(x0, l)
    iy0 = max(y0, t)
    ix1 = min(x1, r)
    iy1 = min(y1, b)

    opacity = layer.get("opacity", 255)
    for y in range(iy0, iy1):
        sy = y - t
        dy = y - y0
        srow = sy * lw
        drow = dy * ow
        for x in range(ix0, ix1):
            si = srow + (x - l)
            di = (drow + (x - x0)) * 4
            out[di] = ch_r[si]
            out[di + 1] = ch_g[si]
            out[di + 2] = ch_b[si]
            a = ch_a[si] if ch_a is not None else 255
            out[di + 3] = (a * opacity) // 255

    return ow, oh, bytes(out)


def scale_down_rgba(w, h, rgba, max_dim=1280):
    """Fast box/nearest-bilinear hybrid downscale when layer exceeds max_dim."""
    if w <= max_dim and h <= max_dim:
        return w, h, rgba
    scale = max_dim / float(max(w, h))
    nw = max(1, int(round(w * scale)))
    nh = max(1, int(round(h * scale)))
    out = bytearray(nw * nh * 4)
    for ny in range(nh):
        sy = min(h - 1, int(ny / scale))
        srow = sy * w
        drow = ny * nw
        for nx in range(nw):
            sx = min(w - 1, int(nx / scale))
            si = (srow + sx) * 4
            di = (drow + nx) * 4
            out[di:di + 4] = rgba[si:si + 4]
    return nw, nh, bytes(out)


def read_psd_layers(psd_path):
    """Parse Lr16 layer metadata and file offsets without loading all pixel data."""
    with open(psd_path, "rb") as f:
        sig, ver, _, channels, h, w, depth, colormode = struct.unpack(">4sH6sHIIHH", f.read(26))
        clen = struct.unpack(">I", f.read(4))[0]
        f.seek(clen, 1)
        rlen = struct.unpack(">I", f.read(4))[0]
        f.seek(rlen, 1)
        lm_len = struct.unpack(">I", f.read(4))[0]
        lm_start = f.tell()
        li_len = struct.unpack(">I", f.read(4))[0]
        f.seek(li_len, 1)
        gm_len = struct.unpack(">I", f.read(4))[0]
        f.seek(gm_len, 1)

        layers = []
        while f.tell() + 12 <= lm_start + lm_len:
            asig, akey, alen = struct.unpack(">4s4sI", f.read(12))
            apos = f.tell()
            if akey == b"Lr16":
                lcount = abs(struct.unpack(">h", f.read(2))[0])
                recs = []
                for _ in range(lcount):
                    top, left, bottom, right, nch = struct.unpack(">iiiiH", f.read(18))
                    chs = [struct.unpack(">hI", f.read(6)) for _ in range(nch)]
                    bm_sig, bm_key, opacity, clipping, flags, _ = struct.unpack(">4s4sBBBB", f.read(12))
                    elen = struct.unpack(">I", f.read(4))[0]
                    eend = f.tell() + elen
                    mlen = struct.unpack(">I", f.read(4))[0]
                    f.seek(mlen, 1)
                    blen = struct.unpack(">I", f.read(4))[0]
                    f.seek(blen, 1)
                    nlen = struct.unpack(">B", f.read(1))[0]
                    raw_name = f.read(nlen)
                    f.seek((4 - ((nlen + 1) % 4)) % 4, 1)
                    uni_name = None
                    sec_type = 0
                    while f.tell() + 12 <= eend:
                        bsig, bkey = struct.unpack(">4s4s", f.read(8))
                        if bsig not in (b"8BIM", b"8B64"):
                            break
                        blen2 = struct.unpack(">I", f.read(4))[0]
                        bpos = f.tell()
                        if bkey == b"luni" and blen2 >= 4:
                            ulen = struct.unpack(">I", f.read(4))[0]
                            uni_name = f.read(ulen * 2).decode("utf-16-be", errors="replace").rstrip("\x00")
                        elif bkey in (b"lsct", b"lsdk") and blen2 >= 4:
                            sec_type = struct.unpack(">I", f.read(4))[0]
                        f.seek(bpos + blen2 + (blen2 % 2), 0)
                    f.seek(eend, 0)
                    name = uni_name if uni_name is not None else raw_name.decode("gbk", errors="replace")
                    recs.append({
                        "name": name,
                        "bbox": (left, top, right, bottom),
                        "chs": chs,
                        "opacity": opacity,
                        "visible": not bool(flags & 2),
                        "sec_type": sec_type,
                        "data_offsets": {},
                    })
                # Record file offsets for each channel
                for rec in recs:
                    for cid, clen2 in rec["chs"]:
                        rec["data_offsets"][cid] = (f.tell(), clen2)
                        f.seek(clen2, 1)
                # Build group path (PSD stores bottom-to-top; reversed is top-to-bottom)
                stack = []
                for rec in reversed(recs):
                    if rec["sec_type"] in (1, 2):
                        stack.append(rec["name"])
                        rec["path"] = "/".join(stack)
                    elif rec["sec_type"] == 3:
                        rec["path"] = "/".join(stack)
                        if stack:
                            stack.pop()
                    else:
                        rec["path"] = "/".join(stack + [rec["name"]])
                layers = list(reversed(recs))
            f.seek(apos + alen + (alen % 2), 0)
        return w, h, depth, layers


def extract_layer(psd_path, layer, depth, out_path, crop_box=None, max_dim=1920):
    l, t, r, b = layer["bbox"]
    lw, lh = r - l, b - t
    if lw <= 0 or lh <= 0:
        print(f"  SKIP empty bbox: {layer['path']} {layer['bbox']}")
        return False

    decoded = {}
    with open(psd_path, "rb") as f:
        for cid in (0, 1, 2, -1):
            if cid not in layer["data_offsets"]:
                continue
            off, length = layer["data_offsets"][cid]
            f.seek(off, 0)
            raw = f.read(length)
            decoded[cid] = decode_channel_to_u8(raw, lw, lh, depth)

    layer_data = dict(layer)
    layer_data["channels"] = decoded
    ow, oh, rgba = composite_rgba_onto_canvas(layer_data, crop_box=crop_box)
    ow, oh, rgba = scale_down_rgba(ow, oh, rgba, max_dim=max_dim)
    write_png_rgba(out_path, ow, oh, rgba)
    print(f"  SAVED {os.path.relpath(out_path, OUT_DIR)} ({ow}x{oh}) from '{layer['path']}'")
    return True


def find_layer(layers, path_contains, exact_name=None, min_w=20):
    for lay in layers:
        if lay["sec_type"] != 0:
            continue
        lw = lay["bbox"][2] - lay["bbox"][0]
        lh = lay["bbox"][3] - lay["bbox"][1]
        if lw < min_w or lh < 10:
            continue
        if exact_name is not None and lay["name"].strip() != exact_name:
            continue
        if all(p in lay["path"] for p in path_contains):
            return lay
    return None


def main():
    parser = argparse.ArgumentParser(description="Extract artwork layers from Cylearun PSD design files.")
    parser.add_argument("--psd-dir", default=DEFAULT_PSD_DIR, help="Directory containing PSD files (or set CYLEARUN_PSD_DIR).")
    parser.add_argument("--out-dir", default=DEFAULT_OUT_DIR, help="Output directory for extracted PNG assets.")
    args = parser.parse_args()
    psd_dir = args.psd_dir
    out_dir = args.out_dir
    os.makedirs(out_dir, exist_ok=True)
    jobs = [
        # Native slot frames include the PSD glow. The profile uses a different 170px frame.
        ("自定义游戏.psd", ["玩家信息/头像/"], "头像框", "Skirmish/avatar_frame.png", None, 123),
        ("自定义游戏.psd", ["玩家信息/段位/"], "头像框 拷贝", "Skirmish/rank_frame.png", None, 89),
        # --- 联机大厅.psd ---
        ("联机大厅.psd", ["联机大厅/背景"], "图层 628", "Multiplayer/lobby_bg.png", (0, 0, 2070, 1230), 2070),
        ("联机大厅.psd", ["快速匹配"], "darius-kalinauskas-city-guys-v2", "Multiplayer/quick_play_bg.png", (122, 205, 365, 528), 640),
        ("联机大厅.psd", ["天梯赛 按钮"], "klaus-wittmann-silver", "Multiplayer/ladder_bg.png", (122, 778, 365, 1101), 640),
        ("联机大厅.psd", ["房间列表"], "图层 657", "Multiplayer/room_table_bg.png", (711, 207, 1571, 1012), 1024),
        ("联机大厅.psd", ["合作战役"], "cloud-imperium-games", "Multiplayer/coop_btn_bg.png", (1631, 284, 1940, 399), 512),
        ("联机大厅.psd", ["好友"], "1554111636980", "Multiplayer/friend_btn_bg.png", (1631, 405, 1940, 520), 512),
        ("联机大厅.psd", ["比赛历史"], "1554822158383", "Multiplayer/record_btn_bg.png", (1631, 526, 1940, 641), 512),

        # --- MOD联合大厅页.psd ---
        ("MOD联合大厅页.psd", ["背景"], "图层 842", "ModHub/hub_bg.png", (0, 0, 2070, 1230), 2070),
        ("MOD联合大厅页.psd", ["播放集设置"], "冰霜巨人", "ModHub/active_mod_bg.png", (1646, 261, 1889, 584), 512),
        ("MOD联合大厅页.psd", ["玩家信息"], "klaus-wittmann-silver", "ModHub/player_card_bg.png", (1646, 630, 1889, 953), 512),
        # 8 MOD banner cards (composite card backgrounds + logos)
        ("MOD联合大厅页.psd", ["新格式MOD/虚幻"], None, "ModHub/mod_cylearun_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/丧命时刻"], None, "ModHub/mod_wlgc_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/幻想奇遇"], None, "ModHub/mod_fa_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/MLP"], None, "ModHub/mod_mlp_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/星辰之光"], None, "ModHub/mod_starry_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/FW"], None, "ModHub/mod_fw_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/世界轴承"], None, "ModHub/mod_axle_bg.png", None, 1024),
        ("MOD联合大厅页.psd", ["新格式MOD/RA1.5"], None, "ModHub/mod_ra15_bg.png", None, 1024),

        # --- 战役界面.psd ---
        ("战役界面.psd", ["额外战役界面/新游戏 拷贝", "图层 36"], None, "Campaign/dlc_ra2.png", (273, 152, 515, 424), 512),
        ("战役界面.psd", ["额外战役界面/新游戏 拷贝 2", "图层 38"], None, "Campaign/dlc_yr.png", (520, 152, 762, 424), 512),
        ("战役界面.psd", ["额外战役界面/新游戏 拷贝 3", "图层 39"], None, "Campaign/dlc_bear.png", (768, 152, 1010, 424), 512),
        ("战役界面.psd", ["额外战役界面/新游戏 拷贝 4", "图层 40"], None, "Campaign/dlc_nbomb.png", (1015, 152, 1257, 424), 512),
        ("战役界面.psd", ["新战役界面/新游戏", "QQ图片20191007021020"], None, "Campaign/briefing_bg.png", (248, 207, 1028, 888), 960),
        ("战役界面.psd", ["新战役界面/esay", "58pic_533032e1c67f3"], None, "Campaign/diff_card_bg.png", (1071, 212, 1460, 461), 640),
        ("战役界面.psd", ["自定义战役界面/新游戏", "t-5-2d"], None, "Campaign/custom_campaign_bg.png", (236, 436, 1016, 1117), 960),
    ]

    cache = {}
    for psd_name, path_parts, exact_name, out_rel, crop, max_dim in jobs:
        if psd_name not in cache:
            psd_path = os.path.join(psd_dir, psd_name)
            print(f"Parsing {psd_name}...")
            cache[psd_name] = (psd_path, *read_psd_layers(psd_path))
        psd_path, w, h, depth, layers = cache[psd_name]
        # Special handling for 8 MOD cards: pick the largest non-text image layer inside that group
        if out_rel.startswith("ModHub/mod_"):
            candidates = [
                lay for lay in layers
                if lay["sec_type"] == 0 and all(p in lay["path"] for p in path_parts)
                and (lay["bbox"][2] - lay["bbox"][0]) >= 300
                and (lay["bbox"][3] - lay["bbox"][1]) >= 80
            ]
            # Pick widest image layer
            candidates.sort(key=lambda x: (x["bbox"][2] - x["bbox"][0]) * (x["bbox"][3] - x["bbox"][1]), reverse=True)
            target = candidates[0] if candidates else None
            if target:
                # Try cropping to card frame if known
                extract_layer(psd_path, target, depth, os.path.join(out_dir, out_rel), crop_box=None, max_dim=max_dim)
            else:
                print(f"  MISS {out_rel} (group={path_parts})")
        else:
            target = None
            for lay in layers:
                if lay["sec_type"] != 0:
                    continue
                if exact_name and exact_name not in lay["name"]:
                    continue
                if not all(p in lay["path"] for p in path_parts):
                    continue
                target = lay
                break
            if target:
                extract_layer(psd_path, target, depth, os.path.join(out_dir, out_rel), crop_box=crop, max_dim=max_dim)
            else:
                print(f"  MISS {out_rel} ({path_parts} / {exact_name})")


if __name__ == "__main__":
    main()
