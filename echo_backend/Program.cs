using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
	public static App app;

	[STAThread]
	private static void Main()
	{
		string name = BuildMutexName();
		bool createdNew;
		using (new Mutex(initiallyOwned: true, name, out createdNew))
		{
			if (!createdNew)
			{
				// A second launch is expected: TTPlayerRebuild may start the
				// backend again while it is already running. Exit silently.
				return;
			}
			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(defaultValue: false);
			app = new App();
			app.Start();
			if (!app.Quitting)
			{
				Application.Run(app);
			}
		}
	}

	private static string BuildMutexName()
	{
		try
		{
			string text = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
			byte[] array = MD5.Create().ComputeHash(Encoding.UTF8.GetBytes(text.ToUpperInvariant()));
			StringBuilder stringBuilder = new StringBuilder("EchoMusic_TTPlayer_SingleInstance_v8_");
			for (int i = 0; i < 8; i++)
			{
				stringBuilder.Append(array[i].ToString("X2"));
			}
			return stringBuilder.ToString();
		}
		catch
		{
			return "EchoMusic_TTPlayer_SingleInstance_v8";
		}
	}
}
