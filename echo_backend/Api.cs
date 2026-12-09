using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

internal class Api
{
	public int Port;

	public Dictionary<string, string> Jar = new Dictionary<string, string>();

	private string jarPath;

	private JavaScriptSerializer json = new JavaScriptSerializer();

	public string LastError = "";

	public bool LoggedIn
	{
		get
		{
			if (Jar.ContainsKey("token") && Jar.ContainsKey("userid"))
			{
				return Jar["userid"] != "0";
			}
			return false;
		}
	}

	public bool HasT1
	{
		get
		{
			if (Jar.TryGetValue("t1", out var value) && value != null)
			{
				return value.Length > 0;
			}
			return false;
		}
	}

	public Api(string jarPath)
	{
		this.jarPath = jarPath;
		json.MaxJsonLength = 33554432;
		LoadJar();
	}

	public void LoadJar()
	{
		try
		{
			if (!File.Exists(jarPath))
			{
				return;
			}
			string[] array = File.ReadAllText(jarPath, Encoding.UTF8).Trim().Split(';');
			foreach (string text in array)
			{
				int num = text.IndexOf('=');
				if (num > 0)
				{
					string text2 = text.Substring(0, num).Trim();
					string text3 = text.Substring(num + 1).Trim();
					if (text2.Length > 0 && text3.Length > 0)
					{
						Jar[text2] = text3;
					}
				}
			}
		}
		catch
		{
		}
	}

	public void SaveJar()
	{
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (KeyValuePair<string, string> item in Jar)
			{
				stringBuilder.Append(item.Key + "=" + item.Value + "; ");
			}
			Directory.CreateDirectory(Path.GetDirectoryName(jarPath));
			File.WriteAllText(jarPath, stringBuilder.ToString().Trim(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
		catch
		{
		}
	}

	public string CookieString()
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (KeyValuePair<string, string> item in Jar)
		{
			if (!item.Key.StartsWith("KUGOU_API_") && item.Value != null && item.Value.Length != 0)
			{
				stringBuilder.Append(item.Key + "=" + item.Value + ";");
			}
		}
		return stringBuilder.ToString().TrimEnd(';');
	}

	public bool RefreshLogin()
	{
		if (!LoggedIn)
		{
			return false;
		}
		try
		{
			string stringToEscape = (Jar.ContainsKey("token") ? Jar["token"] : "");
			string stringToEscape2 = (Jar.ContainsKey("userid") ? Jar["userid"] : "");
			ApiResult apiResult = Get("/login/token?token=" + Uri.EscapeDataString(stringToEscape) + "&userid=" + Uri.EscapeDataString(stringToEscape2));
			if (apiResult.Body == null)
			{
				return false;
			}
			if (!apiResult.Body.TryGetValue("data", out var value))
			{
				return false;
			}
			if (!(value is Dictionary<string, object> dictionary))
			{
				return false;
			}
			bool flag = false;
			string[] array = new string[5] { "t1", "token", "userid", "vip_type", "vip_token" };
			foreach (string text in array)
			{
				if (dictionary.TryGetValue(text, out var value2))
				{
					string text2 = Str(value2);
					if (text2.Length != 0 || !(text != "vip_type"))
					{
						Jar[text] = text2;
						flag = true;
					}
				}
			}
			if (flag)
			{
				SaveJar();
			}
			return HasT1;
		}
		catch
		{
			return false;
		}
	}

	public void Logout()
	{
		Jar.Clear();
		SaveJar();
	}

	public void MergeSetCookie(string header)
	{
		if (string.IsNullOrEmpty(header))
		{
			return;
		}
		string text = header.Split(';')[0].Trim();
		int num = text.IndexOf('=');
		if (num > 0)
		{
			string text2 = text.Substring(0, num).Trim();
			string value = text.Substring(num + 1).Trim();
			if (text2.Length != 0 && !text2.StartsWith("KUGOU_API_"))
			{
				Jar[text2] = value;
			}
		}
	}

	public ApiResult Get(string path)
	{
		ApiResult apiResult = new ApiResult();
		try
		{
			HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + path);
			httpWebRequest.Method = "GET";
			httpWebRequest.Timeout = 30000;
			httpWebRequest.ReadWriteTimeout = 30000;
			httpWebRequest.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) EchoMusic/2.3.2";
			httpWebRequest.KeepAlive = false;
			string text = CookieString();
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
					apiResult.Error = ex.Message;
					LastError = apiResult.Error;
					return apiResult;
				}
			}
			apiResult.Status = (int)httpWebResponse.StatusCode;
			string input;
			using (Stream stream = httpWebResponse.GetResponseStream())
			{
				using StreamReader streamReader = new StreamReader(stream, Encoding.UTF8);
				input = streamReader.ReadToEnd();
			}
			string[] array = httpWebResponse.Headers.GetValues("Set-Cookie") ?? new string[0];
			foreach (string header in array)
			{
				MergeSetCookie(header);
			}
			SaveJar();
			try
			{
				if (json.DeserializeObject(input) is Dictionary<string, object> body)
				{
					apiResult.Body = body;
				}
				else
				{
					apiResult.Error = "unexpected response";
				}
			}
			catch (Exception ex2)
			{
				apiResult.Error = ex2.Message;
			}
			return apiResult;
		}
		catch (Exception ex3)
		{
			apiResult.Error = ex3.Message;
			LastError = ex3.Message;
			return apiResult;
		}
	}

	public static object GetPath(object node, params string[] keys)
	{
		object obj = node;
		foreach (string key in keys)
		{
			if (obj == null)
			{
				return null;
			}
			if (!(obj is Dictionary<string, object> dictionary))
			{
				return null;
			}
			if (!dictionary.ContainsKey(key))
			{
				return null;
			}
			obj = dictionary[key];
		}
		return obj;
	}

	public static string Str(object o)
	{
		if (o == null)
		{
			return "";
		}
		return Convert.ToString(o);
	}

	public static long Num(object o)
	{
		if (o == null)
		{
			return 0L;
		}
		try
		{
			return Convert.ToInt64(o);
		}
		catch
		{
			return 0L;
		}
	}
}
