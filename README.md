# BRIGHT VISION · 崛亮视觉

BRIGHT VISION 是面向建筑与工程交付的开源社区 BIM 工具集，包含 **Revit 导出与计量插件（BV）** 与 **独立本地 BIM 查看器**。模型作者可在 Revit 中导出离线模型包（BV ZIP），接收方无需安装 Revit 即可在桌面端或浏览器查看三维模型、核对属性、筛选剖切、检查交付缺项及导出原始量表；查看器也可直接打开标准 IFC2x3 / IFC4 文件（不能直接读取 RVT 源文件）。

- **在线公开工作台（免登录体验）**：[https://bim-ai.netlify.app/workbench](https://bim-ai.netlify.app/workbench) · [审核示例模型](https://bim-ai.netlify.app/workbench?demo=1&tool=review)
- **完整产品说明与使用边界**：[产品说明书（公开版）](PRODUCT_GUIDE.md) · [Revit 插件功能指南](tools/bright-revit-exporter/USER_GUIDE.md)

## 最新版本下载

| 产品组件 | 最新公开预览版本 | 安装包下载 | 发行说明与校验 |
|---|---|---|---|
| **独立 Revit 插件（BV）** | **1.15.6**（支持 Revit 2015–2026 共 14 个编译目标） | [BV-1.15.6-Setup.exe](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.15.6/BV-1.15.6-Setup.exe) | [revit-v1.15.6 发行说明与 SHA-256](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.15.6) |
| **Windows 桌面查看器** | **0.10.0**（独立查看器，内嵌 BV 1.15.5 组件） | [Bright.Vision-0.10.0-Setup.exe](https://github.com/queqideliang/bright-vision/releases/download/viewer-v0.10.0/Bright.Vision-0.10.0-Setup.exe) | [viewer-v0.10.0 发行说明与 SHA-256](https://github.com/queqideliang/bright-vision/releases/tag/viewer-v0.10.0) |

> **版本与升级说明**
> - 如需最新独立 Revit 插件，请直接下载轻量安装包 `BV-1.15.6-Setup.exe`（约 4.5 MB）；如同时需要桌面查看器，建议先装查看器 `0.10.0`，再装独立插件 `1.15.6`。
> - 安装器内置**防降级保护**：当本机已安装版本高于或等于安装包版本时，不会执行降级覆盖。若此前安装了旧版本（如 1.11 / 1.14 / 1.15.4 / 1.15.5），请保存并退出全部 Revit 进程后运行 `BV-1.15.6-Setup.exe` 即可平滑升级。
> - **进程检测优化（1.15.6 新增）**：自动排除其他 Windows 会话及非 Autodesk 同名进程，拦截时直接显示具体进程 PID 与路径；如确认已关闭 Revit 仍遇到后台残留拦截，可勾选界面上的 **“忽略后台 Revit 检测”** 后重试安装（底层原子写入与失败回滚仍完整生效）。
> - 当前版本为未签名开发预览（`preview` 渠道）。下载完成后请核对 `SHA256SUMS.txt`；SHA-256 校验用于完整性核对，不代替发布者代码签名。

## 本次更新亮点（1.15.6 / 0.10.0）

### Revit 插件 1.15.6
- **安装器后台进程精准识别与兜底选项（1.15.6 修复）**：修复部分电脑关机重启后仍被误报“请先关闭 Revit 窗口”导致无法安装的问题——自动忽略其他会话与非 Autodesk 同名 `Revit.exe` 进程，拦截时直接展示具体进程 PID／窗口状态／路径，并提供显式的 **“忽略后台 Revit 检测”** 勾选兜底。
- **双档导出模式（默认更快看模）**：导出窗口默认勾选 **二进制几何（`bv-geometry-v1`）**，并默认导出 Revit 属性面板可见的实例、类型与族参数（保留原始数值精度）；需要核对面板外全部工程字段或按长度／面积／体积统计时，可勾选 **导出完整工程属性与工程量（高级）**。
- **导出前预计耗时区间**：新增预计总时长区间估算，并在独立进度窗口持续反馈已处理构件数、已写字节、阶段状态与超时提示；支持安全检查点取消与失败诊断落盘。
- **网格优化与大容量支持**：默认开启曲面网格优化与坐标／法线／UV 完全一致的顶点复用；“单 ZIP 容量”支持按物理内存自动分档或手动上限，并持续校验磁盘余量。
- **基础数量工作台与报告包**：保留墙、梁、柱、板原始参数量读取、计量层／施工段工程设置（`.bvproject.json`）、单墙几何试算与墙墙交接体积分配，并支持一键导出“数量报告包”ZIP。
- **全 2015–2026 编译矩阵与诊断工具**：覆盖 Revit 2015–2026（`.NET Framework 4.5 / 4.8`、`.NET 8`、`.NET 10`）共 14 个编译目标；安装器提供“保存诊断”帮助排查页签未出现或注册冲突问题。
- **关于 SCV 转换组件**：GitHub 轻量插件包专注 BV ZIP 导出与土建计量（保持安装包 < 100 MiB 以兼容所有旧版插件内“检查更新”客户端），不含独立的 Node.js 离线 SCV 转换运行时；如需导出 GLB / VIM 等格式，可直接使用配套查看器转换。

### 桌面与网页查看器 0.10.0
- **原生打开 IFC2x3 / IFC4 与 BV ZIP**：支持直接解析标准 IFC STEP 文件及新版二进制几何 `bv-geometry-v1` 模型包，大幅减少文本解析耗时。
- **场景加载批次调度优化**：优化大模型场景准备阶段的批次调度，显著降低可操作等待时间，并保留首批预览与取消响应。
- **内置交付审核与整改闭环**：内置 ISO 19650 / Uniclass 2015 / EIR 参考模板与自定义属性规则，支持问题定位、导出整改 CSV 及报告留档。
- **完整交互与离线模型助手**：提供树筛选、属性检查、隔离隐藏、剖切盒、表面两点测距、视点保存、第一／第三人称漫游与飞行模式，以及不联网的本地规则查询助手。

## 快速开始

1. **安装或升级插件**：保存工程并完全关闭所有 Revit 进程，运行 `BV-1.15.6-Setup.exe`，勾选检测到的 Revit 年份完成安装，重新启动 Revit。
2. **导出模型包**：在 Revit 中进入 **BV → BRIGHT VISION → 本地导出 模型 ZIP**（若自定义页签达上限，入口自动位于 **附加模块 / Add-Ins → BRIGHT VISION**），选择非模板三维视图与保存目录后导出。
3. **查看与核对**：在完成窗口直接点击“打开模型”，或将生成的 `.zip` 交给接收方，在桌面查看器 `0.10.0` 或[在线工作台](https://bim-ai.netlify.app/workbench)打开查看与审核。
4. **后续更新**：在 Revit 插件中进入 **BV → BRIGHT VISION → 检查更新**，或在桌面查看器中检查更新。客户端仅通过匿名 HTTPS 访问本官方 GitHub 仓库并核对长度与 SHA-256，不上传任何模型或工程文件。

## 验证范围与已知边界

- **离线与宿主验证边界**：本仓库源码与安装包已完成全 14 个 Revit 目标编译、导出夹具与 519 项数量断言、插件更新协议／UI 离屏测试、查看器 370 项单元测试及无头浏览器冒烟测试。编译和离线测试不等于每个 Revit 年份的实机全流程验收；具体实机验证边界详见对应 Release 发行说明与 [PRODUCT_GUIDE.md](PRODUCT_GUIDE.md)。
- **计量边界**：原始量工作台保留 Revit 原生参数口径；单墙试算与墙体交接仅处理通过几何证明的普通直墙及限定交接体积，未支持项和失败项单列。完整地区清单／定额、模板量、任意异形族及墙梁柱板全专业扣减仍属后续范围。参见 [土建分期路线](tools/bright-revit-exporter/CIVIL_QUANTITY_ROADMAP.md)。
- **数据隐私边界**：本地桌面查看器、Revit 插件以及在公开工作台打开本机文件均在本地设备完成解析，不向外部上传模型或项目资料。

## 开发者构建

开发者请参阅 [插件构建](tools/bright-revit-exporter/BUILDING.md)、[查看器构建](tools/bim-viewer/BUILDING.md)、[安装器说明](tools/bright-revit-installer/README.md) 与 [发布流程](tools/bright-open-source/RELEASE_PLAN.md)。

编译 Revit 插件需自行合法取得对应年份的 Autodesk Revit API 与 .NET 引用程序集；本仓库不附带 Autodesk DLL、厂商软件、客户模型、私有云服务端代码或本机配置。

## 开源许可与署名

Copyright 2026 BRIGHT VISION（崛亮视觉）。本仓库自有社区源码采用 [Apache License 2.0](LICENSE)，使用、修改与分发请保留适用的版权声明及 [NOTICE](NOTICE)；第三方组件保留各自许可，详见 [第三方通知](THIRD-PARTY-NOTICES.md)。另请参阅 [品牌说明](BRANDING.md)、[社区与服务边界](COMMUNITY-AND-SERVICES.md)、[参与开发](CONTRIBUTING.md) 及 [安全说明](SECURITY.md)。
