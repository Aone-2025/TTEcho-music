using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

internal static class N
{
	public delegate bool EnumProc(IntPtr h, IntPtr l);

	public struct RECT
	{
		public int L;

		public int T;

		public int R;

		public int B;
	}

	public struct POINT
	{
		public int X;

		public int Y;
	}

	public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

	public struct MSLLHOOKSTRUCT
	{
		public POINT pt;

		public uint mouseData;

		public uint flags;

		public uint time;

		public IntPtr dwExtraInfo;
	}

	public delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

	public const int GWL_STYLE = -16;

	public const int GWL_WNDPROC = -4;

	public const int WS_CHILD = 1073741824;

	public const int WS_POPUP = int.MinValue;

	public const uint SWP_NOSIZE = 1u;

	public const uint SWP_NOMOVE = 2u;

	public const uint SWP_NOZORDER = 4u;

	public const uint SWP_NOACTIVATE = 16u;

	public const uint SWP_SHOWWINDOW = 64u;

	public const uint WM_COMMAND = 273u;

	public const uint WM_LBUTTONDOWN = 513u;

	public const uint WM_LBUTTONUP = 514u;

	public const uint SMTO_ABORTIFHUNG = 2u;

	public const uint SMTO_BLOCK = 1u;

	public const int WH_MOUSE_LL = 14;

	public const int WM_MOUSEWHEEL = 522;

	public const uint WM_APP_ECHO_WHEEL = 33041u;

	public const uint WM_APP_NETWORK_WEB_TAB = 33696u;

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern IntPtr FindWindowW(string cls, string title);

	[DllImport("user32.dll")]
	public static extern bool EnumWindows(EnumProc cb, IntPtr l);

	// 用 EnumWindows 按类名找顶层窗口。FindWindowW 在 TTPlayer 处于“托盘式最小化”
	// (iconic+隐藏) 状态时会间歇性返回 0，导致看门狗误判、PollState 失效等一连串问题；
	// 枚举方式实测 100% 稳定，全站统一走这里，不再直接调用 FindWindowW。
	public static IntPtr FindTopWindow(string cls)
	{
		IntPtr found = IntPtr.Zero;
		try
		{
			EnumWindows(delegate(IntPtr h, IntPtr l)
			{
				if (Cls(h) == cls)
				{
					found = h;
					return false;
				}
				return true;
			}, IntPtr.Zero);
		}
		catch
		{
		}
		return found;
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);

	[DllImport("user32.dll")]
	public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);

	// 快照：所有 TTPlayer 顶层窗口与调用方进程窗口的列表（类名+状态），用于诊断
	// “二实例启动时是否冒出新窗口”。返回稳定排序的紧凑字符串，便于 diff。
	public static string SnapshotTTPlayerTops(uint ownPid)
	{
		List<string> list = new List<string>();
		EnumWindows(delegate(IntPtr h, IntPtr l)
		{
			StringBuilder stringBuilder = new StringBuilder(96);
			GetClassNameW(h, stringBuilder, 96);
			string text = stringBuilder.ToString();
			uint pid;
			GetWindowThreadProcessId(h, out pid);
			bool flag = text.StartsWith("TTPlayer", StringComparison.Ordinal) || pid == ownPid;
			if (!flag)
			{
				return true;
			}
			StringBuilder stringBuilder2 = new StringBuilder(64);
			GetWindowTextW(h, stringBuilder2, 64);
			string str = (IsWindowVisible(h) ? (IsIconic(h) ? "(min)" : "(vis)") : "(hid)");
			string text2 = text + str;
			if (pid == ownPid)
			{
				text2 = "ECHO." + text2;
			}
			// 附加实时 alpha：layered 窗口读取其 SetLayeredWindowAttributes 值，
			// 用来诊断“窗口显示着但 alpha 没被盖住”（= 用户能看见的闪现）
			string ex = "0x" + GetWindowLongW(h, GWL_EXSTYLE).ToString("X8");
			if ((GetWindowLongW(h, GWL_EXSTYLE) & WS_EX_LAYERED) != 0)
			{
				uint key;
				byte al;
				uint fl;
				if (GetLayeredWindowAttributes(h, out key, out al, out fl) && (fl & 2u) != 0)
				{
					ex = "a" + al;
				}
			}
			list.Add(text2 + stringBuilder2 + "@" + ex);
			return true;
		}, IntPtr.Zero);
		return string.Join(",", list);
	}

	[DllImport("user32.dll")]
	public static extern bool GetWindowRect(IntPtr h, out RECT r);

	[DllImport("user32.dll")]
	public static extern bool GetClientRect(IntPtr h, out RECT r);

	[DllImport("user32.dll")]
	public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

	[DllImport("user32.dll")]
	public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

	[DllImport("user32.dll")]
	public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);

	public const uint LWA_ALPHA = 0x2u;

	public const int GWL_EXSTYLE = -20;

	public const int WS_EX_LAYERED = 0x00080000;

	// 任务栏隐身样式：置上的顶层可见窗不出现在任务栏/Alt-Tab。
	// 用于转发期间盖住主窗的任务栏按钮（切歌时只保留托盘图标）。
	public const int WS_EX_TOOLWINDOW = 0x00000080;

	[DllImport("user32.dll")]
	public static extern bool ScreenToClient(IntPtr h, ref POINT p);

	[DllImport("user32.dll")]
	public static extern IntPtr SetParent(IntPtr child, IntPtr parent);

	[DllImport("user32.dll")]
	public static extern IntPtr GetParent(IntPtr child);

	[DllImport("user32.dll")]
	public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

	[DllImport("user32.dll")]
	public static extern int GetWindowLongW(IntPtr h, int idx);

	[DllImport("user32.dll")]
	public static extern int SetWindowLongW(IntPtr h, int idx, int val);

	[DllImport("user32.dll")]
	public static extern bool ShowWindow(IntPtr h, int cmd);

	[DllImport("user32.dll")]
	public static extern bool IsWindowVisible(IntPtr h);

	[DllImport("user32.dll")]
	public static extern bool IsIconic(IntPtr h);

	[DllImport("user32.dll")]
	public static extern bool IsWindow(IntPtr h);

	[DllImport("user32.dll")]
	public static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

	[DllImport("user32.dll")]
	public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

	[DllImport("user32.dll")]
	public static extern bool SetForegroundWindow(IntPtr h);

	[DllImport("user32.dll")]
	public static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

	[DllImport("user32.dll")]
	public static extern bool UnhookWindowsHookEx(IntPtr hhk);

	[DllImport("user32.dll")]
	public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
	public static extern IntPtr GetModuleHandle(string lpModuleName);

	[DllImport("kernel32.dll")]
	public static extern uint GetCurrentThreadId();

	[DllImport("user32.dll")]
	public static extern bool GetCursorPos(out POINT p);

	public static int WheelDelta(IntPtr lParam)
	{
		try
		{
			int num = (int)((((MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT))).mouseData >> 16) & 0xFFFF);
			if (num >= 32768)
			{
				num -= 65536;
			}
			return num;
		}
		catch
		{
			return 0;
		}
	}

	[DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
	private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern IntPtr SetWindowLong64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
	private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern IntPtr GetWindowLong64(IntPtr hWnd, int nIndex);

	[DllImport("user32.dll")]
	public static extern IntPtr CallWindowProc(IntPtr prevWndProc, IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

	public static IntPtr SubclassWindow(IntPtr hwnd, WndProcDelegate proc)
	{
		try
		{
			IntPtr result = ((IntPtr.Size == 8) ? GetWindowLong64(hwnd, -4) : ((IntPtr)GetWindowLong32(hwnd, -4)));
			IntPtr functionPointerForDelegate = Marshal.GetFunctionPointerForDelegate(proc);
			if (IntPtr.Size == 8)
			{
				SetWindowLong64(hwnd, -4, functionPointerForDelegate);
			}
			else
			{
				SetWindowLong32(hwnd, -4, functionPointerForDelegate.ToInt32());
			}
			return result;
		}
		catch
		{
			return IntPtr.Zero;
		}
	}

	public static bool Responsive(IntPtr h, uint timeoutMs)
	{
		if (h == IntPtr.Zero)
		{
			return false;
		}
		try
		{
			IntPtr result;
			return SendMessageTimeoutW(h, 0u, IntPtr.Zero, IntPtr.Zero, 2u, timeoutMs, out result) != IntPtr.Zero;
		}
		catch
		{
			return false;
		}
	}

	public static bool CmdSync(IntPtr h, int id, uint timeoutMs)
	{
		if (h == IntPtr.Zero)
		{
			return false;
		}
		try
		{
			IntPtr result;
			return SendMessageTimeoutW(h, 273u, (IntPtr)id, IntPtr.Zero, 3u, timeoutMs, out result) != IntPtr.Zero;
		}
		catch
		{
			return false;
		}
	}

	public static string Cls(IntPtr h)
	{
		StringBuilder stringBuilder = new StringBuilder(256);
		GetClassNameW(h, stringBuilder, 256);
		return stringBuilder.ToString();
	}

	public static string Txt(IntPtr h)
	{
		StringBuilder stringBuilder = new StringBuilder(1024);
		GetWindowTextW(h, stringBuilder, 1024);
		return stringBuilder.ToString();
	}

	public static IntPtr FindChild(IntPtr parent, string cls)
	{
		IntPtr found = IntPtr.Zero;
		EnumChildWindows(parent, delegate(IntPtr h, IntPtr l)
		{
			if (Cls(h) == cls)
			{
				found = h;
				return false;
			}
			return true;
		}, IntPtr.Zero);
		return found;
	}

	public static IntPtr FindChildText(IntPtr parent, string cls, string title)
	{
		IntPtr found = IntPtr.Zero;
		EnumChildWindows(parent, delegate(IntPtr h, IntPtr l)
		{
			if (Cls(h) == cls && Txt(h) == title)
			{
				found = h;
				return false;
			}
			return true;
		}, IntPtr.Zero);
		return found;
	}

	public static IntPtr MakeLParam(int x, int y)
	{
		return (IntPtr)((y << 16) | (x & 0xFFFF));
	}

	public static int PlaylistCount()
	{
		try
		{
			IntPtr intPtr = FindTopWindow("TTPlayer_PlayListWnd");
			if (intPtr == IntPtr.Zero)
			{
				return -1;
			}
			IntPtr list = IntPtr.Zero;
			EnumChildWindows(intPtr, delegate(IntPtr h, IntPtr l)
			{
				if (Cls(h) == "ListCtrl" && Txt(h) == "Files")
				{
					list = h;
					return false;
				}
				return true;
			}, IntPtr.Zero);
			if (list == IntPtr.Zero)
			{
				return -1;
			}
			if (SendMessageTimeoutW(list, 4100u, IntPtr.Zero, IntPtr.Zero, 3u, 800u, out var result) == IntPtr.Zero)
			{
				return -1;
			}
			return result.ToInt32();
		}
		catch
		{
			return -1;
		}
	}
}
