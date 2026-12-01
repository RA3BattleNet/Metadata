# Agent Note: 模组设置改为 SettingsBindings 声明式绑定

Status: proposed

## Problem

Metadata PR #22（`feat/mod-settings`）基于 127 个提交之前的 `main`，当前已经 `CONFLICTING`。它引入的 `Mod/Settings`、`Manifest/Settings/SettingRef`、`Injection` 和 `Dll@ID/@Protocol` 仍然是对的，但代码位置已经变了：

- 根节点模型与查询在 `Ra3.BattleNet.Metadata/MetadataQueryModels.cs`、`MetadataQueryExtensions.cs`；
- 解析在 `Reading/MetadataParser.cs`；
- 引用校验在 `Reading/MetadataValidator.cs`；
- 构建与继承在 `Building/MetadataBuilder.cs`、`Building/MetadataInheritance.cs`；
- 导出在 `Exporting/MetadataSourceExporter.cs`。

旧 PR 里 `ModSettingsContract.cs` 放在仓库根、构建器放在根目录，直接 rebase 会产生大面积假冲突。

同时，旧设计有两个实际使用上的问题：

1. `SettingRef` 只能挂固定动作，新增一种目标（客户端设置、插件 JSON 字段）就要再加一个动作元素，契约会越来越像补丁。
2. `Choice/Option@Value` 被直接当成 `AddBig@Language` 的包标记，导致界面值 `zh`/`en` 和游戏包标记 `chs`/`en` 混在一起。

Desktop PR #19 也落后 355 个提交，旧的 `InstallationRecord.InstalledSettingsXml` 路线已经被 `InstallationDocument` 格式 3 和 `ModLibraryStore` 取代。因此这次不做 rebase，而是从当前 `main` 重新落一遍契约。

## Proposal

### 1. 根定义与版本绑定分离

根 `Mod` 只放设置定义，ID 是 Mod 内局部 ID：

```xml
<Mod ID="Corona">
    <Settings>
        <Boolean ID="extra-units" Default="false">
            <DisplayName Language="zh">额外单位</DisplayName>
            <DisplayName Language="en">Extra units</DisplayName>
        </Boolean>
        <Choice ID="game-mode" Default="normal">
            <Option Value="normal" />
            <Option Value="crates" />
        </Choice>
    </Settings>
</Mod>
```

版本清单放 `<SettingsBindings>`，不再出现 `<Settings><SettingRef>`：

```xml
<Manifest ID="manifest-corona-3260" HashAlgorithm="CRC32C">
    <SettingsBindings>
        <Binding Source="ModSetting" Path="extra-units"
                 Target="Package" />

        <Binding Source="ModSetting" Path="game-mode"
                 Target="Dll"
                 Ref="crates"
                 When="crates" />
    </SettingsBindings>
</Manifest>
```

元素顺序：`Settings` 放在 `Mod` 的 `Style` 之后、`Packages` 之前；`Injection` 放在 `Manifest` 的 `Dependencies` 之后、`SettingsBindings` 之前；`SettingsBindings` 放在 `Injection` 之后、`SubManifest` 之前。旧清单没有这些节点时行为不变。

语言默认不写绑定：`ModSkudefContext` 启动时直接读客户端 `ModLanguage`。只有模组想自己选语言时，才声明 `Choice` 并加 `Source="ModSetting"` 的 `Language` 绑定。

`Binding` 字段按 WPF `Binding` 的含义拆开：

| 字段 | 含义 | 必填 |
|---|---|---|
| `Source` | `ModSetting` 或 `ClientSetting` | 是 |
| `Path` | Mod 设置 ID，或客户端设置名 | 是 |
| `Target` | `Package`、`Language`、`Dll`、`PluginFlag` | 是 |
| `Ref` | 目标自己的 ID；`Package` 省略时用 `Path`，`Dll`/`PluginFlag` 必填 | 视目标而定 |
| `Flag` | `PluginFlag` 在 `Payload@Adapter` 里的字段名 | 视目标而定 |
| `When` | 激活条件；布尔默认 `true`，Choice 必须落在 Option 内 | 否 |
| `FallbackValue` | 源缺失或不在 `Values` 时的回退值 | 否 |
| `Values` | 允许的源值集合，逗号分隔 | 否 |

`Target` 是闭合枚举，不写 `Skudef.` / `Dll.` 这类字符串前缀。目标种类由枚举决定，`Ref` 只负责该种类内部的 ID；`PluginFlag` 激活时写 `true`，不激活时写 `false`，v1 不支持任意字面值。转换规则由目标种类固定，不接受元数据传入任意转换器名。`Payload@Adapter` 选负载适配器，`Flag` 选该适配器认识的字段，两者不能混用。

绑定在启动时单向读取，不提供 `TwoWay`。设置界面写 `Settings.json`，不直接改运行期目标。

### 2. Path 与设置 ID 一一对应

- `Source="ModSetting"` 时，`Path` 必须等于 `Mod/Settings/Boolean@ID` 或 `Mod/Settings/Choice@ID`。
- `Source="ClientSetting"` 时，`Path` 必须是客户端设置白名单里的键；当前只允许 `ModLanguage`。
- 每个 `ModSetting` 绑定都要能解析到定义；每个设置定义至少被这个 Mod 的某一个版本绑定引用。根定义是 Mod 级的，旧版本仍可能使用它，所以按 Mod 跨版本检查，而不是要求每个清单都绑定。
- `(Source, Path, Target, Ref, Flag, When)` 作为唯一键，重复直接失败。
- `When` 必须落在该 Choice 的 Option 内；Boolean 只允许 `true` / `false`。

`Ref` 的对应关系：

| Target | `Ref` 必须对应 |
|---|---|
| `Package` | Skudef 的 `AddBig@Package`，或旧格式 `File@Package`；省略 `Ref` 时用 `Path` |
| `Language` | 不使用 `Ref` |
| `Dll` | `Dependencies/Dll@ID`，且该 DLL 必须声明 `Protocol` |
| `PluginFlag` | `Dependencies/Dll@ID`，且该 DLL 的 `Payload@Adapter` 认识 `Flag` |

设置与启动选项分开：

- `SettingsBindings` 只绑定持久设置（`Settings.json`）。
- 一次性启动选项（例如 Corona 的 `world-builder`）不是设置，不写进 `Mod/Settings`，也不写 Binding；启动入口直接把包名加入 `ModSkudefContext.Packages`。
- 以后如果要做统一的启动选项声明，另加 `Manifest/LaunchOptions`，不要混进 `Settings`。

Metadata 只校验结构、引用和包的声名关系；插件适配器具体认识哪些 flag 由 Desktop 的适配器注册表校验，避免客户端每加一个桥接字段就要改元数据仓库。

### 3. 语言标记统一为 zh / en

- 模组语言包标记统一写 `zh` / `en`，不再新写 `chs`。
- 旧清单里的 `chs` 继续可用：`ManifestMountPlanner` 比较前做规范化，`chs -> zh`、`english -> en`。
- 游戏引擎语言 `chinese_t` / `english` 不改；它只用于 `RA3_chinese_t_1.12.Skudef` 这类文件名，和模组包标记是两套东西。
- 语言默认由客户端直接提供：`ModSkudefContext.FromSettings` 已经把 `SettingJson.ModLanguage` 变成 skudef 语言，清单不需要写 `Language` 绑定。
- 只有确实需要独立语言的模组才声明 `Choice`，并写：

```xml
<Binding Source="ModSetting" Path="language"
         Target="Language"
         Values="zh,en"
         FallbackValue="zh" />
```

`Language` 目标直接读取选中项的 `Option@Language`，省略时用 `Option@Value`。新数据里两者通常都是 `zh` / `en`。

### 4. 注入与负载

注入协议和负载格式分开：

```xml
<Dependencies>
    <Dll ID="lyi" Name="Lyi.dll" KindOf="APPLICATION" Hash="A4A7924F" />
    <Dll ID="bridge" Name="RA3LuaBridge.dll" KindOf="APPLICATION" Hash="0D49B9A0"
         Protocol="lyi-plugin">
        <Payload Adapter="corona-lua" Profile="Corona" />
    </Dll>
    <Dll ID="enhancer" Name="Enhancer.dll" KindOf="APPLICATION" Hash="ECF02F39"
         Protocol="lyi-plugin">
        <Payload Adapter="enhancer-diagnostics" />
    </Dll>
    <Dll ID="crates" Name="ARCratesDll.dll" KindOf="APPLICATION" Hash="7E77F4E5"
         Protocol="easyhook" />
</Dependencies>

<Injection>
    <RequireDll Ref="lyi" />
    <InjectDll Ref="bridge" />
</Injection>
```

- `Protocol` 只允许 `lyi-plugin`、`easyhook`；未知协议构建失败。
- 同一清单最多一个 `lyi-plugin` 注入目标。
- `Payload@Adapter` 决定 Desktop 生成哪种 JSON；`Profile` 区分同一适配器的不同模组规则（例如 `corona-lua` 的 `Corona` / `ArmorRush`）。
- 无条件注入放 `<Injection>`；由设置决定是否注入的放 `<SettingsBindings Target="Dll">`。`Dll` 绑定命中即视为注入，同一 DLL 不需要再写 `<InjectDll>`。
- `Dll/CustomData` 仍然只表示 DLL 运行参数（当前仅 `utf8` + `log-file`），不当作设置项。

### 5. 安装快照

下载安装时把根定义和叶子绑定合并成 `<SettingsSnapshot>`：

```xml
<SettingsSnapshot>
    <Definitions>...</Definitions>
    <SettingsBindings>...</SettingsBindings>
</SettingsSnapshot>
```

Desktop 把它冻结在 `installations.xml` 的 `Installations/Installation/Version` 下。启动与离线设置只读这份快照，不回查线上根元数据。旧安装没有快照时，Desktop 回退到本地声明 + 叶子清单现场合成；再没有就按旧清单路线启动。

### 6. 实现顺序

1. `MetadataQueryModels.cs`：增加 `ModSettingDefinition`、`ModSettingOption`、`SettingsBinding`、`BindingSource`、`BindingTarget`、`ModSettingsSnapshot`。
2. `MetadataQueryExtensions.cs`：`ToMod` 解析 `Settings`；`ToManifestEntry` 解析 `SettingsBindings`、`Injection`、`Dll@ID/@Protocol`、`Dll/Payload`。
3. 新增 `SettingsBindingsContract.cs`：解析、快照序列化/回读、结构校验。
4. `Building/MetadataBuilder.cs`：在 `ValidateHard` 之后逐个 Mod 读取定义和每个版本的叶子绑定，做跨节点校验。
5. `Building/MetadataInheritance.cs`：把 `Settings` 加进显式合并；`SettingsBindings` 只在叶子，不参与继承。
6. `Metadata/MetadataSchema.xsd`、`Metadata/MetadataPublishSchema.xsd`：加新元素与协议枚举，`SchemaVersion` 继续 `1.0`。
7. `ManifestMountPlanner.cs`：语言比较走 `chs -> zh` 规范化。
8. 测试：`Ra3.BattleNet.Metadata.Tests/Queries/SettingsBindingsTests.cs`、`ManifestMountPlannerTests.cs`、`Building/ManifestParseTests.cs`。

### 7. 数据发布顺序

- 契约 PR 先合，不带真实模组数据。
- Desktop 支持 `SettingsBindings`、`zh`/`en` 和快照的版本先发布。
- 之后再合 Corona / AR 的新版本数据；已发布的旧清单（例如 Corona 3.258）不改。
- 旧客户端不认识 `SettingsBindings` 和 `Injection`，新数据提前发布会造成条件注入不生效、`zh` 语言包不挂载。数据 PR 必须晚于客户端发布。

### 8. 与旧 PR 的关系

- 新分支：Metadata `feat/settings-bindings`，Desktop `feat/settings-bindings`。
- Metadata PR #22 不合并、不 force-push；新 PR 描述里链接它作为参考。
- Desktop PR #19 同样由新 PR 取代。
- Desktop PR #194 先合并；新的设置 PR 再把 `ModPluginConfiguration.IsResurrection` 和两个全局诊断字段改为 `Protocol` + `Payload@Adapter` + `PluginFlag`。

## Acceptance criteria

- `Metadata.sln` 全部测试通过。
- 源树与发布物的 XSD 都接受 `<SettingsBindings>`、`<Binding>`、`<Injection>`、`<Payload>`。
- 解析结果里 `ModEntry.Settings`、`ManifestEntry.SettingsBindings`、`ManifestEntry.Injection`、`DllEntry.Id/Protocol/Payload` 都有值。
- 以下情况构建失败且错误指向具体 Mod/版本/绑定：
  - `Path` 找不到设置定义；
  - `When` 不在 Option 内；
  - 重复绑定键；
  - `Package` 的 `Ref` 没有被任何 Skudef/File 声明；
  - `Dll` 的 `Ref` 不是依赖 DLL 或没有 `Protocol`；
  - 同一清单两个 `lyi-plugin`；
  - 设置定义没有被任何版本引用。
- `chs` 旧清单在 `zh` 上下文下仍能挂载语言包。
- 快照序列化/回读往返一致，且不包含 XML 头。
- `node scripts/verify-docs.mjs --write` 与 `node scripts/verify-docs.mjs` 通过。

## Risks

- **旧客户端拿到新数据**：旧客户端不认识 `SettingsBindings`/`Injection`，条件注入和 `zh` 语言包都会失效。必须按“契约 → 客户端 → 数据”的顺序发布。
- **Path 与定义漂移**：根定义是 Mod 级、绑定是版本级，删除定义会影响旧版本。用“跨版本至少一次引用”校验，并保留旧清单快照。
- **适配器名与客户端能力漂移**：Metadata 只校验 `Payload@Adapter` 与 `Flag` 非空，Desktop 必须在启动时明确报未知适配器或未知字段，不能静默忽略。
- **语言别名范围过大**：只把 `chs` 映射到 `zh`、`english` 映射到 `en`；`chinese_t` 属于游戏引擎语言，不能一起吞掉。
- **继承合并顺序**：`Settings` 需要保序合并，同 ID 同类型原位覆盖；类型不一致必须失败，不能悄悄换成另一种控件。

## Alternatives considered

- **用全局唯一 ID 直接写 `Target="enhancer"`**：调用处最短，但要求每个目标都是带 ID 的声明对象。当前包只是 `AddBig@Package` / `File@Package` 上的字符串，语言是单例，没有可引用的目标对象；要这么做就得新增目标注册表并给包、语言补 ID，重复且容易和 DLL ID 撞名，所以 v1 用闭合枚举加 `Ref`。
- **把条件直接写在目标元素上（`<Dll WhenSetting="...">`）**：省掉绑定表，但一个目标可能有多个条件、一个设置也可能控制多个目标，条件会散在 `AddBig`、`Dll`、`Payload` 里，校验和界面都更难，所以不选。
- **按设置 ID 分组（`<Setting Ref="..."><Package .../></Setting>`）**：能去掉 `Source`/`Path` 重复，元素名天然就是目标种类；但和 WPF 扁平 `Binding` 的写法不同，每种目标要有自己的子元素和解析器，v1 先保留扁平绑定，目标种类继续增加时再评估。
- **保留 `SettingRef`，只做重命名**：改动最小，旧 PR 逻辑基本能用；但每加一种运行目标都要加动作元素，客户端设置、插件 JSON 字段会继续变成特例，所以不选。
- **把语言做成每个模组自己的 Choice**：界面可控，但和客户端全局语言重复，参考启动器也一直是全局语言；默认改为 `ClientSetting`，只有独立语言模组才声明 Choice。
- **保留 `chs` 作为规范值**：不用改客户端默认值和测试；但 `chs` 是拼音缩写，和客户端 UI 的 `zh`/`en`、游戏语言的 `chinese_t`/`english` 都不一致，长期会继续混用，所以改成 `zh`/`en` 并保留旧值别名。
- **把快照写回根元数据或缓存目录**：离线可读，但会随线上根刷新而漂移，历史版本无法固定；冻结在 `installations.xml` 的版本节点更符合现有安装事实模型。
- **直接 rebase 旧 PR**：保留提交历史，但 127 个提交的目录迁移会让冲突量远大于重写，且旧测试 API 已不存在，不选。
