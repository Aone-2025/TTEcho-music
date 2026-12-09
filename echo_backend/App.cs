using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

internal class App : ApplicationContext
{
	public string Root;

	public string TtDir;

	public string TtExe;

	public string DataDir;

	public string CacheDir;

	public string CacheDirDefault;

	private DateTime cacheDirChecked = DateTime.MinValue;

	public Config Cfg;

	public SkinWatcher Skin;

	public Api Api;

	public Playback Player;

	public DockHost Dock;

	public HttpServer Server;

	public Exporter Exporter;

	private Process NodeProc;

	private NotifyIcon Tray;

	private System.Windows.Forms.Timer DockTimer;

	private System.Windows.Forms.Timer StateTimer;

	private int ttGoneTicks;

	public bool Quitting;

	private string authToken = "";

	private DateTime authTime = DateTime.MinValue;

	private StreamWriter nodeLog;

	private StreamWriter uiLog;

	private object uiLogLock = new object();

	private StreamWriter startLog;

	private object startLogLock = new object();

	private volatile bool refreshingDfid;

	private DateTime dfidRetryAt = DateTime.MinValue;

	private DateTime loginRetryAt = DateTime.MinValue;

	private string loginUid = "";

	private volatile bool refreshingLogin;

	public bool HasDfid
	{
		get
		{
			if (Api.Jar.TryGetValue("dfid", out var value) && value != null)
			{
				return value.Length > 0;
			}
			return false;
		}
	}

	public App()
	{
		Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
		// EchoBackend ships in the "Music" subfolder of the TTPlayerRebuild
		// package. The player executable and its settings live one level up.
		TtDir = Path.GetDirectoryName(Root);
		if (string.IsNullOrEmpty(TtDir)) TtDir = Root;
		TtExe = Path.Combine(TtDir, "TTPlayerRebuild.exe");
		DataDir = Path.Combine(Root, "data");
		CacheDirDefault = Path.Combine(Root, "Cache");
		CacheDir = CacheDirDefault;
	}

	public void Start()
	{
		Directory.CreateDirectory(DataDir);
		Log("start " + Root);
		try
		{
			WebRequest.DefaultWebProxy = null;
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			ServicePointManager.DefaultConnectionLimit = 16;
		}
		catch
		{
		}
		Cfg = Config.Load(Path.Combine(DataDir, "config.ini"));
		Cfg.Mac = MacAddress();
		Cfg.Save();
		Log("config ok quality=" + Cfg.Quality);
		ResolveCacheDir();
		Directory.CreateDirectory(CacheDir);
		Log("cache dir=" + CacheDir);
		Api = new Api(Path.Combine(DataDir, "cookie.txt"));
		Log("api object ok");
		KillStaleNodes();
		StartApi();
		Log("api server port=" + Api.Port);
		bool started = StartTt();
		Log("ttplayer started=" + started);
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				EnsureDfid(force: false);
			}
			catch
			{
			}
		});
		Player = new Playback(this);
		Skin = new SkinWatcher(this);
		Skin.Init();
		Exporter = new Exporter(this);
		Server = new HttpServer(this);
		try
		{
			Server.Start();
		}
		catch (Exception ex)
		{
			Log("ui server failed: " + ex.Message);
			MessageBox.Show(ex.Message, "千千静听(EchoMusic)");
			Quit();
			return;
		}
		Log("ui server port=" + Server.Port);
		string url = "http://127.0.0.1:" + Server.Port + "/index.html";
		Dock = new DockHost(this, url);
		Dock.SetBackColor(Skin.Current.Bg);
		Log("dock created");
		Tray = new NotifyIcon();
		try
		{
			Tray.Icon = Icon.ExtractAssociatedIcon(TtExe);
		}
		catch
		{
			Tray.Icon = SystemIcons.Application;
		}
		Tray.Text = "Music · EchoMusic";
		Tray.Visible = true;
		ContextMenu contextMenu = new ContextMenu();
		contextMenu.MenuItems.Add("打开音乐窗", delegate
		{
			ToggleBrowser();
		});
		contextMenu.MenuItems.Add("刷新音乐窗", delegate
		{
			if (Dock != null)
			{
				Dock.Reload();
			}
		});
		contextMenu.MenuItems.Add("-");
		contextMenu.MenuItems.Add("打开缓存目录", delegate
		{
			try
			{
				Process.Start("explorer.exe", CacheDir);
			}
			catch
			{
			}
		});
		contextMenu.MenuItems.Add("设置缓存目录…", delegate
		{
			ChooseCacheDir();
		});
		contextMenu.MenuItems.Add("缓存目录跟随千千静听", delegate
		{
			Cfg.CacheDirOverride = "";
			Cfg.Save();
			ResolveCacheDir();
			Log("cache dir reset -> " + CacheDir);
			ShowBalloon("缓存目录", "已改为跟随千千静听：" + CacheDir);
		});
		contextMenu.MenuItems.Add("退出 EchoMusic", delegate
		{
			Quit();
		});
		Tray.ContextMenu = contextMenu;
		Tray.DoubleClick += delegate
		{
			ToggleBrowser();
		};
		DockTimer = new System.Windows.Forms.Timer();
		DockTimer.Interval = 300;
		DockTimer.Tick += delegate
		{
			try
			{
				Dock.Poll();
			}
			catch
			{
			}
		};
		DockTimer.Start();
		StateTimer = new System.Windows.Forms.Timer();
		StateTimer.Interval = 500;
		StateTimer.Tick += delegate
		{
			Tick();
		};
		StateTimer.Start();
		// 皮肤跟着千千静听走，用独立的、更快的定时器；
		// SkinWatcher.Poll 内部还有 250ms 节流，切肤/关窗后能更快把配色同步过去
		System.Windows.Forms.Timer skinTimer = new System.Windows.Forms.Timer();
		skinTimer.Interval = 200;
		skinTimer.Tick += delegate
		{
			try
			{
				if (!Quitting)
				{
					Skin.Poll();
				}
			}
			catch
			{
			}
		};
		skinTimer.Start();
	}

	private void Tick()
	{
		if (Quitting)
		{
			return;
		}
		try
		{
			Player.PollState();
			Skin.Poll();
			if (DateTime.Now - cacheDirChecked > TimeSpan.FromSeconds(5.0))
			{
				cacheDirChecked = DateTime.Now;
				ResolveCacheDir();
			}
			EnsureLoginToken();
			if (!HasDfid)
			{
				EnsureDfid(force: false);
			}
			if (Player.Ended)
			{
				Player.Ended = false;
				if (Player.Queue.Count > 0)
				{
					Player.AutoNext();
				}
			}
			if (N.FindTopWindow("TTPlayer_PlayerWnd") == IntPtr.Zero)
			{
				ttGoneTicks++;
				if (ttGoneTicks == 1)
				{
					Log("ttplayer window gone");
				}
				if (ttGoneTicks > 4)
				{
					Log("quit: ttplayer closed");
					Quit();
				}
			}
			else
			{
				ttGoneTicks = 0;
			}
			if (NodeProc != null && NodeProc.HasExited)
			{
				Log("node exited code=" + SafeExitCode());
				RestartApi();
			}
		}
		catch
		{
		}
	}

	private string SafeExitCode()
	{
		try
		{
			return NodeProc.ExitCode.ToString();
		}
		catch
		{
			return "?";
		}
	}

	public bool EnsureDfid(bool force)
	{
		if (!force && HasDfid)
		{
			return true;
		}
		if (refreshingDfid)
		{
			return HasDfid;
		}
		if (!force && DateTime.Now < dfidRetryAt)
		{
			return HasDfid;
		}
		refreshingDfid = true;
		dfidRetryAt = DateTime.Now.AddSeconds(10.0);
		try
		{
			string text = "";
			for (int i = 0; i < 4; i++)
			{
				if (text.Length != 0)
				{
					break;
				}
				if (i > 0)
				{
					Thread.Sleep(500);
				}
				text = Api.Str(Api.GetPath(Api.Get("/register/dev").Body, "data", "dfid"));
			}
			if (text.Length == 0)
			{
				Log("register dev empty");
				return HasDfid;
			}
			Api.Jar["dfid"] = text;
			Api.SaveJar();
			Log("register dev dfid=" + text);
			return true;
		}
		catch (Exception ex)
		{
			Log("register dev failed: " + ex.Message);
			return HasDfid;
		}
		finally
		{
			refreshingDfid = false;
		}
	}

	public void EnsureLoginToken()
	{
		if (refreshingLogin)
		{
			return;
		}
		if (!Api.LoggedIn)
		{
			loginUid = "";
			return;
		}
		string text = (Api.Jar.ContainsKey("userid") ? Api.Jar["userid"] : "");
		if (text != loginUid)
		{
			loginUid = text;
			loginRetryAt = DateTime.MinValue;
		}
		if (Api.HasT1 || DateTime.Now < loginRetryAt)
		{
			return;
		}
		loginRetryAt = DateTime.Now.AddSeconds(12.0);
		refreshingLogin = true;
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				Log("login token refresh=" + Api.RefreshLogin() + " t1=" + (Api.HasT1 ? "y" : "n"));
			}
			catch
			{
			}
			finally
			{
				refreshingLogin = false;
			}
		});
	}

	public string AuthToken()
	{
		if (DateTime.Now - authTime < TimeSpan.FromMinutes(5.0) && authToken.Length > 0)
		{
			return authToken;
		}
		if (!Api.LoggedIn)
		{
			return "";
		}
		string text = Api.Str(Api.GetPath(Api.Get("/user/verify").Body, "data", "auth"));
		if (text.Length > 0)
		{
			authToken = text;
			authTime = DateTime.Now;
		}
		return text;
	}

	private void StartApi()
	{
		string text = Path.Combine(Root, "runtime", "node.exe");
		if (!File.Exists(text))
		{
			text = "node.exe";
		}
		string serverDir = Path.Combine(Root, "server");
		int num = 0;
		for (int i = 32410; i < 32470; i++)
		{
			if (FreePort(i))
			{
				num = i;
				break;
			}
		}
		if (num == 0)
		{
			num = 32410;
		}
		Api.Port = num;
		LaunchNode(text, serverDir, num);
		for (int j = 0; j < 100; j++)
		{
			if (IsListening(num))
			{
				break;
			}
			Thread.Sleep(200);
		}
	}

	private void RestartApi()
	{
		if (Quitting)
		{
			return;
		}
		try
		{
			Log("restart api");
			if (NodeProc != null)
			{
				try
				{
					NodeProc.Dispose();
				}
				catch
				{
				}
				NodeProc = null;
			}
			string text = Path.Combine(Root, "runtime", "node.exe");
			if (!File.Exists(text))
			{
				text = "node.exe";
			}
			LaunchNode(text, Path.Combine(Root, "server"), Api.Port);
			Thread.Sleep(500);
		}
		catch
		{
		}
	}

	private void LaunchNode(string node, string serverDir, int port)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo(node, "app.js");
		processStartInfo.WorkingDirectory = serverDir;
		processStartInfo.UseShellExecute = false;
		processStartInfo.CreateNoWindow = true;
		processStartInfo.RedirectStandardOutput = true;
		processStartInfo.RedirectStandardError = true;
		// 个别电脑的环境变量块里存在仅大小写不同的重名变量，此时访问
		// ProcessStartInfo.EnvironmentVariables 会在初始化哈希表时抛
		// ArgumentException，导致主程序启动即崩（实测）。这里逐项兜底：
		// 设置失败就改走 cmd.exe 的 set 前缀方案，保证 node 一定能带上
		// 端口等关键环境变量。
		bool envUsable = true;
		try
		{
			_ = processStartInfo.EnvironmentVariables.Count;
		}
		catch
		{
			envUsable = false;
		}
		if (envUsable)
		{
			SetEnv(processStartInfo, "PORT", port.ToString());
			SetEnv(processStartInfo, "HOST", "127.0.0.1");
			SetEnv(processStartInfo, "platform", "lite");
			SetEnv(processStartInfo, "KUGOU_API_GUID", Cfg.Guid);
			if (Cfg.Mac.Length > 0)
			{
				SetEnv(processStartInfo, "KUGOU_API_MAC", Cfg.Mac);
			}
			if (Cfg.Dev.Length > 0)
			{
				SetEnv(processStartInfo, "KUGOU_API_DEV", Cfg.Dev);
			}
			if (Cfg.Webgl.Length > 0)
			{
				SetEnv(processStartInfo, "KUGOU_API_WEBGL", Cfg.Webgl);
			}
		}
		else
		{
			StringBuilder sb = new StringBuilder("/d /c");
			AppendSet(sb, "PORT", port.ToString());
			AppendSet(sb, "HOST", "127.0.0.1");
			AppendSet(sb, "platform", "lite");
			AppendSet(sb, "KUGOU_API_GUID", Cfg.Guid);
			if (Cfg.Mac.Length > 0)
			{
				AppendSet(sb, "KUGOU_API_MAC", Cfg.Mac);
			}
			if (Cfg.Dev.Length > 0)
			{
				AppendSet(sb, "KUGOU_API_DEV", Cfg.Dev);
			}
			if (Cfg.Webgl.Length > 0)
			{
				AppendSet(sb, "KUGOU_API_WEBGL", Cfg.Webgl);
			}
			sb.Append(" \"").Append(node).Append("\" app.js");
			processStartInfo.FileName = Environment.GetFolderPath(Environment.SpecialFolder.System) + "\\cmd.exe";
			processStartInfo.Arguments = sb.ToString();
			Log("node env broken, cmd fallback");
		}
		try
		{
			if (nodeLog == null)
			{
				nodeLog = new StreamWriter(Path.Combine(DataDir, "api.log"), append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				nodeLog.AutoFlush = true;
			}
			NodeProc = new Process();
			NodeProc.StartInfo = processStartInfo;
			NodeProc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
			{
				if (e.Data != null)
				{
					try
					{
						nodeLog.WriteLine(e.Data);
					}
					catch
					{
					}
				}
			};
			NodeProc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
			{
				if (e.Data != null)
				{
					try
					{
						nodeLog.WriteLine("[err] " + e.Data);
					}
					catch
					{
					}
				}
			};
			NodeProc.Start();
			NodeProc.BeginOutputReadLine();
			NodeProc.BeginErrorReadLine();
		}
		catch (Exception ex)
		{
			MessageBox.Show("无法启动音乐接口服务：" + ex.Message, "千千静听(EchoMusic)");
		}
	}

	private static void AppendSet(StringBuilder sb, string name, string value)
	{
		sb.Append(" set \"").Append(name).Append('=').Append(value).Append("\"&&");
	}

	private static void SetEnv(ProcessStartInfo psi, string name, string value)
	{
		try
		{
			psi.EnvironmentVariables[name] = value;
		}
		catch
		{
		}
	}

	private static bool FreePort(int port)
	{
		try
		{
			TcpListener tcpListener = new TcpListener(IPAddress.Loopback, port);
			tcpListener.Start();
			tcpListener.Stop();
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool IsListening(int port)
	{
		try
		{
			using TcpClient tcpClient = new TcpClient();
			return tcpClient.ConnectAsync("127.0.0.1", port).Wait(300);
		}
		catch
		{
			return false;
		}
	}

	private bool StartTt()
	{
		if (N.FindTopWindow("TTPlayer_PlayerWnd") != IntPtr.Zero)
		{
			return false;
		}
		ProcessStartInfo processStartInfo = new ProcessStartInfo(TtExe);
		processStartInfo.WorkingDirectory = TtDir;
		processStartInfo.UseShellExecute = false;
		try
		{
			Process.Start(processStartInfo);
		}
		catch
		{
		}
		for (int i = 0; i < 80; i++)
		{
			Thread.Sleep(150);
			if (N.FindTopWindow("TTPlayer_PlayerWnd") != IntPtr.Zero)
			{
				return true;
			}
		}
		return false;
	}

	public void ToggleBrowser()
	{
		IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayerWnd");
		if (!(intPtr == IntPtr.Zero))
		{
			N.PostMessageW(intPtr, 273u, (IntPtr)32104, IntPtr.Zero);
		}
	}

	public void ResolveCacheDir()
	{
		string text = ((Cfg != null) ? (Cfg.CacheDirOverride ?? "") : "").Trim();
		if (text.Length == 0)
		{
			text = (ReadTtAttr("CacheFolder") ?? "").Trim();
			if (text.Length > 0)
			{
				text = Environment.ExpandEnvironmentVariables(text).TrimEnd('\\');
			}
		}
		if (text.Length == 0)
		{
			CacheDir = CacheDirDefault;
		}
		else if (!string.Equals(text, CacheDir, StringComparison.OrdinalIgnoreCase))
		{
			try
			{
				Directory.CreateDirectory(text);
				string path = Path.Combine(text, ".echomusic_write_test");
				File.WriteAllText(path, "1");
				File.Delete(path);
				CacheDir = text;
			}
			catch
			{
				CacheDir = CacheDirDefault;
			}
		}
	}

	private string ReadTtAttr(string attr)
	{
		try
		{
			string path = Path.Combine(TtDir, "TTPlayerRebuild.xml");
			if (!File.Exists(path))
			{
				return "";
			}
			Match match = Regex.Match(File.ReadAllText(path, Encoding.UTF8), attr + "\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
			return match.Success ? match.Groups[1].Value : "";
		}
		catch
		{
			return "";
		}
	}

	private void ChooseCacheDir()
	{
		try
		{
			using FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog();
			folderBrowserDialog.Description = "选择 EchoMusic 缓存目录（留空则跟随千千静听）";
			folderBrowserDialog.SelectedPath = CacheDir;
			folderBrowserDialog.ShowNewFolderButton = true;
			if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
			{
				Cfg.CacheDirOverride = folderBrowserDialog.SelectedPath;
				Cfg.Save();
				cacheDirChecked = DateTime.Now;
				ResolveCacheDir();
				Log("cache dir choose -> " + CacheDir);
				ShowBalloon("缓存目录", CacheDir);
			}
		}
		catch (Exception ex)
		{
			Log("choose cache dir failed: " + ex.Message);
		}
	}

	private void ShowBalloon(string title, string text)
	{
		try
		{
			if (Tray != null)
			{
				Tray.BalloonTipTitle = title;
				Tray.BalloonTipText = text;
				Tray.ShowBalloonTip(2500);
			}
		}
		catch
		{
		}
	}

	public void ApplySkin(SkinPalette p)
	{
		try
		{
			if (Dock != null && p != null)
			{
				Dock.SetBackColor(p.Bg);
				// 同步把整份配色推给小窗页面，1 秒轮询到的旧/新颜色落差就没了
				Dock.PushSkin(p);
			}
		}
		catch
		{
		}
	}

	public void Log(string line)
	{
		try
		{
			lock (startLogLock)
			{
				if (startLog == null)
				{
					startLog = new StreamWriter(Path.Combine(DataDir, "start.log"), append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				}
				startLog.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + line);
				startLog.Flush();
			}
		}
		catch
		{
		}
	}

	private void KillStaleNodes()
	{
		try
		{
			string b = Path.Combine(Root, "runtime", "node.exe");
			Process[] processesByName = Process.GetProcessesByName("node");
			foreach (Process process in processesByName)
			{
				try
				{
					if (string.Equals(process.MainModule.FileName, b, StringComparison.OrdinalIgnoreCase))
					{
						Log("kill stale node pid=" + process.Id);
						process.Kill();
						process.WaitForExit(3000);
					}
				}
				catch
				{
				}
			}
		}
		catch
		{
		}
	}

	public void LogUi(string line)
	{
		try
		{
			lock (uiLogLock)
			{
				if (uiLog == null)
				{
					uiLog = new StreamWriter(Path.Combine(DataDir, "ui.log"), append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				}
				uiLog.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line);
				uiLog.Flush();
			}
		}
		catch
		{
		}
	}

	public static string MacAddress()
	{
		try
		{
			NetworkInterface[] allNetworkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
			foreach (NetworkInterface networkInterface in allNetworkInterfaces)
			{
				if (networkInterface.OperationalStatus != OperationalStatus.Up || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
				{
					continue;
				}
				string text = networkInterface.GetPhysicalAddress().ToString();
				if (text.Length != 12)
				{
					continue;
				}
				StringBuilder stringBuilder = new StringBuilder();
				for (int j = 0; j < 12; j += 2)
				{
					if (stringBuilder.Length > 0)
					{
						stringBuilder.Append(':');
					}
					stringBuilder.Append(text.Substring(j, 2));
				}
				return stringBuilder.ToString().ToUpperInvariant();
			}
		}
		catch
		{
		}
		return "02:00:00:00:00:00";
	}

	public void Quit()
	{
		if (Quitting)
		{
			return;
		}
		Quitting = true;
		Log("quit begin");
		try
		{
			Thread thread = new Thread((ThreadStart)delegate
			{
				try
				{
					Thread.Sleep(2500);
				}
				catch
				{
				}
				try
				{
					Process.GetCurrentProcess().Kill();
				}
				catch
				{
					Environment.Exit(0);
				}
			});
			thread.IsBackground = true;
			thread.Name = "quit-watchdog";
			thread.Start();
		}
		catch
		{
		}
		try
		{
			if (DockTimer != null)
			{
				DockTimer.Stop();
			}
		}
		catch
		{
		}
		Log("quit: timers stopped");
		try
		{
			if (StateTimer != null)
			{
				StateTimer.Stop();
			}
		}
		catch
		{
		}
		Log("quit: state timer stopped");
		try
		{
			if (Dock != null)
			{
				Dock.Hide();
			}
		}
		catch
		{
		}
		Log("quit: dock hidden");
		try
		{
			if (NodeProc != null && !NodeProc.HasExited)
			{
				NodeProc.Kill();
			}
		}
		catch
		{
		}
		NodeProc = null;
		Log("quit: node killed");
		try
		{
			if (nodeLog != null)
			{
				nodeLog.Close();
			}
		}
		catch
		{
		}
		try
		{
			Process.GetCurrentProcess().Kill();
		}
		catch
		{
			Environment.Exit(0);
		}
	}

	public void Shutdown()
	{
		Quit();
	}
}
