# 决策笔记索引

> 自动生成，勿手改。重新生成：`node scripts/verify-docs.mjs --write`。

共 26 篇。按状态排序：提案 → 已实施 → 已否决。

| 日期 | 状态 | 分类 | 标题 | 问题 |
|---|---|---|---|---|
| 2026-12-01 | proposed | feature | [模组设置改为 SettingsBindings 声明式绑定](../../notes/proposed/feature/2026-12-01-settings-bindings-contract.md) | Metadata PR #22（feat/mod-settings）基于 127 个提交之前的 main，当前已经 CONFLICTING。 |
| 2026-11-15 | implemented | architecture | [离线读取按缓存正文现场组合](../../notes/implemented/architecture/2026-11-15-offline-compose-from-cached-bodies.md) | 缓存分两层：原始正文按发布文件树落盘，规范化结果另存 <cacheDir>/.compositions/<key>.xml，键是 SHA256(SourceRoot + "\n" + 入口 URI)。 |
| 2026-11-15 | implemented | simplification | [Trim the reader, exporter and build surface without changing output](../../notes/implemented/simplification/2026-11-15-reader-surface-trim.md) | The single-format PR already merged reading, exporting and b… |
| 2026-11-09 | implemented | architecture | [SchemaVersion 由源根声明](../../notes/implemented/architecture/2026-11-09-authored-schema-version.md) | 此前 SchemaVersion 只由构建注入：MetadataBuilder.Build 展平时给每份输出 XML 的根节点写 SchemaVersion 和 ContentRevision，源树自己不带这个属性。 |
| 2026-11-09 | implemented | architecture | [移除构建期修订标记 ContentRevision](../../notes/implemented/architecture/2026-11-09-drop-content-revision.md) | ContentRevision 是构建时写进发布物根节点的提交标识，文档里一直写成“客户端据此判断内容是否更新”。 |
| 2026-11-09 | implemented | bug-fix | [叶子清单不再追自己的存根 Source](../../notes/implemented/bug-fix/2026-11-09-leaf-stub-source-loop.md) | MetadataClient.FetchLeafDocumentAsync 读叶子清单时打开了 InlineManifests，CaptureGraphAsync 会把文档里所有带 ID + Source 的 Manifest 当成待内联的正文继续抓取。 |
| 2026-11-09 | implemented | testing | [清单行为用假清单测](../../notes/implemented/testing/2026-11-09-mock-manifest-fixtures.md) | 发布面和展平测试直接断言仓库里的真实清单路径与版本号。 |
| 2026-11-07 | implemented | architecture | [One composition core with layout-only exports](../../notes/implemented/architecture/2026-11-07-composable-metadata.md) | The earlier unified-reader entry point treated Include detec… |
| 2026-11-07 | implemented | bug-fix | [Preserve resource registration keys without colon policing](../../notes/implemented/bug-fix/2026-11-07-resource-id-keys.md) | The single-format decision(../simplification/2026-11-07-sing… |
| 2026-11-07 | implemented | simplification | [One metadata format without compatibility modes](../../notes/implemented/simplification/2026-11-07-single-metadata-format.md) | The user explicitly removes the old compatibility requiremen… |
| 2026-11-06 | implemented | feature | [WebView2 zstd 包采用双层内容指纹](../../notes/implemented/feature/2026-11-06-webview2-raw-fingerprint.md) | 旧 WebView2 清单以 Compression="zip"、HashAlgorithm="None" 描述解包目录，不能验证下载物和待安装 ZIP 的内容。 |
| 2026-11-04 | implemented | process | [Cloudflare 部署统一使用 Workers 静态资源](../../notes/implemented/process/2026-11-04-cloudflare-workers-deployment.md) | Cloudflare 后台项目是 Workers，但 npm 发布和本地服务仍调用 Pages 命令。 |
| 2026-11-04 | implemented | process | [分支预览迁移到 Worker Previews](../../notes/implemented/process/2026-11-04-worker-previews.md) | 此前部署决定使用 wrangler versions upload 创建版本预览 URL，用户现在选择 Cloudflare 新的 Worker Previews 分支预览机制。 |
| 2026-11-01 | implemented | feature | [统一元数据读取入口](../../notes/implemented/feature/2026-11-01-unified-metadata-reader.md) | 元数据读取此前存在两条独立路径：MetadataBuilder.Load 只接受已展平的发布物，遇到 Include 直接报错； |
| 2026-10-31 | implemented | feature | [源格式的导出与清单解析收进库](../../notes/implemented/feature/2026-10-31-source-format-host-api.md) | LoadSource 让宿主能读作者源文件之后，Desktop 仍自己实现了三类源格式逻辑：把在线展平树反向导出成单 Mod 作者声明（ModSourceDeclaration，315 行）、按 stub 找叶子清单并与 LocalId 对齐（ResolveManifestNode）、把独立 Manifest 节点包一层假 Metadata 根再解析。 |
| 2026-10-28 | implemented | feature | [本地作者源文件内存读取](../../notes/implemented/feature/2026-10-28-local-mod-source-load.md) | Desktop 需要直接读作者磁盘上的 Mod 源文件（corona.xml、独立清单、管理目录里的 mod.xml），但库只提供两条路：MetadataBuilder.Build 要求整棵源树、XSD 与输出目录，MetadataParser.Load 又只接受已展平产物。 |
| 2026-10-25 | implemented | process | [文档拆分为人类入口与 Agent 地图](../../notes/implemented/process/2026-10-25-agent-first-docs.md) | README.md 303 行、AGENTS.md 226 行，两个文件都在同时承担四类内容：作者写数据的教程、解析库 API、缓存行为、构建与发布流程。 |
| 2026-10-12 | implemented | architecture | [正文先下载到本地文件再解析与发布](../../notes/implemented/architecture/2026-10-12-metadata-transfer-to-local-file.md) | 库原先自己内联 HttpClient，把响应正文读成字节再写缓存：传输不可替换（宿主无法插手代理、重试或平台网络栈），也没法“先把正文落到本地再解析”。 |
| 2026-10-11 | implemented | feature | [Mod 附属身份与版本兼容声明](../../notes/implemented/feature/2026-10-11-mod-launch-compatibility.md) | Desktop 启动集需要知道哪些内容能够作为附属加载，及是否能够与选定主项或其他附属共同使用。 |
| 2026-10-09 | implemented | architecture | [已登记清单与图片的缓存读取节奏](../../notes/implemented/architecture/2026-10-09-registered-resource-cache-cadence.md) | 普通展示如果在每次读取时发 HTTP，或在命中图片缓存后再做后台条件校验，页面轮询就会放大请求。 |
| 2026-10-09 | implemented | feature | [语言标签统一为 zh 与 en](../../notes/implemented/feature/2026-10-09-unified-language-tags.md) | 仓库里跟语言有关的地方写法不统一：实体显示名、新闻标题／简介／正文、友情链接 Languages、清单 AddBig@Language 各写各的，zh-CN / en-US 与 zh / en 混用。 |
| 2026-10-05 | implemented | feature | [Mod 与 Application 的必填显示名](../../notes/implemented/feature/2026-10-05-required-displayname.md) | Mod 与 Application 是客户端产品列表、应用包下载与增量更新任务里直接展示给用户的实体。 |
| 2026-10-04 | implemented | architecture | [Metadata XML 共享加载与最后有效缓存](../../notes/implemented/architecture/2026-10-04-metadata-xml-runtime.md) | MetadataBuilder.Load 的 HTTP 路径每次下载并解析临时文件，不保存运行时缓存。 |
| 2026-10-04 | implemented | feature | [保持元数据版本 1.0](../../notes/implemented/feature/2026-10-04-metadata-schema-version.md) | Style 字段调整时，默认 SchemaVersion 被提高到 2.0。 |
| 2026-10-04 | implemented | feature | [Mod 页面自定义样式](../../notes/implemented/feature/2026-10-04-mod-style.md) | 修改前，本仓库中的元数据清单（metadata.xml）已经包含 <Style> 节点，但在实际使用与规范约束中存在以下… |
| 2026-10-02 | rejected | architecture | [Metadata 解析库的运行期本地缓存](../../notes/rejected/architecture/2026-10-02-runtime-metadata-cache.md) | 本提案原本想为根清单、包清单、媒体资源和跨进程快照建立统一缓存，并计划接入一个包含租约和回收机制的 MetadataRuntime。 |
