using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal class Playback
{
	private class DownloadState
	{
		public volatile bool Done;

		public volatile bool Ok;

		public string Error = "";
	}

	private App app;

	public object Lock = new object();

	public List<Track> Queue = new List<Track>();

	public int Index = -1;

	// 网络歌曲播放历史：最近播过的歌排在最前（去重，同一首再次播放会移动到最前）
	public List<Track> History = new List<Track>();

	public Track Current;

	public string Status = "stopped";

	public string Error = "";

	public double Duration;

	private double baseElapsed;

	private Stopwatch sw = new Stopwatch();

	public int Volume = 80;

	public bool Muted;

	public string LyricText = "";

	public bool External;

	public bool Ended;

	private string progressFile = "";

	private volatile bool progressDownloading;

	private volatile bool progressFinished;

	private long progressBytes;

	private bool progressEarly;

	private bool resetPlaylist = true;

	private int playToken;

	private volatile bool cancelFlag;

	// 队列替换/换曲纪元。PlayIndex 每次开播时自增；
	// 后台预取线程记录其开始的纪元，若播放其间队列被替换（新播放全部/点台单），预取作废
	private int queueEpoch;

	private static readonly Dictionary<string, DownloadState> InFlight = new Dictionary<string, DownloadState>(StringComparer.OrdinalIgnoreCase);

	private string stopRectSkin;

	private bool stopRectReady;

	private int stopRectL;

	private int stopRectT;

	private int stopRectR;

	private int stopRectB;

	// —— 拖动进度条导致的“自然结束却不自动下一首”修复相关字段 ——
	// 进度条矩形（皮肤设计坐标，随 stopRect 一并解析），
	// 用户在进度条上按下/抬起时会换算出真实位置并校准内部秒表
	private bool progressReady;

	private int progressL;

	private int progressT;

	private int progressR;

	private int progressB;

	// 最近一次“用户明确点停止”的时间戳（Environment.TickCount）。
	// 置值来源有三：皮肤 stop 按钮按下（LL 鼠标钩子）、我们 web 面板的 stop 命令。
	// 播放→停止 转变发生时若距此不足 2 秒，判定为手动停止，不触发自动下一首；
	// 否则（包括拖动进度条后提前播完的情形）一律按自然结束处理，触发自动下一首。
	private int lastStopClickTick = int.MinValue;

	// 钩子线程写、PollState 读的抢先校准请求
	private volatile bool pendingSeekDirty;

	private double pendingSeekPos;

	// 进度条上最近一次 LBUTTONDOWN 的时间戳，用于把 4 秒内的 UP 当作一次拖动
	private int seekDownTick = int.MinValue;

	public double Elapsed => baseElapsed + (sw.IsRunning ? sw.Elapsed.TotalSeconds : 0.0);

	private int NextToken()
	{
		lock (Lock)
		{
			playToken++;
			return playToken;
		}
	}

	private bool IsCurrent(int token)
	{
		lock (Lock)
		{
			return token == playToken;
		}
	}

	public void CancelPending(string why)
	{
		bool flag = false;
		lock (Lock)
		{
			if (Status == "loading")
			{
				cancelFlag = true;
				Status = "stopped";
				Error = "";
				Ended = false;
				baseElapsed = 0.0;
				sw.Reset();
				flag = true;
			}
		}
		if (flag)
		{
			app.Log("play cancelled by user (" + why + ")");
		}
	}

	public void UserClickOnPlayer(IntPtr playerWnd, int screenX, int screenY, bool mouseDown)
	{
		if (Status != "loading" && Status != "playing" && Status != "paused")
		{
			return;
		}
		try
		{
			N.POINT p = default(N.POINT);
			p.X = screenX;
			p.Y = screenY;
			if (N.ScreenToClient(playerWnd, ref p) && N.GetClientRect(playerWnd, out var r) && p.X >= 0 && p.Y >= 0 && p.X < r.R && p.Y < r.B)
			{
				EnsureStopRect(r.B);
				bool onProgress = progressReady && p.X >= progressL && p.X <= progressR && p.Y >= progressT - 8 && p.Y <= progressB + 8;
				bool inStop = stopRectReady && p.X >= stopRectL && p.X <= stopRectR && p.Y >= stopRectT && p.Y <= stopRectB;
				// 记录“用户点停止”时间戳：任何状态（loading/playing/paused）点停止都算主动停止，
				// 500ms 内随之到来的 播放→停止 转变将不被视为自然结束
				if (mouseDown && inStop)
				{
					lastStopClickTick = Environment.TickCount;
					app.Log("seek watch: stop click at " + p.X + "," + p.Y + " loading=" + (Status == "loading"));
				}
				if (onProgress)
				{
					if (mouseDown)
					{
						seekDownTick = Environment.TickCount;
					}
					else if (!mouseDown && Environment.TickCount - seekDownTick < 4000)
					{
						// 抬起点即滑块停留点，换算成皮肤进度比例并请求校准内部时钟
						int width = progressR - progressL;
						if (width > 10)
						{
							double pos = (double)(p.X - progressL) / (double)width;
							if (pos < 0.0)
							{
								pos = 0.0;
							}
							if (pos > 1.0)
							{
								pos = 1.0;
							}
							SeekResyncRequest(pos);
						}
						seekDownTick = int.MinValue;
					}
				}
				bool cancelClick = inStop;
				if (mouseDown && Status == "loading" && (cancelClick || !stopRectReady))
				{
					CancelPending("stop click");
				}
			}
		}
		catch
		{
		}
	}

	// 钩子线程请求把内部时钟校准到 pos（占时长比例）；真正执行在 PollState 的加锁区
	private void SeekResyncRequest(double pos)
	{
		double num = 0.0;
		bool flag = false;
		lock (Lock)
		{
			num = Duration;
			flag = Duration > 1.0;
		}
		if (flag)
		{
			pendingSeekPos = pos * num;
			pendingSeekDirty = true;
			app.Log("seek watch: resync to " + Math.Round(pendingSeekPos, 1) + "s / " + Math.Round(num, 1) + "s");
		}
	}

	private void EnsureStopRect(int clientHeight)
	{
		string text = ReadSkinPackage();
		if (text == stopRectSkin)
		{
			return;
		}
		stopRectSkin = text;
		stopRectReady = false;
		try
		{
			string text2 = ReadSkinXml(text);
			if (text2 == null)
			{
				return;
			}
			List<int[]> list = new List<int[]>();
			foreach (Match item in Regex.Matches(text2, "<stop\\s[^>]*>", RegexOptions.IgnoreCase))
			{
				Match match = Regex.Match(item.Value, "position\\s*=\\s*\"\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\"", RegexOptions.IgnoreCase);
				if (match.Success)
				{
					list.Add(new int[4]
					{
						int.Parse(match.Groups[1].Value),
						int.Parse(match.Groups[2].Value),
						int.Parse(match.Groups[3].Value),
						int.Parse(match.Groups[4].Value)
					});
				}
			}
			if (list.Count != 0)
			{
				int[] array = ((clientHeight >= 60) ? list[0] : list[list.Count - 1]);
				app.Log("stop rect " + array[0] + "," + array[1] + "," + array[2] + "," + array[3] + " skin=" + text);
				stopRectL = array[0];
				stopRectT = array[1];
				stopRectR = array[2];
				stopRectB = array[3];
				stopRectReady = true;
			}
			// 进度条矩形：同样的取法（player_window 在前、mini_window 在后，按窗口高挑）
			List<int[]> list2 = new List<int[]>();
			foreach (Match item2 in Regex.Matches(text2, "<progress\\s[^>]*>", RegexOptions.IgnoreCase))
			{
				Match match2 = Regex.Match(item2.Value, "position\\s*=\\s*\"\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*\"", RegexOptions.IgnoreCase);
				if (match2.Success)
				{
					list2.Add(new int[4]
					{
						int.Parse(match2.Groups[1].Value),
						int.Parse(match2.Groups[2].Value),
						int.Parse(match2.Groups[3].Value),
						int.Parse(match2.Groups[4].Value)
					});
				}
			}
			if (list2.Count != 0)
			{
				int[] array2 = ((clientHeight >= 60) ? list2[0] : list2[list2.Count - 1]);
				progressL = array2[0];
				progressT = array2[1];
				progressR = array2[2];
				progressB = array2[3];
				progressReady = true;
				app.Log("progress rect " + progressL + "," + progressT + "," + progressR + "," + progressB);
			}
			else
			{
				progressReady = false;
			}
		}
		catch
		{
			stopRectReady = false;
		}
	}

	private string ReadSkinPackage()
	{
		try
		{
			string path = Path.Combine(app.TtDir, "TTPlayerRebuild.xml");
			if (!File.Exists(path))
			{
				return "";
			}
			Match match = Regex.Match(File.ReadAllText(path), "\\bPackageName\\s*=\\s*\"([^\"]+)\"");
			if (!match.Success)
			{
				return "";
			}
			return match.Groups[1].Value
				.Replace("&lt;", "<")
				.Replace("&gt;", ">")
				.Replace("&quot;", "\"")
				.Replace("&apos;", "'")
				.Replace("&amp;", "&");
		}
		catch
		{
			return "";
		}
	}

	private string ReadSkinXml(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}
		try
		{
			string text = Path.Combine(Path.Combine(app.TtDir, "Skin"), name);
			if (Directory.Exists(text))
			{
				string path = Path.Combine(text, "Skin.xml");
				return File.Exists(path) ? File.ReadAllText(path, Encoding.Default) : null;
			}
			if (!File.Exists(text))
			{
				return null;
			}
			using ZipArchive zipArchive = ZipFile.OpenRead(text);
			foreach (ZipArchiveEntry entry in zipArchive.Entries)
			{
				if (string.Equals(Path.GetFileName(entry.FullName), "Skin.xml", StringComparison.OrdinalIgnoreCase))
				{
					using (StreamReader streamReader = new StreamReader(entry.Open(), Encoding.Default))
					{
						return streamReader.ReadToEnd();
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	public Playback(App a)
	{
		app = a;
		Volume = a.Cfg.Volume;
		LoadHistory();
		// The direct WM_COPYDATA hand-off below never spawns a second player
		// instance, so the minimize/restore watchdog is not needed.
	}

	// —— 最小化前形态记忆：哪些面板此前在桌面上可见 ——
	// 由还原监视器持续维护：主窗在桌面上时记录可见面板集合。
	// 最小化切歌后用户点击恢复时，把这些面板全部一起带回来——
	// 要求：恢复后不仅播放界面，歌词、浏览器等最小化前的界面都要显示。
	private static string[] preMinPanels = new string[0];
	// 上次的界面清单是否来自 ui.lst（含"空清单"）：为 true 时启动边沿不做
	// DefaultExistingPanels 自愈补种——用户上次把面板全部关掉是有意为之，
	// 重启后不应把四个面板又全部弹回来。
	private static bool panelListFromFile;
	// 各可见面板当时的位置，恢复时的坐标基准：屏幕外兜底可能把面板搬到
	// -32000，光知道"它该显示"不够，还得把它显示在正确的位置。
	private static Dictionary<string, int[]> preMinPanelRects = new Dictionary<string, int[]>();
	// 转发/守护进行中：此时主窗回到 DESKTOP 是机器行为（二实例还原），
	// 还原监视器不得据此做任何恢复/快照动作，收尾由 Launch 自己完成。
	private static volatile bool fwdPhaseActive;
	// 转发结束后的"机器重显压回宽限期"：实测千千在转发收尾的异步任务里会
	// 把主窗变成左下角 160x28 的桌面迷你条（恰落在守护期结束的空档，之后
	// 无人管它 → 桌面残余）。宽限期内 watcher 见迷你态+无前台焦点 = 机器
	// 行为，按原形态压回；带前台焦点 = 用户在点它，放行。
	private static long fwdGraceTicks;
	// 转发前主窗的收起形态：min=任务栏最小化（iconic），hidden=托盘隐藏
	private static volatile string fwdOrigForm = "hidden";
	// 用户持久形态：托盘胶囊最小化后千千残留 WS_MINIMIZE 位（窗已隐藏但
	// IsIconic()=True），转发入口的 IsIconic 快照会把托盘形态误判成任务栏
	// 形态。watcher 在用户阶段看到主窗 hidden 即置 true，看到"用户亲自还原
	// （主窗带前台焦点）"才置 false。true 期间任何可见残余（含 iconic 桌面
	// 条）不受 60s 宽限制约，一律压制——托盘形态下桌面上不该有 anything。
	private static volatile bool userHiddenForm;
	// "可见且无前台焦点"的连续帧计数（去抖防误压用户点击恢复的瞬间）
	private static int residueSteady;
	// 面板可见集合稳定性追踪（快照刷新防手势污染：集合连续 33 帧
	// (~0.5s) 不变才采纳，避免把收起手势进行中的部分集合记进快照）
	private static string prevPanelSetKey = "";
	private static int panelSetSteady;
	// 面板恢复轮询兜底的分频计数（16 tick ≈ 240ms）
	private static int panelPollTick;

	// —— 还原监视器（诊断用，常驻） ——
	// 15ms 采样 TTPlayer 主窗与桌面：谁在什么时候把最小化的主窗还原到了桌面、
	// 是否有二实例的新窗口冒出来、前台焦点有没有被抢。只在状态变化时写日志。
	private static string prevWinState;
	// 主窗本次连续处于桌面态的起始时刻（用于放宽"空集合"快照覆盖）：
	// 主窗在桌面稳定停留超过 2 秒后，用户把面板全部关闭（集合变空）是
	// 明确意愿，应允许空集合覆盖快照；而主窗刚回到桌面的头 2 秒内空集合
	// 只可能是机器行为/还原手势的中间帧，继续沿用旧快照防冲空。
	private static long desktopSinceTicks;
	private static string prevFgState;
	private static string prevTopSet;
	// watcher 启动时刻：启动后前 5 秒是"打开软件"的正当显示窗口——
	// TTPlayer 启动时自主把主窗弹上桌面、焦点短暂落在面板/浏览器窗上，
	// 这期间的"无焦点主窗可见"是双击打开软件的语义，不是托盘残余的
	// 机器重显；前 5 秒内禁用一切"无焦点压回/机器弹回"判定。
	private static long watcherStartTicks;
	// 上次持久化时的面板集合键（只在变化时写盘）
	private static string lastSavedPanelKey = "";
	// "最小化前完整界面"的持久化文件：主窗收起（托盘/最小化）时把
	// 快照面板集合和各面板坐标写盘，下次双击打开软件时恢复同样的
	// 全部窗口——实现"打开软件显示之前的所有窗口"。
	private string UiStatePath
	{
		get { return Path.Combine(app.DataDir, "ui.lst"); }
	}
	private void StartRestoreWatcher()
	{
		// 加载上次会话的完整界面清单 + 各面板位置，启动时在 DESKTOP
		// 边沿把全部窗口一起带回来
		watcherStartTicks = DateTime.UtcNow.Ticks;
		try
		{
			string[] lines = File.ReadAllLines(UiStatePath);
			List<string> panels = new List<string>();
			Dictionary<string, int[]> rects = new Dictionary<string, int[]>();
			string[] array = lines;
			foreach (string line in array)
			{
					try
					{
						if (line.StartsWith("panels=", StringComparison.Ordinal))
						{
							panelListFromFile = true;
							string[] visible = line.Substring(7).Split(',');
						string[] array2 = visible;
						foreach (string cls in array2)
						{
							if (!string.IsNullOrEmpty(cls))
							{
								panels.Add(cls);
							}
						}
					}
					else if (line.StartsWith("rect=", StringComparison.Ordinal))
					{
						string body = line.Substring(5);
						int num = body.IndexOf('=');
						if (num > 0)
						{
							string cls = body.Substring(0, num);
							string[] parts = body.Substring(num + 1).Split(',');
							if (parts.Length == 4)
							{
								int[] rc = new int[4];
								for (int k = 0; k < 4; k++)
								{
									rc[k] = int.Parse(parts[k]);
								}
								rects[cls] = rc;
							}
						}
					}
				}
				catch
				{
				}
			}
			if (panels.Count > 0)
			{
				preMinPanels = panels.ToArray();
			}
			else if (panelListFromFile)
			{
				// ui.lst 明确记录了空面板清单（用户上次关闭了全部面板）
				preMinPanels = new string[0];
			}
			foreach (KeyValuePair<string, int[]> pair in rects)
			{
				preMinPanelRects[pair.Key] = pair.Value;
			}
			LogUiLoad(preMinPanels);
		}
		catch
		{
		}
		Thread thread = new Thread((ThreadStart)delegate
		{
			while (true)
			{
				Thread.Sleep(15);
				try
				{
					IntPtr playerWnd = N.FindTopWindow("TTPlayer_PlayerWnd");
					if (playerWnd == IntPtr.Zero)
					{
						continue;
					}
					bool vis = N.IsWindowVisible(playerWnd);
					bool iconic = N.IsIconic(playerWnd);
					// 迷你形态判别（关键）：千千在转发收尾会把主窗缩成左下角
					// 160x28 的桌面迷你条（同类名同句柄，仅矩形变化）。它"可见"
					// 却不是主界面，若当 DESKTOP 处理会把最小化前界面快照冲空、
					// 还会误触发面板还原；单独归为 mini 态。
					N.RECT mrr;
					bool miniShaped = false;
					if (N.GetWindowRect(playerWnd, out mrr))
					{
						miniShaped = (mrr.B - mrr.T) < 80 && (mrr.R - mrr.L) < 300;
					}
					string winState = vis ? (iconic ? "min" : (miniShaped ? "mini" : "DESKTOP")) : "hidden";
					// 启动后 5 秒是"双击打开软件"的正当显示窗口：TTPlayer 启动时
					// 自主弹显主窗、焦点短暂落在面板/浏览器窗上，此时"无焦点的
					// 主窗可见"是打开语义，不是托盘残余的机器重显。
					bool startupQuiet = DateTime.UtcNow.Ticks < watcherStartTicks + 50000L * 5000L;
					bool becameDesktop = winState != prevWinState && winState == "DESKTOP";
					if (winState != prevWinState)
					{
						app.Log("watcher: mainWnd " + prevWinState + " -> " + winState);
						prevWinState = winState;
						if (winState == "DESKTOP")
						{
							desktopSinceTicks = DateTime.UtcNow.Ticks;
						}
						// 主窗收起（用户托盘/最小化）的瞬间持久化完整界面清单：
						// 恢复/下次启动都按这个清单带回全部窗口
						if (!fwdPhaseActive && winState == "hidden" && preMinPanels.Length > 0)
						{
							SaveUiState();
						}
					}
					IntPtr fg = N.GetForegroundWindow();
					string fgState = (fg == IntPtr.Zero) ? "none" : ("fg:" + fg.ToInt64());
					if (fgState != prevFgState)
					{
						StringBuilder sb = new StringBuilder(128);
						N.GetClassNameW(fg, sb, 128);
						app.Log("watcher: fg -> " + fg.ToInt64() + " " + sb);
						prevFgState = fgState;
					}
					// 用户持久形态更新（仅用户阶段）：hidden → 托盘形态 true；
					// DESKTOP：带前台焦点（用户亲自点击恢复）或**不在转发宽限期
					// 内**（双击打开软件/程序自主显示是最正当的"打开"语义，此时
					// 焦点可能短暂落在面板/浏览器窗上）→ false。min/mini 不翻转。
					if (!fwdPhaseActive)
					{
						if (winState == "hidden")
						{
							userHiddenForm = true;
						}
						else if (winState == "DESKTOP"
							&& (fg == playerWnd || DateTime.UtcNow.Ticks >= fwdGraceTicks))
						{
							userHiddenForm = false;
						}
					}
					string tops = N.SnapshotTTPlayerTops((uint)Process.GetCurrentProcess().Id);
					if (tops != prevTopSet)
					{
						app.Log("watcher: topset " + tops);
						prevTopSet = tops;
					}
					if (winState == "DESKTOP")
					{
						// 机器无焦点弹回（托盘形态下的残余重显）不算用户阶段：
						// 既不刷新快照（防冲空），也不触发面板恢复。
						// 启动后 5 秒豁免：这是"双击打开软件"的正当显示窗口。
						bool machinePop = userHiddenForm && fg != playerWnd && !startupQuiet;
						if (becameDesktop && !fwdPhaseActive && !machinePop)
						{
							// 边沿即时响应（必须是第一件事）：用户刚点恢复，
							// 立刻用"最小化前的完整界面清单"把面板带上。快照
							// 刷新在本块最后才跑，先恢复后刷新，保证恢复时
							// 快照还没被冲掉。
							if (preMinPanels == null || (preMinPanels.Length == 0 && !panelListFromFile))
							{
								// 自愈：快照缺失（历史冲空遗留/极早期启动且无 ui.lst）时，
								// 按"实际存在的默认面板"补种——否则恢复永远
								// 只有主界面，用户没有任何途径找回其他窗口。
								// 注意：ui.lst 明确记录了空清单（用户上次全部关闭）时不补种。
								preMinPanels = DefaultExistingPanels();
							}
							RestorePreMinPanels();
						}
						if (!fwdPhaseActive && !machinePop)
						{
							// 面板可见性以千千静听自己的状态为准：用户点皮肤上的
							// 播放列表/均衡器/歌词秀/音乐窗开关关闭面板后，这里
							// 绝不能再把它强行拉回来（旧版本的 240ms 轮询恢复会
							// 跟千千的隐藏逻辑打架，四个开关全部“点了没用”）。
							// 面板恢复只在两个边沿做：主窗从收起回到桌面的瞬间
							// （上面的 becameDesktop 块）和转发期用户接管（fwd 收尾）。
						}
						if (!fwdPhaseActive && !machinePop)
						{
							// 快照刷新（必须放在恢复之后，且防"收起手势"污染）：
							// 收起（托盘/最小化）时 TTPlayer 会同步连主窗一起瞬间
							// 藏掉所有面板——若逐帧刷新，会在手势进行中采纳部分
							// 集合（如只剩 Equalizer），之后点托盘恢复就只带回
							// 那一块（实测回归）。因此要求：
							//   a) 面板可见集合与上一帧一致且稳定 >=0.5s；
							//   b) 主窗全程仍在桌面（一进 hidden/min 立即停酥）；
							//   c) 空集合不覆盖旧快照（面板尚未被 RestorePreMinPanels
							//      带回时不冲空）。
							string[] nowPanels = VisibleTTPlayerPanels(tops);
							string setKey = string.Join("+", nowPanels);
							if (setKey == prevPanelSetKey)
							{
								panelSetSteady++;
							}
							else
							{
								prevPanelSetKey = setKey;
								panelSetSteady = 0;
							}
							if (panelSetSteady >= 33 && (nowPanels.Length > 0
								|| preMinPanels == null || preMinPanels.Length == 0
								|| DateTime.UtcNow.Ticks - desktopSinceTicks > 50000L * 2000L))
							{
								preMinPanels = nowPanels;
								// 集合变化才写盘：持久化"完整界面清单"供下次启动恢复
								if (setKey != lastSavedPanelKey)
								{
									// 先记录新集合里各面板的当前位置再落盘，
									// 恢复时才有正确的坐标基准
									RefreshPanelRects();
									SaveUiState();
								}
							}
						}
					}
					else
					{
						panelPollTick = 0;
					}
					if (!fwdPhaseActive && !startupQuiet
						&& N.GetForegroundWindow() != playerWnd
						&& (userHiddenForm || DateTime.UtcNow.Ticks < fwdGraceTicks))
					{
						// 机器重显压回（无前台焦点 = 机器行为；带前台焦点 = 用户
						// 在操作，放行）。实测千千转发收尾的异步任务会把主窗变成
						// 两种残余形态：
						//  a) 非典型 iconic 条：窗体处于 WS_MINIMIZE 但图标矩形被
						//     挪到屏幕上（0,700,160,28 左下角），皮肤引擎会在该
						//     矩形上画出迷你条 —— 用户看到的"桌面左下残余"；
						//  b) 非迷你 vis 全尺寸/迷你非 iconic 重显。
						// 触发条件二选一：60s 宽限期内；或用户持久形态是托盘隐藏
						// （托盘形态下任何可见残余都无意义，不受宽限期约束）。
						N.RECT igr;
						bool iconicOnScreen = N.GetWindowRect(playerWnd, out igr) && igr.L > -30000;
						// 去抖：要求连续 4 帧（~60ms）"可见且无焦点"才出手——
						// 机器重显持续数百毫秒以上仍能命中；用户点击恢复瞬间
						// 前台焦点尚未落位时不会误压。
						bool residue = vis && (!iconic || iconicOnScreen);
						residueSteady = residue ? (residueSteady + 1) : 0;
						if (residueSteady >= 4)
						{
							if (userHiddenForm || fwdOrigForm == "hidden")
							{
								// 托盘/隐藏形态：任何重显（全尺寸/迷你/iconic 条）
								// 都回到隐藏，桌面残余随之消失，任务栏无按钮
								app.Log("watcher: residue suppress hidden vis=" + vis + " icon=" + iconic + " on=" + iconicOnScreen);
								N.ShowWindow(playerWnd, 0);
								residueSteady = 0;
							}
							else if (winState == "mini")
							{
								// 任务栏最小化形态：非典型迷你态规范回标准 iconic
								N.ShowWindow(playerWnd, 6);
							}
						}
					}
				}
				catch
				{
				}
			}
		});
		thread.IsBackground = true;
		thread.Name = "restorewatch";
		thread.Start();
	}

	// 从 topset 快照解析出"以 TTPlayer_ 开头且当前可见"的顶层窗类名（排除主窗）。
	// 快照行格式如 "TTPlayer_LyricWnd(vis)Lyric@a136,..."。
	private static string[] VisibleTTPlayerPanels(string tops)
	{
		List<string> list = new List<string>();
		if (string.IsNullOrEmpty(tops))
		{
			return list.ToArray();
		}
		string[] array = tops.Split(',');
		for (int i = 0; i < array.Length; i++)
		{
			string text = array[i];
			if (text.StartsWith("TTPlayer_", StringComparison.Ordinal)
				&& text.IndexOf("(vis)", StringComparison.Ordinal) >= 0)
			{
				int num = text.IndexOf('(');
				if (num > 0)
				{
					string cls = text.Substring(0, num);
					if (cls != "TTPlayer_PlayerWnd")
					{
						list.Add(cls);
					}
				}
			}
		}
		return list.ToArray();
	}

	// 自愈补种用：返回"当前实际存在"的默认四个面板类名（只含窗口句柄真实
	// 存在的）。用于界面快照被历史 bug 冲空后，用户点击托盘恢复时仍能
	// 找回完整界面，而不是只剩主窗。
	private static string[] DefaultExistingPanels()
	{
		string[] def = new string[4]
		{
			"TTPlayer_LyricWnd", "TTPlayer_PlayListWnd", "TTPlayer_EqualizerWnd", "TTPlayer_BrowserWnd"
		};
		List<string> list = new List<string>();
		for (int i = 0; i < def.Length; i++)
		{
			try
			{
				if (N.FindTopWindow(def[i]) != IntPtr.Zero)
				{
					list.Add(def[i]);
				}
			}
			catch
			{
			}
		}
		return list.ToArray();
	}

	// 持久化"最小化前完整界面"：面板清单 + 各面板坐标。下次双击打开
	// 软件或点击托盘恢复时按这份清单把全部窗口一起带回来。
	private void SaveUiState()
	{
		try
		{
			StringBuilder sb = new StringBuilder(256);
			sb.Append("panels=").Append(string.Join(",", preMinPanels)).Append("\r\n");
			foreach (KeyValuePair<string, int[]> pair in preMinPanelRects)
			{
				int[] rc = pair.Value;
				if (rc.Length == 4 && rc[2] > rc[0] && rc[0] > -30000)
				{
					sb.Append("rect=").Append(pair.Key).Append('=')
						.Append(rc[0]).Append(',').Append(rc[1]).Append(',')
						.Append(rc[2]).Append(',').Append(rc[3]).Append("\r\n");
				}
			}
			File.WriteAllText(UiStatePath, sb.ToString());
			lastSavedPanelKey = string.Join("+", preMinPanels);
			app.Log("ui state saved panels=" + string.Join(",", preMinPanels));
		}
		catch
		{
		}
	}

	private void LogUiLoad(string[] panels)
	{
		if (panels == null || panels.Length == 0)
		{
			app.Log("ui state loaded none");
			return;
		}
		app.Log("ui state loaded panels=" + string.Join(",", panels) + " rects=" + preMinPanelRects.Count);
	}

	// 在主窗处于桌面时，记录各当前可见面板的位置（面板恢复的坐标基准）。
	// 只在用户阶段（!fwdPhaseActive）被调用；记录值本身必须在屏幕内。
	private void RefreshPanelRects()
	{
		string[] array = preMinPanels;
		if (array == null)
		{
			return;
		}
		for (int i = 0; i < array.Length; i++)
		{
			try
			{
				IntPtr intPtr = N.FindTopWindow(array[i]);
				if (intPtr == IntPtr.Zero || N.IsIconic(intPtr))
				{
					continue;
				}
				N.RECT r;
				if (N.GetWindowRect(intPtr, out r) && r.R > r.L && r.L > -30000)
				{
					preMinPanelRects[array[i]] = new int[4] { r.L, r.T, r.R, r.B };
				}
			}
			catch
			{
			}
		}
	}

	// 把最小化前的面板恢复到桌面（完整界面还原）。幂等：随时可重复调用。
	// 处理三种"名义上存在、实际看不见"的形态：
	//  1) 隐藏或图标化 → SW_SHOWNOACTIVATE(4) 无激活重显（对 iconic 也有效：
	//     按"最近位置"还原且不抢焦点）；
	//  2) 显示着但被屏幕外兜底搬到了 -32000 → 按记忆坐标搬回；
	//  3) 显示着但还在 alpha=0 隐身罩下 → 恢复不透明。
	private void RestorePreMinPanels()
	{
		string[] array = preMinPanels;
		if (array == null || array.Length == 0)
		{
			return;
		}
		List<string> list = new List<string>();
		for (int i = 0; i < array.Length; i++)
		{
			IntPtr intPtr = N.FindTopWindow(array[i]);
			if (intPtr == IntPtr.Zero)
			{
				continue;
			}
			try
			{
				bool vis = N.IsWindowVisible(intPtr);
				bool iconic = N.IsIconic(intPtr);
				bool needWork = !vis || iconic;
				if (!needWork)
				{
					// 名义可见：检查是否实际不可见（屏幕外 / alpha=0 隐身）
					N.RECT cur;
					if (N.GetWindowRect(intPtr, out cur) && cur.L <= -30000)
					{
						needWork = true;
					}
					else if ((N.GetWindowLongW(intPtr, N.GWL_EXSTYLE) & N.WS_EX_LAYERED) != 0)
					{
						uint num;
						byte al;
						uint fl;
						if (N.GetLayeredWindowAttributes(intPtr, out num, out al, out fl) && (fl & 2u) != 0 && al == 0)
						{
							needWork = true;
						}
					}
				}
				if (!needWork)
				{
					continue;
				}
				// SW_SHOWNOACTIVATE(4)：跟在主窗后面浮出，不抢焦点；
				// 对 iconic 的面板等效"按最近尺寸/位置还原且不激活"。
				N.ShowWindow(intPtr, 4);
				// 屏幕外修复：优先用最小化前的记忆位置；没有记忆（历史污染
				// 面板，从未在本进程里健康过）就按主窗周围给个合理落点自愈。
				N.RECT cur2;
				if (N.GetWindowRect(intPtr, out cur2) && cur2.L <= -30000)
				{
					int[] rc;
					bool hasRc = preMinPanelRects.TryGetValue(array[i], out rc)
						&& rc[2] > rc[0] && rc[0] > -30000;
					if (hasRc)
					{
						N.SetWindowPos(intPtr, IntPtr.Zero, rc[0], rc[1], rc[2] - rc[0], rc[3] - rc[1], 20u);
					}
					else if (!PlaceOffscreenPanelDefault(intPtr, i))
					{
						continue;
					}
				}
				// 隐身罩修复：alpha=0 说明我们的防护罩还没摘
				if ((N.GetWindowLongW(intPtr, N.GWL_EXSTYLE) & N.WS_EX_LAYERED) != 0)
				{
					uint key2;
					byte al2;
					uint fl2;
					if (N.GetLayeredWindowAttributes(intPtr, out key2, out al2, out fl2) && fl2 != 0 && al2 == 0)
					{
						N.SetLayeredWindowAttributes(intPtr, 0u, 255, N.LWA_ALPHA);
					}
				}
				list.Add(array[i]);
			}
			catch
			{
			}
		}
		if (list.Count > 0)
		{
			// 同一面板 5 秒内只记一次，防止轮询兜底反复空转时刷爆滚动日志
			List<string> logList = new List<string>();
			DateTime now = DateTime.UtcNow;
			for (int j = 0; j < list.Count; j++)
			{
				DateTime t;
				if (!panelLogStamp.TryGetValue(list[j], out t) || (now - t).TotalSeconds > 5.0)
				{
					panelLogStamp[list[j]] = now;
					logList.Add(list[j]);
				}
			}
			if (logList.Count > 0)
			{
				app.Log("restore panels " + string.Join(",", logList));
			}
		}
	}

	// 历史污染自愈：面板被旧版本防护搬进屏幕外（TTPlayer.xml 里也记成了
	// -32000），且本进程没有任何健康坐标记忆。按主窗周围给一个合理落点：
	// 优先主窗下方，放不下换主窗上方；尺寸保持原样，只挪位置。
	// 只对"确实卡在屏幕外"的面板触发，健康窗永不触碰。
	private bool PlaceOffscreenPanelDefault(IntPtr wh, int idx)
	{
		IntPtr main = N.FindTopWindow("TTPlayer_PlayerWnd");
		N.RECT mr;
		if (main == IntPtr.Zero || !N.GetWindowRect(main, out mr) || mr.L <= -30000)
		{
			return false;
		}
		N.RECT pr;
		if (!N.GetWindowRect(wh, out pr) || pr.R <= pr.L)
		{
			return false;
		}
		int w = pr.R - pr.L;
		int h = pr.B - pr.T;
		System.Drawing.Rectangle wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
		// 下方放不下 → 主窗上方；再不行贴工作区右上角。轻微错位避免完全重叠
		int x = wa.Right - w - 8 - (idx % 4) * 24;
		int y = wa.Top + 8 + (idx % 4) * 24;
		if (mr.B + h + 16 <= wa.Bottom)
		{
			y = mr.B + 16 + (idx % 4) * 24;
		}
		else if (mr.T - h - 16 >= wa.Top)
		{
			y = mr.T - h - 16 - (idx % 4) * 24;
		}
		if (x < wa.Left)
		{
			x = wa.Left;
		}
		if (y + h > wa.Bottom)
		{
			y = Math.Max(wa.Top, wa.Bottom - h);
		}
		N.SetWindowPos(wh, IntPtr.Zero, x, y, 0, 0, 21u);
		app.Log("panel self-heal -> (" + x + "," + y + ")");
		return true;
	}

	private static readonly Dictionary<string, DateTime> panelLogStamp = new Dictionary<string, DateTime>();

	public void SetQueue(List<Track> q, int index)
	{
		SetQueue(q, index, resetPlaylist: true);
	}

	public void SetQueue(List<Track> q, int index, bool resetPlaylist)
	{
		lock (Lock)
		{
			Queue = q;
			this.resetPlaylist = resetPlaylist;
		}
		PlayIndex(index);
	}

	public void PlayIndex(int index)
	{
		Track t;
		int token;
		lock (Lock)
		{
			if (index < 0 || index >= Queue.Count)
			{
				return;
			}
			Index = index;
			Current = Queue[index];
			t = Current;
			RecordHistory(t);
			Status = "loading";
			Error = "";
			Ended = false;
			LyricText = "";
			Duration = ((t.Duration > 0) ? t.Duration : 0);
			baseElapsed = 0.0;
			sw.Reset();
			cancelFlag = false;
			playToken++;
			queueEpoch++;
			token = playToken;
		}
		Thread thread = new Thread((ThreadStart)delegate
		{
			DoPlay(t, token);
		});
		thread.IsBackground = true;
		thread.Name = "play";
		thread.Start();
	}

	private static string TrackKey(Track t)
	{
		string hash = (!string.IsNullOrEmpty(t.Hash128)) ? t.Hash128 : t.Hash;
		return (hash ?? "").ToUpperInvariant() + "_" + t.AlbumAudioId;
	}

	private void RecordHistory(Track t)
	{
		if (t == null || string.IsNullOrEmpty(t.Hash) ||
			t.Hash.StartsWith("url", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		string key = TrackKey(t);
		History.RemoveAll((Track x) => TrackKey(x) == key);
		History.Insert(0, t);
		if (History.Count > 300)
		{
			History.RemoveRange(300, History.Count - 300);
		}
		SaveHistory();
	}

	private string HistoryPath
	{
		get
		{
			return Path.Combine(app.DataDir, "history.json");
		}
	}

	private void LoadHistory()
	{
		try
		{
			if (!File.Exists(HistoryPath))
			{
				return;
			}
			string json = File.ReadAllText(HistoryPath, Encoding.UTF8).Trim();
			if (json.Length == 0)
			{
				return;
			}
			JavaScriptSerializer serializer = new JavaScriptSerializer();
			serializer.MaxJsonLength = 33554432;
			if (!(serializer.DeserializeObject(json) is Dictionary<string, object> d) ||
				!d.TryGetValue("songs", out var raw) || !(raw is object[] array))
			{
				return;
			}
			List<Track> list = new List<Track>();
			foreach (object item in array)
			{
				if (item is Dictionary<string, object> td)
				{
					Track t = Track.FromJson(td);
					if (!string.IsNullOrEmpty(t.Hash) &&
						!t.Hash.StartsWith("url", StringComparison.OrdinalIgnoreCase))
					{
						list.Add(t);
					}
					if (list.Count >= 300)
					{
						break;
					}
				}
			}
			History = list;
		}
		catch
		{
		}
	}

	private void SaveHistory()
	{
		try
		{
			object[] array = new object[History.Count];
			for (int i = 0; i < History.Count; i++)
			{
				array[i] = History[i].ToJson();
			}
			JavaScriptSerializer serializer = new JavaScriptSerializer();
			serializer.MaxJsonLength = 33554432;
			string text = serializer.Serialize(new Dictionary<string, object> { ["songs"] = array });
			File.WriteAllText(HistoryPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
		catch
		{
		}
	}

	public void PlayUrl(string url, string title, int duration)
	{
		Track t = new Track();
		t.Hash = "url" + DateTime.Now.Ticks.ToString("x");
		t.Name = title;
		t.Singer = "网络";
		t.Duration = duration;
		int token;
		lock (Lock)
		{
			Queue = new List<Track>();
			Queue.Add(t);
			Index = 0;
			Current = t;
			Status = "loading";
			Error = "";
			Ended = false;
			Duration = duration;
			baseElapsed = 0.0;
			sw.Reset();
			cancelFlag = false;
			playToken++;
			token = playToken;
		}
		Thread thread = new Thread((ThreadStart)delegate
		{
			object obj = null;
			try
			{
				string text = Download(url, t, delegate(string f)
				{
					if (IsCurrent(token))
					{
						Launch(f);
					}
				}, token);
				app.Log("play launch ok " + text);
				bool lockTaken = false;
				try
				{
					Monitor.Enter(obj = Lock, ref lockTaken);
					Status = "playing";
					Ended = false;
					baseElapsed = 0.0;
					sw.Reset();
					sw.Start();
				}
				finally
				{
					if (lockTaken)
					{
						Monitor.Exit(obj);
					}
				}
			}
			catch (Exception ex)
			{
				bool lockTaken2 = false;
				try
				{
					Monitor.Enter(obj = Lock, ref lockTaken2);
					Status = "error";
					Error = ex.Message;
				}
				finally
				{
					if (lockTaken2)
					{
						Monitor.Exit(obj);
					}
				}
			}
		});
		thread.IsBackground = true;
		thread.Name = "play";
		thread.Start();
	}

	private void DoPlay(Track t, int token)
	{
		object obj = null;
		try
		{
			app.Log("play begin " + t.Singer + " - " + t.Name);
			if (string.IsNullOrEmpty(t.Hash))
			{
				throw new Exception("歌曲信息不完整");
			}
			List<string> list = Resolve(t);
			app.Log("play url ok " + list.Count);
			if (list.Count == 0)
			{
				throw new Exception("无法获取播放地址");
			}
			if (!IsCurrent(token))
			{
				app.Log("play superseded, skip " + t.Name);
				return;
			}
			string text = "";
			try
			{
				text = FetchLyric(t);
			}
			catch
			{
			}
			lock (Lock)
			{
				LyricText = text;
			}
			string text2 = "";
			Exception ex = null;
			foreach (string item in list)
			{
				if (!IsCurrent(token))
				{
					app.Log("play superseded, abort download " + t.Name);
					return;
				}
				try
				{
					text2 = DownloadOne(item, t, text, token);
				}
				catch (Exception ex2)
				{
					ex = ex2;
					app.Log("play download failed: " + ex2.Message);
					continue;
				}
				break;
			}
			if (text2.Length == 0)
			{
				throw (ex != null) ? ex : new Exception("下载失败");
			}
			if (cancelFlag)
			{
				app.Log("play cancelled, drop " + t.Name);
				return;
			}
			if (!IsCurrent(token))
			{
				app.Log("play superseded, done " + t.Name);
				return;
			}
			app.Log("play download ok " + text2);
			// 下一首预取：在当前歌开播的瞬间就已在后台解析+下载下一首，
			// 让自动切歌时直接命中缓存，衔接不会中断在下载上
			PrefetchNext();
			if (t.Duration <= 0)
			{
				t.Duration = (int)GuessDuration(text2);
			}
			if (text.Length > 0)
			{
				try
				{
					File.WriteAllText(Path.ChangeExtension(text2, ".lrc"), text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
				}
				catch
				{
				}
			}
			bool lockTaken = false;
			try
			{
				Monitor.Enter(obj = Lock, ref lockTaken);
				Status = "playing";
				Error = "";
				Ended = false;
				Duration = t.Duration;
				baseElapsed = 0.0;
				sw.Reset();
				sw.Start();
			}
			finally
			{
				if (lockTaken)
				{
					Monitor.Exit(obj);
				}
			}
		}
		catch (Exception ex3)
		{
			app.Log("play error: " + ex3.Message);
			bool lockTaken2 = false;
			try
			{
				Monitor.Enter(obj = Lock, ref lockTaken2);
				Status = "error";
				Error = ex3.Message;
				sw.Reset();
			}
			finally
			{
				if (lockTaken2)
				{
					Monitor.Exit(obj);
				}
			}
		}
	}

	private string DownloadOne(string url, Track t, string lyric, int token)
	{
		progressDownloading = true;
		progressFinished = false;
		progressEarly = false;
		progressFile = "";
		try
		{
			return Download(url, t, delegate(string file)
			{
				if (!IsCurrent(token) || cancelFlag)
				{
					app.Log("launch superseded, skip " + file);
				}
				else
				{
					try
					{
						if (string.Equals(Path.GetExtension(file), ".mp3", StringComparison.OrdinalIgnoreCase) && lyric.Length > 0 && !progressDownloading)
						{
							Id3.Write(file, t.Name, t.Singer, t.Album, lyric);
						}
					}
					catch
					{
					}
					Launch(file);
					app.Log("play launch ok");
				}
			}, token);
		}
		finally
		{
			progressDownloading = false;
			progressFinished = true;
		}
	}

	private List<string> Resolve(Track t)
	{
		string quality = app.Cfg.Quality;
		string q = "&quality=" + quality + "&album_id=" + t.AlbumId + "&album_audio_id=" + t.AlbumAudioId;
		if (app.Api.LoggedIn && !app.Api.HasT1)
		{
			app.Api.RefreshLogin();
		}
		app.EnsureDfid(force: false);
		string err = "";
		List<string> list = TryResolve(t, q, out err);
		if (list.Count > 0)
		{
			return list;
		}
		if (err.IndexOf("验证") >= 0 && app.EnsureDfid(force: true))
		{
			err = "";
			list = TryResolve(t, q, out err);
			if (list.Count > 0)
			{
				return list;
			}
		}
		throw new Exception(err);
	}

	private List<string> TryResolve(Track t, string q, out string err)
	{
		err = "";
		ApiResult apiResult = app.Api.Get("/song/url?hash=" + Uri.EscapeDataString(t.Hash) + q);
		List<string> list = PickUrls(apiResult.Body);
		if (list.Count > 0)
		{
			return list;
		}
		err = Describe(apiResult);
		string text = app.AuthToken();
		if (!string.IsNullOrEmpty(text))
		{
			string path = "/song/url/auth/merge?hash=" + Uri.EscapeDataString(t.Hash) + q + "&auth=" + Uri.EscapeDataString(text);
			ApiResult apiResult2 = app.Api.Get(path);
			List<string> list2 = PickUrls(apiResult2.Body);
			if (list2.Count > 0)
			{
				return list2;
			}
			string text2 = Describe(apiResult2);
			if (text2.Length > 0)
			{
				err = text2;
			}
		}
		return new List<string>();
	}

	private static string Describe(ApiResult r)
	{
		if (r.Body == null)
		{
			if (r.Error.Length <= 0)
			{
				return "网络请求失败";
			}
			return r.Error;
		}
		string text = Api.Str(Api.GetPath(r.Body, "error"));
		if (text.Length == 0)
		{
			text = Api.Str(Api.GetPath(r.Body, "message"));
		}
		if (text.Length == 0)
		{
			text = Api.Str(Api.GetPath(r.Body, "errmsg"));
		}
		long num = Api.Num(Api.GetPath(r.Body, "errcode"));
		if (num == 0L)
		{
			num = Api.Num(Api.GetPath(r.Body, "error_code"));
		}
		if (num == 20028)
		{
			return "酷狗要求设备验证，请稍后重试";
		}
		if (text.Length > 0)
		{
			return text;
		}
		if (num != 0L)
		{
			return "接口错误 " + num;
		}
		return "无法获取播放地址";
	}

	private static List<string> PickUrls(object node)
	{
		List<string> list = new List<string>();
		List<string> list2 = new List<string>();
		Walk(node, list, list2, 0);
		List<string> list3 = new List<string>();
		foreach (string item in list)
		{
			if (!list3.Contains(item))
			{
				list3.Add(item);
			}
		}
		foreach (string item2 in list2)
		{
			if (!list3.Contains(item2))
			{
				list3.Add(item2);
			}
		}
		return list3;
	}

	private static void Walk(object node, List<string> main, List<string> backup, int depth)
	{
		if (node == null || depth > 8)
		{
			return;
		}
		if (node is Dictionary<string, object> dictionary)
		{
			{
				foreach (KeyValuePair<string, object> item in dictionary)
				{
					string text = item.Key.ToLowerInvariant();
					switch (text)
					{
					case "url":
					case "play_url":
					case "backup_url":
					case "play_backup_url":
					case "backupurl":
					{
						List<string> outList = ((text == "url" || text == "play_url") ? main : backup);
						CollectStrings(item.Value, outList);
						break;
					}
					}
					Walk(item.Value, main, backup, depth + 1);
				}
				return;
			}
		}
		if (node is object[] array)
		{
			object[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				Walk(array2[i], main, backup, depth + 1);
			}
		}
		else
		{
			if (!(node is ArrayList arrayList))
			{
				return;
			}
			foreach (object item2 in arrayList)
			{
				Walk(item2, main, backup, depth + 1);
			}
		}
	}

	private static void CollectStrings(object node, List<string> outList)
	{
		if (node == null)
		{
			return;
		}
		if (node is string text)
		{
			if (text.StartsWith("http") && !outList.Contains(text))
			{
				outList.Add(text);
			}
			return;
		}
		if (node is object[] array)
		{
			object[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				CollectStrings(array2[i], outList);
			}
			return;
		}
		if (node is ArrayList arrayList)
		{
			{
				foreach (object item in arrayList)
				{
					CollectStrings(item, outList);
				}
				return;
			}
		}
		if (!(node is Dictionary<string, object> dictionary))
		{
			return;
		}
		foreach (KeyValuePair<string, object> item2 in dictionary)
		{
			CollectStrings(item2.Value, outList);
		}
	}

	public string Download(string url, Track t, Action<string> onReady)
	{
		return Download(url, t, onReady, NextToken());
	}

	public string Download(string url, Track t, Action<string> onReady, int token)
	{
		string text = GuessExt(url);
		string target = Path.Combine(app.CacheDir, BaseName(t) + text);
		if (File.Exists(target) && new FileInfo(target).Length > 30000)
		{
			onReady?.Invoke(target);
			return target;
		}
		bool flag = false;
		DownloadState downloadState;
		lock (InFlight)
		{
			if (!InFlight.TryGetValue(target, out downloadState))
			{
				downloadState = new DownloadState();
				InFlight[target] = downloadState;
				flag = true;
			}
		}
		if (flag)
		{
			SafeDelete(target);
			Thread thread = new Thread((ThreadStart)delegate
			{
				NodeFetch(url, target, downloadState);
			});
			thread.IsBackground = true;
			thread.Name = "download";
			thread.Start();
		}
		else
		{
			app.Log("dl join in-flight " + target);
		}
		long num = StartBytes(text);
		bool flag2 = false;
		while (!downloadState.Done)
		{
			if (!IsCurrent(token))
			{
				app.Log("dl superseded, stop watch " + target);
				break;
			}
			long num2 = SafeLen(target);
			if (!flag2 && num2 >= num)
			{
				flag2 = true;
				progressEarly = true;
				progressFile = target;
				progressBytes = num2;
				app.Log("dl early start at " + num2 + " bytes");
				onReady?.Invoke(target);
			}
			Thread.Sleep(120);
		}
		long num3 = SafeLen(target);
		if (!downloadState.Ok)
		{
			app.Log("dl failed: " + downloadState.Error);
			if (!flag2)
			{
				SafeDelete(target);
				throw new Exception((downloadState.Error.Length > 0) ? downloadState.Error : "下载失败");
			}
			return target;
		}
		if (num3 < 20000)
		{
			SafeDelete(target);
			throw new Exception("下载的文件无效（" + num3 + " 字节）");
		}
		progressFile = target;
		progressBytes = num3;
		progressFinished = true;
		if (!flag2)
		{
			onReady?.Invoke(target);
		}
		return target;
	}

	private static long StartBytes(string ext)
	{
		switch (ext)
		{
		case ".flac":
		case ".ape":
		case ".wav":
			return 900000L;
		default:
			return 240000L;
		}
	}

	private static long SafeLen(string file)
	{
		try
		{
			FileInfo fileInfo = new FileInfo(file);
			return fileInfo.Exists ? fileInfo.Length : 0;
		}
		catch
		{
			return 0L;
		}
	}

	private static void SafeDelete(string file)
	{
		try
		{
			if (File.Exists(file))
			{
				File.Delete(file);
			}
		}
		catch
		{
		}
	}

	private static string GuessExt(string url)
	{
		try
		{
			string extension = Path.GetExtension(new Uri(url).AbsolutePath);
			if (extension != null && extension.Length >= 2 && extension.Length <= 6)
			{
				return extension.ToLowerInvariant();
			}
		}
		catch
		{
		}
		return ".mp3";
	}

	private bool NodeFetch(string url, string target, DownloadState state)
	{
		try
		{
			HttpWebRequest obj = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + app.Api.Port + "/echo/download?url=" + Uri.EscapeDataString(url) + "&dir=" + Uri.EscapeDataString(Path.GetDirectoryName(target) ?? "") + "&file=" + Uri.EscapeDataString(Path.GetFileName(target)) + "&direct=1&t=" + Environment.TickCount);
			obj.Method = "GET";
			obj.Timeout = 300000;
			obj.ReadWriteTimeout = 300000;
			obj.Proxy = null;
			obj.KeepAlive = false;
			obj.UserAgent = "EchoMusic-TT/1.0";
			using (HttpWebResponse httpWebResponse = (HttpWebResponse)obj.GetResponse())
			{
				using StreamReader streamReader = new StreamReader(httpWebResponse.GetResponseStream(), Encoding.UTF8);
				string text = streamReader.ReadToEnd();
				app.Log("dl node resp=" + (int)httpWebResponse.StatusCode + " " + ((text.Length > 120) ? text.Substring(0, 120) : text));
				if (text.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) < 0)
				{
					state.Error = ExtractMsg(text);
					state.Ok = false;
					state.Done = true;
					ReleaseInFlight(target);
					return false;
				}
			}
			state.Ok = File.Exists(target) && new FileInfo(target).Length > 20000;
			if (!state.Ok)
			{
				state.Error = "下载的文件无效";
			}
			state.Done = true;
			ReleaseInFlight(target);
			return state.Ok;
		}
		catch (Exception ex)
		{
			app.Log("dl node failed: " + ex.Message);
			state.Error = ex.Message;
			state.Ok = false;
			state.Done = true;
			ReleaseInFlight(target);
			return false;
		}
	}

	private static void ReleaseInFlight(string target)
	{
		lock (InFlight)
		{
			InFlight.Remove(target);
		}
	}

	// —— 下一首预取：当前歌开播后立即在后台解析+下载队列中的下一首到缓存 ——
	// 复用 InFlight 通道保证与真实下载互不冲突（后到的真实下载会 join 已在跑的预取）；
	// 预取线程不触碰 progress* 状态（那是“当前下载”的断点续传信息，不能被预取污染）。
	private void PrefetchNext()
	{
		Track nt;
		int epoch;
		lock (Lock)
		{
			if (Queue.Count < 2)
			{
				return;
			}
			int k = Index + 1;
			if (k >= Queue.Count)
			{
				k = 0;
			}
			if (k == Index)
			{
				return;
			}
			nt = Queue[k];
			epoch = queueEpoch;
		}
		Thread thread = new Thread((ThreadStart)delegate
		{
			try
			{
				// 队列已被替换，放弃预取
				lock (Lock)
				{
					if (queueEpoch != epoch)
					{
						nt = null;
					}
				}
				if (nt == null)
				{
					return;
				}
				List<string> list = Resolve(nt);
				lock (Lock)
				{
					if (queueEpoch != epoch)
					{
						nt = null;
					}
				}
				if (nt == null || list.Count == 0)
				{
					return;
				}
				bool flag = false;
				foreach (string item in list)
				{
					try
					{
						PrefetchOne(item, nt);
						flag = true;
						break;
					}
					catch
					{
						continue;
					}
				}
				app.Log(flag ? ("prefetch ok " + nt.Name) : ("prefetch failed " + nt.Name));
			}
			catch
			{
				// 预取失败不打断正常播放
			}
		});
		thread.IsBackground = true;
		thread.Name = "prefetch";
		thread.Start();
	}

	private string PrefetchOne(string url, Track t)
	{
		string text = GuessExt(url);
		string target = Path.Combine(app.CacheDir, BaseName(t) + text);
		if (File.Exists(target) && new FileInfo(target).Length > 30000)
		{
			return target;
		}
		DownloadState downloadState;
		bool flag = false;
		lock (InFlight)
		{
			if (!InFlight.TryGetValue(target, out downloadState))
			{
				downloadState = new DownloadState();
				InFlight[target] = downloadState;
				flag = true;
			}
		}
		if (flag)
		{
			SafeDelete(target);
			NodeFetch(url, target, downloadState);
		}
		DateTime deadline = DateTime.Now + TimeSpan.FromSeconds(180.0);
		while (!downloadState.Done)
		{
			if (DateTime.Now > deadline)
			{
				throw new Exception("prefetch timeout");
			}
			Thread.Sleep(120);
		}
		if (!downloadState.Ok)
		{
			throw new Exception((downloadState.Error.Length > 0) ? downloadState.Error : "下载失败");
		}
		long num2 = SafeLen(target);
		if (num2 < 20000)
		{
			SafeDelete(target);
			throw new Exception("下载的文件无效（" + num2 + " 字节）");
		}
		return target;
	}

	private static string ExtractMsg(string json)
	{
		try
		{
			int num = json.IndexOf("\"msg\"", StringComparison.OrdinalIgnoreCase);
			if (num < 0)
			{
				num = json.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase);
			}
			if (num < 0)
			{
				return "下载失败";
			}
			int num2 = json.IndexOf(':', num);
			if (num2 < 0)
			{
				return "下载失败";
			}
			int num3 = json.IndexOf('"', num2 + 1);
			int num4 = json.IndexOf('"', num3 + 1);
			if (num3 < 0 || num4 < 0)
			{
				return "下载失败";
			}
			return json.Substring(num3 + 1, num4 - num3 - 1);
		}
		catch
		{
			return "下载失败";
		}
	}

	private string BaseName(Track t)
	{
		string text = Safe(t.Singer + " - " + t.Name);
		if (text.Length > 90)
		{
			text = text.Substring(0, 90);
		}
		string text2 = ((t.Hash.Length >= 8) ? t.Hash.Substring(0, 8) : t.Hash);
		return text + "_" + text2;
	}

	public string FetchLyric(Track t)
	{
		if (string.IsNullOrEmpty(t.Hash) || t.Hash.StartsWith("url"))
		{
			return "";
		}
		string text = Path.Combine(app.CacheDir, BaseName(t) + ".lrc");
		try
		{
			if (File.Exists(text) && new FileInfo(text).Length > 20)
			{
				return File.ReadAllText(text, Encoding.UTF8);
			}
		}
		catch
		{
		}
		try
		{
			string path = "/echo/lyric?hash=" + Uri.EscapeDataString(t.Hash) + "&duration=" + ((t.Duration > 0) ? (t.Duration * 1000) : 0);
			string text2 = Api.Str(Api.GetPath(app.Api.Get(path).Body, "lrc"));
			if (text2.Length > 10)
			{
				try
				{
					File.WriteAllText(text, text2, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
				}
				catch
				{
				}
				return text2;
			}
		}
		catch
		{
		}
		try
		{
			string path2 = "/search/lyric?hash=" + Uri.EscapeDataString(t.Hash) + "&album_audio_id=" + t.AlbumAudioId + "&duration=" + ((t.Duration > 0) ? (t.Duration * 1000) : 0) + "&keyword=" + Uri.EscapeDataString(t.Singer + " - " + t.Name);
			if (!(Api.GetPath(app.Api.Get(path2).Body, "candidates") is object[] array) || array.Length == 0)
			{
				return "";
			}
			string text3 = "";
			string stringToEscape = "";
			object[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				if (!(array2[i] is Dictionary<string, object> dictionary))
				{
					continue;
				}
				string text4 = Api.Str(dictionary.ContainsKey("id") ? dictionary["id"] : null);
				string text5 = Api.Str(dictionary.ContainsKey("accesskey") ? dictionary["accesskey"] : null);
				if (text4.Length != 0 && text5.Length != 0)
				{
					text3 = text4;
					stringToEscape = text5;
					if (Api.Num(dictionary.ContainsKey("can_score") ? dictionary["can_score"] : null) != 0L)
					{
						break;
					}
				}
			}
			if (text3.Length == 0)
			{
				return "";
			}
			string text6 = Api.Str(Api.GetPath(app.Api.Get("/lyric?id=" + Uri.EscapeDataString(text3) + "&accesskey=" + Uri.EscapeDataString(stringToEscape) + "&fmt=lrc&decode=1").Body, "decodeContent"));
			if (text6.Length < 10)
			{
				return "";
			}
			try
			{
				File.WriteAllText(text, text6, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
			}
			catch
			{
			}
			return text6;
		}
		catch
		{
			return "";
		}
	}

	private static string Safe(string s)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (char c in s)
		{
			if (c >= ' ')
			{
				if ("\\/:*?\"<>|".IndexOf(c) >= 0)
				{
					stringBuilder.Append('_');
				}
				else
				{
					stringBuilder.Append(c);
				}
			}
		}
		string text = stringBuilder.ToString().Trim().Trim('.');
		if (text.Length == 0)
		{
			text = "track";
		}
		return text;
	}

	private static double GuessDuration(string file)
	{
		return 240.0;
	}

	private void Launch(string file)
	{
		// Hand the downloaded file straight to the running player with
		// WM_COPYDATA instead of spawning a second TTPlayerRebuild process.
		// The silent-open sentinel keeps the player main window from being
		// raised to the foreground when a song is started from the Music window.
		IntPtr player = N.FindTopWindow("TTPlayer_PlayerWnd");
		if (player != IntPtr.Zero && SendCopyDataPath(player, file, kSilentOpenMode))
		{
			app.Log("play launch copydata ok " + file);
			return;
		}
		try
		{
			Process.Start(new ProcessStartInfo(app.TtExe, "\"" + file + "\"")
			{
				WorkingDirectory = app.TtDir,
				UseShellExecute = false
			});
			app.Log("play launch process ok " + file);
		}
		catch (Exception ex)
		{
			app.Log("play launch failed: " + ex.Message);
		}
	}

	private const uint kSilentOpenMode = 0x80000000u;

	[StructLayout(LayoutKind.Sequential)]
	private struct CopyDataStruct
	{
		public IntPtr dwData;
		public int cbData;
		public IntPtr lpData;
	}

	private static bool SendCopyDataPath(IntPtr target, string file, uint mode)
	{
		IntPtr text = IntPtr.Zero;
		IntPtr block = IntPtr.Zero;
		try
		{
			text = Marshal.StringToHGlobalUni(file);
			CopyDataStruct data = default(CopyDataStruct);
			data.dwData = (IntPtr)(int)mode;
			data.cbData = (file.Length + 1) * 2;
			data.lpData = text;
			block = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(CopyDataStruct)));
			Marshal.StructureToPtr(data, block, false);
			return N.SendMessageW(target, 0x004A, IntPtr.Zero, block) != IntPtr.Zero;
		}
		catch
		{
			return false;
		}
		finally
		{
			if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
			if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
		}
	}

	// 隐形罩巡检（10ms 粒度调用）：切歌瞬间千千会剥掉我们跨进程加的 WS_EX_LAYERED
	// 样式并重设不透明度（实测曾把歌词窗一帧打回 0x80 可见样式），甚至把窗口搬回
	// 正常屏幕位置。此方法把被破坏的防护立即修复：
	//  1) 样式被剥 → 重新加上并压 alpha=0；
	//  2) 样式在但 alpha≠0 → 立即压回 0；
	//  3) 屏幕外兜底仅针对"此刻可见"的 TTPlayer 面板窗（防为主窗证人/面板一帧
	//     抢画）；隐藏窗与主窗一律不动坐标 —— 千千把坐标持久化进 TTPlayer.xml，
	//     一旦 -32000 被写入，重启后面板永远在屏幕外（实测事故）。原始坐标记录
	//     在 transpRects，转发结束后统一搬回。
	private static void Repave(IntPtr[] wins, string[] cls)
	{
		for (int k = 0; k < wins.Length; k++)
		{
			try
			{
				IntPtr wh = wins[k];
				if (wh == IntPtr.Zero || !N.IsWindow(wh))
				{
					continue;
				}
				string cn = cls[k];
				// 主窗任务栏隐身帽补挂：千千中途若剥样式，下一拍立即补回，
				// 防止任务栏按钮在切歌期间闪现（仅转发期间 Repave 被调用）。
				if (cn == "TTPlayer_PlayerWnd")
				{
					int exm = N.GetWindowLongW(wh, N.GWL_EXSTYLE);
					if ((exm & N.WS_EX_TOOLWINDOW) == 0)
					{
						N.SetWindowLongW(wh, N.GWL_EXSTYLE, exm | N.WS_EX_TOOLWINDOW);
					}
				}
				// 屏幕外兜底铁律：只搬"可见"的面板窗（歌词/列表/均衡器/浏览器）。
				// 绝不搬主窗 TTPlayer_PlayerWnd：预空间外移动会污染千千内部记忆的
				// "还原图钉"，用户随后点恢复会还原到 -32000 —— (实测点击后界面
				// 永远显示不出来，且再点也无效)。主窗的防闪由 alpha=0 隐形罩承担。
				// 也不能搬隐藏面板：TTPlayer 会把面板坐标写进 TTPlayer.xml 持久化，
				// 搬过 -32000 的坐标一旦被保存，每次重启面板都复位到屏幕外
				// （实测 xml 里 LyricWnd/PlayListWnd 等全是 -32000，跨重启不消失）。
				if (cn != null && cn.StartsWith("TTPlayer", StringComparison.Ordinal)
					&& cn != "TTPlayer_PlayerWnd" && !N.IsIconic(wh) && N.IsWindowVisible(wh))
				{
					// 屏幕外兜底：左边缘 > -30000 视为"在桌面上"，搬走（NOZORDER|NOSIZE|NOACTIVATE）
					N.RECT r;
					if (N.GetWindowRect(wh, out r) && r.L > -30000)
					{
						N.SetWindowPos(wh, IntPtr.Zero, -32000, r.T, 0, 0, 21u);
					}
				}
				int ex = N.GetWindowLongW(wh, N.GWL_EXSTYLE);
				if ((ex & N.WS_EX_LAYERED) == 0)
				{
					N.SetWindowLongW(wh, N.GWL_EXSTYLE, ex | N.WS_EX_LAYERED);
					N.SetLayeredWindowAttributes(wh, 0u, 0, N.LWA_ALPHA);
					continue;
				}
				uint key;
				byte al;
				uint fl;
				if (N.GetLayeredWindowAttributes(wh, out key, out al, out fl) && (fl & 2u) != 0 && al != 0)
				{
					N.SetLayeredWindowAttributes(wh, 0u, 0, N.LWA_ALPHA);
				}
			}
			catch
			{
			}
		}
	}

	private void ClearPlaylistIfNeeded()
	{
		try
		{
			if (N.PlaylistCount() > 0)
			{
				IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayListWnd");
				if (!(intPtr == IntPtr.Zero))
				{
					N.CmdSync(intPtr, 32532, 3000u);
				}
			}
		}
		catch
		{
		}
	}

	public void Command(string c)
	{
		IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayerWnd");
		if (intPtr == IntPtr.Zero)
		{
			return;
		}
		object obj = null;
		if (c == null)
		{
			return;
		}
		bool lockTaken2;
		switch (c.Length)
		{
		case 4:
			switch (c[0])
			{
			default:
				return;
			case 's':
			{
				if (!(c == "stop"))
				{
					return;
				}
				N.PostMessageW(intPtr, 273u, (IntPtr)32002, IntPtr.Zero);
				CancelPending("cmd stop");
				lastStopClickTick = Environment.TickCount;
				bool lockTaken3 = false;
				try
				{
					Monitor.Enter(obj = Lock, ref lockTaken3);
					Status = "stopped";
					Error = "";
					baseElapsed = 0.0;
					sw.Reset();
					return;
				}
				finally
				{
					if (lockTaken3)
					{
						Monitor.Exit(obj);
					}
				}
			}
			case 'm':
				if (c == "mute")
				{
					N.PostMessageW(intPtr, 273u, (IntPtr)32007, IntPtr.Zero);
					Muted = !Muted;
				}
				return;
			case 'p':
				break;
			}
			if (!(c == "play"))
			{
				break;
			}
			goto IL_0409;
		case 6:
			switch (c[0])
			{
			default:
				return;
			case 't':
			{
				if (!(c == "toggle"))
				{
					return;
				}
				bool lockTaken = false;
				try
				{
					Monitor.Enter(obj = Lock, ref lockTaken);
					if (Status == "paused")
					{
						N.PostMessageW(intPtr, 273u, (IntPtr)32001, IntPtr.Zero);
						Status = "playing";
						sw.Start();
					}
					else if (Status == "playing")
					{
						N.PostMessageW(intPtr, 273u, (IntPtr)32001, IntPtr.Zero);
						Status = "paused";
						baseElapsed += sw.Elapsed.TotalSeconds;
						sw.Reset();
					}
					else
					{
						N.PostMessageW(intPtr, 273u, (IntPtr)32000, IntPtr.Zero);
						Status = "playing";
						sw.Start();
					}
					return;
				}
				finally
				{
					if (lockTaken)
					{
						Monitor.Exit(obj);
					}
				}
			}
			case 'r':
				break;
			}
			if (!(c == "resume"))
			{
				break;
			}
			goto IL_0409;
		case 5:
			switch (c[0])
			{
			case 'p':
			{
				if (!(c == "pause"))
				{
					break;
				}
				N.PostMessageW(intPtr, 273u, (IntPtr)32001, IntPtr.Zero);
				bool lockTaken4 = false;
				try
				{
					Monitor.Enter(obj = Lock, ref lockTaken4);
					if (Status == "playing")
					{
						Status = "paused";
						baseElapsed += sw.Elapsed.TotalSeconds;
						sw.Reset();
					}
					break;
				}
				finally
				{
					if (lockTaken4)
					{
						Monitor.Exit(obj);
					}
				}
			}
			case 'v':
				if (c == "volup")
				{
					for (int j = 0; j < 5; j++)
					{
						N.PostMessageW(intPtr, 273u, (IntPtr)32010, IntPtr.Zero);
					}
					Volume = Math.Min(100, Volume + 5);
					app.Cfg.Volume = Volume;
					app.Cfg.Save();
				}
				break;
			}
			break;
		case 7:
			{
				if (c == "voldown")
				{
					for (int i = 0; i < 5; i++)
					{
						N.PostMessageW(intPtr, 273u, (IntPtr)32011, IntPtr.Zero);
					}
					Volume = Math.Max(0, Volume - 5);
					app.Cfg.Volume = Volume;
					app.Cfg.Save();
				}
				break;
			}
			IL_0409:
			N.PostMessageW(intPtr, 273u, (IntPtr)32000, IntPtr.Zero);
			lockTaken2 = false;
			try
			{
				Monitor.Enter(obj = Lock, ref lockTaken2);
				if (Status == "paused")
				{
					Status = "playing";
					sw.Start();
				}
				break;
			}
			finally
			{
				if (lockTaken2)
				{
					Monitor.Exit(obj);
				}
			}
		}
	}

	public void Next()
	{
		int num;
		lock (Lock)
		{
			num = Index + 1;
			if (num >= Queue.Count)
			{
				num = 0;
			}
		}
		if (Queue.Count > 0)
		{
			PlayIndex(num);
		}
	}

	public void AutoNext()
	{
		int num;
		lock (Lock)
		{
			num = Index + 1;
			if (num >= Queue.Count)
			{
				Status = "stopped";
				baseElapsed = 0.0;
				sw.Reset();
				return;
			}
		}
		PlayIndex(num);
	}

	public void Prev()
	{
		int num;
		lock (Lock)
		{
			num = Index - 1;
			if (num < 0)
			{
				num = Queue.Count - 1;
			}
		}
		if (Queue.Count > 0)
		{
			PlayIndex(num);
		}
	}

	public void PollState()
	{
		IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayerWnd");
		if (intPtr == IntPtr.Zero)
		{
			return;
		}
		string status = "";
		N.EnumChildWindows(intPtr, delegate(IntPtr h, IntPtr l)
		{
			string text = N.Cls(h);
			if (text != "LabelCtrl" && text != "MultiLabel")
			{
				return true;
			}
			string text2 = N.Txt(h);
			if (text2.StartsWith("状态"))
			{
				status = text2;
			}
			return true;
		}, IntPtr.Zero);
		lock (Lock)
		{
			// 消费钩子线程的拖动校准请求：把内部秒表对齐到真实位置
			if (pendingSeekDirty)
			{
				pendingSeekDirty = false;
				if (Status == "playing")
				{
					baseElapsed = pendingSeekPos;
					sw.Restart();
				}
				else
				{
					baseElapsed = pendingSeekPos;
					sw.Reset();
				}
			}
			if (Status == "playing" || Status == "paused")
			{
				if (status.Contains("暂停"))
				{
					Status = "paused";
				}
				else if ((status.Contains("停止") || status.Contains("无效")) && Elapsed > 2.0)
				{
					if (progressEarly && progressFinished && progressFile.Length > 0 && Duration > 5.0 && Elapsed < Duration - 5.0)
					{
						app.Log("resume truncated file " + progressFile);
						progressEarly = false;
						baseElapsed = 0.0;
						sw.Reset();
						sw.Start();
						try
						{
							Launch(progressFile);
							return;
						}
						catch
						{
							return;
						}
					}
					Status = "stopped";
					// 自然结束判定：优先用“2 秒内没点过停止按钮”这个可靠信号
					// （对拖动进度条完全免疫——拖完剩余时长播完照样触发下一首）；
					// 皮肤矩形解析失败时退回秒表启发式（旧逻辑）。
					// 注意 TickCount 会回绕，必须用 uint 比较防止减法溢出：
					// lastStopClickTick 为初值 int.MinValue 时，int 相减会溢出为负数，
					// 导致“从未点过停止”被恒判为“刚点过停止”，自然播完被整体误伤。
					bool userStopped = stopRectReady && (uint)(Environment.TickCount - lastStopClickTick) < 2000u;
					if (stopRectReady)
					{
						Ended = Duration > 5.0 && !userStopped;
						if (userStopped)
						{
							app.Log("seek watch: manual stop, no auto-next");
						}
					}
					else
					{
						Ended = Duration > 5.0 && Elapsed > Duration - 3.0;
					}
				}
			}
			if (Status == "playing" && sw.IsRunning && Duration > 1.0 && Elapsed > Duration + 1.5)
			{
				Status = "stopped";
				Ended = true;
			}
		}
	}

	public Dictionary<string, object> HistoryJson()
	{
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		lock (Lock)
		{
			string current = "";
			if (Current != null)
			{
				string key = TrackKey(Current);
				foreach (Track item in History)
				{
					if (TrackKey(item) == key)
					{
						current = key;
						break;
					}
				}
			}
			dictionary["current"] = current;
			object[] array = new object[History.Count];
			for (int i = 0; i < History.Count; i++)
			{
				array[i] = History[i].ToJson();
			}
			dictionary["songs"] = array;
			return dictionary;
		}
	}

	// Removes one entry from the play history (matched by hash + album audio id).
	public int RemoveHistory(string hash, long albumAudioId)
	{
		if (string.IsNullOrEmpty(hash))
		{
			return 0;
		}
		lock (Lock)
		{
			string key = hash.ToUpperInvariant() + "_" + albumAudioId;
			int removed = History.RemoveAll((Track x) => TrackKey(x) == key);
			if (removed > 0)
			{
				SaveHistory();
			}
			return removed;
		}
	}

	// Clears the whole play history and reports how many entries were removed.
	public int ClearHistory()
	{
		lock (Lock)
		{
			int count = History.Count;
			if (count > 0)
			{
				History.Clear();
				SaveHistory();
			}
			return count;
		}
	}

	public Dictionary<string, object> StateJson()
	{
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		lock (Lock)
		{
			dictionary["status"] = Status;
			dictionary["error"] = Error;
			dictionary["index"] = Index;
			dictionary["queue"] = Queue.Count;
			dictionary["title"] = ((Current != null) ? Current.Name : "");
			dictionary["artist"] = ((Current != null) ? Current.Singer : "");
			dictionary["album"] = ((Current != null) ? Current.Album : "");
			dictionary["cover"] = ((Current != null) ? Current.Cover : "");
			dictionary["hash"] = ((Current != null) ? Current.Hash : "");
			dictionary["hash128"] = ((Current == null) ? "" : ((Current.Hash128.Length > 0) ? Current.Hash128 : Current.Hash));
			dictionary["albumAudioId"] = ((Current != null) ? Current.AlbumAudioId : 0L);
			dictionary["elapsed"] = Math.Round(Elapsed, 1);
			dictionary["duration"] = Duration;
			dictionary["volume"] = Volume;
			dictionary["muted"] = Muted;
			dictionary["quality"] = app.Cfg.Quality;
			dictionary["loggedin"] = app.Api.LoggedIn;
			return dictionary;
		}
	}
}
