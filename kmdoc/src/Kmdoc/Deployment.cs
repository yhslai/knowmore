using System.Diagnostics;

namespace Kmdoc;

/// <summary>
/// Keeps the build output (kmdoc\bin) unlocked so it can be republished while kmdoc runs.
///
/// The daemon never runs from bin: it copies bin to %LOCALAPPDATA%\kmdoc\run\&lt;stamp&gt;\ and
/// relaunches from there ("shadow copy"). It then watches bin\kmdoc.exe and, when a new build
/// lands, starts it and exits, so a publish goes live by itself.
///
/// Hand-over between two daemons uses <c>--after PID</c>: the new process waits for the old one
/// to exit before taking the single-instance mutex, hotkey and pipe.
/// </summary>
internal static class Deployment
{
	static readonly string RunRoot = Path.Combine(Log.Dir, "run");

	/// <summary>The exe in the build folder (what autostart and restarts point at).</summary>
	public static string OriginExe { get; private set; } = Environment.ProcessPath!;
	public static string OriginDir => Path.GetDirectoryName(OriginExe)!;
	public static bool IsShadow => Path.GetFullPath(AppContext.BaseDirectory).StartsWith(Path.GetFullPath(RunRoot), StringComparison.OrdinalIgnoreCase);

	/// <summary>Where install.ps1 puts the full app (exe + native UI libraries).</summary>
	public static readonly string InstallDir = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "kmdoc");

	/// <summary>
	/// The exe that can run the daemon. The copy on PATH (~/.local/bin/kmdoc.exe) has no UI libraries
	/// next to it, so it hands daemon work to the installed app; a build folder runs itself.
	/// </summary>
	public static string AppExe
	{
		get
		{
			var self = Environment.ProcessPath!;
			if (HasUiLibraries(Path.GetDirectoryName(self)!)) return self;
			var installed = Path.Combine(InstallDir, Path.GetFileName(self));
			return File.Exists(installed) ? installed : self;
		}
	}

	static bool HasUiLibraries(string dir) => File.Exists(Path.Combine(dir, "libSkiaSharp.dll"));

	/// <summary>Reads <c>--origin</c> (set when running from a shadow copy).</summary>
	public static void Init(string[] args)
	{
		var i = Array.IndexOf(args, "--origin");
		if (i >= 0 && i + 1 < args.Length) OriginExe = args[i + 1];
	}

	/// <summary>Stamp of a build: changes whenever bin\kmdoc.exe is rewritten.</summary>
	static string Stamp(string exe)
	{
		var fi = new FileInfo(exe);
		return $"{fi.LastWriteTimeUtc:yyyyMMdd-HHmmss}-{fi.Length:x}";
	}

	public static string CurrentStamp { get; private set; } = "";

	/// <summary>
	/// Copies the build folder to a shadow folder and starts the daemon from there.
	/// Returns false (caller runs in place) if anything goes wrong.
	/// </summary>
	public static bool RelaunchFromShadow()
	{
		try
		{
			var stamp = Stamp(OriginExe);
			var target = Path.Combine(RunRoot, stamp);
			var marker = Path.Combine(target, ".complete");
			if (!File.Exists(marker))
			{
				Directory.CreateDirectory(target);
				foreach (var file in Directory.EnumerateFiles(OriginDir))
				{
					if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
					File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
				}
				File.WriteAllText(marker, OriginExe);
			}
			var exe = Path.Combine(target, Path.GetFileName(OriginExe));
			Log.Write($"relaunching from shadow copy {target}");
			return Win32.StartDetached(exe, $"daemon --after {Environment.ProcessId} --origin \"{OriginExe}\"");
		}
		catch (Exception ex)
		{
			Log.Write("shadow copy failed, running in place: " + ex.Message);
			return false;
		}
	}

	/// <summary>Deletes shadow copies other than the running one (old ones may still be locked; that's fine).</summary>
	public static void CleanupOldCopies()
	{
		CurrentStamp = IsShadow ? Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) : Stamp(OriginExe);
		if (!Directory.Exists(RunRoot)) return;
		foreach (var dir in Directory.EnumerateDirectories(RunRoot))
		{
			if (Path.GetFileName(dir) == CurrentStamp) continue;
			try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}

	/// <summary>Waits for a previous daemon to exit (hand-over).</summary>
	public static void WaitForPrevious(string[] args)
	{
		var i = Array.IndexOf(args, "--after");
		if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
		try { using var p = Process.GetProcessById(pid); p.WaitForExit(15000); }
		catch (ArgumentException) { } // already gone
	}

	/// <summary>
	/// Calls <paramref name="onNewBuild"/> once bin\kmdoc.exe has been replaced by a different build
	/// and is no longer being written.
	/// </summary>
	public static IDisposable WatchForNewBuild(Action onNewBuild)
	{
		var watcher = new FileSystemWatcher(OriginDir, Path.GetFileName(OriginExe))
		{
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
		};
		Timer? debounce = null;
		void Changed(object? _, FileSystemEventArgs __)
		{
			debounce?.Dispose();
			debounce = new Timer(_ =>
			{
				try
				{
					if (!File.Exists(OriginExe) || Stamp(OriginExe) == CurrentStamp) return;
					// Still being written by the publish? Try again on the next event / tick.
					using (new FileStream(OriginExe, FileMode.Open, FileAccess.Read, FileShare.None)) { }
					onNewBuild();
				}
				catch (IOException) { debounce?.Change(1000, Timeout.Infinite); }
			}, null, 1500, Timeout.Infinite);
		}
		watcher.Changed += Changed;
		watcher.Created += Changed;
		watcher.Renamed += (s, e) => Changed(s, e);
		watcher.EnableRaisingEvents = true;
		return watcher;
	}

	/// <summary>Calls <paramref name="onChange"/> (debounced) when <paramref name="file"/> is saved.</summary>
	public static IDisposable WatchFile(string file, Action onChange)
	{
		var watcher = new FileSystemWatcher(Path.GetDirectoryName(file)!, Path.GetFileName(file))
		{
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
		};
		Timer? debounce = null;
		void Changed(object? _, FileSystemEventArgs __)
		{
			debounce?.Dispose();
			debounce = new Timer(_ => onChange(), null, 400, Timeout.Infinite);
		}
		watcher.Changed += Changed;
		watcher.Created += Changed;
		watcher.Renamed += (s, e) => Changed(s, e);
		watcher.EnableRaisingEvents = true;
		return watcher;
	}
}
