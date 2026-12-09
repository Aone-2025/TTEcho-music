using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal class Exporter
{
	private readonly App app;

	public Exporter(App a)
	{
		app = a;
	}

	public string Export(string target)
	{
		try
		{
			string root = app.Root;
			if (string.IsNullOrEmpty(target))
			{
				return "目标目录为空";
			}
			target = NormalizePath(target);
			if (string.Equals(target, NormalizePath(root), StringComparison.OrdinalIgnoreCase))
			{
				return "目标目录与运行目录相同，请换一个目录";
			}
			int num = 0;
			List<string> list = new List<string>();
			Directory.CreateDirectory(target);
			string text = FindEchoExe(root);
			if (text.Length > 0)
			{
				string fileName = Path.GetFileName(text);
				string text2 = Path.Combine(target, fileName);
				if (CopyOne(Path.Combine(root, fileName), text2, list))
				{
					num++;
				}
				else
				{
					app.Log("export: exe copy fallback -> " + text2);
					bool flag = CopyRunning(Path.Combine(root, fileName), text2, list);
					app.Log("export: exe fallback result=" + flag + " exists=" + File.Exists(text2));
					if (flag)
					{
						num++;
					}
				}
			}
			else
			{
				list.Add("找不到主程序 exe");
			}
			num += (CopyOne(Path.Combine(root, "Microsoft.Web.WebView2.Core.dll"), Path.Combine(target, "Microsoft.Web.WebView2.Core.dll"), list) ? 1 : 0);
			num += (CopyOne(Path.Combine(root, "Microsoft.Web.WebView2.WinForms.dll"), Path.Combine(target, "Microsoft.Web.WebView2.WinForms.dll"), list) ? 1 : 0);
			num += (CopyOne(Path.Combine(root, "WebView2Loader.dll"), Path.Combine(target, "WebView2Loader.dll"), list) ? 1 : 0);
			app.Log("export: exe=" + text + " copied=" + num + " errors=" + list.Count);
			for (int i = 0; i < list.Count; i++)
			{
				app.Log("export err: " + list[i]);
			}
			num += (CopyOne(Path.Combine(root, "runtime", "node.exe"), Path.Combine(target, "runtime", "node.exe"), list) ? 1 : 0);
			num += CopyTree(Path.Combine(root, "server"), Path.Combine(target, "server"), list);
			num += CopyTree(Path.Combine(root, "web"), Path.Combine(target, "web"), list);
			num += CopyTree(Path.Combine(root, "TTPlayer"), Path.Combine(target, "TTPlayer"), list);
			num += (CopyOne(Path.Combine(root, "data", "config.ini"), Path.Combine(target, "data", "config.ini"), list) ? 1 : 0);
			num += (CopyOne(Path.Combine(root, "data", "cookie.txt"), Path.Combine(target, "data", "cookie.txt"), list) ? 1 : 0);
			string text3 = FindReadme(root);
			string text4 = Path.Combine(root, "data", "readme.txt");
			if (File.Exists(text4))
			{
				text3 = text4;
			}
			if (text3.Length > 0)
			{
				num += (CopyOne(text3, Path.Combine(target, "使用说明.txt"), list) ? 1 : 0);
			}
			long num2 = DirSize(target);
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append("导出完成：").Append(target);
			stringBuilder.Append("；文件 ").Append(num).Append(" 个");
			stringBuilder.Append("；总大小 ").Append(num2 / 1024 / 1024).Append(" MB");
			if (list.Count > 0)
			{
				stringBuilder.Append("；跳过 ").Append(list.Count).Append(" 个：");
				for (int j = 0; j < list.Count && j < 8; j++)
				{
					stringBuilder.Append(" [").Append(list[j]).Append("]");
				}
			}
			app.Log("export: " + stringBuilder.ToString());
			return stringBuilder.ToString();
		}
		catch (Exception ex)
		{
			app.Log("export failed: " + ex.Message);
			return "导出失败：" + ex.Message;
		}
	}

	public string Verify(string target)
	{
		try
		{
			target = NormalizePath(target);
			StringBuilder stringBuilder = new StringBuilder();
			string[] array = new string[15]
			{
				"Microsoft.Web.WebView2.Core.dll",
				"Microsoft.Web.WebView2.WinForms.dll",
				"WebView2Loader.dll",
				Path.Combine("runtime", "node.exe"),
				Path.Combine("server", "app.js"),
				Path.Combine("server", "module", "echo_download.js"),
				Path.Combine("server", "module", "echo_lyric.js"),
				Path.Combine("server", "node_modules", "axios"),
				Path.Combine("web", "index.html"),
				Path.Combine("web", "app.js"),
				Path.Combine("web", "style.css"),
				Path.Combine("data", "config.ini"),
				Path.Combine("data", "cookie.txt"),
				Path.Combine("TTPlayer", "TTPlayer.exe"),
				Path.Combine("TTPlayer", "TTPlayer.xml")
			};
			int num = 0;
			int num2 = 0;
			List<string> list = new List<string>();
			for (int i = 0; i < array.Length; i++)
			{
				string path = Path.Combine(target, array[i]);
				if (File.Exists(path) || Directory.Exists(path))
				{
					num++;
					continue;
				}
				num2++;
				list.Add(array[i]);
			}
			if (FindEchoExe(target).Length > 0)
			{
				num++;
			}
			else
			{
				num2++;
				list.Add("主程序 exe");
			}
			string text = "";
			try
			{
				string[] files = Directory.GetFiles(target, "*.exe");
				foreach (string text2 in files)
				{
					text = text + Path.GetFileName(text2) + "(" + new FileInfo(text2).Length + ") ";
				}
			}
			catch
			{
			}
			long num3 = DirSize(target);
			int value = 0;
			try
			{
				value = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length;
			}
			catch
			{
			}
			stringBuilder.Append("校验：关键项 ").Append(num).Append("/")
				.Append(num + num2);
			stringBuilder.Append("；目录内共 ").Append(value).Append(" 个文件，")
				.Append(num3 / 1024 / 1024)
				.Append(" MB");
			if (list.Count > 0)
			{
				stringBuilder.Append("；缺失：");
				for (int k = 0; k < list.Count; k++)
				{
					stringBuilder.Append(list[k]).Append(" ");
				}
			}
			if (text.Length > 0)
			{
				stringBuilder.Append("；目录内 exe：").Append(text);
			}
			try
			{
				string text3 = "";
				int num4 = 0;
				string[] files = Directory.GetFiles(target);
				foreach (string path2 in files)
				{
					if (num4 >= 12)
					{
						break;
					}
					text3 = text3 + Path.GetFileName(path2) + " ";
					num4++;
				}
				stringBuilder.Append("；根部文件：").Append(text3);
			}
			catch
			{
			}
			return stringBuilder.ToString();
		}
		catch (Exception ex)
		{
			return "校验失败：" + ex.Message;
		}
	}

	private static void CleanupTarget(string target, List<string> errors)
	{
		string[] array = new string[9] { "server", "web", "TTPlayer", "data", "runtime", "Cache", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll" };
		try
		{
			string[] directories = Directory.GetDirectories(target);
			foreach (string path in directories)
			{
				string fileName = Path.GetFileName(path);
				bool flag = false;
				for (int j = 0; j < array.Length; j++)
				{
					if (string.Equals(fileName, array[j], StringComparison.OrdinalIgnoreCase))
					{
						flag = true;
						break;
					}
				}
				if (flag)
				{
					continue;
				}
				try
				{
					if (Directory.GetFileSystemEntries(path).Length == 0)
					{
						Directory.Delete(path);
					}
				}
				catch (Exception ex)
				{
					errors.Add("清理 " + fileName + ":" + ex.Message);
				}
			}
		}
		catch
		{
		}
	}

	private static string NormalizePath(string p)
	{
		if (string.IsNullOrEmpty(p))
		{
			return "";
		}
		string text = p.Trim().Replace('/', '\\');
		while (text.Contains("\\\\"))
		{
			text = text.Replace("\\\\", "\\");
		}
		if (text.Length > 3 && text.EndsWith("\\", StringComparison.Ordinal))
		{
			text = text.Substring(0, text.Length - 1);
		}
		return text;
	}

	private static string FindEchoExe(string dir)
	{
		try
		{
			string[] files = Directory.GetFiles(dir, "*.exe");
			foreach (string text in files)
			{
				if (Path.GetFileName(text).IndexOf("EchoMusic", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return text;
				}
			}
		}
		catch
		{
		}
		return "";
	}

	private static string FindReadme(string dir)
	{
		try
		{
			string[] files = Directory.GetFiles(dir, "*.txt");
			foreach (string text in files)
			{
				if (Path.GetFileName(text).IndexOf("FAQ", StringComparison.OrdinalIgnoreCase) < 0)
				{
					return text;
				}
			}
		}
		catch
		{
		}
		return "";
	}

	private static bool CopyRunning(string s, string d, List<string> errors)
	{
		string text = d + ".new";
		try
		{
			string directoryName = Path.GetDirectoryName(d);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			byte[] array;
			using (FileStream fileStream = new FileStream(s, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
			{
				array = new byte[fileStream.Length];
				fileStream.Read(array, 0, array.Length);
			}
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch
			{
			}
			using (FileStream fileStream2 = new FileStream(text, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				fileStream2.Write(array, 0, array.Length);
			}
			try
			{
				string text2 = d + ".old";
				try
				{
					if (File.Exists(text2))
					{
						File.Delete(text2);
					}
				}
				catch
				{
				}
				try
				{
					File.Move(d, text2);
					File.Move(text, d);
					try
					{
						File.Delete(text2);
					}
					catch
					{
					}
					return true;
				}
				catch
				{
					File.Copy(text, d, overwrite: true);
					try
					{
						File.Delete(text);
					}
					catch
					{
					}
					return true;
				}
			}
			catch (Exception ex)
			{
				errors.Add(Path.GetFileName(d) + ":" + ex.Message + "（已另存为 " + Path.GetFileName(text) + "，请手动改名）");
				return false;
			}
		}
		catch (Exception ex2)
		{
			errors.Add(Path.GetFileName(d) + ":" + ex2.Message);
			return false;
		}
	}

	private static bool CopyOne(string s, string d, List<string> errors)
	{
		try
		{
			if (!File.Exists(s))
			{
				errors.Add(Path.GetFileName(s) + " 缺失");
				return false;
			}
			string directoryName = Path.GetDirectoryName(d);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			File.Copy(s, d, overwrite: true);
			return true;
		}
		catch (Exception ex)
		{
			errors.Add(Path.GetFileName(d) + ":" + ex.Message);
			return false;
		}
	}

	private static int CopyTree(string s, string d, List<string> errors)
	{
		int num = 0;
		try
		{
			if (!Directory.Exists(s))
			{
				errors.Add(Path.GetFileName(s) + " 缺失");
				return 0;
			}
			Directory.CreateDirectory(d);
			string[] files = Directory.GetFiles(s);
			foreach (string text in files)
			{
				string fileName = Path.GetFileName(text);
				if (!fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".nodepart", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && CopyOne(text, Path.Combine(d, fileName), errors))
				{
					num++;
				}
			}
			files = Directory.GetDirectories(s);
			foreach (string text2 in files)
			{
				num += CopyTree(text2, Path.Combine(d, Path.GetFileName(text2)), errors);
			}
			return num;
		}
		catch (Exception ex)
		{
			errors.Add(Path.GetFileName(s) + ":" + ex.Message);
			return num;
		}
	}

	private static long DirSize(string dir)
	{
		try
		{
			long num = 0L;
			string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
			foreach (string fileName in files)
			{
				try
				{
					num += new FileInfo(fileName).Length;
				}
				catch
				{
				}
			}
			return num;
		}
		catch
		{
			return 0L;
		}
	}
}
