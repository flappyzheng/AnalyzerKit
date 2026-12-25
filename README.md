# AnalyzerKit

通用 C# Roslyn 分析器：约束“生命周期对象引用”（静态捕获、组件缓存）。不依赖任何游戏框架，被分析的类型、宿主基类、引用包装类型全部可配置。

默认配置面向 Fantasy-Next（`Fantasy.Scene` / `Fantasy.Network.Session` / `Fantasy.Entitas.Entity`），其他项目可以直接用配置覆盖。

## 规则

| ID | 说明 | 默认严重级别 |
|----|------|--------------|
| `AK0001` | 静态字段/属性持有受生命周期管理的类型（含数组、泛型参数、子类/基类链） | Error |
| `AK0002` | 宿主类型（默认 `Fantasy.Entitas.Entity` 派生类）的实例字段/属性缓存受管上下文类型（默认 Scene/Session） | Error |

引用包装类型（默认按简单名 `EntityRef` / `EntityReference` / `SessionRef`，也可写完整类型名）内部持有受管类型不报错：
例如 Fantasy 自带的 `EntityReference<T>` 或业务封装的 `EntityRef<T>`（内部带 `IsDisposed` 校验）。

### 运行时配套：`AnalyzerKit.Fantasy`

`src/AnalyzerKit.Fantasy/`（net10.0，引用 `Fantasy-Next.Server`）提供开箱即用的安全引用包装：

- `AnalyzerKit.Fantasy.EntityRef<T>`：包装 `Fantasy.EntityReference<T>` 并额外校验 `IsDisposed`，覆盖销毁窗口；
- `AnalyzerKit.Fantasy.SessionRef`：包装 `Fantasy.Network.Session`，读取时校验 `IsDisposed`。

```xml
<ProjectReference Include="path/to/AnalyzerKit/src/AnalyzerKit.Fantasy/AnalyzerKit.Fantasy.csproj" />
```

```csharp
using AnalyzerKit.Fantasy;

EntityRef<Scene> _scene;          // 替代 static Scene / 字段 Scene
SessionRef _session;              // 替代字段 Session
```

分析器默认 `wrapper_type_names` 已包含这三个简单名；其他框架可在自己的运行时包里提供同名包装，不强制引用本项目。

## 配置

配置项支持三种方式，优先级：`.editorconfig`（按文件） > `.analyzerkit` 文件（按源码目录向上查找） > MSBuild 属性（全局） > 默认值。

| 含义 | `.editorconfig` 键 | `.analyzerkit` 键 | MSBuild 属性 |
|------|-------------------|-------------------|--------------|
| 禁止静态持有的类型（完整名，`;`/`,` 分隔） | `analyzer_kit_tracked_types` | `tracked_types` | `AnalyzerKitTrackedTypes` |
| 宿主类型（实例字段检查应用到其派生类） | `analyzer_kit_owner_types` | `owner_types` | `AnalyzerKitOwnerTypes` |
| 宿主类型禁止缓存的成员类型 | `analyzer_kit_forbidden_owner_member_types` | `forbidden_owner_member_types` | `AnalyzerKitForbiddenOwnerMemberTypes` |
| 引用包装类型（简单名或完整名） | `analyzer_kit_wrapper_type_names` | `wrapper_type_names` | `AnalyzerKitWrapperTypeNames` |
| 跳过分析的路径前缀 | `analyzer_kit_exclude_path_prefixes` | `exclude_path_prefixes` | `AnalyzerKitExcludePathPrefixes` |

列表配置为 `none` 表示禁用对应检查；空/不配则使用默认值。

### 默认值

```
AnalyzerKitTrackedTypes              = Fantasy.Scene;Fantasy.Network.Session;Fantasy.Entitas.Entity
AnalyzerKitOwnerTypes                = Fantasy.Entitas.Entity
AnalyzerKitForbiddenOwnerMemberTypes = Fantasy.Scene;Fantasy.Network.Session
AnalyzerKitWrapperTypeNames          = EntityRef;EntityReference;SessionRef
AnalyzerKitExcludePathPrefixes       = (空)
```

### 方式一：.analyzerkit 文件（Unity 推荐）

Unity 2022.3 不会把 `.editorconfig` 传给 Roslyn（编译 rsp 里没有 `-analyzerconfig`），且 `.asmdef` 不支持 MSBuild 属性。
所以在 Unity 工程根目录放一个 `.analyzerkit`（key=value），分析器会从每个源码文件所在目录向上查找最近的配置文件，同一工程内所有 asmdef / 包源码都适用：

```ini
# RollsRoyce 客户端示例
tracked_types=Fantasy.Scene;Fantasy.Session
owner_types=Fantasy.Entitas.Entity
forbidden_owner_member_types=Fantasy.Scene;Fantasy.Session
wrapper_type_names=EntityRef;EntityReference;SessionRef
# 框架/第三方源码（用户改不了）不参与分析
exclude_path_prefixes=Library/PackageCache/;Packages/
```

支持 `#` 注释，多个值用 `;` 或 `,` 分隔；路径匹配忽略大小写，同时匹配相对路径和绝对路径中的 `/前缀`。

### 方式二：.editorconfig

在项目根目录 `.editorconfig` 中按文件前缀配置，例如：

```ini
[*.cs]
analyzer_kit_tracked_types = MyGame.Scene;MyGame.Session
analyzer_kit_owner_types = MyGame.Entity
analyzer_kit_forbidden_owner_member_types = MyGame.Scene;MyGame.Session
analyzer_kit_wrapper_type_names = SceneRef;SessionRef
analyzer_kit_exclude_path_prefixes = Library/PackageCache/;Packages/
```

也可以按目录/文件覆盖（Roslyn 的 analyzer config 按语法树生效）：

```ini
[Assets/Scripts/Game/**/*.cs]
analyzer_kit_tracked_types = MyGame.Scene
```

### 方式三：MSBuild 属性

在 `.csproj` 中声明属性并暴露给编译器（`CompilerVisibleProperty`）：

```xml
<PropertyGroup>
  <AnalyzerKitTrackedTypes>MyGame.Scene;MyGame.Session</AnalyzerKitTrackedTypes>
  <AnalyzerKitOwnerTypes>MyGame.Entity</AnalyzerKitOwnerTypes>
  <AnalyzerKitForbiddenOwnerMemberTypes>MyGame.Scene;MyGame.Session</AnalyzerKitForbiddenOwnerMemberTypes>
  <AnalyzerKitWrapperTypeNames>SceneRef;SessionRef</AnalyzerKitWrapperTypeNames>
  <AnalyzerKitExcludePathPrefixes>Library/PackageCache/;Packages/</AnalyzerKitExcludePathPrefixes>
</PropertyGroup>

<ItemGroup>
  <CompilerVisibleProperty Include="AnalyzerKitTrackedTypes" />
  <CompilerVisibleProperty Include="AnalyzerKitOwnerTypes" />
  <CompilerVisibleProperty Include="AnalyzerKitForbiddenOwnerMemberTypes" />
  <CompilerVisibleProperty Include="AnalyzerKitWrapperTypeNames" />
  <CompilerVisibleProperty Include="AnalyzerKitExcludePathPrefixes" />
</ItemGroup>
```

## 引用方式

### 1. 仓库源码引用（推荐，与 OpsKit/RoomKit 同风格）

```xml
<PropertyGroup>
  <AnalyzerKitRoot Condition="'$(AnalyzerKitRoot)' == ''">$(MSBuildThisFileDirectory)..\..\..\AnalyzerKit\</AnalyzerKitRoot>
</PropertyGroup>

<ItemGroup>
  <ProjectReference Include="$(AnalyzerKitRoot)src\AnalyzerKit\AnalyzerKit.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
</ItemGroup>
```

### 2. NuGet 包

```bash
dotnet pack src/AnalyzerKit/AnalyzerKit.csproj -c Release -o artifacts
# 把 AnalyzerKit.1.0.0.nupkg 放进私有源（或本地目录）
```

```xml
<PackageReference Include="AnalyzerKit" Version="1.0.0" PrivateAssets="all" />
```

包内只有 `analyzers/dotnet/cs/AnalyzerKit.dll`，不会给项目引入任何运行时依赖。

### 3. Unity 工程

1. 构建 `AnalyzerKit.dll`（`dotnet build src/AnalyzerKit/AnalyzerKit.csproj -c Release`），复制到 `Assets/Plugins/AnalyzerKit/`；
2. `.meta` 使用 `PluginImporter`（所有平台 `enabled: 0`、`validateReferences: 0`），并带 `labels: [RoslynAnalyzer]`（等价于 Inspector 勾选 **Roslyn Analyzer**）；
3. 在 Unity 工程根目录放 `.analyzerkit` 配置文件（见上方“方式一”）；
4. 用框架自带的 `Fantasy.EntityReference<Scene>` 或 `AnalyzerKit.Fantasy` 的 `EntityRef<T>` / `SessionRef` 替换静态 `Scene`/字段引用即可通过 AK0001；需要保留的全局单例可在声明处用 `#pragma warning disable AK0001` 局部抑制并写明原因；
5. 框架/第三方源码目录（`Library/PackageCache/`、`Packages/`）建议配到 `exclude_path_prefixes`，避免分析无法修改的第三方代码。

> 客户端实际配置可参考 `RollsRoyceClient/RollsRoyce/.analyzerkit`（`Fantasy.Scene` / `Fantasy.Session`；客户端静态 ECS 入口持有 Entity 组件属于架构约定，未把 `Fantasy.Entitas.Entity` 列入 `tracked_types`）。

## 实现说明

- 类型匹配用“无命名空间别名、无可空修饰符”的完整名（`Outer.Inner` 用点连接），因此 `Scene?`、`Dictionary<string, Session>`、`Session[]`、子类字段都能被识别；
- 只分析源码中声明的字段/属性（跳过隐式成员、枚举、生成代码）；
- 诊断定位在成员声明处，报错名称与实际命中的配置类型一致。

## 开发 / 测试

```bash
dotnet test tests/AnalyzerKit.Tests/AnalyzerKit.Tests.csproj -c Release
```

测试用 Roslyn 内存编译 + `WithAnalyzers(...).GetAnalyzerDiagnosticsAsync()`，覆盖静态捕获、集合/数组、基类链、包装类型豁免、`.editorconfig`、`.analyzerkit`、`exclude_path_prefixes`、MSBuild `build_property.*`、`none` 禁用等场景。
