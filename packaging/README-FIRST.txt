TTPlayer-Echo（千千静听 · 网络音乐版）使用说明

一、这个包是什么
  在千千静听 5.7.9 复刻版（TTPlayerRebuild）的播放列表窗口里，加入网络音乐界面：
  推荐 / 播放 / 排行榜 / 搜索 / 电台，支持酷狗账号登录、在线播放、播放历史、
  右键“加入我的歌单”。

  本包是“解压即用”的完整运行包，已经包含主程序、运行库和本地接口服务，
  不需要另外安装原版千千静听。

二、运行
  1. 把压缩包解压到任意一个可写的目录，例如 D:\TTPlayer-Echo
     （不要放在 C:\Program Files 下，以免没有写权限）。
  2. 双击 TTPlayerRebuild.exe。
  3. 首次启动会自动生成 TTPlayerRebuild.xml 和 Music\data\ 等配置文件。

三、首次设置
  1. 主播放器上点右键 → 千千选项 → 常规 → 千千缓存，选择一个缓存目录
     （例如 D:\TT）。网络歌曲和歌词会缓存在这里。
  2. 在播放列表窗口的网页界面右上角点击“未登录”，扫码或短信登录酷狗账号。
  3. 网页顶部页签：推荐 / 播放 / 排行榜 / 搜索 / 电台。
     “播放”页会显示当前歌曲（高亮）和已经播放过的歌曲。
  4. 在任意歌曲上点右键，可以播放、加入“我喜欢”，或“加入我的歌单”。

四、皮肤
  默认界面由 ttpres.dll 提供，因此没有 Skin 目录也能正常显示。
  如果想用社区皮肤，把皮肤文件放进程序目录下的 Skin\ 文件夹，
  再在主播放器右键菜单里切换即可。

五、常见问题
  - 网页空白 / 无法播放：
      确认 Music\server\node_modules 和 Music\runtime\node.exe 都在，
      并安装 Microsoft Edge WebView2 Runtime（Windows 10/11 通常已自带）。
  - 启动后没有声音：先在网页里点一首歌，确认账号和音质设置。
  - 杀毒软件报警：主程序和插件是未签名的开源构建，可自行从仓库源码编译核对。
  - 想完全重置：关闭程序后删除 Music\data\ 目录，再重新启动。

六、文件说明
  TTPlayerRebuild.exe        主程序（含网络音乐宿主）
  ttpcomm.dll                千千静听公共库（TTPlayerComm 重建版）
  ttpres.dll                 千千静听默认资源/皮肤（TTPlayerRes 重建版）
  AddIn\ttp_https.dll        HTTPS 支持插件（MIT）
  AddIn\ttp_lrcsh.dll        在线歌词插件（MIT）
  Music\EchoBackend.exe      网络页宿主
  Music\web\                 网页界面
  Music\server\              本地酷狗接口服务
  Music\runtime\node.exe     接口服务运行时

七、许可与免责
  本项目以 GPL-3.0 发布；主程序基于 Sonic853/TTPlayer（MIT）；
  网络界面部分改编自 hoowhoami/EchoMusic（GPL-3.0）；
  接口服务来自 KuGouMusicApi（MIT）。
  详见 LICENSE.txt 与 THIRD_PARTY_NOTICES.md。
  本项目非官方，与千千静听、百度、酷狗音乐无关，仅供学习与个人使用。
  音乐版权归原作者和平台所有，请勿用于商业用途或批量下载。
