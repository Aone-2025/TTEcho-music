using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal class HttpServer
{
	private App app;

	private HttpListener listener;

	public int Port;

	private JavaScriptSerializer json = new JavaScriptSerializer();

	private string webDir;

	public HttpServer(App a)
	{
		app = a;
		json.MaxJsonLength = 33554432;
		webDir = Path.Combine(a.Root, "web");
	}

	public void Start()
	{
		for (int i = 32470; i < 32560; i++)
		{
			try
			{
				HttpListener httpListener = new HttpListener();
				httpListener.Prefixes.Add("http://127.0.0.1:" + i + "/");
				httpListener.Start();
				listener = httpListener;
				Port = i;
			}
			catch
			{
				continue;
			}
			break;
		}
		if (listener == null)
		{
			throw new Exception("无法启动本地界面服务（端口被占用）");
		}
		Thread thread = new Thread(Loop);
		thread.IsBackground = true;
		thread.Name = "ui-server";
		thread.Start();
	}

	private void Loop()
	{
		while (true)
		{
			HttpListenerContext context;
			try
			{
				context = listener.GetContext();
			}
			catch
			{
				break;
			}
			ThreadPool.QueueUserWorkItem(delegate(object o)
			{
				Handle((HttpListenerContext)o);
			}, context);
		}
	}

	private void Handle(HttpListenerContext ctx)
	{
		try
		{
			string absolutePath = ctx.Request.Url.AbsolutePath;
			string pathAndQuery = ctx.Request.Url.PathAndQuery;
			app.LogUi(ctx.Request.HttpMethod + " " + pathAndQuery);
			if (absolutePath.StartsWith("/api/"))
			{
				Proxy(ctx, pathAndQuery.Substring(4));
				return;
			}
			switch (absolutePath)
			{
			case "/state":
				Json(ctx, app.Player.StateJson());
				break;
			case "/history":
				Json(ctx, app.Player.HistoryJson());
				break;
			case "/history/remove":
				HistoryRemove(ctx);
				break;
			case "/history/clear":
				HistoryClear(ctx);
				break;
			case "/tab":
				NetworkTab(ctx);
				break;
			case "/skin":
				Skin(ctx);
				break;
			case "/cachedir":
				Json(ctx, app.CacheDir);
				break;
			case "/lyric":
				Json(ctx, app.Player.LyricText);
				break;
			case "/session":
				Session(ctx);
				break;
			case "/play":
				Play(ctx);
				break;
			case "/cmd":
				Cmd(ctx);
				break;
			case "/quality":
				Quality(ctx);
				break;
			case "/logout":
				app.Api.Logout();
				Json(ctx, Ok(b: true));
				break;
			case "/reload":
				app.Dock.Reload();
				Json(ctx, Ok(b: true));
				break;
			case "/login":
			{
				string text = ctx.Request.QueryString["mode"];
				app.Dock.Navigate(app.Dock.Url + "?login=" + Uri.EscapeDataString(text ?? "qr"));
				Json(ctx, Ok(b: true));
				break;
			}
			case "/togglebrowser":
				app.ToggleBrowser();
				Json(ctx, Ok(b: true));
				break;
			case "/export":
				Export(ctx);
				break;
			case "/exportcheck":
				ExportCheck(ctx);
				break;
			case "/writereadme":
				WriteReadme(ctx);
				break;
			case "/launchcopy":
				LaunchCopy(ctx);
				break;
			default:
				Static(ctx, absolutePath);
				break;
			}
		}
		catch (Exception ex)
		{
			try
			{
				Error(ctx, ex.Message);
			}
			catch
			{
			}
		}
		finally
		{
			try
			{
				ctx.Response.Close();
			}
			catch
			{
			}
		}
	}

	private static Dictionary<string, object> Ok(bool b)
	{
		return new Dictionary<string, object> { ["ok"] = b };
	}

	private static Dictionary<string, object> Ok(bool b, string msg)
	{
		return new Dictionary<string, object>
		{
			["ok"] = b,
			["msg"] = msg
		};
	}

	private void Session(HttpListenerContext ctx)
	{
		app.EnsureLoginToken();
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["loggedin"] = app.Api.LoggedIn;
		dictionary["userid"] = (app.Api.Jar.ContainsKey("userid") ? app.Api.Jar["userid"] : "");
		dictionary["quality"] = app.Cfg.Quality;
		Json(ctx, dictionary);
	}

	private void Skin(HttpListenerContext ctx)
	{
		string s = ((app.Skin != null) ? app.Skin.Current.Json() : "{}");
		byte[] bytes = Encoding.UTF8.GetBytes(s);
		ctx.Response.StatusCode = 200;
		ctx.Response.ContentType = "application/json; charset=utf-8";
		ctx.Response.Headers["Cache-Control"] = "no-store";
		ctx.Response.ContentLength64 = bytes.Length;
		ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
	}

	private void HistoryRemove(HttpListenerContext ctx)
	{
		Dictionary<string, object> body = null;
		try
		{
			body = ReadJson(ctx);
		}
		catch
		{
		}
		string hash = ((body != null && body.ContainsKey("hash")) ? Api.Str(body["hash"]) : "").Trim();
		if (hash.Length == 0)
		{
			hash = QueryParam(ctx, "hash").Trim();
		}
		if (hash.Length == 0)
		{
			Error(ctx, "缺少 hash 参数");
			return;
		}
		long albumAudioId = 0L;
		if (body != null && body.ContainsKey("albumAudioId"))
		{
			albumAudioId = Api.Num(body["albumAudioId"]);
		}
		else
		{
			long.TryParse(QueryParam(ctx, "albumAudioId"), out albumAudioId);
		}
		int removed = app.Player.RemoveHistory(hash, albumAudioId);
		Dictionary<string, object> dictionary = Ok(b: true);
		dictionary["removed"] = removed;
		Json(ctx, dictionary);
	}

	private void HistoryClear(HttpListenerContext ctx)
	{
		int removed = app.Player.ClearHistory();
		Dictionary<string, object> dictionary = Ok(b: true);
		dictionary["removed"] = removed;
		Json(ctx, dictionary);
	}

	private void NetworkTab(HttpListenerContext ctx)
	{
		Dictionary<string, object> body = null;
		try
		{
			body = ReadJson(ctx);
		}
		catch
		{
		}
		string tab = ((body != null && body.ContainsKey("tab")) ? Api.Str(body["tab"]) : "").Trim();
		if (tab.Length == 0)
		{
			tab = QueryParam(ctx, "tab").Trim();
		}
		app.SetNetworkTab(string.Equals(tab, "play", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
		Json(ctx, Ok(b: true));
	}

	private void LaunchCopy(HttpListenerContext ctx)
	{
		string text = ReadTarget(ctx);
		if (string.IsNullOrEmpty(text))
		{
			Error(ctx, "缺少 dir 参数");
			return;
		}
		try
		{
			string text2 = "";
			string[] files = Directory.GetFiles(text, "*.exe");
			foreach (string text3 in files)
			{
				if (Path.GetFileName(text3).IndexOf("EchoMusic", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					text2 = text3;
					break;
				}
			}
			if (text2.Length == 0)
			{
				Error(ctx, "该目录没有找到主程序");
				return;
			}
			Process.Start(new ProcessStartInfo(text2)
			{
				WorkingDirectory = text,
				UseShellExecute = false
			});
			Json(ctx, Ok(b: true, "已启动 " + text2));
		}
		catch (Exception ex)
		{
			Error(ctx, ex.Message);
		}
	}

	private void WriteReadme(HttpListenerContext ctx)
	{
		try
		{
			using StreamReader streamReader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
			string text = streamReader.ReadToEnd();
			if (text.Length < 50)
			{
				Error(ctx, "内容太短");
				return;
			}
			string text2 = Path.Combine(app.DataDir, "readme.txt");
			File.WriteAllText(text2, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
			Json(ctx, Ok(b: true, "已写入 " + text2 + "（" + text.Length + " 字符）"));
		}
		catch (Exception ex)
		{
			Error(ctx, ex.Message);
		}
	}

	private void ExportCheck(HttpListenerContext ctx)
	{
		string text = ReadTarget(ctx);
		if (string.IsNullOrEmpty(text))
		{
			Error(ctx, "缺少 dir 参数");
		}
		else
		{
			Json(ctx, Ok(b: true, app.Exporter.Verify(text)));
		}
	}

	private string ReadTarget(HttpListenerContext ctx)
	{
		try
		{
			if (ctx.Request.HttpMethod == "POST")
			{
				Dictionary<string, object> dictionary = ReadJson(ctx);
				if (dictionary != null && dictionary.ContainsKey("dir"))
				{
					string text = Api.Str(dictionary["dir"]);
					if (text.Length > 0)
					{
						return text;
					}
				}
			}
		}
		catch
		{
		}
		return QueryParam(ctx, "dir");
	}

	private static string QueryParam(HttpListenerContext ctx, string name)
	{
		try
		{
			string rawUrl = ctx.Request.RawUrl;
			if (string.IsNullOrEmpty(rawUrl))
			{
				return "";
			}
			int num = rawUrl.IndexOf('?');
			if (num < 0)
			{
				return "";
			}
			rawUrl = rawUrl.Substring(num + 1);
			string[] array = rawUrl.Split('&');
			foreach (string text in array)
			{
				int num2 = text.IndexOf('=');
				string stringToUnescape = ((num2 >= 0) ? text.Substring(0, num2) : text);
				string stringToUnescape2 = ((num2 >= 0) ? text.Substring(num2 + 1) : "");
				if (Uri.UnescapeDataString(stringToUnescape) == name)
				{
					return Uri.UnescapeDataString(stringToUnescape2);
				}
			}
		}
		catch
		{
		}
		return ctx.Request.QueryString[name] ?? "";
	}

	private void Export(HttpListenerContext ctx)
	{
		string text = ReadTarget(ctx);
		if (string.IsNullOrEmpty(text))
		{
			Error(ctx, "缺少 dir 参数");
			return;
		}
		string text2 = app.Exporter.Export(text);
		if (text2.StartsWith("导出失败", StringComparison.Ordinal))
		{
			Error(ctx, text2);
		}
		else
		{
			Json(ctx, Ok(b: true, text2));
		}
	}

	private void Quality(HttpListenerContext ctx)
	{
		Dictionary<string, object> dictionary = ReadJson(ctx);
		string text = ((dictionary != null && dictionary.ContainsKey("q")) ? Api.Str(dictionary["q"]) : "");
		switch (text)
		{
		case "128":
		case "320":
		case "flac":
		case "high":
			app.Cfg.Quality = text;
			app.Cfg.Save();
			break;
		}
		Json(ctx, Ok(b: true));
	}

	private void Cmd(HttpListenerContext ctx)
	{
		Dictionary<string, object> dictionary = ReadJson(ctx);
		switch ((dictionary != null && dictionary.ContainsKey("c")) ? Api.Str(dictionary["c"]) : "")
		{
		case "next":
			app.Player.Next();
			break;
		case "prev":
			app.Player.Prev();
			break;
		case "play":
			app.Player.Command("play");
			break;
		case "pause":
			app.Player.Command("pause");
			break;
		case "toggle":
			app.Player.Command("toggle");
			break;
		case "stop":
			app.Player.Command("stop");
			break;
		case "volup":
			app.Player.Command("volup");
			break;
		case "voldown":
			app.Player.Command("voldown");
			break;
		case "mute":
			app.Player.Command("mute");
			break;
		}
		Json(ctx, Ok(b: true));
	}

	private void Play(HttpListenerContext ctx)
	{
		Dictionary<string, object> dictionary = ReadJson(ctx);
		if (dictionary == null)
		{
			Error(ctx, "bad request");
			return;
		}
		if (dictionary.ContainsKey("url"))
		{
			app.Player.PlayUrl(Api.Str(dictionary["url"]), dictionary.ContainsKey("title") ? Api.Str(dictionary["title"]) : "网络音频", 0);
			Json(ctx, Ok(b: true));
			return;
		}
		int index = (int)Api.Num(dictionary.ContainsKey("index") ? dictionary["index"] : null);
		List<Track> list = new List<Track>();
		if ((dictionary.ContainsKey("queue") ? dictionary["queue"] : null) is object[] array)
		{
			object[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				if (array2[i] is Dictionary<string, object> d)
				{
					list.Add(Track.FromJson(d));
				}
			}
		}
		if (list.Count == 0)
		{
			Error(ctx, "empty queue");
			return;
		}
		bool resetPlaylist = !dictionary.ContainsKey("reset") || Api.Num(dictionary["reset"]) != 0;
		app.Player.SetQueue(list, index, resetPlaylist);
		Json(ctx, Ok(b: true));
	}

	private Dictionary<string, object> ReadJson(HttpListenerContext ctx)
	{
		try
		{
			if (ctx.Request.HttpMethod != "POST")
			{
				return null;
			}
			using StreamReader streamReader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
			string text = streamReader.ReadToEnd();
			if (text.Length == 0)
			{
				return new Dictionary<string, object>();
			}
			return json.DeserializeObject(text) as Dictionary<string, object>;
		}
		catch
		{
			return null;
		}
	}

	private void Proxy(HttpListenerContext ctx, string pathAndQuery)
	{
		string requestUriString = "http://127.0.0.1:" + app.Api.Port + pathAndQuery;
		try
		{
			HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create(requestUriString);
			httpWebRequest.Method = "GET";
			httpWebRequest.Timeout = 30000;
			httpWebRequest.ReadWriteTimeout = 30000;
			httpWebRequest.KeepAlive = false;
			httpWebRequest.UserAgent = "EchoMusic-TT/1.0";
			string text = app.Api.CookieString();
			if (text.Length > 0)
			{
				httpWebRequest.Headers["Authorization"] = text;
			}
			HttpWebResponse httpWebResponse = null;
			try
			{
				httpWebResponse = (HttpWebResponse)httpWebRequest.GetResponse();
			}
			catch (WebException ex)
			{
				httpWebResponse = ex.Response as HttpWebResponse;
				if (httpWebResponse == null)
				{
					Error(ctx, "上游服务未响应");
					return;
				}
			}
			byte[] array2;
			using (Stream stream = httpWebResponse.GetResponseStream())
			{
				using MemoryStream memoryStream = new MemoryStream();
				byte[] array = new byte[65536];
				int count;
				while ((count = stream.Read(array, 0, array.Length)) > 0)
				{
					memoryStream.Write(array, 0, count);
				}
				array2 = memoryStream.ToArray();
			}
			string[] array3 = httpWebResponse.Headers.GetValues("Set-Cookie") ?? new string[0];
			foreach (string header in array3)
			{
				app.Api.MergeSetCookie(header);
			}
			app.Api.SaveJar();
			ctx.Response.StatusCode = 200;
			ctx.Response.ContentType = "application/json; charset=utf-8";
			ctx.Response.Headers["Cache-Control"] = "no-store";
			ctx.Response.ContentLength64 = array2.Length;
			ctx.Response.OutputStream.Write(array2, 0, array2.Length);
		}
		catch (Exception ex2)
		{
			Error(ctx, ex2.Message);
		}
	}

	private void Static(HttpListenerContext ctx, string path)
	{
		if (path == "/" || path == "")
		{
			path = "/index.html";
		}
		string path2 = Uri.UnescapeDataString(path).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
		string fullPath = Path.GetFullPath(Path.Combine(webDir, path2));
		if (!fullPath.StartsWith(Path.GetFullPath(webDir)))
		{
			ctx.Response.StatusCode = 403;
			return;
		}
		if (!File.Exists(fullPath))
		{
			ctx.Response.StatusCode = 404;
			return;
		}
		byte[] array = File.ReadAllBytes(fullPath);
		ctx.Response.ContentType = ContentType(fullPath);
		ctx.Response.Headers["Cache-Control"] = "no-cache";
		ctx.Response.ContentLength64 = array.Length;
		ctx.Response.OutputStream.Write(array, 0, array.Length);
	}

	private static string ContentType(string file)
	{
		switch (Path.GetExtension(file).ToLowerInvariant())
		{
		case ".html":
			return "text/html; charset=utf-8";
		case ".js":
			return "application/javascript; charset=utf-8";
		case ".css":
			return "text/css; charset=utf-8";
		case ".png":
			return "image/png";
		case ".jpeg":
		case ".jpg":
			return "image/jpeg";
		case ".svg":
			return "image/svg+xml";
		case ".ico":
			return "image/x-icon";
		default:
			return "application/octet-stream";
		}
	}

	private void Json(HttpListenerContext ctx, object obj)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(obj));
		ctx.Response.StatusCode = 200;
		ctx.Response.ContentType = "application/json; charset=utf-8";
		ctx.Response.Headers["Cache-Control"] = "no-store";
		ctx.Response.ContentLength64 = bytes.Length;
		ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
	}

	private void Error(HttpListenerContext ctx, string msg)
	{
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["ok"] = false;
		dictionary["error"] = msg;
		Json(ctx, dictionary);
	}
}
