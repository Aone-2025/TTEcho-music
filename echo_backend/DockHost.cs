using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal class DockHost
{
	private App app;

	public Form Form;

	public WebView2 Web;

	private IntPtr hostHwnd = IntPtr.Zero;

	private IntPtr parentHwnd = IntPtr.Zero;

	private IntPtr ieHwnd = IntPtr.Zero;

	public string Url;

	private bool ready;

	public bool Failed;

	public string LastError = "";

	private string lastCreateError = "";

	private static readonly N.WndProcDelegate HookProc = DockWndProc;

	private IntPtr prevWndProc = IntPtr.Zero;

	private IntPtr mouseHook = IntPtr.Zero;

	private static readonly N.LowLevelMouseProc MouseProc = MouseHookProc;

	private static IntPtr hookHost = IntPtr.Zero;

	private static IntPtr prevWndProcGlobal = IntPtr.Zero;

	private static WebView2 webStatic;

	private Color pendingBack = Color.Empty;

	private Size lastRegionSize = Size.Empty;

	public DockHost(App a, string url)
	{
		app = a;
		Url = url;
	}

	public void Create(IntPtr parent)
	{
		Dispose();
		lastRegionSize = Size.Empty;
		try
		{
			Form form = new Form();
			form.FormBorderStyle = FormBorderStyle.None;
			form.ShowInTaskbar = false;
			form.StartPosition = FormStartPosition.Manual;
			form.Bounds = new Rectangle(0, 0, 400, 300);
			form.BackColor = (pendingBack.IsEmpty ? Color.FromArgb(16, 19, 26) : pendingBack);
			form.Text = "EchoMusic";
			WebView2 wv = new WebView2();
			wv.Dock = DockStyle.Fill;
			form.Controls.Add(wv);
			form.Show();
			hostHwnd = form.Handle;
			Form = form;
			Web = wv;
			webStatic = wv;
			SubclassHost();
			InstallMouseHook();
			Attach(parent);
			wv.CoreWebView2InitializationCompleted += delegate(object s, CoreWebView2InitializationCompletedEventArgs e)
			{
				if (e.IsSuccess)
				{
					ready = true;
					try
					{
						wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
					}
					catch
					{
					}
					try
					{
						wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
					}
					catch
					{
					}
					try
					{
						wv.CoreWebView2.Settings.AreDevToolsEnabled = false;
					}
					catch
					{
					}
					if (!pendingBack.IsEmpty)
					{
						try
						{
							// The page paints its own background inside a rounded
							// clip, so the surface outside that clip must stay
							// transparent for the skin frame to show through.
							wv.DefaultBackgroundColor = Color.Transparent;
						}
						catch
						{
						}
					}
					wv.CoreWebView2.NavigationCompleted += delegate
					{
						PushSkin(app.Skin != null ? app.Skin.Current : null);
					};
					PushSkin(app.Skin != null ? app.Skin.Current : null);
					wv.CoreWebView2.Navigate(Url);
				}
				else
				{
					Failed = true;
					LastError = ((e.InitializationException != null) ? e.InitializationException.Message : "WebView2 初始化失败");
				}
			};
			string text = Path.Combine(app.DataDir, "WebView2");
			Directory.CreateDirectory(text);
			SynchronizationContext ctx = SynchronizationContext.Current;
			CoreWebView2Environment.CreateAsync(null, text).ContinueWith(delegate(Task<CoreWebView2Environment> t)
			{
				if (ctx != null)
				{
					ctx.Post(delegate
					{
						try
						{
							if (t.IsFaulted)
							{
								Failed = true;
								LastError = t.Exception.GetBaseException().Message;
							}
							else
							{
								wv.EnsureCoreWebView2Async(t.Result);
							}
						}
						catch (Exception ex2)
						{
							Failed = true;
							LastError = ex2.Message;
						}
					}, null);
				}
			});
		}
		catch (Exception ex)
		{
			Failed = true;
			LastError = ex.Message;
			hostHwnd = IntPtr.Zero;
		}
	}

	private void Attach(IntPtr parent)
	{
		if (!(hostHwnd == IntPtr.Zero))
		{
			N.SetParent(hostHwnd, parent);
			parentHwnd = parent;
			int windowLongW = N.GetWindowLongW(hostHwnd, -16);
			windowLongW = (windowLongW & 0x7FFFFFFF) | 0x40000000;
			N.SetWindowLongW(hostHwnd, -16, windowLongW);
		}
	}

	private void SubclassHost()
	{
		try
		{
			if (!(hostHwnd == IntPtr.Zero))
			{
				prevWndProc = N.SubclassWindow(hostHwnd, HookProc);
				prevWndProcGlobal = prevWndProc;
				hookHost = hostHwnd;
			}
		}
		catch (Exception ex)
		{
			app.Log("subclass failed: " + ex.Message);
		}
	}

	private static IntPtr DockWndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam)
	{
		try
		{
			switch (msg)
			{
			case 522:
				return IntPtr.Zero;
			case 33041:
				ForwardWheel(wParam.ToInt32());
				return IntPtr.Zero;
			}
		}
		catch
		{
		}
		return N.CallWindowProc(prevWndProcGlobal, hWnd, msg, wParam, lParam);
	}

	private static void ForwardWheel(int delta)
	{
		try
		{
			WebView2 webView = webStatic;
			if (webView != null && webView.CoreWebView2 != null && delta != 0)
			{
				string webMessageAsJson = "{\"type\":\"wheel\",\"dy\":" + delta + "}";
				webView.CoreWebView2.PostWebMessageAsJson(webMessageAsJson);
			}
		}
		catch
		{
		}
	}

	private static IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
	{
		try
		{
			if (nCode >= 0 && ((int)wParam == 513 || (int)wParam == 514) && Program.app != null && Program.app.Player != null && N.GetCursorPos(out var p))
			{
				IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayerWnd");
				if (intPtr != IntPtr.Zero)
				{
					Program.app.Player.UserClickOnPlayer(intPtr, p.X, p.Y, (int)wParam == 513);
				}
			}
			if (nCode >= 0 && (int)wParam == 522 && hookHost != IntPtr.Zero && N.GetCursorPos(out var p2) && N.GetWindowRect(hookHost, out var r) && p2.X >= r.L && p2.X < r.R && p2.Y >= r.T && p2.Y < r.B)
			{
				int num = N.WheelDelta(lParam);
				if (num != 0)
				{
					N.PostMessageW(hookHost, 33041u, (IntPtr)num, IntPtr.Zero);
				}
				return (IntPtr)1;
			}
		}
		catch
		{
		}
		return N.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
	}

	private void InstallMouseHook()
	{
		try
		{
			if (!(mouseHook != IntPtr.Zero))
			{
				mouseHook = N.SetWindowsHookEx(14, MouseProc, N.GetModuleHandle(null), 0u);
				if (mouseHook == IntPtr.Zero)
				{
					app.Log("mouse hook install failed err=" + Marshal.GetLastWin32Error());
				}
			}
		}
		catch (Exception ex)
		{
			app.Log("mouse hook failed: " + ex.Message);
		}
	}

	private void RemoveMouseHook()
	{
		try
		{
			if (mouseHook != IntPtr.Zero)
			{
				N.UnhookWindowsHookEx(mouseHook);
				mouseHook = IntPtr.Zero;
			}
		}
		catch
		{
		}
	}

	public void Poll()
	{
		// The network page lives inside the playlist frame now.  Prefer that
		// surface; fall back to the legacy standalone Music window only when
		// the skin package has no playlist at all.
		IntPtr intPtr = N.FindTopWindow("TTPlayer_PlayListWnd");
		if (intPtr == IntPtr.Zero)
		{
			intPtr = N.FindTopWindow("TTPlayer_BrowserWnd");
		}
		if (intPtr == IntPtr.Zero)
		{
			Hide();
			return;
		}
		if (!N.IsWindowVisible(intPtr))
		{
			Hide();
			return;
		}
		IntPtr intPtr2 = N.FindChild(intPtr, "TTPlayer_MusicHost");
		if (intPtr2 == IntPtr.Zero) intPtr2 = N.FindChild(intPtr, "AtlAxWin71");
		if (intPtr2 == IntPtr.Zero)
		{
			Hide();
			return;
		}
		if (hostHwnd == IntPtr.Zero || !N.IsWindow(hostHwnd))
		{
			Create(intPtr);
			if (hostHwnd == IntPtr.Zero)
			{
				if (LastError != lastCreateError)
				{
					lastCreateError = LastError;
					app.Log("dock create failed: " + LastError);
				}
				return;
			}
			app.Log("dock created hwnd=" + hostHwnd + " parent=" + intPtr);
		}
		if (N.GetParent(hostHwnd) != intPtr)
		{
			Attach(intPtr);
			// 浏览器窗被关闭/重开后，把当前配色立刻补一次，避免沿用旧底色
			try
			{
				app.ApplySkin(app.Skin != null ? app.Skin.Current : null);
			}
			catch
			{
			}
		}
		if (N.IsWindowVisible(intPtr2))
		{
			N.ShowWindow(intPtr2, 0);
		}
		ieHwnd = intPtr2;
		N.GetWindowRect(intPtr2, out var r);
		N.POINT pOINT = default(N.POINT);
		pOINT.X = r.L;
		pOINT.Y = r.T;
		N.POINT p = pOINT;
		pOINT = default(N.POINT);
		pOINT.X = r.R;
		pOINT.Y = r.B;
		N.POINT p2 = pOINT;
		N.ScreenToClient(intPtr, ref p);
		N.ScreenToClient(intPtr, ref p2);
		int x = p.X;
		int y = p.Y;
		int num = p2.X - p.X;
		int num2 = p2.Y - p.Y;
		if (num < 40 || num2 < 40)
		{
			Hide();
			return;
		}
		N.SetWindowPos(hostHwnd, IntPtr.Zero, x, y, num, num2, 84u);
		ApplyRoundedRegion(num, num2);
		if (!N.IsWindowVisible(hostHwnd))
		{
			N.ShowWindow(hostHwnd, 5);
		}
	}

	private void ApplyRoundedRegion(int width, int height)
	{
		if (width <= 0 || height <= 0)
		{
			return;
		}
		if (width == lastRegionSize.Width && height == lastRegionSize.Height)
		{
			return;
		}
		lastRegionSize = new Size(width, height);
		int radius = Math.Min(18, Math.Min(width, height) / 8);
		if (radius <= 0)
		{
			return;
		}
		int d = radius * 2;
		try
		{
			using (System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath())
			{
				path.AddArc(0, 0, d, d, 180, 90);
				path.AddArc(width - d, 0, d, d, 270, 90);
				path.AddArc(width - d, height - d, d, d, 0, 90);
				path.AddArc(0, height - d, d, d, 90, 90);
				path.CloseFigure();
				if (Form != null)
				{
					Region previous = Form.Region;
					Form.Region = new Region(path);
					if (previous != null)
					{
						previous.Dispose();
					}
				}
				if (Web != null)
				{
					Region previous2 = Web.Region;
					Web.Region = new Region(path);
					if (previous2 != null)
					{
						previous2.Dispose();
					}
				}
			}
		}
		catch
		{
		}
	}

	public void Hide()
	{
		if (hostHwnd != IntPtr.Zero && N.IsWindow(hostHwnd) && N.IsWindowVisible(hostHwnd))
		{
			N.ShowWindow(hostHwnd, 0);
		}
	}

	public void SetBackColor(int rgb)
	{
		try
		{
			Color color = Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
			Form form = Form;
			if (form != null && form.IsHandleCreated)
			{
				if (form.InvokeRequired)
				{
					form.BeginInvoke((MethodInvoker)delegate
					{
						DoSetBackColor(color);
					});
				}
				else
				{
					DoSetBackColor(color);
				}
			}
			else
			{
				pendingBack = color;
			}
		}
		catch
		{
		}
	}

	private void DoSetBackColor(Color color)
	{
		try
		{
			if (Form != null)
			{
				Form.BackColor = color;
			}
			if (Web != null && Web.CoreWebView2 != null)
			{
				Web.DefaultBackgroundColor = Color.Transparent;
			}
		}
		catch
		{
		}
	}

	// 把整份皮肤配色直接推给小窗页面，页面收到后立即重涂，不必等下一次轮询 /skin
	public void PushSkin(SkinPalette p)
	{
		try
		{
			WebView2 webView = Web;
			if (webView != null && webView.CoreWebView2 != null && p != null)
			{
				webView.CoreWebView2.PostWebMessageAsJson("{\"type\":\"skin\",\"p\":" + p.Json() + "}");
			}
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		RemoveMouseHook();
		hookHost = IntPtr.Zero;
		webStatic = null;
		try
		{
			if (Web != null)
			{
				Web.Dispose();
				Web = null;
			}
			if (Form != null)
			{
				Form.Dispose();
				Form = null;
			}
		}
		catch
		{
		}
		hostHwnd = IntPtr.Zero;
		parentHwnd = IntPtr.Zero;
		ready = false;
	}

	public void Reload()
	{
		Navigate(Url);
	}

	public void Navigate(string url)
	{
		try
		{
			Form form = Form;
			if (form == null || !form.IsHandleCreated)
			{
				return;
			}
			if (form.InvokeRequired)
			{
				form.BeginInvoke((MethodInvoker)delegate
				{
					DoNavigate(url);
				});
			}
			else
			{
				DoNavigate(url);
			}
		}
		catch (Exception ex)
		{
			app.Log("navigate fail " + ex.Message);
		}
	}

	private void DoNavigate(string url)
	{
		try
		{
			if (ready && Web != null && Web.CoreWebView2 != null)
			{
				Web.CoreWebView2.Navigate(url);
			}
		}
		catch (Exception ex)
		{
			app.Log("navigate fail " + ex.Message);
		}
	}
}
