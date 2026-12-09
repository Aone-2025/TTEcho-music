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

	// Lyric window colours.  The Music window uses the lyric skin as its frame,
	// so its content palette must come from here rather than from the playlist.
	public int LyricBg = -1;

	public int LyricText = -1;

	public int LyricAccent = -1;

	public string Json()
	{
		StringBuilder stringBuilder = new StringBuilder(256);
		stringBuilder.Append("{\"name\":\"").Append(Esc(Name)).Append("\",");
		stringBuilder.Append("\"bg\":\"").Append(Hex(Bg)).Append("\",");
		stringBuilder.Append("\"bg2\":\"").Append(Hex(Bg2)).Append("\",");
		stringBuilder.Append("\"text\":\"").Append(Hex(Text)).Append("\",");
		stringBuilder.Append("\"sub\":\"").Append(Hex(Sub)).Append("\",");
		stringBuilder.Append("\"accent\":\"").Append(Hex(Accent)).Append("\",");
		stringBuilder.Append("\"line\":\"").Append(Hex(Line)).Append("\",");
		stringBuilder.Append("\"hover\":\"").Append(Hex(Hover)).Append("\",");
		stringBuilder.Append("\"dark\":").Append(Dark ? "true" : "false");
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
