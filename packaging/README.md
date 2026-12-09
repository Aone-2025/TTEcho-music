# packaging

| 脚本 | 用途 |
|---|---|
| `build-release.ps1` | 构建并组装发布目录/zip（不含皮肤、原版 DLL、用户数据） |
| `collect-assets.ps1` | 从本机合法安装复制 `Skin`、`ttpcomm.dll`、`ttpres.dll`，仅用于本地测试 |

## 典型流程

```powershell
# 1. 完整构建
powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1 -Version 2026.12.09 `
  -NodeExe "C:\node\node.exe" -AddInDir "C:\TTPlayer\AddIn"

# 2. 本机测试：把发布目录和原版资源合并到临时目录
powershell -ExecutionPolicy Bypass -File packaging\collect-assets.ps1 `
  -Source "C:\Program Files (x86)\TTPlayer" `
  -Target "dist\TTPlayerRebuild-Network-2026.12.09"

# 3. 运行 dist\...\TTPlayerRebuild.exe
```

## 注意

- `build-release.ps1` 默认用 CMake + Ninja 构建 C++；没有构建环境时可用
  `-CppExe <已构建的 TTPlayerRebuild.exe>` 或 `-SkipCpp`。
- C++ 首次配置需要联网拉取 VC-LTL / WTL / YY-Thunks。
- `-WithAssets` 会把原版皮肤和 DLL 一起放进发布目录，**只能本机使用，禁止上传**。
- `Music\server\node_modules` 可用 `-NodeModulesDir` 指定；否则脚本会尝试 `npm ci --omit=dev`。
- Release 包默认包含 Node 运行时；不想附带 83 MB 的 `node.exe` 时可省略 `-NodeExe`，
  但用户需要自行安装 Node 并加入 PATH。
