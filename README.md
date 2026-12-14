# BRIGHT VISION · 崛亮视觉

[English](README.en.md) · [更新日志](CHANGELOG.md)

BRIGHT VISION 是面向建筑与工程交付的开源社区 BIM 工具集，包含 **Revit 导出与计量插件（BV）** 与 **独立本地 BIM 查看器**。模型作者可在 Revit 中导出离线模型包（BV ZIP），接收方无需安装 Revit 即可在桌面端或浏览器查看三维模型、核对属性、筛选剖切、检查交付缺项及导出原始量表；查看器也可直接打开标准 IFC2x3 / IFC4 文件（不能直接读取 RVT 源文件）。

- **在线工作台**　[打开自己的 IFC 或 BV ZIP](https://bim-ai.netlify.app/workbench) · [体验幼儿园和 Copilot](https://bim-ai.netlify.app/workbench?demo=kindergarten&tool=copilot) · [下载独立浏览器 Viewer](https://github.com/queqideliang/bright-vision/releases)
- **[48 扇门核查实录](https://bim-ai.netlify.app/?lang=zh#engineering)**　在当前网页工作台或用最新源码构建的查看器中打开 BV ZIP，可按 Revit 来源编号查找构件。已发布的桌面安装包尚未更新。
- **[BRIGHT Academy](https://bim-ai.netlify.app/academy)**　BIM 工程交付、智能硬件、物联网、AI 工程应用四条路线，共 21 节中文课。[从设备编号找到 IFC 构件](https://bim-ai.netlify.app/academy?lesson=bim-01) · [课程讨论](https://bim-ai.netlify.app/academy?discuss=all) · [学习记录](https://bim-ai.netlify.app/academy?view=records)
- **学习与演示**　[原版 ESP32 课程与本机论坛](https://bim-ai.netlify.app/learn/index.html) · [客户演示](https://bim-ai.netlify.app/learn/showcase.html)。访客进度保存在当前浏览器。用 BRIGHT 账号登录 Academy 后可同步进度，主动导入本机完成项，并以化名参与其他学员可见的讨论。原论坛帖子始终留在本机。
- **[ESP32-S3 中文互动实验台](https://bim-ai.netlify.app/learn/esp-labs/index.html#/lessons?lang=zh)**　从[第 05 课 LED 实验](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=05#/lessons/02?lang=zh)开始，在浏览器模拟调光、阅读代码，再带着实验链接回原课提问。官网实验台基于 Abderrehmen Gharsallah 的 [esp-labs-web](https://github.com/agharsallah/esp-labs-web) 和 [esp-labs](https://github.com/agharsallah/esp-labs)（MIT）。
- **完整产品说明与使用边界**：[产品说明书（公开版）](PRODUCT_GUIDE.md) · [Revit 插件功能指南](tools/bright-revit-exporter/USER_GUIDE.md)

## 最新版本下载

| 产品组件 | 最新公开预览版本 | 安装包下载 | 发行说明与校验 |
|---|---|---|---|
| **独立 Revit 插件（BV）** | **1.17.0 预发布**，提供原生土建及机电算量、明细表和 PDF | [BV-1.17.0-Setup.exe](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-1.17.0-Setup.exe) | [发行说明与 SHA-256](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) |
| **Windows 桌面查看器** | **0.10.1**，内置 BV 1.15.7 插件，149.78 MB | [Bright.Vision-0.10.1-Setup.exe](https://github.com/queqideliang/bright-vision/releases/download/viewer-v0.10.1/Bright.Vision-0.10.1-Setup.exe) | [发行说明与 SHA-256](https://github.com/queqideliang/bright-vision/releases/tag/viewer-v0.10.1) |

在 Revit 内导出 BV ZIP 或 SCV，只需安装独立插件。还要在桌面看模，或希望把已有 BV ZIP 转成 SCV，可直接选择查看器。在安装了 Revit 的电脑上，查看器的“Revit插件 → 安装 / 修复插件”可以为当前 Windows 账户注册随包插件。两个安装包均为开发预览，下载后可使用对应发行页中的 `SHA256SUMS.txt` 核对文件。

## 本地工程量和版本复核

从当前主分支构建查看器后，导出本机 IFC 或 BV ZIP 的量表时，可用 **SHA-256 摘要** 核对源文件版本。IFC 表格还列出构件 GlobalId 和它在整个模型中的唯一性。已发布的安装包和 ZIP 功能以各自发行说明为准。

打开 IFC 或 BV ZIP 后，进入「工程量」，选择来源字段，核对单位、有效构件数与缺失项，再按类别、楼层或构件导出当前范围的 CSV。同一项目的两份 IFC 可以在「版本对比」中选择旧版与新版，按变化筛选并定位到对应版本。工具比较已读取的属性和原始工程量，几何变化另行核查。[操作说明](PRODUCT_GUIDE.md) · [发行附件](https://github.com/queqideliang/bright-vision/releases)

## 既有版本修复与主要功能

## Revit 插件 1.17.0 预发布

[独立安装包与校验值](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) · [免安装 ZIP 转 SCV 工具](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-SCV-Offline-1.17.0.zip)

- 在 **BV → BRIGHT VISION → 模型导出 ZIP / SCV** 选择 BV ZIP、双文件或仅 SCV。双文件保留已完成的 ZIP，便于再次转换。仅 SCV 会在输出文件夹暂存 ZIP，结束后清理，不替换同名 ZIP 或 SCV。
- ZIP 成功、SCV 失败时，完整解压免安装工具，双击 `Bright.Vision.Scv.exe`，选原 BV ZIP 和新的 SCV 文件名。可直接用 Windows x64 本地目录，无需启动 Revit 或另外安装 Node.js。
- 大模型均衡保留可见属性，精细交付保留原网格并读取完整工程参数，快速预览减少曲面细分并关闭贴图。高级设置可调整工程树、实例预分析、曲面、贴图、压缩与容量。仅 SCV 可在本地 SSD 上启用加速暂存，需要额外磁盘空间。
- SCV 保存三维与属性明细。重名参数按 `param_details` 和作用域核对。需要 BV 计量快照、工程树、二维附件时选择 ZIP 或双文件，并勾选对应内容。转换预算按可用内存下调，自动最高 16 GiB。ZIP32 单包及单个未压缩条目均须小于 4 GiB，超限请分视图导出。第三方导入另行验证。

### 历史更新 · Revit 插件 1.15.7

- **恢复离线 SCV 导出。** GitHub 预览版 1.15.6 缺少转换组件。1.15.7 将运行时和转换脚本放在安装包内，可从 1.15.6 直接升级，客户电脑无需单独安装 Node.js。
- **安装首页显示下一步操作。** 只有安装管理器发现阻塞进程时才提示关闭 Revit。提示附带进程编号（PID）和可读取的路径，便于在“任务管理器 → 详细信息”中核对。
- **看模与工程交付。** 默认档采用二进制几何（`bv-geometry-v1`），导出属性面板可见的实例、类型与族参数，保留原始数值精度。需要面板外的工程字段，或需按长度、面积和体积统计时，勾选 **导出完整工程属性与工程量（高级）**。
- **导出前预计耗时区间**：新增预计总时长区间估算，并在独立进度窗口持续反馈已处理构件数、已写字节、阶段状态与超时提示；支持安全检查点取消与失败诊断落盘。
- **网格优化与大容量支持**：默认开启曲面网格优化与坐标／法线／UV 完全一致的顶点复用；“单 ZIP 容量”支持按物理内存自动分档或手动上限，并持续校验磁盘余量。
- **基础数量工作台与报告包**：保留墙、梁、柱、板原始参数量读取、计量层／施工段工程设置（`.bvproject.json`）、单墙几何试算与墙墙交接体积分配，并支持一键导出“数量报告包”ZIP。
- **全 2015–2026 编译矩阵与诊断工具**：覆盖 Revit 2015–2026（`.NET Framework 4.5 / 4.8`、`.NET 8`、`.NET 10`）共 14 个编译目标；安装器提供“保存诊断”帮助排查页签未出现或注册冲突问题。

### Windows 桌面查看器 0.10.1

- **插件安装提示按实际原因显示。** 若需在使用 Revit 的 Windows 账户下完成注册，查看器会提示切换账户。若 Revit 进程占用插件，则显示进程阻断信息。
- **原生打开 IFC2x3 / IFC4 与 BV ZIP**：支持直接解析标准 IFC STEP 文件及新版二进制几何 `bv-geometry-v1` 模型包，大幅减少文本解析耗时。
- **场景加载批次调度优化**：优化大模型场景准备阶段的批次调度，显著降低可操作等待时间，并保留首批预览与取消响应。
- **内置交付审核与整改闭环**：内置 ISO 19650 / Uniclass 2015 / EIR 参考模板与自定义属性规则，支持问题定位、导出整改 CSV 及报告留档。
- **完整交互与离线模型助手**：提供树筛选、属性检查、隔离隐藏、剖切盒、表面两点测距、视点保存、第一／第三人称漫游与飞行模式，以及不联网的本地规则查询助手。

## 快速开始

1. 保存工程并退出 Revit。使用平时打开 Revit 的 Windows 账户运行上表的独立插件安装包，勾选目标年份，点击“安装插件”并重新打开 Revit。
2. 进入 **BV → BRIGHT VISION → 模型导出 ZIP / SCV**，选择三维视图、输出格式与文件夹。
3. 已有 BV ZIP 的接收方可在桌面查看器打开 ZIP，点击 **导出 GLB / SCV**，选择 SCV，核对源模型长度单位，再依次点击 **生成 SCV** 和 **保存 SCV 文件**。只需看模时，直接打开 ZIP 即可。
4. **后续更新**：在 Revit 插件中进入 **BV → BRIGHT VISION → 检查更新**，或在桌面查看器中检查更新。客户端仅通过匿名 HTTPS 访问本官方 GitHub 仓库并核对长度与 SHA-256，不上传任何模型或工程文件。

## 验证范围与已知边界

- **本次验证。** 已在隔离目录验证独立插件首次安装和从 1.15.6 升级。安装后的 Revit 2020 组件将两份已有的 BV ZIP（2,283 与 57,071 个构件）成功转成 SCV，构件身份、类别、三维文件结构和节点映射均通过独立核对。Revit 2015–2026 共 14 个目标已编译，各年份的按钮全流程和 Spatial Construx 云端导入仍待实测。详见[产品说明书](PRODUCT_GUIDE.md)。
- **计量边界**：原始量工作台保留 Revit 原生参数口径；单墙试算与墙体交接仅处理通过几何证明的普通直墙及限定交接体积，未支持项和失败项单列。完整地区清单／定额、模板量、任意异形族及墙梁柱板全专业扣减仍属后续范围。参见 [土建分期路线](tools/bright-revit-exporter/CIVIL_QUANTITY_ROADMAP.md)。
- **数据隐私边界**：本地桌面查看器、Revit 插件以及在公开工作台打开本机文件均在本地设备完成解析，不向外部上传模型或项目资料。

## 开发者构建

开发者请参阅 [插件构建](tools/bright-revit-exporter/BUILDING.md)、[查看器构建](tools/bim-viewer/BUILDING.md)、[安装器说明](tools/bright-revit-installer/README.md) 与 [发布流程](tools/bright-open-source/RELEASE_PLAN.md)。

编译 Revit 插件需自行合法取得对应年份的 Autodesk Revit API 与 .NET 引用程序集；本仓库不附带 Autodesk DLL、厂商软件、客户模型、私有云服务端代码或本机配置。

## 开源许可与署名

Copyright 2026 BRIGHT VISION（崛亮视觉）。本仓库自有社区源码采用 [Apache License 2.0](LICENSE)，使用、修改与分发请保留适用的版权声明及 [NOTICE](NOTICE)；第三方组件保留各自许可，详见 [第三方通知](THIRD-PARTY-NOTICES.md)。另请参阅 [品牌说明](BRANDING.md)、[社区与服务边界](COMMUNITY-AND-SERVICES.md)、[参与开发](CONTRIBUTING.md) 及 [安全说明](SECURITY.md)。
