# BRIGHT VISION 产品说明书（公开版）

模型交付、信息审核与社区版能力边界 · 2026 年 12 月发布候选 · [English guide](PRODUCT_GUIDE.en.md)

## 按 Revit 来源编号查找构件

在官网查看[48 扇门核查实录](https://bim-ai.netlify.app/?lang=zh#engineering)。以下操作适用于[当前网页工作台](https://bim-ai.netlify.app/workbench)和用最新源码构建的查看器。已发布的桌面安装包尚未更新。

1. 打开包含来源标识的 BV ZIP，从 Revit 或对应版本的核查记录中取出完整的构件编号（ElementId）。
2. 在「模型结构」的搜索框中输入 `Revit #` 加上完整编号。也可以输入 `#` 加编号或直接输入数字。数字也会匹配名称等普通文本，请核对结果中显示的 `Revit #` 编号。
3. 同一来源可能对应多条模型记录。用楼层和类别缩小范围，选中构件后核对属性。没有结果时可先清除筛选，再检查源文件版本及是否导出了来源标识。IFC 的 GlobalId 与 Revit ElementId 属于不同标识。

## IFC 工程量和版本对比

1. 从发行附件下载浏览器 Viewer ZIP，解压整个目录，按包内说明在本机启动。也可以从在线工作台打开 IFC 或 BV ZIP，免费基础功能支持访客。
2. 在「工程量」中选择具体数量集与字段，查看原始来源、单位及有效覆盖数。按类别或楼层筛选、分组，导出表格。零值是文件内的有效数值；缺失、不可换算单位和未支持的数量类型分别核对。BV ZIP 可用字段取决于 Revit 导出选项。
3. 在「版本对比」分别选择旧、新 IFC，人工确认同一项目及来源。选中类别和数量字段后，分别核对两版的有效合计、共同有效构件的变化及新增量。缺少一侧值时，单项差额留空。
4. 用状态筛选新增、删除、修改、待确认项。点相应版本的定位操作查看该构件，导出差异 CSV 留档。相同的资产编号不能单独证明同一构件；GlobalId 重复或变更时应核实。比较范围是属性及原始工程量，几何需要单独检查。
5. 托管候选的「资产运维」可导入版本对比导出的换版清单，在当前项目确认关联、查看原有工单与照片。资产编号按文本保存。多格式几何预览也在该页面，导入 glTF 时同时选择引用的文件；OBJ、MTL 和贴图一起选择，按来源确认单位。单独发行的浏览器 ZIP 提供 IFC / BV 工作流。模拟读数与模拟巡检供试用。

### 用 CSV 核对交付版本

使用当前主分支构建的查看器打开本机文件。导出后，先核对表头的源文件名、模型版本摘要、筛选范围和 UTC 导出时间。文件同名也可能来自不同版本。将摘要和原始 IFC 或 BV ZIP 文件的 SHA-256 比对，摘要缺失时请重新选择原文件导出。

IFC 量表还记录 IfcProject.GlobalId。分组时，构件标识、IFC GlobalId 与状态按单元格中的行序一一对应。状态 `unique` 表示本版全模型内唯一。对 `duplicate`、`invalid`、`missing` 和 `not-provided`，请查原模型再决定如何关联。BV ZIP 保留 Revit 来源构件信息。用电子表格打开 CSV 时，将标识列按文本导入，避免丢失前导零。

## BRIGHT Academy

[BRIGHT Academy](https://bim-ai.netlify.app/academy) 提供四条学习路线，共 21 节中文课。第一课[从设备编号找到 IFC 构件](https://bim-ai.netlify.app/academy?lesson=bim-01)用风机案例核对设备编号、IFC 行号和 GlobalId。

| 路线 | 课时 | 练习内容 |
| --- | ---: | --- |
| BIM 工程交付 | 4 节 | 定位构件、导出量表、追溯整改工单与交付依据 |
| 智能硬件 | 11 节 | 打开[原版 ESP32 课程](https://bim-ai.netlify.app/learn/index.html)，配合 ESP Labs 练习 |
| 物联网 | 3 节 | 关联测点、辨认缺测、编写巡检交接记录 |
| AI 工程应用 | 3 节 | 核对 AI 回答、审核条件和工程结论的依据 |

### 学习记录与讨论

1. 访客进度保存在当前浏览器。使用工作台同一个 BRIGHT 账号登录 Academy 后，学习进度可在不同设备间同步。
2. 在保存过记录的浏览器打开[学习记录](https://bim-ai.netlify.app/academy?view=records)，核对当前账号后，按需导入本机已完成的课程。只有主动导入时，这些完成项才会加入账号记录。
3. 登录后打开[课程讨论](https://bim-ai.netlify.app/academy?discuss=all)，选择课程发起话题或回复。其他学员可以看到你的化名和内容。请用示例数据提问，避免贴出客户资料或个人信息。

原版硬件论坛的帖子始终保存在当前浏览器。登录或导入学习记录都不会上传这些帖子。向客户展示课程时可使用[客户演示](https://bim-ai.netlify.app/learn/showcase.html)。

### ESP32-S3 中文互动实验台

在官网的 [ESP32-S3 互动实验台](https://bim-ai.netlify.app/learn/esp-labs/index.html#/lessons?lang=zh) 中可以运行模拟实验、阅读示例代码。下表列出八节带拓展实验或资料的硬件课。以第 05 课为例，调节 LED 亮度后，选择返回原课提问，写帖框会自动带上实验链接。补充现象后保存到原版硬件论坛。若希望其他学员参与，请在 Academy 的课程讨论中另发话题。

BRIGHT 主课使用经典 ESP32。实验台模拟的是 ESP32-S3，板型、引脚和固件有差异，请按实际开发板确认接线与固件。实验台不连接真实串口，也不向开发板刷写程序。

| BRIGHT 课号 | 对应的 S3 实验或参考资料 |
| --- | --- |
| 00 | [认识开发工具，比较两套开发环境](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=00#/lessons/00?lang=zh) |
| 01 | [辨认数据线和 S3 的两种 USB 接口](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=01#/lessons/00?lang=zh) |
| 02 | [用串口日志和时间戳核对心跳](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=02#/lessons/01?lang=zh) |
| 04 | [查看 S3 引脚图中的 GPIO 编号](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=04#/datasheet/pins?lang=zh) |
| 05 | [调节 LED 亮度，观察面包板连通关系](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=05#/lessons/02?lang=zh) |
| 06 | [查看 I²C 地址与应答位](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=06#/datasheet/blocks/i2c?lang=zh) |
| 07 | [对比 SPI 彩屏与 I²C OLED 的刷新方式](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=07#/lessons/03?lang=zh) |
| 09 | [区分 Wi-Fi 扫描与成功入网](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=09#/lessons/W1?lang=zh) |

官网实验台基于 [esp-labs-web](https://github.com/agharsallah/esp-labs-web) 和 [esp-labs](https://github.com/agharsallah/esp-labs)，两者均采用 MIT 许可证。Copyright (c) 2026 Abderrehmen Gharsallah。

## 在线工作台快速开始

1. 点击「打开自己的模型」读取本机 IFC 或 BV ZIP，或选择「体验幼儿园模型」。访客可以查看属性、测量、剖切和运行基础规则审核。
2. 打开 BRIGHT Copilot。需要使用项目资料或真实模型服务时，从设置登录，可选择邮箱或 Google。登录返回后查看活动模型、对话和草稿。浏览器提示无法恢复本机文件时，重新选择原文件。
3. 选择已授权的资料和模型字段，核对发送范围后提问。专业风机演示可核对规格书与构件设计压力，再从结果生成 PDF。
4. 点击工作台左上角「版本」核对当前环境、应用版本及 Git 提交。[正式工作台](https://bim-ai.netlify.app/workbench) · [版本记录](https://bim-ai.netlify.app/api/release)

## 一、产品定位与适用场景

BRIGHT VISION 帮助 BIM 工程师把 Revit 模型转换成轻量离线模型包（BV ZIP），让没有安装 Revit 的同事、甲方与审核人员在桌面端或浏览器中查看三维模型、核对构件属性、检查交付缺项并导出整改清单，并在模型修改后按同一规则完成复查。

| 使用角色 | 当前可完成的工作 | 使用入口 |
|---|---|---|
| **模型作者（BIM 工程师）** | 可单独导出 BV ZIP、SCV 或两个文件。读取墙梁柱板原始参数量，管理计量层和施工段，导出数量报告，试算限定普通直墙的面积、体积和交接体积分配 | [独立 Revit 插件 BV 1.17.0 预发布](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-1.17.0-Setup.exe) |
| **模型接收方（项目／施工／业主）** | 在桌面或浏览器打开 BV ZIP、IFC2x3 或 IFC4，筛选、查属性、剖切、两点测距、漫游与导出原始量 CSV。已有 BV ZIP 也可在桌面转为 SCV | [Windows 桌面查看器 0.10.1](https://github.com/queqideliang/bright-vision/releases/download/viewer-v0.10.1/Bright.Vision-0.10.1-Setup.exe) / [公开工作台](https://bim-ai.netlify.app/workbench) |
| **BIM 审核人** | 使用内置交付参考模板或自定义属性规则检查缺项，点击定位有几何的构件，导出整改 CSV 与审核报告，并在改版后复查 | 桌面查看器 **0.10.1** / [在线审核演示](https://bim-ai.netlify.app/workbench?demo=kindergarten&tool=review) |

需要在 Revit 内交付模型或使用原生土建、机电工程量表及 PDF 时，选择独立插件 1.17.0 预发布。Windows 桌面查看器 0.10.1（149.78 MB）内置已冻结的 1.15.7 组件，可在“Revit插件”中安装或修复。只接收模型的同事无需安装 Revit。附件与校验值见[独立插件发行页](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0)和[桌面查看器发行页](https://github.com/queqideliang/bright-vision/releases/tag/viewer-v0.10.1)。

## Revit 插件 1.17.0 预发布

[独立安装包与校验值](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) · [免安装 ZIP 转 SCV 工具](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-SCV-Offline-1.17.0.zip)

- 在 **BV → BRIGHT VISION → 模型导出 ZIP / SCV** 选择 BV ZIP、双文件或仅 SCV。双文件保留已完成的 ZIP，便于再次转换。仅 SCV 会在输出文件夹暂存 ZIP，结束后清理，不替换同名 ZIP 或 SCV。
- ZIP 成功、SCV 失败时，完整解压免安装工具，双击 `Bright.Vision.Scv.exe`，选原 BV ZIP 和新的 SCV 文件名。可直接用 Windows x64 本地目录，无需启动 Revit 或另外安装 Node.js。
- 大模型均衡保留可见属性，精细交付保留原网格并读取完整工程参数，快速预览减少曲面细分并关闭贴图。高级设置可调整工程树、实例预分析、曲面、贴图、压缩与容量。仅 SCV 可在本地 SSD 上启用加速暂存，需要额外磁盘空间。
- SCV 保存三维与属性明细。重名参数按 `param_details` 和作用域核对。需要 BV 计量快照、工程树、二维附件时选择 ZIP 或双文件，并勾选对应内容。转换预算按可用内存下调，自动最高 16 GiB。ZIP32 单包及单个未压缩条目均须小于 4 GiB，超限请分视图导出。第三方导入另行验证。

## 二、Revit 模型导出与桌面看模

### 1. 从模型作者交付给接收方
1. 在对应年份的 Revit 中打开源模型，进入 **BV → BRIGHT VISION → 模型导出 ZIP / SCV**（若自定义页签达到 Revit 上限，入口自动位于 **附加模块 / Add-Ins → BRIGHT VISION**）。
2. 选择非模板三维视图、输出文件夹和导出内容。导出以所选三维视图的可见范围为准，导出前请确认隐藏构件、视图范围与链接模型加载状态。
3. 选择导出档位：
   - **默认看模档**：默认勾选“二进制几何（`bv-geometry-v1`）”，输出几何、构件标识以及 Revit 属性面板可见的实例／类型／族参数（保留原始数值精度），兼顾导出速度与浏览器／桌面解析速度。
   - **高级工程档**：勾选“完整工程属性与工程量”，补充输出面板外完整工程字段与独立 SI 工程量快照，适合在查看器中按长度、面积、体积统计复核。
4. 在导出格式中选择所需结果。首次交付建议选 **BV ZIP + SCV**，不留 ZIP 时选 **仅 SCV**。已有同名 SCV 时请更换模型名。
5. 进度窗显示构件数、已写字节与当前阶段。仅 SCV 完成后点击“打开文件夹”。转换失败时优先使用上方免安装工具重试已保存的 BV ZIP。

### 2. 已有 BV ZIP，如何另存一份 SCV

1. 在桌面查看器打开 BV ZIP。点击 **导出 GLB / SCV**，在“输出格式”中选择 **SCV · 云端兼容包（试验）**。
2. 核对“源模型长度单位”。如果显示“未知”，根据模型实际单位选择后再继续。转换覆盖已加载模型中的全部构件，当前筛选、隐藏和剖切不会缩小导出范围。
3. 点击 **生成 SCV**。看到文件已生成后，再点击 **保存 SCV 文件** 选择目标位置。SCV 包含三维几何、构件属性和楼层数据。需要 VIM 文件时使用独立的 **导出 VIM** 入口。

**实测范围。** 使用 1.15.7 安装后的 Revit 2020 转换组件，2,283 个构件的模型从已有 ZIP 生成 SCV 用时 3.73 秒，57,071 个构件的模型用时 42.92 秒。两份文件的构件身份、类别、三维文件结构和节点映射均通过独立核对。这些时间从读取 ZIP 开始，Revit 打开 RVT、提取几何与属性并生成 ZIP 的耗时另计。尚待验证的环节包括客户机 Revit 按钮全流程、逐参数与逐顶点核对、Spatial Construx 云端入库。

### 3. 原始量工作台与限定墙体试算
- **土建原始量工作台（基础数量／墙梁板柱）**：按当前视图、当前选择或当前工程读取 Revit 原生长度／面积／体积参数，保留来源、单位与缺失状态（NA／空白不记为零），支持导出单表 CSV 或完整“数量报告包”ZIP。
- **计量工程设置（`.bvproject.json`）**：可将整构件映射到计量层与施工段用于组织报表；工程设置仅改变汇总归属，不修改 RVT 也不几何切分构件。
- **单墙试算与墙体交接体积核算**：在通过独立基准与实体几何校验的普通直墙范围内，支持单侧轴向投影面积、矩形门窗切洞扣减台账，以及按项目确认优先级分配相交墙共享体积。弧墙、斜墙、幕墙、异形交接、模板量、抹灰量及地区清单／定额规则仍属后续能力，未支持项会明确列出原因而非静默归零。

详细操作步骤请参阅插件内置帮助与 [Revit 插件功能指南](tools/bright-revit-exporter/USER_GUIDE.md)。

## 三、在线查看与模型信息审核

1. 打开桌面查看器或[公开工作台](https://bim-ai.netlify.app/workbench)，选择示例模型或本机 IFC / BV ZIP 文件。仅打开本机文件时，解析、查看与基础规则审核均在本地完成，不上传模型。
2. 进入 **模型审核**，可使用内置交付参考模板（文件命名、精简 Uniclass 2015 编码参考、EIR 必填属性参考），或输入**自定义规则**（例如针对 IFC 输入 `IfcWall | Pset_WallCommon | FireRating` 检查耐火等级字段是否填写）。
3. 运行审核后先核对“适用数”是否大于零，再逐项查看通过、失败与未检查数。点击失败项可定位有几何的构件，并导出整改 CSV 或报告文件；模型修正后用同一规则重跑即可核对缺项是否归零。
4. **结果解读边界**：查到属性字段有值仅说明该项已填写，不替代设计合规审查、图纸依据或现场实物核验；国内项目采用自定义规则前应先由交付各方确认合同约定的字段口径。

## 四、数据流向与隐私边界

| 使用方式 | 数据流向与本地边界 |
|---|---|
| **Revit 插件导出与计量** | 插件在 Revit 中读取模型并生成 BV ZIP。勾选 SCV 时，随包转换器在本机读取 ZIP 并写入 SCV。模型和项目配置均留在本机。 |
| **插件／查看器“检查更新”** | 仅通过匿名 HTTPS GET 访问本官方 GitHub 仓库 Releases API 与安装包附件，校对大小和 SHA-256，不发送模型或用户信息。 |
| **桌面查看器 / 公开工作台打开本机文件** | 模型文件仅在用户本机内存／浏览器 Worker 内解析渲染，不上传至外部服务器。 |
| **云端账号模型库与在线问答（如选用）** | 属于独立提供的在线服务，仅在用户主动登录并上传或提交问题时按服务说明处理；本开源社区仓库不包含私有云服务端代码或用户数据。 |

## 五、安装、升级与常见排查

1. **1.15.6 提示“未安装 SCV 转换组件”。** GitHub 上该版本缺少转换器。保存工程并退出 Revit，用平时使用 Revit 的 Windows 账户运行 `BV-1.17.0-Setup.exe`。勾选相应年份后点“安装插件”，完成后重开 Revit。从 1.15.6 可直接升级；安装器会拦截降级。
2. **已关闭 Revit，安装仍被拦截。** 独立安装器首页应提示选择年份和安装。若点击安装后列出进程编号（PID）和路径，在 Windows“任务管理器 → 详细信息”核对该 PID。确认对应 Revit 会话已保存并正常退出，再重试。若提示仍在，保留完整提示并在安装器点 **保存诊断**，使用生成的 `诊断摘要.txt` 排查。若桌面查看器提示“当前 Windows 账户与插件安装目标不符”，请切换到实际使用 Revit 的账户，在查看器“Revit插件”中点击 **安装 / 修复插件**。
3. **安装后看不到 BV 页签。** 先检查 **附加模块 / Add-Ins → BRIGHT VISION** 面板。还未出现时，用同一 Windows 账户打开 1.17.0 安装器并点 **保存诊断**，核对相应年份的注册状态。
4. **大型合模超出容量。** 核对高级设置内的内存和输出预算。退出占内存的程序，再用已有 ZIP 在本地磁盘离线转换。超过 ZIP32 限制时分视图导出。

## 六、开源与服务边界

本仓库自有社区源码（查看器、Revit 导出插件、安装器与发布工具）遵循 [Apache License 2.0](LICENSE) 开源；详见 [社区与服务边界](COMMUNITY-AND-SERVICES.md)、[品牌说明](BRANDING.md) 与 [第三方通知](THIRD-PARTY-NOTICES.md)。
