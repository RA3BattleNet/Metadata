# Agent Note: 在原清单兼容模组补丁与应用更新来源

Status: implemented

## Problem

新客户端需要在原清单里识别增量来源；旧客户端还要识别完整下载、原应用更新线和原 Updater 清单。

## Decision

- 模组用 `File/Sources/Source Type="PATCH"`，不改已有 HTTP/BT。基包声明文件名、相对路径、SHA-256 和大小，补丁有独立、按声明顺序尝试的 HTTP/BT 镜像，共用同一份补丁的长度和 SHA-256；目标的 SHA-256 和安装大小写在外层 File。结构化 PATCH 留在原始节点。
- App/Content 作者可在首条 `UpdateKind` 开启 `PublishInManifest`。生成器按 Current 找到原 Updater 和完整包叶子，在原清单正文按 `SourceOrder` 写入 `UPDATER` 和 `FULL`（默认先增量），`FULL` 使用原 File 表，保留旧根、外链登记和相对地址语义。
- 详细例子见[版本清单参考](../../../docs/references/manifest-and-skudef.md)。

## Alternatives considered

- **发布独立索引**：更容易保证旧清单字节不变，但需要维护并读取新的发布地址。
- **让 Updater 解读应用清单**：可以减少 Desktop 的转换，但会改变 Updater 已有协议，不利于兼容。

## Consequences

现有源数据不启用新来源。新增来源需旧客户端回归后再公开发布；旧完整下载和独立 Updater 清单不改。

## Verification

构建测试覆盖禁用选项时的字节一致、App/Content 同版本独立选源、双向顺序、多文件与镜像顺序、非法或空的完整包声明、URL 有效性、Windows 保留文件名、补丁镜像的独立传输方式和保序、共享指纹及错误声明清理输出。
