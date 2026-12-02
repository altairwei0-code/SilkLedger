#!/usr/bin/env python3
"""
从 quests.bundle 抽取「任务 → 奖励物品」，生成 data/quest_rewards.json。

任务奖励在 quests.bundle 里只是个 PPtr（rewardItem），目标对象在
toolitems / collectables 里，必须把几个 bundle 一起加载才能解析出名字。
没接上的任务（奖励是钱或图标而非物品）不会写进结果。

依赖：pip install UnityPy
"""
import argparse
import json
import logging
import os
import re
import warnings

import UnityPy
import UnityPy.config

warnings.filterwarnings("ignore")
logging.disable(logging.CRITICAL)


def unity_version(data_dir):
    """Unity 版本串。app.info 只有厂商/游戏名，版本来在 globalgamemanagers 头部。"""
    head = open(os.path.join(data_dir, "globalgamemanagers"), "rb").read(256)
    m = re.search(rb"\d{4}\.\d+\.\d+[a-z]\d+", head)
    if not m:
        raise LookupError("读不到 Unity 版本")
    return m.group(0).decode()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True)
    ap.add_argument("--repo", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    args = ap.parse_args()

    data = os.path.join(args.game, "Hollow Knight Silksong_Data")
    UnityPy.config.FALLBACK_UNITY_VERSION = unity_version(data)

    assets = os.path.join(data, "StreamingAssets", "aa", "StandaloneWindows64",
                          "dataassets_assets_assets", "dataassets")
    paths = [os.path.join(assets, "questsystem", "quests.bundle")]
    for sub in ("tools", "collectables"):
        d = os.path.join(assets, sub)
        if os.path.isdir(d):
            paths += [os.path.join(d, f) for f in sorted(os.listdir(d))]

    env = UnityPy.load(*paths)

    out = {}
    for o in env.objects:
        if o.type.name != "MonoBehaviour":
            continue
        d = o.read()
        name = str(getattr(d, "m_Name", "") or "")
        if not name:
            continue
        ptr = getattr(d, "rewardItem", None)
        if ptr is None or not getattr(ptr, "m_PathID", 0):
            continue
        try:
            item = str(getattr(ptr.read(), "m_Name", "") or "")
        except Exception:
            continue
        if item and item != "Money Reward":
            out.setdefault(name, item)

    path = os.path.join(args.repo, "data", "quest_rewards.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1, sort_keys=True)
        f.write("\n")
    print(f"写出 {len(out)} 条任务奖励 → {path}")


if __name__ == "__main__":
    main()
