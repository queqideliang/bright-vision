# Phase 1：材质缓存与参数共享索引

本次只修改材质解析后的缓存、参数读取与属性存储。`OnInstanceBegin`、曲面重建、网格解析、顶点、法线、UV 和几何写出算法不在本次范围内。

## 调用链

1. `RevitParameterReader.CaptureRecords` 读取原生参数一次，按名称、ID、存储类型、组、单位、原始数值及显示值排序，统一分配无冲突的名称。原始名称和 ID 仍保留；同 ID 别名不被丢弃。
2. `ExportContext.Parameters` 将记录立即交给 `ParameterSharedDictionary.Add`。实例快照仅缓存 `int[]`，不缓存原生 API 包装器或两棵属性字典。
3. `PackageWriter.AddProperties(IJsonWritable)` 直接序列化索引行。实例、类型和族使用同一协议。
4. `WriteAttachments` 在所有构件处理完毕后写出共享表，再由 `PackageWriter.Complete` 原子提交 ZIP。分块之间检查取消；取消或预算失败保留原目标文件。
5. 查看器先加载并验证共享表，再恢复原来的属性接口；显示值与 raw 始终采用同一条定义的已分配名称。

`Capture` 兼容入口保留给参考测试，生产导出主路径不再调用它。

## ZIP 协议 `bv-parameters-v1`

清单必须包含 `parameterEncoding: "bv-parameters-v1"`。`parameterDictionary` 记录各表数量与共享内存估计。每张表通过 `RecordSink` 分块为 `parameterDictionary/<表名>00001.json` 等文件；每个文件为 `{ "全局索引": 值 }`。索引从 0 连续递增，跨分块不重新编号。

| 表 | 值 |
| --- | --- |
| `names` | 已分配名称、原始参数名称（Ordinal 去重） |
| `groups` | Revit 参数组 API 标识 |
| `units` | Revit 显示单位 API 标识；不可用时为空字符串 |
| `strings` | 字符串值、十进制参数 ID、来源字段 |
| `numbers` | 有限 double；Int32 值也可精确表示；负零写为 `-0.0` |
| `definitions` | 六个 int：`[名称, 原名, 组, 单位, StorageType, 参数ID字符串]` |

参数组和单位使用稳定标识而非本地化标签；通过缓存反射兼容新旧 API，读取不到时不从显示文本猜测单位。参数 ID 在字符串表中保留 Int64 精度。

每个属性记录的 `rows` 是一维 int 数组，每四项是一行：

```text
[definitionIndex, valueKind, valueIndex, rawNumberIndex]
```

`valueKind` 为 0（null）、1（strings）、2（numbers）。缺失引用为 `-1`；空字符串有自己的有效索引。显示值和 raw 不独立分配名称。实例还有四个字符串索引组成的 `source`：`[UniqueId, ElementId, DocumentScope, LinkInstanceScope]`。类型和族不附加实例来源字段。

索引只在一次导出中有效，不承诺不同 Element 遍历顺序的不同 ZIP 使用相同整数编号；同一组参数的排列不会改变名称/值/原始值关联。

## 内存与兼容边界

- 全局字典为单生产线程使用，不调用 `String.Intern`，不保留 Revit 原生对象。默认共享表保留内存估计预算为 256 MiB，覆盖索引、表项和字符串开销；这不是整个 Revit 进程的内存上限。
- 超过预算会中止 ZIP 事务，不逐出已被整数引用的条目，也不静默丢参数。高基数字符串仍需要相应的共享表空间。
- 实例索引缓存保持 256 条及 4 MiB 上限。共享表按 500 条/约 4 MiB 分块写出，沿用 ZIP 容量和记录总数限制。原生集合未列出的核心类型身份、分类、长度/面积/体积及 MEP 标高，按固定 BuiltInParameter ID 补读实际存在的值；不覆盖同 ID 别名，也不补造默认值。补读总数及标高补读数记录在 `parameterCapture.supplementedBuiltInValues` 和 `supplementedMepOffsets`。
- 参数集合最多枚举四轮：首轮读取值，后续仅补读新出现的身份/出现次数，直到没有新增条目。这样保留读取期间惰性出现的参数，也保留同 ID 别名；已经捕获的原始数值不会重复读取。无法在四轮内收敛会中止导出，不会输出缺字段的成功包。新增条目数量记录在 `recoveredAfterEnumeration`。
- 参数数值表用 InvariantCulture `G17` 输出 double，并显式写出负零；避免 .NET Framework x64 的 `R` 在 JS/Python 回读时出现 1 ULP 偏差。几何及通用 JSON 写法不变。
- 新查看器兼容旧 ZIP。新索引 ZIP 需要包含本次属性读取适配的查看器；不能只替换旧安装中的导出 DLL 就宣称完成产品升级。
- 共享字典改善保留对象和元数据重复；原生参数读取、`AsValueString`、几何预分析和 ZIP 压缩仍有成本。真实速度必须在相同模型、视图、配置及宿主 build 下测量。

## 材质缓存

`MaterialCache` 的键包含实际 RGB、opacity 的 IEEE 位模式、解析后的 map/bumpMap 路径。普通贴图绑定仍按文档与材质 ID 缓存；有外观覆盖时单独解析绑定。只有完整外观未命中才分配材质字典、序列化、散列及注册输出，注册成功后才记入缓存。材质 ID 算法与现有颜色/透明度/贴图语义保持一致。

## 验证与后续

执行 `tests/Test-ParameterReader.ps1`、`tests/Test-ParameterSharedDictionary.ps1` 和 `tests/Test-MaterialCache.ps1`；查看器执行 `tests/parameter-dictionary.test.ts` 及现有导入/容量/元数据测试。共享字典夹具生成新旧实际 ZIP，供查看器跨语言对照。

四组真实宿主回归采用优化/复用的 00、01、10、11 组合，全部开启纹理，并逐项对照原生实例、类型、族属性。旧报告或仅编译通过不能替代本次宿主验收。

下一阶段先增加曲面回退原因统计，用确实含圆柱和弧面的专用算例检查形状误差、法线、材质及纹理；正确性通过后，再根据参数读取、实例预分析、几何、JSON 与压缩计时决定减少重复预分析或推进二进制列式写出。已有 ZIP 转 VIM 不会缩短其前面的 Revit 导出过程。
