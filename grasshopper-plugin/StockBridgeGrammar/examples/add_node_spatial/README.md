# 三锚点原长空间加点 / Original-length Addnode example

本例关闭裁切，以已知三球交点验证原长模式。Addnode 默认允许裁切；本例的 allowCutting=false 保留镜像坐标。坐标和长度采用米。本例的 [graph.json](graph.json) 未指定支座约束方向，以下预期结果适用于 `Stock only` 模式。

## 接线与镜像结果

1. [graph.json](graph.json) → Apply.G，[stock.json](stock.json) → Apply.S。
2. 一条规则 **Addnode** → Rule，三个已有节点 ID **N0,N1,N2** → NodeIDs；EdgeID 留空。
3. P 接 (1,1,2)，Radius=1。右键 **Show advanced Params**，Params 填 `{"allowCutting":false,"minHeight":0.01}`。
4. 读取 G、Edges、Nodes、History 和 Report。把 P 改为 (1,1,-2)，仍从原始 graph.json 输入，比较下方镜像。不要串接第一次结果，因为那三件材料已经占用。

| 检查项 | 上方目标 | 下方目标 |
| --- | --- | --- |
| P | (1,1,2) | (1,1,-2) |
| 预期新点 | (1,1,+√2) | (1,1,-√2) |
| 每根使用长度 | 2 m | 2 m |
| 原长余料 | 0 m | 0 m |
| 库存占用 | 3 件互不重复的 S2#… | 3 件互不重复的 S2#… |

锚点为 (0,0,0)、(2,0,0)、(0,2,0)，原长半径均为 2，交点满足 x=y=1、z²=2。目标到对应交点约 0.586 m，所以默认 Radius=0.5 不够，本例使用 1 m。Radius 始终限制最终位置。

[params_above.json](params_above.json) / [params_below.json](params_below.json) 提供完整参数对象。接入高级 Params 时，同时在 NodeIDs/P 明确提供上表锚点和目标，并设 Radius=1。外部锚点须先纳入 Graph，再使用其 NodeIDs。

## 拒绝检查

- count=2：没有三件可用材料。
- 料长=1：原长三球无交点。
- minHeight=2：镜像高度不足。
- 锚点重复或共线：不能定义所需空间锚平面。
- 失败应保留原图，原因见 Report。

## 主动搜索对照

继续用上面的三个锚点，每次从原始 graph.json 开始。移除高级参数中的 `allowCutting=false`，把原料改为三根 4 m，设 P=(1,1,1.5)。

- Radius=0 时，每根新杆约长 2.062 m，两根合计超过 4 m，所以需要三根原料。
- Radius=0.5 时，球内存在只用两根原料的方案。例如 (1,1,1.25) 距 P 为 0.25 m，每根新杆约长 1.887 m，同一根原料能切出两根杆。此坐标仅作可行示例。由于所有原料均未使用，两根原料的方案中优先选择新料裁切总长度更短的方案，其次才比较离 P 的距离。

在 Apply.Report 的 `Stock search` 中查看 `offset from P` 和 `Occupied pieces (P -> selected)`。对照 Apply.Nodes 与 NodeIDs 确定新节点坐标，并在 Visualize Stock 中核对原料根数和裁切区间。Radius 限制最大移动距离，输入 P 本身不会改变。

## Cutting comparison

Leave cutting enabled, set P=(1,1,0.5) and use Radius=0 to fix each bar at 1.5 m. With 2 m stock, each 1.5 m bar needs its own source and leaves 0.5 m. With 3.5 m stock, two bars can share one source (0–1.5 m and 1.5–3 m), leaving 0.5 m; the third bar uses a second source. Adequate offcuts remain available for later cuts.

For the strict mirror check, use Rule=Addnode, NodeIDs=N0,N1,N2, P=(1,1,±2), Radius=1 and advanced allowCutting=false. Expected nodes are (1,1,±√2), each with three full-length 2 m braces. Read History and Report for actual allocations and diagnostics. See the [user guide](../../README_UserGuide_EN.md) for force-mode screening and re-analysis.
