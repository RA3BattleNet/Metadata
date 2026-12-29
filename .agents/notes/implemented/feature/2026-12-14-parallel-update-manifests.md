# Agent Note: 在原清单兼容模组补丁与应用更新来源

Status: implemented

## Problem

新客户端需要在原清单里识别增量来源；旧客户端还要识别完整下载、原应用更新线和原 Updater 清单。

## Decision

- 模组的 `File/Sources` 按 XML 顺序尝试 HTTP、BT 和 PATCH，多个 PATCH 不按大小重排。各补丁的 `Patch/File/Sources` 独立按序尝试 HTTP/BT 镜像。`ManifestFileEntry.Raw` 保留完整顺序，`Sources` 只列完整下载来源。
- 基包按登记路径、文件名和长度筛选，HDiffPatch 生成安装文件。基包、补丁和目标的 `Sha256` 保留为描述字段，构建器检查声明格式。增量处理不计算内容哈希。成品统一按 `Manifest@HashAlgorithm` 和 `File@Hash` 校验，压缩整包另按下载长度和声明的 `RawHash` 校验下载物。
- App/Content 作者可在首条 `UpdateKind` 开启 `PublishInManifest`。生成器按 Current 找到原 Updater 和完整包叶子，在原清单正文按 `SourceOrder` 写入 `UPDATER` 和 `FULL`（默认先增量），`FULL` 使用原 File 表，保留旧根、外链登记和相对地址语义。`FULL` 发布前按客户端安装规格校验：Desktop 必须恰好一个 `.exe`（辅助文件不限制扩展名），Content 每个安装文件名都必须以 `.zip` 结尾；规范化后的安装输出路径不得越出安装根目录或重复，下载名不得重复，哈希、大小与来源必须有效。
- 详细例子见[版本清单参考](../../../docs/references/manifest-and-skudef.md)。

## Alternatives considered

- 按补丁大小排序可能减少流量，但会覆盖作者为完整包与补丁指定的优先级。构建器仅要求每份补丁小于完整下载物。
- 额外计算基包和补丁的 SHA-256 能更早发现同长度的错误内容，但会增加读取和计算成本。统一校验成品可以复用完整下载的校验规则。
- **发布独立索引**：更容易保证旧清单字节不变，但需要维护并读取新的发布地址。
- **让 Updater 解读应用清单**：可以减少 Desktop 的转换，但会改变 Updater 已有协议，不利于兼容。

## Consequences

同长度的错误基包或补丁可能到合成或成品校验时才暴露。来源失败后按声明顺序继续，因此作者需要把备用整包放在首选补丁之后。现有源数据不启用新来源。新增来源需旧客户端回归后再公开发布，旧完整下载和独立 Updater 清单不改。

## Verification

构建测试覆盖禁用选项时的字节一致、App/Content 同版本独立选源、双向顺序、多文件与镜像顺序、非法或空的完整包声明、URL 有效性、Windows 保留文件名及错误声明清理输出。`FULL` 发布校验回归还覆盖 Desktop/Content 不支持的文件类型、双安装器、规范化后重复或越界的输出路径、非法安装/下载文件名，以及 Content 多 ZIP 与 Desktop 辅助文件的正例。`ManifestPatchTests` 还检查较大补丁在前、与整包交错时的发布和读取顺序、补丁镜像独立保序、`Hash` 与 `RawHash` 分离及三处 `Sha256` 的格式约束。
