using System.Text;

internal class SkinPalette
{
	public string Name = "";

	public int Bg = 1710618;

	public int Bg2 = 1315860;

	public int Text = 15264493;

	public int Sub = 9147303;

	public int Accent = 3526821;

	public int Line = 2763306;

	public int Hover = 2236962;

	public bool Dark = true;

	// Lyric skin colours kept as a fallback for the web palette.
	public int LyricBg = -1;

	public int LyricText = -1;

	public int LyricAccent = -1;

	// Font from 千千选项 → 播放列表, applied to the whole music window.
	public string FontFace = "";

	public int FontSize = 0;

	public int FontWeight = 0;

	public bool FontItalic = false;

	public string Json()
	{
		StringBuilder stringBuilder = new StringBuilder(320);
		stringBuilder.Append("{\"name\":\"").Append(Esc(Name)).Append("\",");
		stringBuilder.Append("\"bg\":\"").Append(Hex(Bg)).Append("\",");
		stringBuilder.Append("\"bg2\":\"").Append(Hex(Bg2)).Append("\",");
		stringBuilder.Append("\"text\":\"").Append(Hex(Text)).Append("\",");
		stringBuilder.Append("\"sub\":\"").Append(Hex(Sub)).Append("\",");
		stringBuilder.Append("\"accent\":\"").Append(Hex(Accent)).Append("\",");
		stringBuilder.Append("\"line\":\"").Append(Hex(Line)).Append("\",");
		stringBuilder.Append("\"hover\":\"").Append(Hex(Hover)).Append("\",");
		stringBuilder.Append("\"dark\":").Append(Dark ? "true" : "false").Append(",");
		stringBuilder.Append("\"fontFace\":\"").Append(Esc(FontFace)).Append("\",");
		stringBuilder.Append("\"fontSize\":").Append(FontSize).Append(",");
		stringBuilder.Append("\"fontWeight\":").Append(FontWeight).Append(",");
		stringBuilder.Append("\"fontItalic\":").Append(FontItalic ? "true" : "false");
		stringBuilder.Append("}");
		return stringBuilder.ToString();
	}

	public static string Hex(int c)
	{
		return "#" + (c & 0xFFFFFF).ToString("x6");
	}

	private static string Esc(string s)
	{
		return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
	}
}
