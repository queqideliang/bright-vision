# 从社区源码构建 Revit 插件

## 1.17.0 离线 SCV 安装包

从仓库根目录在 Windows x64 PowerShell 中执行。SCV 转换器使用 Node.js 24.14.0，对应的运行时许可位于 `converter-licenses/`。将 `reference-paths.example.json` 复制成自己的本机配置，指定 Revit API 与编译用框架的引用路径。数量夹具还会从 `tools/revit-reference-cache/framework/net45` 读取 .NET 4.5 引用程序集，可用 `-ReferenceCache` 指定包含该相对子目录的其他位置。请为本次构建使用新的输出目录。

```powershell
$hostConfig = 'C:\DevConfig\bright-revit.json'
npm ci --prefix tools/bim-viewer
node tools/bim-viewer/scripts/build-brand-assets.mjs
node tools/bim-viewer/scripts/build-scv-converter.mjs artifacts/scv-converter
.\tools\bright-revit-exporter\Build-Exporter.ps1 -HostConfigPath $hostConfig -ScvConverterPath artifacts/scv-converter -OutputPath artifacts/revit-build
.\tools\bright-revit-installer\Build-BrightVisionInstaller.ps1 -BuildManifestPath artifacts/revit-build/build-manifest.json -ExpectedPackageVersion 1.17.0 -OutputPath artifacts/revit-setup
```

使用 `artifacts/revit-setup/Bright.Vision-Setup.exe` 验证全新安装和从 1.15.6 升级。安装器校验 14 个编译目标，归档一份共享 SCV 运行时，并将完整组件写入所选年份的插件目录。任一目标缺少转换组件会使打包失败。重建含此组件的桌面查看器请参阅[查看器构建说明](../bim-viewer/BUILDING.md)。

构建可独立分发的转换工具时，使用同一个转换目录。将输出目录的可执行文件、运行时、脚本、清单和许可一起打包。

```powershell
.\tools\bright-revit-exporter\tools\ScvOffline\Build-ScvOffline.ps1 -ConverterPath artifacts/scv-converter -OutputDirectory artifacts/scv-offline
.\artifacts\scv-offline\Bright.Vision.Scv.exe --check
```

## 历史版本的构建记录

自有源码采用 Apache-2.0。编译引用需要开发者自行合法取得对应 Revit API 和 .NET reference assemblies；源码仓库不分发 Autodesk DLL、厂商安装程序或样例模型。

当前目标为已独立发布的 **BV 1.8.0 开发预览／第三期第二批**，源码提交 `997b1c2df62f67452b0165485c202d24f7284093` 已通过 [实际 CI](https://github.com/queqideliang/bright-vision/actions/runs/40793987502)。本版 25 份源码／14 目标、后台测试与四年份 CLI 部署分别核对，但没有新 Revit SDK／窗口验证，不能继承旧 1.7 的 81 项断言。

在 Windows 上复制 `reference-paths.example.json` 为仓库外或被忽略的本机配置，填写实际目录。`apiDirectories` 可按年份或 `年份-runtime` 指定；完整版本需分别提供 2015—2026 API，2025／2026 有 net8、net10 两个目标。没有配置时，脚本只查 `ReferenceCache/refs/<年份-runtime>` 与 `ReferenceCache/refs/<年份>`，不会搜索磁盘或自动下载 API。

```powershell
# 先在已装有相应合法开发引用的机器编译一个目标。
.\Build-Exporter.ps1 -HostConfigPath C:\DevConfig\bright-revit.json `
  -TargetIds 2020-net45 -OutputPath artifacts\BV-1.8.0-local-2020 -SkipFixture

# 为完整安装器编译全部 14 个目标。
.\Build-Exporter.ps1 -HostConfigPath C:\DevConfig\bright-revit.json `
  -OutputPath artifacts\BV-1.8.0-local-all -SkipFixture
```

2015—2020 使用 net45 reference assemblies，2021—2024 使用 net48；现代目标需要 .NET SDK 和相应 .NET／Windows Desktop reference packs。net8/net10 优先使用显式配置或缓存，否则从 SDK 已安装的对应主版本选择最新引用包。脚本不再固定维护者个人磁盘路径或特定补丁版本。

输出清单保存源码、API 和载荷散列，编译结束再次检查源码没有变化。编译成功不代表在所有 Revit 年份完成实际加载。2025-net10 的具体宿主兼容性应按发行说明核对。

`-SkipFixture` 只控制构建脚本内的旧导出夹具；领域、读取适配、WPF 和实际宿主测试分别执行并记录。新的墙体单元测试是项目自有 DLL，不启动临时测试 EXE。运行真实宿主测试需要维护者明确准备专用样例副本、一次性注册和模型回滚，不能把用户正在编辑的工程当测试素材。

## 1.8 分层验证要求

- **纯领域 DLL：** 验证单侧轴向投影面积 `L × H − U`、带符号台账、旧体积规则，以及旧 CSV 的 25／11 列兼容性。独立矩形单元格基准验证并集，不加载 Revit 或桌面窗口。
- **报表 DLL：** 验证 `BV.Wall.Report/2` 的完整来源绑定、工程设置副本、计量层／施工段／原生楼层／类型分组、覆盖和缺值、筛选范围、单位、CSV 安全及关联来源；不能只比较最终合计。
- **读取与 API 编译：** 保留现有实体一致性和他墙正体积交集拒绝门槛，明确引用与输出 SHA。14 个目标全部编译成功也不等于 14 个目标都在真实宿主执行。
- **离屏 WPF 与安装包 CLI：** 验证界面数据与当前过滤／分组、失效状态、导出及受管理安装结构；不等同于真实 Revit 窗口点击或修改本机安装。
- **真实宿主：** 新版本需另外明确年份、build、专用算例及回滚证据。本轮只授权后台验证，不启动或控制 Revit，不复用 1.7 SDK 结果冒充 1.8 结果。

测试报告应包含版本、当前源码散列、执行范围与未执行项。开发中的新源码需等待冻结后再统一构建，不能把并发修改中的文件混入最终负载。已有冻结版本及其报告不覆盖、不重签或改写。

完整 Windows 产品还需先构建独立安装模块，再在查看器侧审核并准备该模块。C# 编译器和环境可能改变二进制散列，不能把“源码可重建”描述为已经实现逐字节相同的可复现构建；新的自建模块需要自己的审核和清单。

API 引用、本机配置、编译输出、宿主验收日志和真实模型不提交到公共源码仓库。安装程序作为独立 GitHub Release 资产分发，不放进 Git 历史。
