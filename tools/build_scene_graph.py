#!/usr/bin/env python3
"""
从 Completionist Map 的 transition_points.json 生成 data/scene_graph.json。

数据来源（不进仓库，需要时按 HANDOFF.md 重新下载 Yoraiz0r-Completionist_Map 1.0.3）：
  CMAP_DIR/transition_points.json   场景之间的门 / 过渡点，1597 条左右
    每条形如 {"GameObjectName": "top1", "TargetScene": "Under_23",
              "EntryPoint": "bot1", "Hierarchy": {"CleanScenePath": "Wisp_09", ...}}
    CleanScenePath 是源场景，TargetScene 是目标场景。

输出：
  data/scene_graph.json   {"Scene_A": ["Scene_B", "Scene_C"], ...}
                          邻居去重并排序；没有任何边的场景保留空列表（孤立场景）

用法：
  python3 tools/build_scene_graph.py --cmap /tmp/ssmod/cmap/CompletionistMap

关于脏数据：
  TargetScene 里混着占位串，例如 " (Load Scene)"、"(Memory Scene)"、"[dynamic]"、
  "Bone_05 (To Scene)"、空字符串，还有个 "Demo Start"/"Demo End" 不是真实场景。
  处理办法是先去掉结尾的括号注释再按场景名正则校验；"Demo End" 这类没有括号但
  也过不了正则（含空格），同样会被丢掉。丢掉的数量会打印出来，不静默吞掉。

关于连通性：
  门是无向的——能走过去就能走回来，所以每条边双向记录。
  Dust_Maze_* 那几个场景的目标全是 "[dynamic]"（游戏里动态拼接的场景名），
  数据里读不出来，它们会显示成孤立场景，这是数据源的限制，不是读错了。
"""
import argparse
import json
import os
import re
import sys
from collections import defaultdict, deque

# 真实场景名：字母开头，只含字母数字下划线，可带点分层（如 Assets 里的路径片段）
SCENE_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*$")

# 结尾的括号注释，如 "Bone_05 (To Scene)"、"(Memory Scene)"
PLACEHOLDER_SUFFIX_RE = re.compile(r"\s*\([^()]*\)\s*$")


def clean_scene(raw):
    """把 TargetScene / CleanScenePath 洗成裸场景名；不是真实场景名就返回 None。"""
    if not isinstance(raw, str):
        return None
    s = PLACEHOLDER_SUFFIX_RE.sub("", raw.strip()).strip()
    if not s or s.startswith("["):          # "[dynamic]" 这类占位串
        return None
    if not SCENE_RE.match(s):
        return None
    return s


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def components(nodes, adj):
    """按邻接表切连通分量，返回按大小降序的分量列表。"""
    seen = set()
    comps = []
    for start in sorted(nodes):
        if start in seen:
            continue
        seen.add(start)
        queue = deque([start])
        comp = []
        while queue:
            cur = queue.popleft()
            comp.append(cur)
            for nxt in adj.get(cur, ()):
                if nxt not in seen:
                    seen.add(nxt)
                    queue.append(nxt)
        comps.append(sorted(comp))
    comps.sort(key=len, reverse=True)
    return comps


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cmap", default="/tmp/ssmod/cmap/CompletionistMap",
                    help="Completionist Map 解包目录（里面要有 transition_points.json）")
    ap.add_argument("--repo", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                    help="仓库根目录，默认是本脚本的上一级")
    args = ap.parse_args()

    src_path = os.path.join(args.cmap, "transition_points.json")
    if not os.path.exists(src_path):
        sys.exit(f"找不到 {src_path}\n"
                 f"解包目录可能被清理了，按 HANDOFF.md 重新下载 "
                 f"Yoraiz0r-Completionist_Map 1.0.3 再解包。")

    rows = load(src_path)

    adj = defaultdict(set)      # 场景 -> 邻居集合
    nodes = set()               # 所有合法场景（含孤立）
    dropped = defaultdict(int)  # 被丢掉的脏 TargetScene -> 次数
    bad_src = defaultdict(int)  # 源场景名不合法 -> 次数
    self_loops = 0

    for e in rows:
        hierarchy = e.get("Hierarchy") or {}
        src_raw = hierarchy.get("CleanScenePath")
        dst_raw = e.get("TargetScene")

        src = clean_scene(src_raw)
        if not src:
            bad_src[str(src_raw)] += 1
            continue
        nodes.add(src)

        dst = clean_scene(dst_raw)
        if not dst:
            dropped[str(dst_raw)] += 1
            continue
        nodes.add(dst)

        if src == dst:          # 同一场景内部的门，对寻路没用
            self_loops += 1
            continue

        # 门是无向的
        adj[src].add(dst)
        adj[dst].add(src)

    # 输出：每个场景都出现（孤立场景给空列表），邻居按小写排序，同一大小写再按原名
    graph = {
        scene: sorted(adj.get(scene, ()), key=lambda s: (s.lower(), s))
        for scene in sorted(nodes, key=lambda s: (s.lower(), s))
    }

    comps = components(nodes, adj)
    edge_count = sum(len(v) for v in adj.values()) // 2
    isolated = [s for s in graph if not graph[s]]
    largest = len(comps[0]) if comps else 0

    out_dir = os.path.join(args.repo, "data")
    os.makedirs(out_dir, exist_ok=True)
    out_path = os.path.join(out_dir, "scene_graph.json")
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(graph, f, ensure_ascii=False, indent=1)
        f.write("\n")

    # ---- 统计 ----
    print(f"读入过渡点 {len(rows)} 条 → 写出 {os.path.relpath(out_path, args.repo)}")
    print(f"场景数 {len(graph)}，边数 {edge_count}，孤立场景数 {len(isolated)}")
    print(f"最大连通分量 {largest} 个场景；连通分量共 {len(comps)} 个")
    if len(comps) > 1:
        others = "，".join(str(len(c)) for c in comps[1:])
        print(f"其余分量大小：{others}")
    if isolated:
        print("孤立场景：", ", ".join(isolated))

    if dropped:
        total = sum(dropped.values())
        print(f"丢弃脏 TargetScene {total} 条（{len(dropped)} 种）：")
        for name, n in sorted(dropped.items(), key=lambda kv: -kv[1]):
            print(f"  - {name!r} × {n}")
    if bad_src:
        total = sum(bad_src.values())
        print(f"丢弃源场景名不合法 {total} 条：")
        for name, n in sorted(bad_src.items(), key=lambda kv: -kv[1]):
            print(f"  - {name!r} × {n}")
    if self_loops:
        print(f"忽略同场景自环 {self_loops} 条")

    if largest < 300:
        print("⚠️ 最大连通分量小于 300，边很可能读错了，别直接拿去用", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
