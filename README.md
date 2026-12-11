# TTEcho-music（千千静听 · 网络音乐版）
好看！！好听！！鱼与熊掌兼得！
在 [Sonic853/TTPlayer](https://github.com/Sonic853/TTPlayer)（千千静听 5.7.9 社区复刻版）的播放列表窗口里，嵌入一套类似 [EchoMusic](https://github.com/hoowhoami/EchoMusic) 的网络音乐界面：推荐、播放历史、排行榜、搜索、电台，支持酷狗账号登录、在线播放、歌词缓存和“加入我的歌单”。

> **非官方项目**：与千千静听、百度、酷狗音乐、Sonic853、EchoMusic 均无隶属关系。本仓库源码不含原版千千静听的皮肤或用户数据；在播放器文件夹内新建 Skin 文件夹，皮肤放进去即可（推荐贵族的乐章、重回至爱等超美的皮肤）；原千千静听的音效插件也可以自行下载放到 Plugins 文件夹。Release 包内附的是 TTPlayerRebuild 组织以重建方式发布的 `ttpcomm.dll`、`ttpres.dll`，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

<p align="center">
  <img src="docs/经典.png" alt="TTEcho-music：音乐界面（含千千静听皮肤外框）" width="760">
  <img src="docs/重回至爱.png" alt="TTEcho-music：重回至爱（皮肤可自行查找）" width="760">
</p>

## 下载（解压即用）

到 [Releases](https://github.com/Aone-2025/TTEcho-music/releases) 下载最新的 `TTPlayerRebuild-Network-<日期>.zip`：

1. 解压到任意可写目录（例如 `D:\TTPlayer-Echo`，不要放 `C:\Program Files`）；
2. 双击 `TTPlayerRebuild.exe`；
3. 首次启动会自动生成配置，随后在网页界面右上角登录酷狗账号即可。

压缩包已包含主程序、`ttpcomm.dll`、`ttpres.dll`、MIT 插件、本地接口服务和 Node 运行时，**不需要**另外安装原版千千静听。默认界面由 `ttpres.dll` 提供；想换社区皮肤时，自行把皮肤放进 `Skin\` 即可。

## 功能

- **保留原版皮肤框架**：播放列表窗口的外框、按钮、皮肤切换逻辑仍是千千静听；切换皮肤时网页内容不丢失。
- **播放列表外观联动**：网络音乐窗口的背景、文字、高亮等颜色跟随当前皮肤，换肤时与主窗口同步变化；字体、字号仍可在主界面右键 → 千千选项 → 播放列表里设置。
- **网络音乐页签**：推荐 / 播放 / 排行榜 / 搜索 / 电台，在播放列表窗口内直接使用。
- **播放页**：显示当前正在播放的歌曲（高亮）和已播放历史（最新在前，自动去重，最多 300 首）；历史持久化到 `Music/data/history.json`，重启后仍在。历史列表右键可“删除”当前歌曲或“删除全部”。
- **右键菜单**：任意歌曲右键可播放、加入/移出“我喜欢”、加入账号里的“我的歌单”。
- **登录与音质**：酷狗扫码 / 短信登录，支持标准 / 高品质 / 无损。
- **千千缓存目录**：主播放器右键 → 千千选项 → 常规 → 千千缓存，可手动指定网络歌曲与歌词的缓存位置。
- **本地功能不受影响**：本地播放列表、歌词、均衡器、皮肤等仍由原程序处理。

## 目录结构

```
.
├─ src/                     # C++ 主程序（基于 Sonic853/TTPlayer，MIT）
├─ include/ cmake/ third_party/ docs/
├─ echo_backend/            # EchoBackend（C#，负责网络播放、缓存、历史、WebView2 宿主）
├─ Music/
│  ├─ server/               # KuGouMusicApi（MIT）Node 服务源码
│  ├─ web/                  # 网络音乐前端（部分改编自 EchoMusic，GPL-3.0）
│  └─ runtime/              # 打包时放入 node.exe（仓库不含）
├─ packaging/               # 打包与资源收集脚本
├─ LICENSES/                # 各第三方组件的许可证原文
├─ LICENSE                  # 本项目整体许可证：GPL-3.0
└─ THIRD_PARTY_NOTICES.md
```

## 构建

### 1. C++ 主程序

需要 Visual Studio（含“使用 C++ 的桌面开发”）、CMake 3.2x+，必须 **Win32/x86**。

```powershell
cmake -S . -B build -G "Visual Studio 18 2026" -A Win32 -DBUILD_TESTING=OFF -DTTPLAYER_STAGE_RUNTIME=OFF
cmake --build build --config Release --target TTPlayerRebuild --parallel 4
```

生成 `build/Release/TTPlayerRebuild.exe`。也可以使用 Ninja：

```powershell
cmd /c "call ""C:\BuildTools\VC\Auxiliary\Build\vcvars32.bat"" && cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DTTPLAYER_STAGE_RUNTIME=OFF && cmake --build build --target TTPlayerRebuild.exe"
```

首次配置会通过 CMake FetchContent 拉取 VC-LTL、WTL、YY-Thunks 等依赖，需要网络。

### 2. EchoBackend

```powershell
powershell -ExecutionPolicy Bypass -File echo_backend\build.ps1
```

脚本会自动寻找 Visual Studio 的 Roslyn `csc.exe`（也可用 `-CscPath` 指定），生成 `echo_backend\EchoBackend.exe`。

### 3. 前端与服务

`Music/web` 是纯静态文件，无需构建；`Music/server` 需要安装依赖：

```powershell
cd Music\server
npm ci --omit=dev
```

## 打包 Release

```powershell
powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1 `
  -Version 2026.12.09 `
  -NodeExe "D:\path\to\node.exe" `
  -AddInDir "D:\path\to\AddIn" `
  -SelfContained `
  -TtpCommDll "D:\components\ttpcomm.dll" `
  -TtpResDll "D:\components\ttpres.dll"
```

脚本会：

1. 构建（或用 `-SkipCpp` / `-SkipBackend` 跳过已构建产物）C++ 主程序与 EchoBackend；
2. 组装 `dist\TTPlayerRebuild-Network-<版本>\`；
3. 生成 `dist\TTPlayerRebuild-Network-<版本>.zip` 与 `SHA256SUMS.txt`。

`-SelfContained` 会把 `-TtpCommDll` / `-TtpResDll` 指定的两个重建 DLL 复制到包根目录，使解压后的目录可以直接运行。它们来自上游官方重建项目：

- https://github.com/TTPlayerRebuild/TTPlayerComm （`ttpcomm.dll`）
- https://github.com/TTPlayerRebuild/TTPlayerRes （`ttpres.dll`）

不加 `-SelfContained` 时生成的是“精简包”，需要放进已有的千千静听目录使用。

Release 包**不包含**以下内容：

- `Skin\`（原版/社区皮肤，版权归各自作者；默认界面来自 `ttpres.dll`）
- `Music\data\`（登录 Cookie、配置、历史）
- `Music\Cache\`（歌曲缓存）
- `PlayList\*.ttbl`（用户播放列表）

## 安装

1. 解压 Release 压缩包到任意可写目录。
2. 运行 `TTPlayerRebuild.exe`。
3. 首次使用建议：
   - 主播放器右键 → 千千选项 → 常规 → **千千缓存**，指定缓存目录；
   - 在播放列表窗口的网页界面里登录酷狗账号。

如果需要把某台机器上的原版皮肤收集到测试目录，可以用：

```powershell
powershell -ExecutionPolicy Bypass -File packaging\collect-assets.ps1 `
  -Source "C:\Program Files (x86)\TTPlayer" `
  -Target "dist\TTPlayerRebuild-Network-2026.12.09"
```

> 该脚本只用于本机自用；收集出来的皮肤等原版资源**不要**再次分发。

## 网络接口说明

网络音乐接口来自第三方项目 [KuGouMusicApi](https://github.com/MakcRe/KuGouMusicApi)（MIT），属于非官方接口。登录、播放、歌单操作都依赖酷狗服务，可能随平台调整失效；请使用自己的账号并自行承担风险，不要用于商业用途或批量下载。

## 许可

- 本项目整体以 **GNU GPL v3.0** 发布，全文见 [LICENSE](LICENSE)。
- `src/` 等来自 Sonic853/TTPlayer 的代码仍为 **MIT**，原始许可证见 [LICENSES/TTPlayer-MIT.txt](LICENSES/TTPlayer-MIT.txt)，版权归 Sonic853 所有。
- `Music/web/` 的部分界面与实现改编自 [hoowhoami/EchoMusic](https://github.com/hoowhoami/EchoMusic)（GPL-3.0）。
- `Music/server/` 来自 KuGouMusicApi（MIT），见 [LICENSES/KuGouMusicApi-MIT.txt](LICENSES/KuGouMusicApi-MIT.txt)。
- `ttpcomm.dll`、`ttpres.dll` 是 [TTPlayerComm](https://github.com/TTPlayerRebuild/TTPlayerComm) / [TTPlayerRes](https://github.com/TTPlayerRebuild/TTPlayerRes) 的官方重建构建，上游仓库暂未声明开源许可证；本项目与上游 Release 一样原样附带，未作修改。
- Node.js、WebView2 等组件的许可证见 `LICENSES/`。

## 致谢

- [Sonic853/TTPlayer](https://github.com/Sonic853/TTPlayer)：千千静听复刻版主程序
- [hoowhoami/EchoMusic](https://github.com/hoowhoami/EchoMusic)：网络音乐界面参考
- [KuGouMusicApi](https://github.com/MakcRe/KuGouMusicApi)：酷狗接口服务
- 千千静听社区的所有皮肤与插件作者

## 免责声明

本项目仅供学习和个人使用，不提供任何音源下载，不绕过付费/版权限制。所有音乐版权归原作者及平台所有。因使用本项目产生的账号、数据或法律风险由使用者自行承担。

---

Copyright (C) 2026 TTPlayer-Echo contributors
