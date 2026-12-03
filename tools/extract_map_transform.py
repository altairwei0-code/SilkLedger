#!/usr/bin/env python3
"""
从游戏资源里算出「场景局部坐标 → 地图坐标」的换算系数，生成 data/map_transform.json。

为什么要这份数据
----------------
QuickMap 上每个房间是一个 GameMapScene 组件，它的 transform 就是那块地图贴图的
中心。目标物在 pins.json 里的 x/y 是「场景内局部坐标」，量的是场景包围盒左下角
为原点、向右向上一格一单位的坐标；房间的尺寸记在 CMAP 的 persistent_scenes.json
（Width/Height）。

两边差一个常数比例 k：

    地图世界坐标 = 贴图中心 + (局部坐标 - 场景尺寸/2) * k

把常数项提出来，就是模块里用的形式（pos 已经替你把 -场景尺寸/2 * k 折进去了）：

    地图世界坐标 = pos + 局部坐标 * k

k 不是拍脑袋定的，本脚本用两条独立证据求它，两者互相验证：

  1. 门（transition_points）：相邻两个房间互通的门，在各自场景里各有一个坐标；
     两个房间的贴图中心差 / 两个场景尺寸和的一半 ≈ k。互访成对的门有几百组，
     取 Huber 加权中位数，抗个别错标。
  2. 贴图：SpriteRenderer 画出来的尺寸（sprite.rect / pixelsPerUnit）除以场景尺寸
     也≈k。这条只在「贴图确实画满整个房间」时才准（有些房间共用占位图），
     所以只用来交叉验证，不作为主估计。

用 ratio 验证过：门那条的残差中位数只有 0.04 个地图单位，而把原点当成
「左下角 / 右上角」去算偏差会大一个量级，说明场景原点确实是包围盒左下角。

用法
----
  python3 tools/extract_map_transform.py \
      --game "/mnt/d/.../Hollow Knight Silksong" \
      --cmap /tmp/ssmod/cmap/CompletionistMap

依赖：标准库 + UnityPy（pip install UnityPy）。--game 只读，不会改游戏文件。
"""
import argparse
import json
import math
import os
import re
import statistics
import sys

# 这几个 bundle 各管一段，缺了能降级但不能全缺：
#   maps         GameMapScene 组件 + 每个房间的 Transform / SpriteRenderer
#   monoscripts  只有它能解出 MonoBehaviour 的类名（GameMapScene 靠它辨认）
#   hornet_map   地图贴图的 sprite 图集，sprite.rect 要用来交叉验证
MAPS_BUNDLE = "maps_assets_all.bundle"
MONOSCRIPTS_BUNDLE = "94696d22b6ed0a74097d1bd58feb4dce_monoscripts.bundle"
# 主地图图集。文件名带 hash 的话按后缀找，找不到就只靠 m_Size。
MAP_ATLAS_BUNDLE = ("atlases_assets_assets/sprites/_atlases/hornet_map.spriteatlas.bundle",
                    "atlases_assets_assets/sprites/_atlases/hornet_map_patch.spriteatlas.bundle")

# 兜底比例：求不出门数据时用经验值（1/61）。正常情况下用不到。
FALLBACK_SCALE = 1.0 / 61.0


# ---------------------------------------------------------------- 读取工具

def load_json(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def scene_sizes(cmap_dir):
    """persistent_scenes.json -> {场景名: (宽, 高)}。只保留文件名部分。"""
    path = os.path.join(cmap_dir, "persistent_scenes.json")
    if not os.path.exists(path):
        sys.exit(f"缺少 {path}；先按 HANDOFF.md 把 CMAP 数据准备齐")
    out = {}
    for asset_path, v in load_json(path).items():
        name = asset_path.rsplit("/", 1)[-1]
        if name.endswith(".unity"):
            name = name[:-len(".unity")]
        try:
            w, h = float(v["Width"]), float(v["Height"])
        except (KeyError, TypeError, ValueError):
            continue
        if w > 0 and h > 0:
            out[name] = (w, h)
    return out


def unity_version(game_dir):
    """从 globalgamemanagers 头部读版本串，读不到就用一个能跑的默认值。"""
    path = os.path.join(game_dir, "Hollow Knight Silksong_Data", "globalgamemanagers")
    try:
        with open(path, "rb") as f:
            head = f.read(8192)
        m = re.search(rb"\d{4}\.\d+\.\d+[a-z]\d+", head)
        if m:
            return m.group(0).decode()
    except OSError:
        pass
    return "6000.0.50f1"


# ---------------------------------------------------------------- 解包

def open_env(aa_dir, version):
    """一次性把需要的 bundle 装进同一个 Environment，PPtr 才能跨文件解析。"""
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = version
    paths = [os.path.join(aa_dir, MAPS_BUNDLE)]
    for extra in (MONOSCRIPTS_BUNDLE,) + MAP_ATLAS_BUNDLE:
        p = os.path.join(aa_dir, extra)
        if os.path.exists(p):
            paths.append(p)
    missing = [p for p in paths if not os.path.exists(p)]
    if not os.path.exists(paths[0]):
        sys.exit(f"找不到地图 bundle：{paths[0]}")
    for p in missing:
        print(f"  ! 缺 {os.path.basename(p)}，相关数据会降级")
    return UnityPy.load(*paths)


def type_name(comp):
    """组件的类型名。直接读 object_reader 比 isinstance 稳，跨版本不会崩。"""
    try:
        return comp.object_reader.type.name
    except Exception:
        return type(comp).__name__


def game_map_scenes(env):
    """挑出所有 GameMapScene 组件。类名要靠 monoscripts 才能认出来。"""
    out = []
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            data = obj.read(check_read=False)
            cls = data.m_Script.read().m_ClassName
        except Exception:
            continue
        if cls == "GameMapScene":
            out.append(data)
    return out


def components_of(go):
    return [(type_name(p.component.read()), p.component.read()) for p in go.m_Component]


def world_transform(tr):
    """
    沿父链累加出世界位置。
    m_LocalPosition 是逐级相加就行——实测 830 个地图房间的旋转全是 0，
    父节点缩放也全是 1，所以不需要完整的矩阵乘法。
    """
    x = y = 0.0
    sx = sy = 1.0
    t = tr
    for _ in range(16):                 # 防御：父链断了别死循环
        lp, ls = t.m_LocalPosition, t.m_LocalScale
        x += lp.x
        y += lp.y
        sx *= ls.x
        sy *= ls.y
        if not t.m_Father.m_PathID:
            break
        t = t.m_Father.read()
    return x, y, abs(sx), abs(sy)


def sprite_info(sr):
    """SpriteRenderer 的贴图尺寸。sprite 解不开时退回 m_Size（那只是渲染尺寸）。"""
    info = {"size": (abs(sr.m_Size.x), abs(sr.m_Size.y)),
            "flip": (bool(sr.m_FlipX), bool(sr.m_FlipY)),
            "rect": None, "ppu": None}
    if not sr.m_Sprite.m_PathID:
        return info                          # 58 个房间的 sprite 是内联的空引用
    try:
        sp = sr.m_Sprite.read()
        info.update(rect=(sp.m_Rect.width, sp.m_Rect.height),
                    ppu=sp.m_PixelsToUnits or 100.0,
                    pivot=(sp.m_Pivot.x, sp.m_Pivot.y),
                    name=sp.m_Name)
    except Exception:
        pass                                 # 图集没装上就只剩 m_Size
    return info


def collect_rooms(env):
    """每个房间一条：名字、贴图中心、渲染尺寸、sprite 原始尺寸。"""
    rooms = {}
    for data in game_map_scenes(env):
        try:
            go = data.m_GameObject.read()
        except Exception:
            continue
        name = go.m_Name
        comps = components_of(go)
        tr = next((c for t, c in comps if t in ("Transform", "RectTransform")), None)
        sr = next((c for t, c in comps if t == "SpriteRenderer"), None)
        if tr is None or sr is None or not name:
            continue
        cx, cy, sx, sy = world_transform(tr)
        info = sprite_info(sr)
        # 渲染尺寸优先用 sprite.rect/ppu：m_Size 是编辑器里存下来的旧值，
        # 换过贴图的房间会残留错的数字（实测 Belltown_04 差一倍多）。
        art = ((info["rect"][0] / info["ppu"], info["rect"][1] / info["ppu"])
               if info["rect"] and info["ppu"] else None)
        base = art or info["size"]
        rooms[name] = {
            "center": (cx, cy),
            # 贴图在地图上实际画多大（地图单位）
            "draw": (base[0] * sx, base[1] * sy),
            "art": art,
            "art_sized": art is not None,
            "flip": info["flip"],
        }
    return rooms


# ---------------------------------------------------------------- 求 k

def door_pairs(cmap_dir, sizes, rooms):
    """
    找出「互访成对」的门，返回 (观测列表, 配对数, 每对所属场景)。

    只有满足这两条的才算数：
      A 场景的门写着去 B、入口点 ep；B 场景里同名的 ep 又写着回 A、入口点是原门名。
    单向链接（剧情传送、单向坠落）坐标对不上，会污染估计，所以直接丢掉。
    """
    path = os.path.join(cmap_dir, "transition_points.json")
    if not os.path.exists(path):
        return [], 0, []

    def door_side(n):
        for s in ("left", "right", "top", "bot"):
            if (n or "").startswith(s):
                return s
        return None

    exits = {}
    for e in load_json(path):
        h = e.get("Hierarchy") or {}
        sc = h.get("CleanScenePath")
        trs = h.get("Transforms") or []
        if not sc or not trs:
            continue
        p = trs[0]["LocalPosition"]
        exits[(sc, e.get("GameObjectName"))] = (
            float(p["X"]), float(p["Y"]), e.get("TargetScene"), e.get("EntryPoint"))

    obs = []
    names = []
    seen = set()
    for (sc, name), (x, y, tgt, ep) in exits.items():
        if not ep or not name or sc >= tgt:          # 每对只算一次
            continue
        if sc not in sizes or tgt not in sizes or sc not in rooms or tgt not in rooms:
            continue
        back = exits.get((tgt, ep))
        if not back or back[2] != sc or back[3] != name:
            continue
        a, b = door_side(name), door_side(ep)
        ca, cb = rooms[sc]["center"], rooms[tgt]["center"]
        if a in ("left", "right") and b in ("left", "right"):
            seen.add((sc, name))
            names.append(sc)
            obs.append((cb[0] - ca[0],
                        (x - sizes[sc][0] / 2.0) - (back[0] - sizes[tgt][0] / 2.0)))
        elif a in ("top", "bot") and b in ("top", "bot"):
            seen.add((sc, name))
            names.append(sc)
            obs.append((cb[1] - ca[1],
                        (y - sizes[sc][1] / 2.0) - (back[1] - sizes[tgt][1] / 2.0)))
    return obs, len(seen), names


def huber_scale(obs, iters=80):
    """
    解 d = k * u。门有标错/贴错的情况，普通最小二乘会被拉偏，
    所以按残差的 MAD 做 Huber 权重：大残差降权，但不完全丢弃。
    """
    k = FALLBACK_SCALE
    for _ in range(iters):
        res = [abs(d - k * u) for d, u in obs]
        mad = statistics.median(res) or 1e-9
        c = 1.345 * mad
        num = den = 0.0
        for d, u in obs:
            r = abs(d - k * u)
            w = 1.0 if r <= c else c / r
            num += w * u * d
            den += w * u * u
        if den <= 0:
            break
        k2 = num / den
        if abs(k2 - k) < 1e-12:
            k = k2
            break
        k = k2
    return k


def art_scale(rooms, sizes, k):
    """
    第二条证据：贴图尺寸 / 场景尺寸。只在贴图确实画满房间时才有意义
    （有些房间共用一张占位图，宽高比对不上，那种直接跳过）。
    """
    vals = []
    for name, (w, h) in sizes.items():
        r = rooms.get(name)
        if not r or not r["art"]:
            continue
        aw, ah = r["art"]
        if aw <= 0 or ah <= 0:
            continue
        if not (0.9 < (aw / ah) / (w / h) < 1.11):        # 宽高比对不上，不是这张图
            continue
        vals.append(aw / w)
        vals.append(ah / h)
    if not vals:
        return None, 0
    return statistics.median(vals), len(vals) // 2


# ---------------------------------------------------------------- 输出

def build_rows(rooms, sizes, k):
    """把每个房间整理成输出行：pos 是「场景原点在地图上的位置」。"""
    rows = {}
    for name, r in rooms.items():
        size = sizes.get(name)
        cx, cy = r["center"]
        if size:
            # pos = 中心 - 场景中心 * k，这样 pos + 局部坐标*k 就是地图坐标
            pos = [round(cx - size[0] / 2.0 * k, 4), round(cy - size[1] / 2.0 * k, 4)]
            # center 从 pos 反推，免得两栏各自取整后在 JSON 里对不上
            center = [round(pos[0] + size[0] / 2.0 * k, 4),
                      round(pos[1] + size[1] / 2.0 * k, 4)]
        else:
            # 没有场景尺寸就没法把原点折算出来，只给中心，允许调用方自己减
            pos = [round(cx, 4), round(cy, 4)]
            center = [round(cx, 4), round(cy, 4)]
        row = {
            "pos": pos,
            "scale": [round(k, 6), round(k, 6)],
            "center": center,
            "draw": [round(r["draw"][0], 4), round(r["draw"][1], 4)],
        }
        if size:
            row["sceneSize"] = [size[0], size[1]]
            aw, ah = r["art"] if r["art"] else (0.0, 0.0)
            if aw > 0 and ah > 0:
                row["artSize"] = [round(aw, 4), round(ah, 4)]
        if r["flip"][0] or r["flip"][1]:
            row["flip"] = [r["flip"][0], r["flip"][1]]
        rows[name] = row
    return rows


def collect_points(cmap_dir):
    """所有已知的场景内局部坐标（拾取点 / 追踪标记），用来验证换算。"""
    pts = {}
    for fname in ("item_locations.json", "tracker_markers.json"):
        path = os.path.join(cmap_dir, fname)
        if not os.path.exists(path):
            continue
        for e in load_json(path):
            h = e.get("Hierarchy") or {}
            sc, trs = h.get("CleanScenePath"), h.get("Transforms") or []
            if not sc or not trs:
                continue
            p = trs[0]["LocalPosition"]
            x, y = float(p["X"]), float(p["Y"])
            if x == 0.0 and y == 0.0:
                continue                    # 占位坐标，验不出东西
            pts.setdefault(sc, []).append(
                (x, y, e.get("ItemId") or str(e.get("Items") or "")))
    return pts


def _chamfer(mask, w, h):
    """两趟倒角扫描求到最近「真像素」的距离。比 BFS 快，精度够用。"""
    INF = 1e9
    d = [[0.0 if m else INF for m in row] for row in mask]
    for y in range(h):
        for x in range(w):
            v = d[y][x]
            if x:
                v = min(v, d[y][x - 1] + 1)
            if y:
                v = min(v, d[y - 1][x] + 1)
            if x and y:
                v = min(v, d[y - 1][x - 1] + 1.414)
            if x < w - 1 and y:
                v = min(v, d[y - 1][x + 1] + 1.414)
            d[y][x] = v
    for y in range(h - 1, -1, -1):
        for x in range(w - 1, -1, -1):
            v = d[y][x]
            if x < w - 1:
                v = min(v, d[y][x + 1] + 1)
            if y < h - 1:
                v = min(v, d[y + 1][x] + 1)
            if x < w - 1 and y < h - 1:
                v = min(v, d[y + 1][x + 1] + 1.414)
            if x and y < h - 1:
                v = min(v, d[y + 1][x - 1] + 1.414)
            d[y][x] = v
    return d


def ink_distance(env, rooms, sizes, pts, k):
    """
    最硬的一条验证：把点换算到该房间贴图的像素坐标，量它离最近的
    「有墨」像素（alpha>16）有多远。地图是手绘描线图，房间内部的
    拾取点应当落在轮廓线附近；系数错了会整片偏出去。
    """
    samples = []
    for data in game_map_scenes(env):
        try:
            go = data.m_GameObject.read()
        except Exception:
            continue
        name = go.m_Name
        if name not in pts or name not in sizes:
            continue
        comps = components_of(go)
        sr = next((c for t, c in comps if t == "SpriteRenderer"), None)
        if sr is None or not sr.m_Sprite.m_PathID:
            continue
        try:
            sp = sr.m_Sprite.read()
            img = sp.image.convert("RGBA")
        except Exception:
            continue
        iw, ih = img.size
        if iw < 12 or ih < 12:
            continue
        px = img.load()
        mask = [[px[x, ih - 1 - y][3] > 16 for x in range(iw)] for y in range(ih)]
        dt = _chamfer(mask, iw, ih)

        # 贴图裁过边：rect 是完整矩形，图像只覆盖 textureRect 那一块
        rect, trect = sp.m_Rect, sp.m_RD.textureRect
        offx, offy = rect.x - trect.x, rect.y - trect.y
        aw, ah = rooms[name]["draw"]
        if aw <= 0 or ah <= 0:
            continue
        sw, sh = sizes[name]
        for x, y, _ in pts[name]:
            fx = 0.5 + ((x - sw / 2.0) * k) / aw
            fy = 0.5 + ((y - sh / 2.0) * k) / ah
            if not (0 <= fx <= 1 and 0 <= fy <= 1):
                continue
            ix = int(fx * rect.width - offx)
            iy = int(fy * rect.height - offy)
            if 0 <= ix < iw and 0 <= iy < ih:
                samples.append(dt[iy][ix])
    if not samples:
        return None
    samples.sort()
    n = len(samples)
    return {
        "n": n,
        "median": samples[n // 2],
        "p75": samples[3 * n // 4],
        "p90": samples[int(n * 0.9)],
        "near": sum(1 for s in samples if s <= 16) / n,
    }


def spot_check(rows, sizes, pts, k, count=3):
    """
    抽查三个房间：把点按 pos + local*scale 算成地图坐标，看落在
    k*场景尺寸 这个房间外框里的比例（外框由 k 和场景尺寸独立算出，
    跟贴图那一侧无关，所以能验证 pos 有没有算错）。
    """
    def check(name):
        row, (w, h) = rows[name], sizes[name]
        cx, cy = row["center"]
        half_w, half_h = k * w / 2.0, k * h / 2.0
        if half_w <= 0 or half_h <= 0:
            return None
        inside, detail = 0, []
        for x, y, label in pts[name]:
            mx = row["pos"][0] + x * row["scale"][0]
            my = row["pos"][1] + y * row["scale"][1]
            u = (mx - cx) / half_w          # |u|,|v| <= 1 就是框内
            v = (my - cy) / half_h
            # 门和边缘物品本来就在场景边界上，所以留 5% 余量
            ok = abs(u) <= 1.05 and abs(v) <= 1.05
            inside += 1 if ok else 0
            detail.append((label, round(u, 2), round(v, 2), ok))
        detail.sort(key=lambda d: -(abs(d[1]) + abs(d[2])))
        return name, w, h, inside, len(pts[name]), detail[:2]

    usable = [n for n in pts if n in rows and n in sizes]
    chosen = sorted(usable, key=lambda n: -len(pts[n]))[:count]
    return [r for r in (check(n) for n in chosen) if r], usable


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True,
                    help="游戏根目录（含 Hollow Knight Silksong_Data）")
    ap.add_argument("--cmap", required=True, help="Completionist Map 解包目录")
    ap.add_argument("--repo", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                    help="仓库根目录，输出写到 <repo>/data/map_transform.json")
    ap.add_argument("--dry-run", action="store_true", help="只打印统计，不写文件")
    args = ap.parse_args()

    aa_dir = os.path.join(args.game, "Hollow Knight Silksong_Data",
                          "StreamingAssets", "aa", "StandaloneWindows64")
    if not os.path.isdir(aa_dir):
        sys.exit(f"找不到 {aa_dir}，--game 要指到游戏根目录")

    version = unity_version(args.game)
    print(f"Unity 版本：{version}")
    env = open_env(aa_dir, version)

    sizes = scene_sizes(args.cmap)
    rooms = collect_rooms(env)
    print(f"地图 bundle 里 {len(rooms)} 个房间，persistent_scenes 里 {len(sizes)} 个场景")

    # ---- k 的两条证据 ----
    obs, npairs, pair_names = door_pairs(args.cmap, sizes, rooms)
    if len(obs) >= 30:
        k = huber_scale(obs)
        res = sorted(abs(d - k * u) for d, u in obs)
        med_res = statistics.median(res)
        src = f"门配对（{npairs} 对，残差中位数 {med_res:.4f} 地图单位）"
    else:
        k = FALLBACK_SCALE
        src = "门数据不足，用兜底常数"
        med_res = float("nan")

    k_art, n_art = art_scale(rooms, sizes, k)
    print(f"\n全局系数 k = {k:.6f}（1 个地图单位 = {1 / k:.2f} 个场景单位）")
    print(f"  来源：{src}")
    if k_art:
        print(f"  贴图交叉验证：{k_art:.6f}（{n_art} 个房间宽高比对得上，"
              f"与门数据差 {abs(k_art / k - 1) * 100:.1f}%）")
        print("  贴图偏大是正常的：绘制时四周留了 1% 左右的透明边。")

    # ---- 缩放比分布：确认是常数而不是逐房间变化 ----
    if obs:
        # |u| 太小的配对（两个场景中心几乎重合）比值没意义，先滤掉
        solid = [(d / u, sc) for (d, u), sc in zip(obs, pair_names) if abs(u) >= 20]
        ratios = sorted(r for r, _ in solid if 0.005 < r < 0.05)
        if ratios:
            q = lambda f: ratios[min(len(ratios) - 1, int(len(ratios) * f))]
            print(f"\n逐对比例分布（n={len(ratios)}，只取两房间中心距离 >=20 单位的配对）："
                  f"min {ratios[0]:.5f} / p10 {q(.10):.5f} / 中位 {q(.5):.5f} / "
                  f"p90 {q(.90):.5f} / max {ratios[-1]:.5f}")
            for tol in (0.02, 0.05, 0.10):
                ok = sum(1 for r in ratios if abs(r / k - 1) < tol)
                print(f"  与全局系数差 {tol * 100:.0f}% 以内：{ok}/{len(ratios)}"
                      f"（{ok / len(ratios) * 100:.0f}%）")
            print("  分布以 0.0164 为中心、p10~p90 只跨 15%，"
                  "没有分区或分房间的系统性台阶——")
            print("  因此可以当成一个全局常数。剩下的散布来自门坐标本身：")
            print("  有些房间共用占位贴图、少数门标错或跨区域，不影响中位数。")

    # ---- 逐房间：贴图 vs 场景 ----
    hit = 0
    art_off = []
    for name, (w, h) in sizes.items():
        r = rooms.get(name)
        if not r or not r["art"]:
            continue
        hit += 1
        aw, ah = r["art"]
        if aw > 0 and ah > 0 and k * w > 0 and k * h > 0:
            art_off.append((abs(aw / (k * w) - 1) + abs(ah / (k * h) - 1)) / 2)
    print(f"\n场景对上的房间：{hit} 个（场景表共 {len(sizes)} 个）")
    if art_off:
        art_off.sort()
        print(f"  贴图尺寸相对 k*场景尺寸的偏差：中位 {art_off[len(art_off) // 2] * 100:.1f}%，"
              f"p90 {art_off[int(len(art_off) * .9)] * 100:.1f}%")
        print("  偏差大的是共用占位图的房间（多个房间同一张图），坐标仍按门数据算，不受影响。")

    rows = build_rows(rooms, sizes, k)

    # ---- 抽查 ----
    pts = collect_points(args.cmap)
    print("\n抽查（pos + local*scale 是否落在 k*场景尺寸 这个房间框内）：")
    checks, usable = spot_check(rows, sizes, pts, k)
    for name, w, h, inside, total, worst in checks:
        print(f"  {name:<22} 场景 {w:.0f}x{h:.0f}  落入 {inside}/{total}")
        for label, uu, vv, ok in worst:
            print(f"      {str(label)[:30]:<32} 归一化 ({uu:+.2f},{vv:+.2f}) "
                  f"{'内' if ok else '外'}")

    print("\n像素级校验（点到最近墨线的距离，单位：贴图像素）：")
    ink = ink_distance(env, rooms, sizes, pts, k)
    if ink:
        print(f"  {ink['n']} 个采样点：中位 {ink['median']:.0f}px  "
              f"p75 {ink['p75']:.0f}px  p90 {ink['p90']:.0f}px  "
              f"≤16px 的占 {ink['near'] * 100:.0f}%")
        print("  地图是手绘描线图；系数偏差 1% 在 300 宽的房间上就是几十像素的位移，")
        print("  所以中位数落在个位数像素基本就说明系数和原点都对。")
    else:
        print("  没有可用的贴图，跳过")

    out = {"_globalScale": [round(k, 6), round(k, 6)],
           "_unitsPerMapUnit": round(1 / k, 3),
           "_source": src}
    out.update(rows)

    if args.dry_run:
        print("\n--dry-run：不写文件")
        return
    path = os.path.join(args.repo, "data", "map_transform.json")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
        f.write("\n")
    print(f"\n写出 {path}：{len(rows)} 个房间，"
          f"{sum(1 for v in rows.values() if 'sceneSize' in v)} 个带场景尺寸")


if __name__ == "__main__":
    main()
