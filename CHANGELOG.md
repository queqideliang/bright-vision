# 更新日志

## Revit 插件 1.17.0 预发布

[独立安装包与校验值](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) · [免安装 ZIP 转 SCV 工具](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-SCV-Offline-1.17.0.zip)

- 在 **BV → BRIGHT VISION → 模型导出 ZIP / SCV** 选择 BV ZIP、双文件或仅 SCV。双文件保留已完成的 ZIP，便于再次转换。仅 SCV 会在输出文件夹暂存 ZIP，结束后清理，不替换同名 ZIP 或 SCV。
- ZIP 成功、SCV 失败时，完整解压免安装工具，双击 `Bright.Vision.Scv.exe`，选原 BV ZIP 和新的 SCV 文件名。可直接用 Windows x64 本地目录，无需启动 Revit 或另外安装 Node.js。
- 大模型均衡保留可见属性，精细交付保留原网格并读取完整工程参数，快速预览减少曲面细分并关闭贴图。高级设置可调整工程树、实例预分析、曲面、贴图、压缩与容量。仅 SCV 可在本地 SSD 上启用加速暂存，需要额外磁盘空间。
- SCV 保存三维与属性明细。重名参数按 `param_details` 和作用域核对。需要 BV 计量快照、工程树、二维附件时选择 ZIP 或双文件，并勾选对应内容。转换预算按可用内存下调，自动最高 16 GiB。ZIP32 单包及单个未压缩条目均须小于 4 GiB，超限请分视图导出。第三方导入另行验证。


## Web 2026.12.11 候选 · 对比 2026.12.07

- 本机助手的缺失项检查会列出仅归入 Revit 导出包“未指定楼层”分组的构件。有实际楼层的构件仍可按楼层浏览。

- IFC 工程量表可按文件中的数量集、名称和计量维度选字段，查看单位、来源、有效数和缺失项。构件明细或分类、楼层汇总可导出 CSV。
- 新增同项目两版 IFC 的本地比较，支持新增、删除、修改和待确认分类，按版本定位，导出差异 CSV 和资产换版清单。分别列示两版有效合计与双方均有效的共同构件变化。
- 托管工作台的资产运维入口提供本机几何文件预览与资产关联，可携带 glTF 依赖或 OBJ 材质及贴图；历史工单和照片保留在所属项目的本机资产记录中。浏览器独立 ZIP 的范围见产品说明。
- 更正独立 Revit 下载入口至 1.16.0 预发布；已发布的 Desktop 0.10.1 内置组件仍为 1.15.7。本次没有更改 Revit 插件版本。几何差异检查及现场网关未列入本次稳定功能。

## Web 2026.12.07

发布公开工作台与独立浏览器 Viewer。[历史附件](https://github.com/queqideliang/bright-vision/releases/tag/web-2026.12.07) · [English](CHANGELOG.en.md)
