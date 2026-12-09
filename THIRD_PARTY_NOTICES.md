# 第三方组件与许可说明

本项目包含或依赖以下第三方作品。各组件的版权归其原作者所有，许可证原文放在 `LICENSES/`。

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
- 说明：Release 中的 `AddIn/ttp_https.dll`、`AddIn/ttp_lrcsh.dll` 来自上述项目的最新正式 Release，用于 HTTPS 支持和在线歌词搜索。它们仍归原作者所有，本项目仅重新分发其官方构建产物。

## 4. KuGouMusicApi（Node 接口服务）

- 来源：https://github.com/MakcRe/KuGouMusicApi
- 许可证：MIT
- 版权：Copyright (c) Lines
- 许可证原文：`LICENSES/KuGouMusicApi-MIT.txt`
- 说明：`Music/server/` 来自该项目，仅用于个人学习。接口为非官方接口，可能与酷狗音乐服务条款冲突，使用者自行承担风险。

## 5. Node.js（可选运行时）

- 来源：https://nodejs.org/
- 许可证：MIT（含部分第三方组件，详见 `LICENSES/Node.txt`）
- 说明：Release 包可选择附带 `Music/runtime/node.exe`，仅为方便运行本地接口服务。

## 6. Microsoft Edge WebView2

- 来源：https://developer.microsoft.com/microsoft-edge/webview2/
- 许可证：Microsoft 软件许可条款，见 `LICENSES/WebView2.txt`
- 说明：`Music/Microsoft.Web.WebView2.*.dll`、`WebView2Loader.dll` 来自 WebView2 SDK；运行时依赖系统安装的 Evergreen WebView2 Runtime。

## 7. 原版千千静听运行资源（不随本项目分发）

以下内容属于原版千千静听或其社区作者，**不在本仓库和 Release 中**：

- `Skin/` 皮肤（美术资源版权归各皮肤作者）
- `ttpcomm.dll`、`ttpres.dll`
- 原版 `AddIn/` 插件（TTPlayerRebuild 组织以 MIT 发布的重建插件除外）
- `TTPlayer.exe`、`TTPlayer.rll` 等

用户需自行准备合法的原版安装。本项目不会因为提供构建脚本而授予这些资源的任何权利。

## 8. 免责声明

本项目与千千静听、百度、酷狗音乐、Sonic853、EchoMusic 均无隶属关系，不代表其立场。项目仅供学习和个人使用，不提供音源下载，不绕过任何付费或版权限制。
