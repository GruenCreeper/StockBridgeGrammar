# 完整工作流 / Complete workflow — 1.6.0

本例自动建立 **Recognize → Section Check → Addnode → Visualize Diagrams / Visualize Stock**，演示库存分配、图更新及荷载均分。无需手动选择 Rhino 曲线。坐标与库存采用米，力采用 kN。

## 运行与预期结果

1. 安装插件，在空白 Grasshopper 文档中添加 GhPython 或 Rhino 8 Python 3 组件。
2. 添加名为 **Run** 的 Boolean 输入，粘贴 [build_workflow_canvas.py](build_workflow_canvas.py)。
3. 将 Run=True 一次，待示例出现后设回 False。
4. 查看 Apply 的 Report、History、LoadPts、Loads，以及两种视图。

| 项目 | 输入 / 预期结果 |
| --- | --- |
| 初始几何 | A=(0,0,0)、B=(2,0,0)、C=(0,2,0) 组成三角形；3 节点、3 杆 |
| 初始库存 | 三角形占用 3 件底边材料；另有 3 件 2 m 材料 |
| 搜索 | Addnode，锚点 A/B/C，P=(1,1,√2)，Radius=0.5 |
| 更新几何 | 4 节点、6 杆；实际新节点位置受库存排序和 Radius 限制，不必等于 P |
| Average=True | 两个向下 6 kN 荷载变为三个向下 4 kN 荷载，总和仍为向下 12 kN |
| Average=False | 保留两个向下 6 kN 荷载，新增节点不自动受荷 |
| 受力状态 | 未提供 Fix 和杆件内力；采用 Stock only，Section Check 显示 noForce |

用同一级 Apply 的 **Nodes / NodeIDs** 检查位置，用 Visualize Stock 的记录检查裁切区间。此画布采用手动 Addnode，不依赖 Section Check 的建议。它没有生成 VGS 求解器或设定实际支座条件。

## Apply 端口

索引从 0 开始。

| 输入索引 | 名称 / 昵称 | 内容 |
| --- | --- | --- |
| 0 | Graph / G | 当前图 |
| 1 | Stock / S | 完整共享库存 |
| 2 | Rule | 一条规则 |
| 3 | EdgeID | 目标边；Splitedge 要求一条 |
| 4 | NodeIDs | Addnode 的三个已有锚点，或 Splitedge 折点要连接的节点 |
| 5 | P | 搜索中心 |
| 6 | Radius | 接 P 时默认 0.5；0 只测试中心，正值在球内搜索 |
| 7 | Average | Boolean Toggle，控制是否将新增主节点纳入荷载均分 |

右键 **Show advanced Params** 显示索引 8 的 Params。原长模式可填 `{"allowCutting":false}`。P 不能接 JSON，外部锚点须先成为图节点再用其 NodeIDs。三个锚点合成一组；多个规则输入不会依次执行，要串联不同 Apply 并传递更新图。

| 输出索引 | 名称 / 昵称 | 内容 |
| --- | --- | --- |
| 0 | Graph / G | 更新图；接视图、下一次 Apply 或重新分析时的 Recognize.G0 |
| 1 | Edges | 完整杆件线 |
| 2 | Nodes | 完整节点位置 |
| 3 | LoadPts | 外荷载作用点 |
| 4 | Loads | 对应的外荷载向量；未知值为空 |
| 5 | ms | 操作耗时 |
| 6 | History | 累计成功操作 |
| 7 | Report | Applied / No change / Rejected、诊断与参数 |
| 8 | EdgeIDs | 与 Edges 同序的 ID |
| 9 | NodeIDs | 与 Nodes 同序的 ID |

输入图有效时，无操作或规则拒绝仍透传完整几何、荷载与历史，不追加成功记录。

## Recognize 与 Section Check

| 输入索引 | 昵称 | 内容 |
| --- | --- | --- |
| 0 | EdgeLn | 杆件线 |
| 1 | Tol | 节点合并、几何匹配容差 |
| 2 | S | 支座点，与 Fix 同序 |
| 3 | EdgeMag | 与杆件线同序的有符号轴力；拉正、压负 |
| 4 | EdgeID | 可选边 ID，与杆件线同序 |
| 5 | LP | 外荷载作用点；LV 为原始荷载线时可省略 |
| 6 | LV | 原始荷载线，或与 LP 对应的手动荷载向量 |
| 7 | G0 | 重新分析前的最新图 |
| 8 | Fix | 支座锁定的世界轴平移方向，每个支座一项 |

Recognize 输出依次为 **N、M、L、J、R、W**，对应节点、杆件文字、杆件线、Graph JSON、Report 和 Warnings。

将 **Recognize.J → Check.G → Check.G2 → Apply.G**。同一库存接 Check.S、Apply.S、Visualize Stock.S。执行一条建议可连接 **Check.G2/Nr/Nt → Apply.G/Rule/EdgeID**，再补足该规则需要的 NodeIDs/P；建议不保证一定可行。

要启用 Force first，提供真实支座点、按相同顺序的 Fix 轴代码，以及完整节点外荷载。每个支座须在 Tol 内唯一匹配已有节点。候选按应力、屈曲、全桥轴向应变能及库存使用排序；具体条件、默认材料属性和诊断含义见[中文指南](../../使用说明_中文.md#支座约束与候选排序)或[English guide](../../README_UserGuide_EN.md#support-restraints-and-candidate-ranking)。

## 直接读取 VGS 外荷载

使用 **Evaluate Equilibrium.Model → Extract Form Diagram.F**，保留施加荷载与支座反力的区别。Evaluate.ExtForce 包含两者，经 Assemble Form Diagram 重组后再提取可能把反力带入荷载列表。

| VGS 输出 | Recognize 输入 |
| --- | --- |
| ExtForceLn | LV |
| ExtForceAppPt | LP；可省略并采用各线 From 点 |

插件按 `To − From` 得到 kN 向量，不归一化、不额外缩放。例如 (0,0,0) → (0,0,-6) 表示向下 6 kN。若提供 LP，必须与线起点同序、等量且在 Tol 内重合。手动向量输入需要对应 LP。整组 LV 须统一为线或向量；空项、混合类型、无效坐标和不匹配的数据会被拒绝。手动反转的线不会自动重定向。

依据 [VGS Extract Form Diagram 源码](https://github.com/computational-structural-design/VGS/blob/7b3de7f5e1db1a7f4a36e5b6d9b5820385a890ae/Source%20code/3DGS_Main/3.Components/38_Extract%20Form%20Diagram.cs#L94-L113)，作用点取荷载线 From；[荷载线构造](https://github.com/computational-structural-design/VGS/blob/7b3de7f5e1db1a7f4a36e5b6d9b5820385a890ae/Source%20code/3DGS_Main/1.Modelling/0.StructureElements.cs#L43-L69)使用作用点与力向量。

## 荷载处理与下一轮分析

Average=True 要求原荷载向量完整且所有非零向量同向，允许精确零向量。均分加入的是主新节点或主折点，辅助支座或锚点不自动受荷。Average=False 保留原荷载。

混合或相反方向会使 Average unavailable。在 Stock only 模式下，原荷载集合被保留，几何仍可能改变；Force first 在请求的均分不能完成时拒绝操作。未知向量不会被当成零。总向量和为零也不表示结构无荷载；请在 VGS 原模型中核对荷载与反力。

改形、改料或改荷载后，用**同一级 Apply 的 Edges、LoadPts、Loads** 重新分析。LoadPts → VGS Loads.Pt，Loads → Loads.Vec，保留实际支座条件。求解后将最新 Apply.G 接新 Recognize.G0，再导入完整的新杆件线和轴力后检查。LP/LV 省略时保留 G0 荷载。不要直接环接同一组组件。

## English quick start

Run the builder once on a blank canvas. It creates a triangle, reserved base stock, three available 2 m pieces, two downward 6 kN loads, and an Addnode operation. Expect **4 nodes and 6 members**. With Average=True, the updated load set has three downward 4 kN vectors; with False, it retains the two original loads.

This is a **Stock only** example with no assumed restraints or member-force analysis. P is a search centre, so cutting-mode optimisation may choose another position within Radius. Read Nodes/NodeIDs and the stock ledger for actual results.

For force-mode ranking, supply actual supports at Recognize.S, matching locked-axis codes at Fix, and complete node loads at LP/LV. Reanalyse the updated edges and loads, then import the full result with the latest graph at Recognize.G0. See the [user guide](../../README_UserGuide_EN.md) for ranking, load validation and modelling limits.
