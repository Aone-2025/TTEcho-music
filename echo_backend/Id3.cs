using System.IO;
using System.Text;

internal static class Id3
{
	public static void Write(string path, string title, string artist, string album)
	{
		Write(path, title, artist, album, "");
	}

	public static void Write(string path, string title, string artist, string album, string lyric)
	{
		try
		{
			using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
			if (fileStream.Length < 128)
			{
				return;
			}
			long num = 0L;
			byte[] array = new byte[10];
			if (ReadFull(fileStream, array, 10) == 10 && array[0] == 73 && array[1] == 68 && array[2] == 51)
			{
				int num2 = ((array[6] & 0x7F) << 21) | ((array[7] & 0x7F) << 14) | ((array[8] & 0x7F) << 7) | (array[9] & 0x7F);
				num = 10L + (long)num2;
				if (num >= fileStream.Length)
				{
					num = 0L;
				}
			}
			fileStream.Seek(num, SeekOrigin.Begin);
			byte[] array2 = new byte[fileStream.Length - num];
			ReadFull(fileStream, array2, array2.Length);
			MemoryStream memoryStream = new MemoryStream();
			AddFrame(memoryStream, "TIT2", title);
			AddFrame(memoryStream, "TPE1", artist);
			AddFrame(memoryStream, "TALB", album);
			if (!string.IsNullOrEmpty(lyric))
			{
				AddLyric(memoryStream, lyric);
			}
			long length = memoryStream.Length;
			byte[] obj = new byte[10] { 73, 68, 51, 3, 0, 0, 0, 0, 0, 0 };
			obj[6] = (byte)((length >> 21) & 0x7F);
			obj[7] = (byte)((length >> 14) & 0x7F);
			obj[8] = (byte)((length >> 7) & 0x7F);
			obj[9] = (byte)(length & 0x7F);
			byte[] buffer = obj;
			fileStream.Seek(0L, SeekOrigin.Begin);
			fileStream.SetLength(0L);
			fileStream.Write(buffer, 0, 10);
			byte[] array3 = memoryStream.ToArray();
			fileStream.Write(array3, 0, array3.Length);
			fileStream.Write(array2, 0, array2.Length);
		}
		catch
		{
		}
	}

	private static int ReadFull(Stream s, byte[] buf, int len)
	{
		int i;
		int num;
		for (i = 0; i < len; i += num)
		{
			num = s.Read(buf, i, len - i);
			if (num <= 0)
			{
				break;
			}
		}
		return i;
	}

	private static void WriteFrame(MemoryStream ms, string id, byte[] c)
	{
		byte[] bytes = Encoding.ASCII.GetBytes(id);
		ms.Write(bytes, 0, 4);
		int num = c.Length;
		ms.WriteByte((byte)((uint)(num >> 24) & 0xFFu));
		ms.WriteByte((byte)((uint)(num >> 16) & 0xFFu));
		ms.WriteByte((byte)((uint)(num >> 8) & 0xFFu));
		ms.WriteByte((byte)((uint)num & 0xFFu));
		ms.WriteByte(0);
		ms.WriteByte(0);
		ms.Write(c, 0, c.Length);
	}

	private static void AddFrame(MemoryStream ms, string id, string text)
	{
		if (!string.IsNullOrEmpty(text))
		{
			MemoryStream memoryStream = new MemoryStream();
			memoryStream.WriteByte(1);
			memoryStream.WriteByte(byte.MaxValue);
			memoryStream.WriteByte(254);
			byte[] bytes = Encoding.Unicode.GetBytes(text);
			memoryStream.Write(bytes, 0, bytes.Length);
			memoryStream.WriteByte(0);
			memoryStream.WriteByte(0);
			WriteFrame(ms, id, memoryStream.ToArray());
		}
	}

	private static void AddLyric(MemoryStream ms, string text)
	{
		MemoryStream memoryStream = new MemoryStream();
		memoryStream.WriteByte(1);
		memoryStream.Write(Encoding.ASCII.GetBytes("chi"), 0, 3);
		memoryStream.WriteByte(byte.MaxValue);
		memoryStream.WriteByte(254);
		memoryStream.WriteByte(0);
		memoryStream.WriteByte(0);
		memoryStream.WriteByte(byte.MaxValue);
		memoryStream.WriteByte(254);
		byte[] bytes = Encoding.Unicode.GetBytes(text);
		memoryStream.Write(bytes, 0, bytes.Length);
		WriteFrame(ms, "USLT", memoryStream.ToArray());
	}
}
