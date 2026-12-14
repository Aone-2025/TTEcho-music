using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal class SkinWatcher
{
	private struct RECT
	{
		public int L;

		public int T;

		public int R;

		public int B;
	}

	private struct MEMORY_BASIC_INFORMATION64
	{
		public ulong BaseAddress;

		public ulong AllocationBase;

		public uint AllocationProtect;

		public uint Align1;

		public ulong RegionSize;

		public uint State;

		public uint Protect;

		public uint Type;

		public uint Align2;
	}

	private App app;

	public SkinPalette Current = new SkinPalette();

	private List<string> skinFiles = new List<string>();

	private DateTime lastPoll = DateTime.MinValue;

	private DateTime lastPoll2 = DateTime.MinValue;

	private DateTime lastColorScan = DateTime.MinValue;

	private int lastFlatColor = -1;

	private string lastColorMatched = "";

	private long frameHash;

	private long pendingHash;

	private Dictionary<string, long> sigOf = new Dictionary<string, long>();

	private DateTime lastScan = DateTime.MinValue;

	private string lastName = "";

	private IntPtr procHandle = IntPtr.Zero;

	private int procPid;

	private int lastBg = -1;

	private int sampledAccent = -1;

	private string pkgName = "";

	private long pkgTicks = -1L;

	private SkinPalette pkgPalette;

	private static readonly Regex RxColorBkgnd = new Regex("Color_Bkgnd\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxColorBkgnd2 = new Regex("Color_Bkgnd2\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxColorText = new Regex("Color_Text\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxColorHilight = new Regex("Color_Hilight\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxColorSelect = new Regex("Color_Select\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxColorDuration = new Regex("Color_Duration\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxLyricBkgnd = new Regex("BkgndColor\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxLyricText = new Regex("(?<!Color_)TextColor\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxLyricHilight = new Regex("(?<!Color_)HilightColor\\s*=\\s*\"#?([0-9a-fA-F]{1,6})\"", RegexOptions.Compiled);

	private static readonly Regex RxSkinPackage = new Regex("<Skin\\b[^>]*?\\bPackageName\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	[DllImport("user32.dll")]
	private static extern bool GetClientRect(IntPtr h, out RECT r);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(IntPtr h);

	[DllImport("user32.dll")]
	private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

	[DllImport("kernel32.dll")]
	private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

	[DllImport("kernel32.dll")]
	private static extern bool CloseHandle(IntPtr h);

	[DllImport("kernel32.dll")]
	private static extern int VirtualQueryEx(IntPtr hp, IntPtr addr, out MEMORY_BASIC_INFORMATION64 mbi, IntPtr len);

	[DllImport("kernel32.dll")]
	private static extern bool ReadProcessMemory(IntPtr hp, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

	private long FrameHash()
	{
		IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayerWnd");
		if (intPtr == IntPtr.Zero || !IsWindowVisible(intPtr))
		{
			return 0L;
		}
		if (!N.Responsive(intPtr, 300u))
		{
			return 0L;
		}
		if (!GetClientRect(intPtr, out var r))
		{
			return 0L;
		}
		int num = r.R - r.L;
		int num2 = Math.Min(26, r.B - r.T);
		if (num < 24 || num2 < 8)
		{
			return 0L;
		}
		try
		{
			using Bitmap bitmap = new Bitmap(num, num2, PixelFormat.Format32bppArgb);
			using (Graphics graphics = Graphics.FromImage(bitmap))
			{
				IntPtr hdc = graphics.GetHdc();
				bool flag;
				try
				{
					flag = PrintWindow(intPtr, hdc, 1u);
				}
				finally
				{
					graphics.ReleaseHdc(hdc);
				}
				if (!flag)
				{
					return 0L;
				}
			}
			long num3 = 1469598103934665603L;
			int num4 = Math.Max(8, num - 130);
			for (int i = 2; i < num4; i += 3)
			{
				for (int j = 2; j < num2; j += 3)
				{
					num3 = (num3 ^ bitmap.GetPixel(i, j).ToArgb()) * 1099511628211L;
				}
			}
			return num3;
		}
		catch
		{
			return 0L;
		}
	}

	public SkinWatcher(App a)
	{
		app = a;
	}

	public void Init()
	{
		try
		{
			RefreshSkinFiles();
			// TTPlayerRebuild.xml is the authoritative source: it records the
			// exact package the player last loaded.  Colour/sidecar/memory
			// guessing is only a fallback for the built-in skin or a missing
			// config, because several skins can share the same flat colours.
			string name = ReadXmlPackage();
			if (!IsKnownSelector(name))
			{
				name = "";
			}
			if (name.Length == 0)
			{
				name = DetectByColor();
			}
			if (name.Length == 0)
			{
				name = DetectSidecar();
			}
			if (name.Length == 0)
			{
				name = DetectName(force: true);
			}
			lastName = name;
			Current = Build(name, lastBg = (NeedsSample(name) ? SampleBg() : (-1)));
			app.Log("skin init " + Current.Name + " bg=" + SkinPalette.Hex(Current.Bg));
		}
		catch (Exception ex)
		{
			app.Log("skin init failed: " + ex.Message);
		}
	}

	private bool NeedsSample(string name)
	{
		SkinPalette skinPalette = ReadSkinPackage(name) ?? ReadSkinXml(name);
		if (skinPalette != null)
		{
			return skinPalette.Bg < 0;
		}
		return true;
	}

	public void Poll()
	{
		if (DateTime.Now - lastPoll < TimeSpan.FromMilliseconds(250.0))
		{
			return;
		}
		lastPoll = DateTime.Now;
		IntPtr playerWnd = N.FindTopWindow("TTPlayer_PlayerWnd");
		bool visible = playerWnd != IntPtr.Zero && IsWindowVisible(playerWnd);
		if (!visible)
		{
			return;
		}
		try
		{
			RefreshSkinFiles();
			// 皮肤身份判定优先级：
			// 1) TTPlayerRebuild.xml 的 PackageName —— 播放器换肤成功后会立即回写，
			//    是唯一无歧义的“当前皮肤”来源；
			// 2) 实际渲染底色比对 —— 配置文件缺失/内置 Default 时的兜底；
			// 3) 伴随文件 mtime（仅兜底：歌词窗/播放列表窗都不可见时无法采样）；
			// 4) 帧哈希 + 内存扫描（内置 Default 等无皮肤包时的最后兜底）。
			string text = ReadXmlPackage();
			if (!IsKnownSelector(text))
			{
				text = "";
			}
			if (text.Length == 0 && DateTime.Now - lastColorScan >= TimeSpan.FromMilliseconds(800.0))
			{
				lastColorScan = DateTime.Now;
				text = DetectByColor();
			}
			if (text.Length == 0)
			{
				// 色彩扫描处于节流期内：沿用上一次色彩识别结果，绝不能掉进伴随文件兜底，
				// 否则身份会在两个周期之间来回翻转（切肤抖动的根源）
				text = lastColorMatched;
			}
			if (text.Length == 0)
			{
				text = DetectSidecar();
			}
			if (text.Length == 0)
			{
				text = DetectName(force: false);
			}
			bool flag = text != lastName;
			if (flag)
			{
				sampledAccent = -1;
				lastBg = -1;
				frameHash = 0L;
				pendingHash = 0L;
				lastName = text;
			}
			long num = FrameHash();
			if (num == 0L)
			{
				return;
			}
			if (num != pendingHash)
			{
				pendingHash = num;
				return;
			}
			if (frameHash == 0L)
			{
				frameHash = num;
			}
			sigOf[text] = num;
			int num3 = -1;
			if (NeedsSample(text))
			{
				if (flag || DateTime.Now - lastPoll2 > TimeSpan.FromSeconds(4.0))
				{
					lastPoll2 = DateTime.Now;
					num3 = SampleBg();
				}
				else
				{
					num3 = lastBg;
				}
				if (num3 >= 0)
				{
					lastBg = num3;
				}
			}
			SkinPalette skinPalette = Build(text, num3);
			if (skinPalette.Json() != Current.Json())
			{
				Current = skinPalette;
				app.Log("skin -> " + skinPalette.Name + " bg=" + SkinPalette.Hex(skinPalette.Bg) + " accent=" + SkinPalette.Hex(skinPalette.Accent));
				app.ApplySkin(skinPalette);
			}
		}
		catch (Exception ex)
		{
			app.Log("skin poll err " + ex.GetType().Name + ": " + ex.Message);
		}
	}

	// 皮肤身份最可靠判定：截取歌词窗/播放列表窗的大块平铺底色，
	// 与各皮肤包声明的 Color_Bkgnd/BkgndColor 精确比对。所见即所得，
	// 能覆盖 TTPlayer 在快速来回切换、重选已加载皮肤等伴随文件 mtime 不更新的场景。
	// 需要唯一匹配（最近的两两个差异必须拉开距离），不满意时返回 "" 走兜底。
	private string DetectByColor()
	{
		if (skinFiles.Count == 0)
		{
			return "";
		}
		int lyricRgb = SampleFlatWindow("TTPlayer_LyricWnd");
		int listRgb = ((lyricRgb < 0) ? SampleFlatWindow("TTPlayer_PlayListWnd") : (-1));
		int rgb = ((lyricRgb >= 0) ? lyricRgb : listRgb);
		if (rgb < 0)
		{
			return "";
		}
		string best = "";
		int bestD = int.MaxValue;
		string second = "";
		int secondD = int.MaxValue;
		foreach (string item in skinFiles)
		{
			SkinPalette skinPalette = ReadSkinPackage(item);
			if (skinPalette == null)
			{
				continue;
			}
			int num;
			if (lyricRgb >= 0)
			{
				// Lyric window sample must be compared with the lyric window's
				// declared colour.  Falling back to the playlist colour made
				// every light lyric skin mismatch and let a dark playlist skin
				// (e.g. a brown one) win by accident.
				int c = ((skinPalette.LyricBg >= 0) ? skinPalette.LyricBg : skinPalette.Bg);
				if (c < 0)
				{
					continue;
				}
				num = Dist(rgb, c);
			}
			else
			{
				int d = int.MaxValue;
				if (skinPalette.Bg >= 0)
				{
					d = Math.Min(d, Dist(rgb, skinPalette.Bg));
				}
				if (skinPalette.Bg2 >= 0)
				{
					d = Math.Min(d, Dist(rgb, skinPalette.Bg2));
				}
				if (d == int.MaxValue)
				{
					continue;
				}
				num = d;
			}
			if (num < bestD)
			{
				second = best;
				secondD = bestD;
				best = item;
				bestD = num;
			}
			else if (num < secondD)
			{
				second = item;
				secondD = num;
			}
		}
		lastColorMatched = ((best.Length == 0 || bestD > 30 || secondD - bestD < 20) ? "" : best);
		lastFlatColor = rgb;
		return lastColorMatched;
	}

	// 取窗口内容的主导平铺色（11x11 网格采样），平铺占比不足 1/3 时返回 -1（视为图像/不可信）
	private int SampleFlatWindow(string cls)
	{
		IntPtr intPtr = N.FindTopWindow(cls);
		if (intPtr == IntPtr.Zero || !IsWindowVisible(intPtr))
		{
			return -1;
		}
		if (!N.Responsive(intPtr, 300u))
		{
			return -1;
		}
		RECT r;
		if (!GetClientRect(intPtr, out r))
		{
			return -1;
		}
		int num = r.R - r.L;
		int num2 = r.B - r.T;
		if (num < 60 || num2 < 40)
		{
			return -1;
		}
		try
		{
			using Bitmap bitmap = new Bitmap(num, num2, PixelFormat.Format32bppArgb);
			using (Graphics graphics = Graphics.FromImage(bitmap))
			{
				IntPtr hdc = graphics.GetHdc();
				bool flag;
				try
				{
					flag = PrintWindow(intPtr, hdc, 1u);
				}
				finally
				{
					graphics.ReleaseHdc(hdc);
				}
				if (!flag)
				{
					return -1;
				}
			}
			Dictionary<int, int> dictionary = new Dictionary<int, int>();
			for (int i = 1; i <= 11; i++)
			{
				for (int j = 1; j <= 11; j++)
				{
					Color pixel = bitmap.GetPixel(num * j / 12, num2 * i / 12);
					if (pixel.A == 0)
					{
						continue;
					}
					int key = pixel.ToArgb() & 0xFFFFFF;
					if (!dictionary.TryGetValue(key, out var n))
					{
						dictionary[key] = 1;
					}
					else
					{
						dictionary[key] = n + 1;
					}
				}
			}
			int num3 = -1;
			int num4 = 0;
			int num5 = 0;
			foreach (KeyValuePair<int, int> item in dictionary)
			{
				num5 += item.Value;
				if (item.Value > num4)
				{
					num4 = item.Value;
					num3 = item.Key;
				}
			}
			if (num3 < 0 || num4 * 3 < num5)
			{
				return -1;
			}
			return num3;
		}
		catch
		{
			return -1;
		}
	}

	// 在 Skin 目录里找 mtime 最新的 <皮肤文件>.xml 伴随文件（基名须命中某个 .skn/.skn.zip 包），其基名即当前皮肤
	// 注意：TTPlayer 重选已加载过的皮肤时不一定更新伴随文件，此法只能兜底
	private string DetectSidecar()
	{
		if (skinFiles.Count == 0)
		{
			return "";
		}
		string path = Path.Combine(app.TtDir, "Skin");
		if (!Directory.Exists(path))
		{
			return "";
		}
		string result = "";
		DateTime dt = DateTime.MinValue;
		try
		{
			HashSet<string> titles = new HashSet<string>(skinFiles, StringComparer.OrdinalIgnoreCase);
			foreach (string item in Directory.GetFiles(path, "*.xml"))
			{
				string fileName = Path.GetFileName(item);
				// GetFiles("*.xml") 可能经由 8.3 短名匹配到 .xml.bak，需要再按扩展名过滤
				if (!fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				string text = fileName.Substring(0, fileName.Length - 4);
				if (!titles.Contains(text))
				{
					continue;
				}
				DateTime t = File.GetLastWriteTime(item);
				if (t > dt)
				{
					dt = t;
					result = text;
				}
			}
		}
		catch
		{
			return "";
		}
		return result;
	}

	private void RefreshSkinFiles()
	{
		string path = Path.Combine(app.TtDir, "Skin");
		if (!Directory.Exists(path))
		{
			return;
		}
		List<string> list = new List<string>();
		try
		{
			string[] files = Directory.GetFiles(path);
			for (int i = 0; i < files.Length; i++)
			{
				string fileName = Path.GetFileName(files[i]);
				string text = fileName.ToLowerInvariant();
				// TTPlayer accepts .skn, .skn.zip and plain .zip packages.  The
				// plain .zip form is by far the most common in the Skin folder;
				// ignoring it made colour detection blind to most skins.
				if (text.EndsWith(".skn") || text.EndsWith(".skn.zip") ||
				    text.EndsWith(".zip"))
				{
					list.Add(fileName);
				}
			}
		}
		catch
		{
		}
		list.Sort();
		skinFiles = list;
	}

	private string Identify(long sig)
	{
		foreach (KeyValuePair<string, long> item in sigOf)
		{
			if (item.Value == sig && item.Key != lastName)
			{
				return item.Key;
			}
		}
		string text = ScanMemory();
		if (text.Length > 0 && text != lastName)
		{
			return text;
		}
		text = DetectName(force: true);
		if (text.Length <= 0)
		{
			return lastName;
		}
		return text;
	}

	private string DetectName(bool force)
	{
		if (skinFiles.Count == 0)
		{
			return ReadXmlPackage();
		}
		if (!force && lastName.Length > 0 && DateTime.Now - lastScan < TimeSpan.FromSeconds(15.0))
		{
			return lastName;
		}
		lastScan = DateTime.Now;
		string text = ScanMemory();
		if (text.Length > 0)
		{
			lastName = text;
			return text;
		}
		if (lastName.Length <= 0)
		{
			return ReadXmlPackage();
		}
		return lastName;
	}

	private string ScanMemory()
	{
		if (!EnsureProcess())
		{
			return "";
		}
		Dictionary<string, long> dictionary = new Dictionary<string, long>();
		long num = 0L;
		int value = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION64));
		DateTime now = DateTime.Now;
		string[] array = new string[skinFiles.Count];
		for (int i = 0; i < skinFiles.Count; i++)
		{
			array[i] = "Skin\\" + skinFiles[i];
		}
		try
		{
			MEMORY_BASIC_INFORMATION64 mbi;
			while (DateTime.Now - now < TimeSpan.FromMilliseconds(1500.0) && VirtualQueryEx(procHandle, new IntPtr(num), out mbi, new IntPtr(value)) != 0)
			{
				ulong regionSize = mbi.RegionSize;
				if (regionSize == 0L || regionSize > 67108864)
				{
					break;
				}
				if (mbi.State == 4096 && (mbi.Protect & 0x100) == 0 && (mbi.Protect & 1) == 0 && (mbi.Type == 131072 || mbi.Type == 16777216))
				{
					byte[] array2 = new byte[regionSize];
					if (ReadProcessMemory(procHandle, new IntPtr((long)mbi.BaseAddress), array2, new IntPtr((int)regionSize), out var read) && read.ToInt64() > 0)
					{
						string @string = Encoding.Unicode.GetString(array2, 0, (int)read.ToInt64());
						for (int j = 0; j < array.Length; j++)
						{
							int startIndex = 0;
							while (true)
							{
								int num2 = @string.IndexOf(array[j], startIndex, StringComparison.OrdinalIgnoreCase);
								if (num2 < 0)
								{
									break;
								}
								long num3 = (long)mbi.BaseAddress + (long)(num2 * 2);
								if (!dictionary.TryGetValue(skinFiles[j], out var value2) || num3 > value2)
								{
									dictionary[skinFiles[j]] = num3;
								}
								startIndex = num2 + array[j].Length;
							}
						}
					}
				}
				ulong num4 = mbi.BaseAddress + regionSize;
				if (num4 > (ulong)num)
				{
					num = (long)num4;
					continue;
				}
				break;
			}
		}
		catch
		{
			procHandle = IntPtr.Zero;
			procPid = 0;
			return "";
		}
		string result = "";
		long num5 = long.MinValue;
		foreach (KeyValuePair<string, long> item in dictionary)
		{
			if (item.Value > num5)
			{
				num5 = item.Value;
				result = item.Key;
			}
		}
		return result;
	}

	private bool EnsureProcess()
	{
		if (procHandle != IntPtr.Zero)
		{
			if (IsProcessAlive(procPid))
			{
				return true;
			}
			CloseHandle(procHandle);
			procHandle = IntPtr.Zero;
		}
		try
		{
			Process[] processesByName = Process.GetProcessesByName("TTPlayerRebuild");
			if (processesByName.Length == 0)
			{
				return false;
			}
			procPid = processesByName[0].Id;
			procHandle = OpenProcess(1040, inherit: false, procPid);
			if (procHandle == IntPtr.Zero)
			{
				procPid = 0;
				return false;
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool IsProcessAlive(int pid)
	{
		if (pid <= 0)
		{
			return false;
		}
		try
		{
			Process.GetProcessById(pid);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private int SampleBg()
	{
		// 网络音乐窗与歌词窗同色，采样顺序也从歌词窗开始；列表/主窗仅兜底。
		int num = SampleWindow("TTPlayer_LyricWnd");
		if (num >= 0)
		{
			return num;
		}
		num = SampleWindow("TTPlayer_PlayListWnd");
		if (num >= 0)
		{
			return num;
		}
		return SampleWindow("TTPlayer_PlayerWnd");
	}

	private int SampleWindow(string cls)
	{
		IntPtr intPtr = N.FindTopWindow(cls);
		if (intPtr == IntPtr.Zero || !IsWindowVisible(intPtr))
		{
			return -1;
		}
		if (!N.Responsive(intPtr, 300u))
		{
			return -1;
		}
		if (!GetClientRect(intPtr, out var r))
		{
			return -1;
		}
		int num = r.R - r.L;
		int num2 = r.B - r.T;
		if (num < 24 || num2 < 24)
		{
			return -1;
		}
		try
		{
			using Bitmap bitmap = new Bitmap(num, num2, PixelFormat.Format32bppArgb);
			using (Graphics graphics = Graphics.FromImage(bitmap))
			{
				IntPtr hdc = graphics.GetHdc();
				bool flag;
				try
				{
					flag = PrintWindow(intPtr, hdc, 1u);
				}
				finally
				{
					graphics.ReleaseHdc(hdc);
				}
				if (!flag)
				{
					return -1;
				}
			}
			Dictionary<int, int> dictionary = new Dictionary<int, int>();
			double num3 = 0.0;
			int num4 = -1;
			for (int i = 1; i <= 7; i++)
			{
				for (int j = 1; j <= 7; j++)
				{
					Color pixel = bitmap.GetPixel(num * j / 8, num2 * i / 8);
					int num5 = (pixel.R << 16) | (pixel.G << 8) | pixel.B;
					if (dictionary.ContainsKey(num5))
					{
						dictionary[num5]++;
					}
					else
					{
						dictionary[num5] = 1;
					}
					double num6 = Luma(num5);
					double num7 = Sat(num5);
					if (num6 > 45.0 && num6 < 232.0 && num7 > 0.35)
					{
						double num8 = num7 * (0.4 + num6 / 255.0);
						if (num8 > num3)
						{
							num3 = num8;
							num4 = num5;
						}
					}
				}
			}
			if (num4 >= 0)
			{
				sampledAccent = num4;
			}
			int result = -1;
			int num9 = -1;
			foreach (KeyValuePair<int, int> item in dictionary)
			{
				if (item.Value > num9)
				{
					num9 = item.Value;
					result = item.Key;
				}
			}
			if (num9 < 5)
			{
				return -1;
			}
			return result;
		}
		catch
		{
			return -1;
		}
	}

	private SkinPalette Build(string name, int sampledBg)
	{
		SkinPalette skinPalette = ReadSkinPackage(name) ?? ReadSkinXml(name);
		SkinPalette obj = new SkinPalette
		{
			Name = (name ?? "")
		};
		// 网络音乐窗与歌词窗口共用同一套观感：背景/文字/高亮优先取歌词窗
		// 当前设置（皮肤 sidecar 的 <Lyric> 或皮肤包 Lyric.xml），而不是播放
		// 列表配色。这样换肤后页面底色、文字色和字体都与歌词窗一致。
		string profile = ReadProfileText(name);
		string globalProfile = ReadXml() ?? "";
		string lyricTag = ElementTag(profile, "Lyric");
		int lyricBg = TagColor(lyricTag, "BkgndColor", -1);
		if (lyricBg < 0 && skinPalette != null) lyricBg = skinPalette.LyricBg;
		if (lyricBg < 0) lyricBg = TagColor(ElementTag(globalProfile, "Lyric"), "BkgndColor", -1);
		int lyricText = TagColor(lyricTag, "TextColor", -1);
		if (lyricText < 0 && skinPalette != null) lyricText = skinPalette.LyricText;
		if (lyricText < 0) lyricText = TagColor(ElementTag(globalProfile, "Lyric"), "TextColor", -1);
		int lyricAccent = TagColor(lyricTag, "HilightColor", -1);
		if (lyricAccent < 0 && skinPalette != null) lyricAccent = skinPalette.LyricAccent;
		if (lyricAccent < 0) lyricAccent = TagColor(ElementTag(globalProfile, "Lyric"), "HilightColor", -1);
		int num = ((lyricBg >= 0) ? lyricBg : ((skinPalette != null && skinPalette.Bg >= 0) ? skinPalette.Bg : ((sampledBg < 0) ? Current.Bg : sampledBg)));
		int num2 = -1;
		int num3 = ((lyricText >= 0) ? lyricText : (-1));
		int num4 = -1;
		int num5 = ((lyricAccent >= 0) ? lyricAccent : (-1));
		if (skinPalette != null)
		{
			num2 = skinPalette.Bg2;
			if (num3 < 0) num3 = skinPalette.Text;
			if (num5 < 0) num5 = skinPalette.Accent;
		}
		if (num2 < 0 || Math.Abs(Luma(num2) - Luma(num)) > 20.0 || Dist(num2, num) < 4)
		{
			num2 = Shift(num, (Luma(num) < 128.0) ? 7 : (-7));
		}
		// 歌词窗下发的是作者为该底色挑选的配色，只要还能看清就直接采用；旧的
		// 3.0/2.6 阈值会把 #5c5c5c on #d6d6d6 这类正常配色误判成不可读，从而
		// 悄悄换成通用灰黑，页面就不再与歌词窗同色。
		double textGate = (lyricText >= 0) ? 1.45 : 3.0;
		bool textOk = num3 >= 0 && Contrast(num3, num) >= textGate &&
			(lyricText >= 0 || Contrast(num3, num2) >= 2.6);
		int num6 = (textOk ? num3 : ((Luma(num) < 128.0) ? 15264493 : 1842204));
		int num7 = ((num4 >= 0 && Contrast(num4, num) >= 2.1) ? num4 : Blend(num6, num, 0.42));
		if (Dist(num7, num6) < 30)
		{
			num7 = Blend(num7, num, 0.4);
		}
		double accentGate = (num5 >= 0) ? 1.35 : 2.2;
		int accent = ((num5 >= 0 && Contrast(num5, num) >= accentGate) ? num5 : ((sampledAccent >= 0 && Contrast(sampledAccent, num) >= 2.2) ? sampledAccent : ((Luma(num) < 128.0) ? Blend(16777215, num, 0.42) : Blend(0, num, 0.3))));
		obj.Bg = num;
		obj.Bg2 = num2;
		obj.Text = num6;
		obj.Sub = num7;
		obj.Accent = accent;
		obj.Line = Blend(num6, num, 0.8);
		obj.Hover = Blend(num6, num, 0.9);
		obj.Dark = Luma(num) < 128.0;
		// 字体优先级：本皮肤 sidecar → 皮肤包 Lyric.xml/PlayList.xml → 主配置
		// 播放列表字体。没有 sidecar 的新皮肤必须用包内字体，否则会沿用上
		// 一套皮肤的字体。
		ParseLogFont(TagString(lyricTag, "Font"), out obj.FontFace, out obj.FontSize, out obj.FontWeight, out obj.FontItalic);
		if (obj.FontFace.Length == 0 && skinPalette != null && !string.IsNullOrEmpty(skinPalette.FontFace))
		{
			obj.FontFace = skinPalette.FontFace;
			obj.FontSize = skinPalette.FontSize;
			obj.FontWeight = skinPalette.FontWeight;
			obj.FontItalic = skinPalette.FontItalic;
		}
		if (obj.FontFace.Length == 0)
		{
			string playlistTag = ElementTag(profile, "PlayList");
			if (playlistTag.Length == 0) playlistTag = ElementTag(globalProfile, "PlayList");
			if (playlistTag.Length > 0)
			{
				ParseLogFont(TagString(playlistTag, "Font"), out obj.FontFace, out obj.FontSize, out obj.FontWeight, out obj.FontItalic);
			}
		}
		return obj;
	}

	private static string ElementTag(string xml, string name)
	{
		if (string.IsNullOrEmpty(xml))
		{
			return "";
		}
		Match match = Regex.Match(xml, "<" + name + "\\b[^>]*>", RegexOptions.IgnoreCase);
		return match.Success ? match.Value : "";
	}

	private static string TagString(string tag, string name)
	{
		Match match = Regex.Match(tag, "\\b" + name + "\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
		return match.Success ? match.Groups[1].Value : "";
	}

	private static int TagColor(string tag, string name, int fallback)
	{
		string text = TagString(tag, name).Trim();
		if (text.StartsWith("#", StringComparison.Ordinal))
		{
			text = text.Substring(1);
		}
		if (text.Length == 0 || text.Length > 6)
		{
			return fallback;
		}
		if (!int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
		{
			return fallback;
		}
		return result;
	}

	private static void ParseLogFont(string text, out string face, out int size, out int weight, out bool italic)
	{
		face = "";
		size = 0;
		weight = 0;
		italic = false;
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		string[] parts = text.Split(new char[1] { ',' }, 14);
		if (parts.Length < 14)
		{
			return;
		}
		if (int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var height))
		{
			size = Math.Abs(height);
		}
		if (int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
		{
			weight = num;
		}
		italic = parts[5].Trim() == "1";
		face = parts[13].Trim();
		if (size <= 0)
		{
			size = 0;
		}
	}

	private SkinPalette ReadSkinPackage(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}
		try
		{
			string text = Path.Combine(Path.Combine(app.TtDir, "Skin"), name);
			if (!File.Exists(text))
			{
				return null;
			}
			long ticks = new FileInfo(text).LastWriteTimeUtc.Ticks;
			if (pkgName == name && pkgTicks == ticks && pkgPalette != null)
			{
				return pkgPalette;
			}
			string text2 = "";
			string text3 = "";
			using (ZipArchive zipArchive = ZipFile.OpenRead(text))
			{
				foreach (ZipArchiveEntry entry in zipArchive.Entries)
				{
					string fileName = Path.GetFileName(entry.Name);
					if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || entry.Length > 262144)
					{
						continue;
					}
					using StreamReader streamReader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
					string text4 = streamReader.ReadToEnd();
					string text5 = fileName.ToLowerInvariant();
					if (text5.StartsWith("playlist"))
					{
						text2 = text4;
					}
					else if (text5.StartsWith("lyric"))
					{
						text3 = text4;
					}
					else
					{
						text5.StartsWith("visual");
					}
				}
			}
			if (text2.Length == 0 && text3.Length == 0)
			{
				return null;
			}
			SkinPalette skinPalette = new SkinPalette();
			skinPalette.Name = name;
			skinPalette.Bg = Match(text2, RxColorBkgnd, Match(text3, RxLyricBkgnd, -1));
			skinPalette.Bg2 = Match(text2, RxColorBkgnd2, -1);
			if (skinPalette.Bg2 < 0)
			{
				skinPalette.Bg2 = Match(text3, RxLyricBkgnd, -1);
			}
			skinPalette.Text = Match(text2, RxColorText, Match(text3, RxLyricText, -1));
			skinPalette.Sub = Match(text2, RxColorDuration, Match(text3, RxLyricText, -1));
			skinPalette.Accent = Match(text2, RxColorHilight, Match(text3, RxLyricHilight, -1));
			if (skinPalette.Accent < 0)
			{
				skinPalette.Accent = Match(text2, RxColorSelect, -1);
			}
			if (skinPalette.Bg < 0 && skinPalette.Text < 0 && skinPalette.Accent < 0)
			{
				return null;
			}
			skinPalette.LyricBg = Match(text3, RxLyricBkgnd, -1);
			skinPalette.LyricText = Match(text3, RxLyricText, -1);
			skinPalette.LyricAccent = Match(text3, RxLyricHilight, -1);
			// 皮肤包自带的歌词/播放列表字体。刚切换到没有 sidecar 的皮肤时，
			// 主配置里的字体仍是上一套皮肤的，必须优先使用包内定义。
			if (text3.Length > 0)
			{
				ParseLogFont(TagString(ElementTag(text3, "Lyric"), "Font"), out skinPalette.FontFace, out skinPalette.FontSize, out skinPalette.FontWeight, out skinPalette.FontItalic);
			}
			if (skinPalette.FontFace.Length == 0 && text2.Length > 0)
			{
				ParseLogFont(TagString(ElementTag(text2, "PlayList"), "Font"), out skinPalette.FontFace, out skinPalette.FontSize, out skinPalette.FontWeight, out skinPalette.FontItalic);
			}
			pkgName = name;
			pkgTicks = ticks;
			pkgPalette = skinPalette;
			return skinPalette;
		}
		catch
		{
			return null;
		}
	}

	// 皮肤 sidecar（<package>.skn.xml）保存着该皮肤下用户改过的歌词/播放
	// 列表设置。只在 sidecar 真正存在时返回它：没有 sidecar 的新皮肤必须
	// 让 Build 继续读皮肤包内的 Lyric.xml，而不是拿主配置里上一套皮肤的
	// 颜色顶上去。
	private string ReadProfileText(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return "";
		}
		try
		{
			string path = Path.Combine(Path.Combine(app.TtDir, "Skin"), name + ".xml");
			if (File.Exists(path))
			{
				return File.ReadAllText(path, Encoding.UTF8);
			}
		}
		catch
		{
		}
		return "";
	}

	private SkinPalette ReadSkinXml(string name)
	{
		string text = null;
		if (!string.IsNullOrEmpty(name))
		{
			try
			{
				string path = Path.Combine(Path.Combine(app.TtDir, "Skin"), name + ".xml");
				if (File.Exists(path))
				{
					text = File.ReadAllText(path, Encoding.UTF8);
				}
			}
			catch
			{
			}
		}
		if (string.IsNullOrEmpty(text))
		{
			text = ReadXml();
		}
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		SkinPalette skinPalette = new SkinPalette();
		skinPalette.Name = name ?? "";
		skinPalette.Bg = Match(text, RxColorBkgnd, -1);
		skinPalette.Bg2 = Match(text, RxColorBkgnd2, -1);
		if (skinPalette.Bg2 < 0)
		{
			skinPalette.Bg2 = Match(text, RxLyricBkgnd, -1);
		}
		skinPalette.Text = Match(text, RxColorText, -1);
		skinPalette.Sub = Match(text, RxColorDuration, -1);
		skinPalette.Accent = Match(text, RxColorHilight, -1);
		if (skinPalette.Accent < 0)
		{
			skinPalette.Accent = Match(text, RxColorSelect, -1);
		}
		return skinPalette;
	}

	private string ReadXml()
	{
		try
		{
			string path = Path.Combine(app.TtDir, "TTPlayerRebuild.xml");
			if (File.Exists(path))
			{
				return File.ReadAllText(path, Encoding.UTF8);
			}
		}
		catch
		{
		}
		return null;
	}

	private string ReadXmlPackage()
	{
		string text = ReadXml();
		if (string.IsNullOrEmpty(text))
		{
			return "";
		}
		Match match = RxSkinPackage.Match(text);
		if (!match.Success)
		{
			return "";
		}
		// The settings file stores the built-in selector XML-escaped as
		// "&lt;Default_Skin&gt;".  Decode it so the palette follows the
		// authoritative setting instead of falling back to colour sampling
		// (which now sees the docked web page rather than the playlist).
		return match.Groups[1].Value
			.Replace("&lt;", "<")
			.Replace("&gt;", ">")
			.Replace("&quot;", "\"")
			.Replace("&apos;", "'")
			.Replace("&amp;", "&");
	}

	// A selector from TTPlayerRebuild.xml is usable when it names the built-in
	// skin or an installed package file.
	private bool IsKnownSelector(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return false;
		}
		if (name == "<Default_Skin>")
		{
			return true;
		}
		try
		{
			return File.Exists(Path.Combine(Path.Combine(app.TtDir, "Skin"), name));
		}
		catch
		{
			return false;
		}
	}

	private static int Match(string text, Regex rx, int fallback)
	{
		Match match = rx.Match(text);
		if (!match.Success)
		{
			return fallback;
		}
		if (!int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
		{
			return fallback;
		}
		return result;
	}

	private static double Ch(int c, int shift)
	{
		return (c >> shift) & 0xFF;
	}

	public static double Luma(int c)
	{
		return 0.2126 * Ch(c, 16) + 0.7152 * Ch(c, 8) + 0.0722 * Ch(c, 0);
	}

	private static double Sat(int c)
	{
		double val = Ch(c, 16);
		double val2 = Ch(c, 8);
		double val3 = Ch(c, 0);
		double num = Math.Max(val, Math.Max(val2, val3));
		double num2 = Math.Min(val, Math.Min(val2, val3));
		if (!(num <= 0.0))
		{
			return (num - num2) / num;
		}
		return 0.0;
	}

	private static double Contrast(int a, int b)
	{
		double num = Luma(a) / 255.0;
		double num2 = Luma(b) / 255.0;
		if (num < num2)
		{
			double num3 = num;
			num = num2;
			num2 = num3;
		}
		return (num + 0.05) / (num2 + 0.05);
	}

	public static int Blend(int a, int b, double t)
	{
		int v = (int)Math.Round(Ch(a, 16) * (1.0 - t) + Ch(b, 16) * t);
		int v2 = (int)Math.Round(Ch(a, 8) * (1.0 - t) + Ch(b, 8) * t);
		int v3 = (int)Math.Round(Ch(a, 0) * (1.0 - t) + Ch(b, 0) * t);
		return (Clamp(v) << 16) | (Clamp(v2) << 8) | Clamp(v3);
	}

	private static int Shift(int c, int delta)
	{
		return (Clamp((int)Ch(c, 16) + delta) << 16) | (Clamp((int)Ch(c, 8) + delta) << 8) | Clamp((int)Ch(c, 0) + delta);
	}

	private static int Clamp(int v)
	{
		if (v >= 0)
		{
			if (v <= 255)
			{
				return v;
			}
			return 255;
		}
		return 0;
	}

	private static int Dist(int a, int b)
	{
		return Math.Abs((int)Ch(a, 16) - (int)Ch(b, 16)) + Math.Abs((int)Ch(a, 8) - (int)Ch(b, 8)) + Math.Abs((int)Ch(a, 0) - (int)Ch(b, 0));
	}
}
