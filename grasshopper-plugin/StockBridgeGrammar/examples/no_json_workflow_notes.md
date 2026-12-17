# 不手写 JSON 的工作流 — 1.6.0

Stock Item 创建材料条目，多个条目接 Stock Inventory Builder，形成共享库存。坐标和库存采用米，力采用 kN，材料应力与弹性模量采用 kPa。

1. 曲线 / VGS 杆线 → Recognize.EdgeLn，对应有符号轴力 → EdgeMag；外荷载点、向量或原始荷载线 → LP/LV。
2. Recognize.J → Section Check.G，完整库存 → Check.S、Apply.S、Visualize Stock.S。
3. Check.G2 → Apply.G，一条 Addnode 或 Splitedge → Apply.Rule。
4. Addnode 的三个已有锚点 ID 合成一组接 NodeIDs。Splitedge 的目标边接 EdgeID，折点连接节点接 NodeIDs。搜索中心接 P。
5. 设置 Radius，将 Boolean Toggle 接 Average。True 在原荷载完整且非零向量同向时，加入主新增节点并均分原总外力；False 保留原荷载，新节点不自动受荷。
6. 查看 Report 与 History，Apply.G 接两种视图或下一次 Apply。改形后用同一级 Edges、LoadPts、Loads 重新分析，再将最新图接 Recognize.G0 导入完整结果。

Target Picker.T 输出已有目标 ID：边接 EdgeID，节点接 NodeIDs；Tp 输出点坐标，可接 P。ID 区分大小写。外部锚点须先成为 Graph 节点。

Addnode 默认允许裁切；一根物料可以提供多段互不重叠的连续材料，分配图记录来源编号、起点和长度。minHeight 默认为 0.01 m。Radius=0 固定搜索中心，正值在球内搜索。配料成功不保证节点一定离开 P。

启用 Force first 时，提供 Recognize.S 支座点和同序 Fix 约束方向，并输入完整节点外荷载、排除反力。没有约束方向时采用 Stock only。排序、自动搜索中心及均分拒绝条件见[主指南](../使用说明_中文.md)。

特殊参数通过右键 **Show advanced Params** 显示。Rule Params Builder 的 P 输出接 Apply.Params；其 R/Def/Fc/X 分别为规则、默认参数开关、Fan Count、额外 JSON。Def=true 忽略 Fc/X，Fan Count 用于 fanOutLoadPath。Apply.P 仍是点输入。

[完整接线表与可运行示例](workflow/README.md)提供端口索引和预期结果。Section Check.G2/Nr/Nt → Apply.G/Rule/EdgeID 只代表一条建议，仍需补足锚点和位置；逐杆建议列表不会自动依次执行。
