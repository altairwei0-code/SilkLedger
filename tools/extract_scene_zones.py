#!/usr/bin/env python3
"""
从游戏 assetbundle 抽取「场景 → MapZone」，生成 data/scene_zones.json。

单个场景可以横跨多个区域（比如 Coral_42 属于判官阶梯），所以这里读的是
每个场景 `_SceneManager` 上的 `mapZone` 字段 —— 那是游戏自己判定归属区域用的值，
比按场景名前缀猜准确得多。枚举数值↔名字从 Assembly-CSharp.dll 的
GlobalEnums.MapZone 里读，不硬编码。

依赖：pip install UnityPy dnfile

用法：
  python3 tools/extract_scene_zones.py \
      --game "/mnt/d/GAME/steamapps/common/Hollow Knight Silksong"
"""
import argparse
import json
import logging
import os
import re
import struct
import warnings

import UnityPy
import UnityPy.config

warnings.filterwarnings("ignore")
logging.disable(logging.CRITICAL)


def read_enum_values(managed_dll, type_name="MapZone"):
    """从 .NET 程序集读枚举名→值。"""
    import dnfile
    pe = dnfile.dnPE(managed_dll)
    md = pe.net.mdtables

    def const_val(v):
        b = getattr(v, "value", v)
        if isinstance(b, (bytes, bytearray)):
            b = bytes(b)
            if len(b) == 4:
                return struct.unpack("<i", b)[0]
            if len(b) in (1, 2):
                return int.from_bytes(b, "little")
            return None
        return b if isinstance(b, int) else None

    consts = {}
    for c in md.Constant:
        try:
            if c.Parent.table.name != "Field":
                continue
            idx = c.Parent.row_index
        except Exception:
            continue
        v = const_val(c.Value)
        if isinstance(v, int):
            consts[idx] = v

    for t in md.TypeDef:
        if str(t.TypeName) != type_name:
            continue
        out = {}
        for f in t.FieldList:
            name = str(f.row.Name)
            if name == "value__":
                continue
            val = consts.get(f.row_index)
            if val is not None:
                out[name] = val
        return out
    raise LookupError(f"程序集里找不到 {type_name}")


def unity_version(data_dir):
    """Unity 版本串。app.info 只有厂商/游戏名，版本来在 globalgamemanagers 头部。"""
    head = open(os.path.join(data_dir, "globalgamemanagers"), "rb").read(256)
    m = re.search(rb"\d{4}\.\d+\.\d+[a-z]\d+", head)
    if not m:
        raise LookupError("读不到 Unity 版本")
    return m.group(0).decode()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True, help="Silksong 安装目录")
    ap.add_argument("--repo", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    args = ap.parse_args()

    data = os.path.join(args.game, "Hollow Knight Silksong_Data")
    UnityPy.config.FALLBACK_UNITY_VERSION = unity_version(data)

    enum = read_enum_values(os.path.join(data, "Managed", "Assembly-CSharp.dll"))
    inv = {v: k for k, v in enum.items()}

    scene_dir = os.path.join(data, "StreamingAssets", "aa", "StandaloneWindows64",
                            "scenes_scenes_scenes")
    bundles = sorted(f for f in os.listdir(scene_dir) if f.endswith(".bundle"))

    result, missing = {}, []
    for i, fn in enumerate(bundles, 1):
        key = fn[:-len(".bundle")]
        try:
            env = UnityPy.load(os.path.join(scene_dir, fn))
            names = {o.path_id: o.read().m_Name for o in env.objects
                     if o.type.name == "GameObject"}
            zone = None
            for o in env.objects:
                if o.type.name != "MonoBehaviour":
                    continue
                d = o.read()
                if not hasattr(d, "mapZone"):
                    continue
                go = getattr(d, "m_GameObject", None)
                if go and names.get(go.m_PathID) == "_SceneManager":
                    zone = inv.get(int(str(getattr(d, "mapZone"))))
                    break
            if zone and zone not in ("NONE", "TEST_AREA"):
                result[key] = zone
            else:
                missing.append(key)
        except Exception as e:
            missing.append(f"{key} ({type(e).__name__})")
        if i % 100 == 0:
            print(f"  {i}/{len(bundles)}", flush=True)

    out = os.path.join(args.repo, "data", "scene_zones.json")
    with open(out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=1, sort_keys=True)
        f.write("\n")

    print(f"写出 {len(result)} 个场景 → {out}")
    print(f"无区域（菜单/过场/副本）：{len(missing)}")


if __name__ == "__main__":
    main()
