#!/usr/bin/env python3
"""
从 Completionist Map 的数据集 + 游戏 assetbundle 生成 data/pins.json。

数据来源（都不进仓库，需要时按 HANDOFF.md 重新下载）：
  CMAP_DIR/        Yoraiz0r-Completionist_Map 1.0.3 解包目录
    item_locations.json   场景里的拾取
    shops.json            商店货架
    item_fsm_actions.json FSM 直接发物品 / 解锁工具
    quest_actions.json    任务奖励
    playmakers.json       PlayerData 开关（能力 / 剧情旗标）
  data/scene_zones.json   场景 → MapZone（由 extract_scene_zones.py 生成）

用法：
  python3 tools/build_pins.py --cmap /tmp/ssmod/cmap/CompletionistMap \
                              --snapshot /mnt/d/.../BepInEx/config/SilkLedger/snapshot.json

每条 pin 带 src 字段，说明位置是从哪来的：
  pickup  场景里的可拾取物
  shop    商店货架上买到
  grant   NPC / FSM 直接给
  quest   任务奖励
  ability 能力类工具（学习地点）

没有位置数据的工具写进 data/pins_unlocated.json，不静默丢弃。
"""
import argparse
import json
import os
import sys

# src 的优先级：越靠前越可信
SRC_PRIORITY = {"pickup": 0, "grant": 1, "quest": 2, "ability": 3, "shop": 4}

# 同一个物品有多个获取点时，指定用哪一个（默认取最靠上的那个）。
# 装订点要求稳定：换别的数据源重建时坐标不该乱跳。
SCENE_PREFERENCE = {
    "Shakra Ring": "Shadow_24",      # 制图师大师，最终任务的奖励
    "Pinstress Tool": "Room_Pinstress",  # 针娘子本体所在房间
    "Longneedle": "Room_Huntress",   # 女猎手任务奖励
    "Poison Pouch": "Room_Witch",    # 木巫女「壳花」任务奖励
    "Lifeblood Syringe": "Crawl_08",  # 蓝色学者「蓝色蛆虫」任务奖励
    "Compass": "Bonetown",           # 制图师在骨镇就有常驻摊位
}


def norm(s):
    return "".join(c.lower() for c in (s or "") if c.isalnum())


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def local_pos(hierarchy):
    """取层级里第一个 Transform 的局部坐标。"""
    try:
        p = hierarchy["Transforms"][0]["LocalPosition"]
        return round(float(p["X"]), 2), round(float(p["Y"]), 2)
    except (KeyError, IndexError, TypeError, ValueError):
        return 0.0, 0.0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cmap", required=True, help="Completionist Map 解包目录")
    ap.add_argument("--snapshot", help="snapshot.json，用来对齐运行时 65 个工具 ID")
    ap.add_argument("--repo", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    args = ap.parse_args()

    repo = args.repo
    scene_zones = load(os.path.join(repo, "data", "scene_zones.json"))

    # ---- 运行时全集：优先用 snapshot，退而用 assetbundle 导出的 toolitems ----
    tool_names = []
    if args.snapshot and os.path.exists(args.snapshot):
        snap = load(args.snapshot)
        tool_names = [t["id"] for t in snap["tools"]["items"]]
    else:
        ti = os.path.join("/tmp", "toolitems.json")
        if os.path.exists(ti):
            tool_names = [r["name"] for r in load(ti)]
    if not tool_names:
        sys.exit("需要 snapshot.json 或 /tmp/toolitems.json 才能对齐工具全集")

    # ---- 证据收集：itemId -> 候选位置 ----
    cand = {}

    def add(item, kind, scene, xy, src, note=""):
        if not item or not scene:
            return
        zone = scene_zones.get(scene.lower())
        if not zone:
            return
        cand.setdefault(item, []).append({
            "id": item, "kind": kind, "scene": scene, "zone": zone,
            "x": xy[0], "y": xy[1], "src": src, "note": note,
        })

    for e in load(os.path.join(args.cmap, "item_locations.json")):
        add(e["ItemId"], "Collectable", e["Hierarchy"]["CleanScenePath"],
            local_pos(e["Hierarchy"]), "pickup")

    for shop in load(os.path.join(args.cmap, "shops.json")):
        scene = shop["Hierarchy"]["CleanScenePath"]
        xy = local_pos(shop["Hierarchy"])
        for it in shop["Items"]:
            add(it["SavedItemId"], "Tool", scene, xy, "shop", shop["Id"])

    for e in load(os.path.join(args.cmap, "item_fsm_actions.json")):
        if e["ActionName"] not in ("SavedItemGet", "SavedItemGetV2",
                                   "SetToolUnlocked", "DialogueYesNoItemV3"):
            continue
        add(e["SavedItemId"], "Tool", e["Hierarchy"]["CleanScenePath"],
            local_pos(e["Hierarchy"]), "grant", e["GoName"])

    # 能力类工具：PlayerData 里的 hasXxx 开关在哪被点亮
    ability_fields = {
        "hasParry": "Parry",
        "hasSilkBomb": "Silk Bomb",
        "hasSilkBossNeedle": "Silk Boss Needle",
        "hasThreadSphere": "Thread Sphere",
        "hasSilkCharge": "Silk Charge",
        "hasNeedleThrow": "Silk Spear",
    }
    for e in load(os.path.join(args.cmap, "playmakers.json")):
        item = ability_fields.get(e.get("DataKey"))
        if not item or str(e.get("DataValue")) != "true":
            continue
        add(item, "Tool", e["Hierarchy"]["CleanScenePath"],
            local_pos(e["Hierarchy"]), "ability", e["gameObjectName"])

    # 任务奖励：只有任务名和物品名对得上时才认
    quest_items = {}
    qr_path = os.path.join(repo, "data", "quest_rewards.json")
    if os.path.exists(qr_path):
        quest_items = {q: it for q, it in load(qr_path).items()}
    for e in load(os.path.join(args.cmap, "quest_actions.json")):
        if e["ActionName"] not in ("GetQuestReward", "GetQuestRewardV2"):
            continue
        item = quest_items.get(e["QuestObjectId"])
        if not item:
            continue
        add(item, "Tool", e["Hierarchy"]["CleanScenePath"],
            local_pos(e["Hierarchy"]), "quest", e["QuestObjectId"])

    # ---- 已有的 pins 保留（带真实坐标的地图针），但要按 (id, zone) 去重 ----
    existing = load(os.path.join(repo, "data", "pins.json"))
    pinned = {}
    rezoned = []
    for p in existing:
        # 区域一律以场景表为准：模块里「当前区域」用的是游戏自己的
        # GetMapZoneFromSceneName，两边不一致的话进度会对不上。
        true_zone = scene_zones.get(p["scene"].lower())
        if true_zone and true_zone != p["zone"]:
            rezoned.append((p["id"], p["scene"], p["zone"], true_zone))
            p["zone"] = true_zone
        key = (norm(p["id"]), p["zone"])
        if key not in pinned:
            p.setdefault("src", "pickup")
            pinned[key] = p

    # ---- 为缺位置的工具补条目 ----
    added, unlocated = [], []
    for name in tool_names:
        n = norm(name)
        if any(k[0] == n for k in pinned):
            continue
        opts = cand.get(name) or [c for k, v in cand.items() if norm(k) == n for c in v]
        if not opts:
            unlocated.append(name)
            continue
        pref = SCENE_PREFERENCE.get(name)
        if pref:
            preferred = [c for c in opts if c["scene"].lower() == pref.lower()]
            if preferred:
                opts = preferred
        opts.sort(key=lambda c: (SRC_PRIORITY.get(c["src"], 9), -abs(c["x"]) - abs(c["y"])))
        best = opts[0]
        pinned[(n, best["zone"])] = {
            "id": name, "kind": "Tool", "scene": best["scene"], "zone": best["zone"],
            "x": best["x"], "y": best["y"], "src": best["src"],
            "hint": best["note"],
        }
        added.append((name, best["zone"], best["scene"], best["src"], best["note"]))

    # ---- 排序输出：按区域再按名字，方便人读 diff ----
    rows = sorted(pinned.values(), key=lambda p: (p["zone"], norm(p["id"])))
    with open(os.path.join(repo, "data", "pins.json"), "w", encoding="utf-8") as f:
        json.dump(rows, f, ensure_ascii=False, indent=1)
        f.write("\n")

    with open(os.path.join(repo, "data", "pins_unlocated.json"), "w", encoding="utf-8") as f:
        json.dump(sorted(unlocated), f, ensure_ascii=False, indent=1)
        f.write("\n")

    covered = sum(1 for t in tool_names if any(norm(p["id"]) == norm(t) for p in rows))
    print(f"工具覆盖 {covered}/{len(tool_names)}，缺 {len(unlocated)}")
    print(f"pins 共 {len(rows)} 条（原 {len(existing)} 条，新增 {len(added)}）")
    if rezoned:
        print(f"按场景表修正区域 {len(rezoned)} 条：")
        for r in rezoned:
            print(f"  ~ {r[0]:<24} {r[1]:<22} {r[2]} → {r[3]}")
    for a in added:
        print(f"  + {a[0]:<20} {a[1]:<18} {a[2]:<24} {a[3]:<8} {a[4]}")
    if unlocated:
        print("无位置数据：", ", ".join(unlocated))


if __name__ == "__main__":
    main()
