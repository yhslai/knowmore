using System.Diagnostics;
using Avalonia;
using Kmdoc.Core;

namespace Kmdoc;

/// <summary>
/// One exe, two roles:
///   kmdoc                       start the resident daemon (tray + hotkey + search window)
///   kmdoc show [text]           open the search box (starts the daemon if needed)
///   kmdoc guess --file F --row R --col C [--selection S]   open it pre-filled from editor context
///   kmdoc reload | quit         control the daemon
///   kmdoc autostart [on|off]    show / change "autostart" in kmdoc.json and the login registry entry
///   kmdoc search QUERY...       one-off search printed to the console (no daemon)
/// Client commands only touch a named pipe, so the AOT exe exits in a few ms.
/// </summary>
internal static class Program
{
	[STAThread]
	public static int Main(string[] args)
	{
		var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		switch (cmd)
		{
			case "":
			case "daemon":
				return RunDaemon(args);
			case "show":
				return Client(new Ipc.Request("show", args.Length > 1 ? string.Join(' ', args[1..]) : null, null, 0, 0, null));
			case "guess":
				return Client(ParseGuess(args[1..]));
			case "reload":
			case "quit":
			case "ping":
			case "hide":
				return Ipc.TrySend(new Ipc.Request(cmd, null, null, 0, 0, null), 300) ? 0 : 1;
			case "search":
				return Search(string.Join(' ', args[1..]));
			case "bench":
				return Bench(args[1..]);
			case "autostart":
				return AutostartCommand(args.Length > 1 ? args[1].ToLowerInvariant() : "");
			default:
				Console(Usage());
				return 2;
		}
	}

	static string Usage() => "usage: kmdoc [daemon | show [text] | guess --file F --row R --col C [--selection S] | reload | quit | ping | hide | autostart [on|off] | search QUERY]";

	static Ipc.Request ParseGuess(string[] args)
	{
		string? file = null, selection = null;
		int row = 0, col = 0;
		// Zed drops arguments that expand to "", so a flag may be followed by the next flag instead of a value.
		for (var i = 0; i < args.Length; i++)
		{
			var flag = args[i];
			if (!flag.StartsWith("--", StringComparison.Ordinal)) continue;
			var v = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
			switch (flag)
			{
				case "--file": file = v; break;
				case "--row": int.TryParse(v, out row); break;
				case "--col": int.TryParse(v, out col); break;
				case "--selection": selection = v; break;
			}
		}
		return new Ipc.Request("guess", null, file, row, col, string.IsNullOrEmpty(selection) ? null : selection);
	}

	static int Client(Ipc.Request request)
	{
		// We were started by the foreground app (e.g. Zed), so we may pass on the right to take focus.
		Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
		if (Ipc.TrySend(request, 150)) return 0;

		// No daemon yet: start one and retry while it boots.
		if (!Win32.StartDetached(Deployment.AppExe, "daemon")) return 1;
		var sw = Stopwatch.StartNew();
		while (sw.ElapsedMilliseconds < 8000)
		{
			Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
			if (Ipc.TrySend(request, 250)) return 0;
		}
		return 1;
	}

	static int RunDaemon(string[] args)
	{
		// The PATH copy can't show UI; let the installed app be the daemon.
		if (!string.Equals(Deployment.AppExe, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
			return Win32.StartDetached(Deployment.AppExe, string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))) ? 0 : 1;

		Deployment.Init(args);
		Log.Write($"daemon process: {Environment.ProcessPath} {string.Join(' ', args)}");
		Deployment.WaitForPrevious(args);

		// Acquire (not just "create") the single-instance mutex: during a hand-over the old daemon
		// may still be tearing down, and an abandoned mutex counts as acquired.
		var mutex = new Mutex(false, @"Local\kmdoc-daemon-" + Environment.UserName);
		bool acquired;
		try { acquired = mutex.WaitOne(args.Contains("--after") ? 10000 : 0); }
		catch (AbandonedMutexException) { acquired = true; }
		if (!acquired)
		{
			Log.Write("another daemon is running; asking it to show");
			Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
			Ipc.TrySend(new Ipc.Request("show", null, null, 0, 0, null), 1000);
			return 0;
		}

		// Run from a copy so the build folder stays unlocked (see Deployment). "--in-place" opts out.
		if (!Deployment.IsShadow && !args.Contains("--in-place") && Deployment.RelaunchFromShadow())
		{
			mutex.ReleaseMutex();
			mutex.Dispose();
			return 0;
		}

		Deployment.CleanupOldCopies();
		// Searches allocate little, but avoid blocking gen2 collections while the user types.
		System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
		Log.Write($"daemon starting from {AppContext.BaseDirectory} (origin {Deployment.OriginExe})");
		BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
		Log.Write("daemon exit");
		GC.KeepAlive(mutex);
		return 0;
	}

	/// <summary>Types each query one character at a time (like a user) and reports per-keystroke search times.</summary>
	static int Bench(string[] queries)
	{
		var path = KmdocConfig.Locate();
		if (path is null) { Console("kmdoc.json not found"); return 1; }
		var sw = Stopwatch.StartNew();
		var (index, reports) = IndexBuilder.Build(KmdocConfig.Load(path));
		var sb = new System.Text.StringBuilder();
		sb.AppendLine($"index: {index.Count:N0} entries in {sw.ElapsedMilliseconds} ms ({string.Join(", ", reports.Select(r => $"{r.SourceId} {r.Entries:N0}/{r.Elapsed.TotalMilliseconds:F0}ms"))})");
		if (queries.Length == 0) queries = ["SDL_Ev", "ROS", "sop xform", "hou.Node.parm", "String.Split", "extrude", @"\vex noise", "e"];
		index.Search("warmup");
		System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
		int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
		var all = new List<double>();
		foreach (var q in queries)
		{
			var times = new List<double>();
			for (var n = 1; n <= q.Length; n++)
			{
				var t = Stopwatch.StartNew();
				index.Search(q[..n], 200);
				times.Add(t.Elapsed.TotalMilliseconds);
			}
			// Fresh (non-incremental) search of the full query, e.g. after a paste or a Zed guess.
			index.Search("\u0001reset");
			var cold = Stopwatch.StartNew();
			var hits = index.Search(q, 5);
			var coldMs = cold.Elapsed.TotalMilliseconds;
			all.AddRange(times);
			sb.AppendLine($"{q,-16} keystrokes: {string.Join(" ", times.Select(x => x.ToString("F1")))} ms | fresh {coldMs:F1} ms | top: {string.Join(", ", hits.Take(3).Select(h => h.Entry.Name))}");
		}
		all.Sort();
		sb.AppendLine($"GCs during bench: gen0 {GC.CollectionCount(0) - gc0}, gen1 {GC.CollectionCount(1) - gc1}, gen2 {GC.CollectionCount(2) - gc2}");
		sb.AppendLine($"per keystroke: median {all[all.Count / 2]:F2} ms, p95 {all[(int)(all.Count * 0.95)]:F2} ms, max {all[^1]:F2} ms");
		Console(sb.ToString());
		return 0;
	}

	static int AutostartCommand(string arg)
	{
		var path = KmdocConfig.Locate(Deployment.OriginDir);
		if (path is null) { Console("kmdoc.json not found"); return 1; }
		if (arg is "on" or "off")
		{
			var on = arg == "on";
			KmdocConfig.SetBool(path, "autostart", on);
			Autostart.Apply(on, Deployment.OriginExe); // the daemon would also do this when it sees the file change
		}
		else if (arg.Length > 0) { Console("usage: kmdoc autostart [on|off]"); return 2; }
		Console($"{Autostart.Status()}\nconfig: {path} (\"autostart\": {KmdocConfig.Load(path).Autostart.ToString().ToLowerInvariant()})");
		return 0;
	}

	public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

	static int Search(string query)
	{
		var path = KmdocConfig.Locate();
		if (path is null) { Console("kmdoc.json not found"); return 1; }
		var sw = Stopwatch.StartNew();
		var (index, reports) = IndexBuilder.Build(KmdocConfig.Load(path));
		var built = sw.Elapsed;
		sw.Restart();
		var hits = index.Search(query, 20);
		var sb = new System.Text.StringBuilder();
		foreach (var r in reports) sb.AppendLine($"# {r.SourceId}: {r.Entries} entries, {r.Elapsed.TotalMilliseconds:F0} ms {r.Error}");
		sb.AppendLine($"# index {built.TotalMilliseconds:F0} ms, search {sw.Elapsed.TotalMilliseconds:F1} ms, filters [{string.Join(", ", index.Parse(query).Filters)}] text \"{index.Parse(query).Text}\"");
		foreach (var h in hits) sb.AppendLine($"{h.Score,5}  {h.Entry.Name,-40} {h.Entry.Kind,-10} {h.Entry.Detail}  {h.Entry.Target()}");
		Console(sb.ToString());
		return 0;
	}

	/// <summary>Writes to the parent console (this is a GUI-subsystem exe, so stdout isn't attached by default).</summary>
	static void Console(string text)
	{
		Win32.AttachConsole(-1);
		using var stdout = System.Console.OpenStandardOutput();
		var bytes = System.Text.Encoding.UTF8.GetBytes(text + Environment.NewLine);
		stdout.Write(bytes);
	}
}
