# 第三方组件与许可说明

本项目包含或依赖以下第三方作品。各组件的版权归其原作者所有，许可证原文放在 `LICENSES/`。仓库源码本身以 GPL-3.0 发布；Release 包按下面的说明重新分发对应的官方构建产物。

## 1. TTPlayer / TTPlayerRebuild（C++ 主程序）

- 来源：https://github.com/Sonic853/TTPlayer
- 许可证：MIT
- 版权：Copyright (c) 2026 Sonic853
- 许可证原文：`LICENSES/TTPlayer-MIT.txt`
- 说明：`src/`、`include/`、`cmake/`、`third_party/`、`docs/` 以及根目录构建脚本来自该项目，本项目在其基础上增加了网络音乐宿主集成与“千千缓存”等修改。上游 README 保留为 `README_UPSTREAM.md` / `README_UPSTREAM_chs.md`。

## 2. EchoMusic（网络音乐前端参考）

- 来源：https://github.com/hoowhoami/EchoMusic
- 许可证：GNU GPL v3.0
- 说明：`Music/web/` 的部分界面布局、交互和实现改编自 EchoMusic。按 GPL-3.0 要求，本项目整体以 GPL-3.0 发布并提供完整源码。

## 3. TTPlayerHttps / TTPlayerLrcsh（MIT 插件）

- 来源：https://github.com/TTPlayerRebuild/TTPlayerHttps 、 https://github.com/TTPlayerRebuild/TTPlayerLrcsh
- 许可证：MIT
- 说明：Release 中的 `AddIn/ttp_https.dll`、`AddIn/ttp_lrcsh.dll` 来自上述项目的最新正式 Release，用于 HTTPS 支持和在线歌词搜索。本项目仅重新分发其官方构建产物。

## 4. TTPlayerComm / TTPlayerRes（运行库重建）

- 来源：https://github.com/TTPlayerRebuild/TTPlayerComm 、 https://github.com/TTPlayerRebuild/TTPlayerRes
- 版权：Copyright (c) 2026 Sonic853（构建产物中的 CompanyName 字段）
- 说明：Release 中的 `ttpcomm.dll`、`ttpres.dll` 是上述项目的官方重建构建，分别提供千千静听公共库和默认资源/皮肤。上游 Sonic853/TTPlayer 的 Release 也以同样方式打包这两个文件；本项目仅原样重新分发，未做修改，也未声明对其拥有任何额外权利。
- 版本：`ttpcomm.dll` 2026.11.14（SHA256 `3a6e9d4f…e7b0c4d`）；`ttpres.dll` 5.7.9 / 2026.11.10（SHA256 `e28227e7…c394ed86`）。
- 注意：这两个上游仓库目前未声明开源许可证。若原作者提出要求，本项目会立即停止分发相应文件并从 Release 中移除；仓库源码不依赖这两个二进制即可构建。

## 5. KuGouMusicApi（Node 接口服务）

- 来源：https://github.com/MakcRe/KuGouMusicApi
- 许可证：MIT
- 版权：Copyright (c) Lines
- 许可证原文：`LICENSES/KuGouMusicApi-MIT.txt`
- 说明：`Music/server/` 来自该项目，仅用于个人学习。接口为非官方接口，可能与酷狗音乐服务条款冲突，使用者自行承担风险。

## 6. Node.js（可选运行时）

- 来源：https://nodejs.org/
- 许可证：MIT（含部分第三方组件，详见 `LICENSES/Node.txt`）
- 说明：Release 包可选择附带 `Music/runtime/node.exe`，仅为方便运行本地接口服务。

## 7. Microsoft Edge WebView2

- 来源：https://developer.microsoft.com/microsoft-edge/webview2/
- 许可证：Microsoft 软件许可条款，见 `LICENSES/WebView2.txt`
- 说明：`Music/Microsoft.Web.WebView2.*.dll`、`WebView2Loader.dll` 来自 WebView2 SDK；运行时依赖系统安装的 Evergreen WebView2 Runtime。

## 8. 原版千千静听资源（不随本项目分发）

以下内容属于原版千千静听或其社区作者，**不在本仓库和 Release 中**：

- `Skin/` 皮肤（美术资源版权归各皮肤作者）
- 原版 `AddIn/` 插件（TTPlayerRebuild 组织以 MIT 发布的重建插件除外）
- `TTPlayer.exe`、`TTPlayer.rll` 等原版可执行文件
- 用户数据：`Music/data`、`Music/Cache`、`PlayList`

默认界面由 `ttpres.dll` 提供，因此没有 `Skin/` 也能运行；想要社区皮肤请自行放入 `Skin/`。

## 9. 免责声明

本项目与千千静听、百度、酷狗音乐、Sonic853、EchoMusic 均无隶属关系，不代表其立场。项目仅供学习和个人使用，不提供音源下载，不绕过任何付费或版权限制。
