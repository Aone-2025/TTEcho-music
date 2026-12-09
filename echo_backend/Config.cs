using System;
using System.Globalization;
using System.IO;
using System.Text;

internal class Config
{
	public string FilePath;

	public string Quality = "128";

	public string Guid = "";

	public int Volume = 80;

	public string Mac = "";

	public bool AutoShow = true;

	public string Dev = "";

	public string Webgl = "";

	public string CacheDirOverride = "";

	public static Config Load(string path)
	{
		Config config = new Config();
		config.FilePath = path;
		try
		{
			if (File.Exists(path))
			{
				string[] array = File.ReadAllLines(path, Encoding.UTF8);
				foreach (string text in array)
				{
					int num = text.IndexOf('=');
					if (num <= 0)
					{
						continue;
					}
					string text2 = text.Substring(0, num).Trim();
					string text3 = text.Substring(num + 1).Trim();
					switch (text2)
					{
					case "quality":
						config.Quality = text3;
						break;
					case "guid":
						config.Guid = text3;
						break;
					case "volume":
					{
						if (int.TryParse(text3, out var result))
						{
							config.Volume = result;
						}
						break;
					}
					case "mac":
						config.Mac = text3;
						break;
					case "autoshow":
						config.AutoShow = text3 != "0";
						break;
					case "dev":
						config.Dev = text3;
						break;
					case "webgl":
						config.Webgl = text3;
						break;
					case "cachedir":
						config.CacheDirOverride = text3;
						break;
					}
				}
			}
		}
		catch
		{
		}
		if (string.IsNullOrEmpty(config.Guid))
		{
			config.Guid = NewGuid32();
		}
		if (string.IsNullOrEmpty(config.Dev))
		{
			config.Dev = config.Guid.Substring(0, 10).ToUpperInvariant();
		}
		if (string.IsNullOrEmpty(config.Webgl))
		{
			config.Webgl = "9655615838832711846";
		}
		return config;
	}

	public void Save()
	{
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendLine("quality=" + Quality);
			stringBuilder.AppendLine("guid=" + Guid);
			stringBuilder.AppendLine("volume=" + Volume.ToString(CultureInfo.InvariantCulture));
			stringBuilder.AppendLine("mac=" + Mac);
			stringBuilder.AppendLine("autoshow=" + (AutoShow ? "1" : "0"));
			stringBuilder.AppendLine("dev=" + Dev);
			stringBuilder.AppendLine("webgl=" + Webgl);
			stringBuilder.AppendLine("cachedir=" + CacheDirOverride);
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			File.WriteAllText(FilePath, stringBuilder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
		catch
		{
		}
	}

	public static string NewGuid32()
	{
		byte[] array = System.Guid.NewGuid().ToByteArray();
		StringBuilder stringBuilder = new StringBuilder();
		byte[] array2 = array;
		foreach (byte b in array2)
		{
			stringBuilder.Append(b.ToString("x2"));
		}
		return stringBuilder.ToString();
	}
}
