# Penumbra Mod Preview

在 **Penumbra → 模组列表** 这一列悬停任意 Mod，即可在鼠标旁看到该 Mod 的总览预览。它不会启用 Mod、不会改动当前角色，也不会修改你的收藏或角色档案。

> 独立的 Dalamud 伴随插件，不需要修改 Penumbra 本体。

## 功能

- **悬停整行 Mod 显示总览**
  - Penumbra 的模组列表用 ImGui `TreeNodeEx` 绘制每一行；插件钩住 native `igTreeNodeEx_Str`，再按 Penumbra `GetModList` 返回的目录/名称把行对应到 Mod。
  - 汇总该 Mod 的默认数据与全部选项，而不是只预览某一个选项。
  - 指针离开该行后，卡片约 0.2 秒内消失。
- **动作 / 动画 Mod：火柴人 GIF 循环预览**
  - 找出该 Mod 的 `.pap` 文件，读取 PAP 头和动画表。
  - 从当前角色主骨架读取 PAP 被剥离的骨骼名称，通过客户端自带的 Havok 运行时采样 `hkaAnimatedSkeleton`。
  - 映射 `j_kosi`、`j_sebo_a/b/c`、`j_kubi`、`j_kao`、`j_sako_l/r`、`j_ude_a/b_l/r`、`j_te_l/r`、`j_asi_a/b/c_l/r` 等关键骨骼。
  - 将 Havok 的局部骨骼变换沿 `hkaSkeleton.ParentIndices` 合成为模型空间位置，再投影成 2D；肩→肘→手、髋→膝→脚→脚趾完整连通，不再把局部偏移直接当成关节坐标。
- 在总览卡片中以 2×2 四视角（正视 / 右侧 / 背视 / 顶视）按 30 fps 同步循环播放 2D 火柴人动画（GIF 效果），显示动画名、时长、帧数与 `GIF 循环` 标记。
  - 支持没有动画名称表的 PAP，也支持从多个候选 PAP 中自动挑选第一个可采样的文件。
- **非动作 Mod：效果图总览**
  - 模型替换 / 贴图 / 服装 Mod：在后台读取实际 `.mdl` 网格、`.mtrl` 材质与 `.tex` 贴图，用软件光栅化渲染完整的 Mod 模型效果图（灰色渐变背景）。
  - 角色服装的 `.mtrl` 颜色集（Dawntrail `_id` 贴图 + `2n/2n+1` 成对颜色表行）会按游戏规则映射为真实配色；材质启用 Diffuse Texture shader key（`B616DC5A`）且存在 `_d` 漫反射贴图时改为使用 `_d` 的真实颜色，直接贴图 Alpha 仅在材质启用 alpha threshold 时参与透明。
  - TEX 的 `0x1450` / `0x1451` 原始 BGRA 与 BC5 / BC4 格式直接解码基础 mip，避免 Lumina 的 B8G8R8A8 转换在部分文件上只写入开头像素而把法线 Blue 透明通道变成 0；其余格式用 Lumina，BC7 等再由 Penumbra 随附的 OtterTex / DirectXTex 解码。
  - 透明衣物会读取材质的 `g_AlphaThreshold` 常量与法线贴图 Blue 通道（以及直接贴图 Alpha），用半透明混合/镂空通道绘制，不再把透明区域画成不透明色块。
  - 光栅化读取每个材质的 `ShaderPackage.Flags` bit 0（`HideBackfaces`，对应 Penumbra 材质编辑器“隐藏背面”复选框）：开启时按三角形绕序剔除背面，关闭时双面渲染；并使用随视角旋转的法线着色，避免背部裙摆从正面透出并保持四视角明暗一致。
  - 模型与材质、贴图的对应关系按“模型→同槽位材质路径（模型所在 equipment/accessory 的 material 目录）→材质文件名/路径→材质内贴图路径→当前选项的实际重定向文件”建立；避免同名的饰品材质覆盖装备材质，同一游戏路径被后选中的选项覆盖时以最后一个选项为准。
  - 读取当前选项的 IMC 变体开关与 Imc 操作，按装备槽计算生效的 AttributeMask：以 `Imc` 组的 `DefaultEntry.AttributeMask` 为基准、对选中项做异或（OFF 类选项可关闭属性位），无保存选择时按组的 `DefaultSettings`；再按模型自身的属性名表把 `atr_tv_*` / `atr_dv_*` 等变体属性映射到对应位，非变体属性保持启用，只渲染被启用属性对应的子网格。
  - 没有随 Mod 提供 `.mtrl` 的模型会尝试从游戏数据解析同路径的默认材质，并在该材质有任意贴图被 Mod 重定向时套用默认配色与 Mod 贴图；材质完全未解析的身体仍显示为中性人台。
  - 贴图角色识别兼容 `_id` / `id`、`_d` / `diffuse` / `albedo` / `basecolor`、`_n` / `normal` / `norm`、`_m` / `mask` 等命名；没有颜色贴图但存在颜色表的材质会直接使用默认颜色行。
  - 每个模型卡片输出 **512×512 四视角**（正面 / 右侧 / 背面 / 左侧，2×2 排列），便于观察服装背面、侧缝和透明区域。
  - 模型内自带的未替换身体材质显示为中性服装模特躯干/四肢；Mod 提供的衣物、鞋袜、饰品保持原模型与原配色渲染。
  - 优先使用 Penumbra 当前角色集合里该 Mod **实际选中的选项**（通过 `Penumbra.GetCollection` 与 `Penumbra.GetCurrentModSettingsWithTemp` IPC 读取，包含临时选项，500 毫秒刷新，选项变化后自动重新渲染）；没有保存设置时回退到“默认数据 + 非 Multi 组的第一个非空选项”。
  - 渲染在后台线程完成，并按 Mod 总览缓存为 512×512 贴图；首次悬停会显示“正在渲染完整模型与贴图…”，完成后再次悬停即可立即看到。
  - 悬停总览卡片会读取 Penumbra 模组列表所在窗口的矩形，自动放到窗口左侧或右侧以免遮挡列表；动画火柴人用蓝/粉区分左右臂、绿/橙区分左右腿，左右手/脚端点使用对应高亮色。
  - 悬停模组右侧设置面板里的选项（复选框 / 单选项 / 下拉列表选项）时，会把该选项叠加到当前其它已选设置上生成对应预览；动作 Mod 会切换到该选项对应的 PAP 动画，模型 / 贴图 Mod 渲染该选项的模型与贴图。
  - 悬停更换贴图的选项（选项文件中包含 `.tex`）时，其余模型设置仍使用当前生效的选项（体型、部件等），只覆盖该贴图选项；四视角中的右下角改为该选项的主贴图原图（优先 `_d` / diffuse，其次 `_id`），并标注“贴图原图”。
- 只要 Mod 自带本地预览图（`meta.json` 的 `Image` 或 `CoverImage/` 目录且可读取），总览卡片就优先直接显示该图；没有本地预览图或关闭该开关时才生成模型 / 火柴人效果图。
  - Mod 自带预览图 / `CoverImage` 在悬浮卡片中按原图宽高比等比缩放（contain），不会拉伸成正方形。
  - 界面 / 特效 / 其他 Mod：显示 Mod 原始预览图（若提供）与文件摘要。
  - 汇总该 Mod 所有选项里的模型、贴图和材质，而不是只画火柴人。
  - 不会把 Mod 应用到角色，也不会改变装备。
- **不修改角色**
  - 预览只读 Mod 文件；不会向 Penumbra 写入临时 Mod 设置。

## 安装

1. 需要 **Dalamud API 15** 和 **Penumbra**。
2. 用 `dotnet build PenumbraModPreview.slnx -c Release` 构建，或下载 Release 的 zip。
3. 将构建产物里的 `PenumbraModPreview.dll`、`PenumbraModPreview.Core.dll`、`PenumbraModPreview.json` 放到 Dalamud 的 dev plugins 目录，或把 `latest.zip` 作为开发插件加载。

## 使用

打开 Penumbra → **模组列表**，把鼠标指针放在左侧模组列表的任意一行上：

- 动画 Mod：显示四视角循环火柴人 GIF 预览。
- 模型替换 / 贴图 Mod：显示实际模型 + 贴图渲染效果图（灰色背景，不带头部/手部的服装展示模特姿态）。

| 命令 | 作用 |
| --- | --- |
| `/pmp` 或 `/pmodpreview` | 打开/关闭设置窗口 |
| `/pmp on` / `/pmp off` | 启用/停用悬停预览 |
| `/pmp refresh` | 清理 Mod、动画、贴图与模型效果图缓存 |

设置窗口里可以开关：启用悬停预览、优先显示 Mod 自带预览图 / `CoverImage`。

## 构建与测试

需要 .NET 10 SDK 和 Dalamud 开发文件（默认路径为 `%AppData%\XIVLauncher\addon\Hooks\dev`；可通过 `DALAMUD_HOME` 覆盖）。

```powershell
dotnet build PenumbraModPreview.slnx -c Release
dotnet test --project PenumbraModPreview.Tests/PenumbraModPreview.Tests.csproj -c Release
```

把真实 Mod 文件夹作为环境变量可以运行 PAP / meta.json 冒烟测试：

```powershell
$env:PMP_REAL_MODS = "<你的 Penumbra Mod 目录>"
dotnet test --project PenumbraModPreview.Tests/PenumbraModPreview.Tests.csproj -c Release
```

## 上传到 GitHub 与 Dalamud 订阅

1. 在 GitHub 创建一个公开仓库（例如 `PenumbraModPreview`），把本目录（`PenumbraModPreview/` 文件夹里的内容）作为仓库根目录提交并推送到 `main`：

   ```powershell
   cd PenumbraModPreview
   git init -b main
   git add .
   git commit -m "Initial release"
   git remote add origin https://github.com/EvelynnMoringStar/PenumbraModPreview.git
   git push -u origin main
   ```

2. 确认 `PenumbraModPreview/PenumbraModPreview.csproj` 的 `<Version>` 与 tag 对应（例如版本 `0.1.0.0` 对应 tag `v0.1.0.0`），然后推送 tag：

   ```powershell
   git tag v0.1.0.0
   git push origin v0.1.0.0
   ```

   GitHub Actions 会自动构建、运行测试、创建 Release（包含 `PenumbraModPreview-0.1.0.0.zip` 和 `repo.json`），并把实际版本号、仓库地址和下载链接写回 `main` 分支的 `repo.json`。`repo.json` 里的 `YOUR_GITHUB_USER` 占位符会在这一流程中被替换，无需手动修改。

3. Dalamud 自定义插件订阅地址：

   - 推荐：`https://raw.githubusercontent.com/EvelynnMoringStar/PenumbraModPreview/main/repo.json`
   - 或使用最新 Release 附件：`https://github.com/EvelynnMoringStar/PenumbraModPreview/releases/latest/download/repo.json`

   打开 Dalamud 安装器 → Settings → Experimental → Custom Plugin Repositories，填入上面的地址并保存，然后在插件列表搜索 `Penumbra Mod Preview` 安装。

- 如果仓库启用了分支保护、机器人无法推回 `repo.json`，发布后手动把 `repo.json` 中的 `RepoUrl`、`AssemblyVersion`、`DownloadLinkInstall`、`DownloadLinkUpdate` 改为实际仓库地址和 Release 资源地址。
- 仓库目前没有替作者选择许可证，如需开源协议请按需添加 `LICENSE`。

## 说明与边界

- 动画采样调用游戏进程内的 Havok，必须随 FFXIV / Dalamud 运行；离线解析器只负责 PAP 头和动画表。
- 火柴人预览是卡片内的实时循环动画（GIF 效果），不会导出独立 `.gif` 文件。
- 模型效果图是本地软件光栅化的 Mod 实际网格 + 材质/颜色集 + 贴图 + 透明通道，不是游戏内 3D 实时截屏；不会读取或渲染角色的个性化身体，也不会修改角色的装备或 Mod 设置。
- 四视角图固定输出为 512×512（每格 256×256），透明材质采用近似半透明混合而非游戏的完整多层渲染；极复杂的 Mod 仍需几百毫秒到数秒生成。
- 模型内自带的未替换身体材质会渲染为中性服装模特，因此服装 Mod 通常显示无头/无手的服装展示人台；这是为了集中展示 Mod 本身的模型与贴图。
- 为保证响应速度，每个模型效果图固定渲染为 512×512，贴图采样在 512 像素上限内进行；首次渲染某个 Mod 需要几百毫秒到数秒，结果缓存在内存中，`/pmp refresh` 或重载插件后清空。
- 一个 Mod 有多个 PAP 时，预览最多尝试前 6 个可读 PAP，并显示第一个成功采样的动画。
- 大幅 Mod 或第一次读取大贴图时，首次悬停会有一点解码等待；结果会按文件修改时间缓存。

## 目录结构

```text
PenumbraModPreview/
  PenumbraModPreview.Core/       # PAP、meta.json、Mod 总览聚合、火柴人投影、贴图筛选（可离线测试）
  PenumbraModPreview/            # Dalamud 插件、Penumbra IPC、模组列表悬停钩子、总览卡片
  PenumbraModPreview.Tests/      # xUnit 测试与真实 Mod 冒烟测试
  repo.json                      # Dalamud 仓库模板
  .github/workflows/             # 构建/发布工作流
```

## 许可与致谢

本插件使用公开的 Penumbra IPC 与 Dalamud API；没有复制 Penumbra 源文件。PAP 头部结构、`hkaSplineCompressedAnimation` 采样思路和关键骨骼命名参考了 FFXIV 社区的公开格式资料。
