namespace Kmdoc;

/// <summary>Append-only log at %LOCALAPPDATA%\kmdoc\kmdoc.log (the daemon has no console).</summary>
internal static class Log
{
	static readonly object Lock = new();
	public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "kmdoc");
	public static readonly string FilePath = Path.Combine(Dir, "kmdoc.log");

	public static void Write(string message)
	{
		try
		{
			lock (Lock)
			{
				Directory.CreateDirectory(Dir);
				var info = new FileInfo(FilePath);
				if (info.Exists && info.Length > 1024 * 1024) info.Delete();
				File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
			}
		}
		catch (IOException) { }
	}
}
