using System.Diagnostics;
using Kmdoc.Core;

namespace Kmdoc;

/// <summary>
/// Local help servers (e.g. Houdini's <c>hhelp serve</c>, ~600 MB): started hidden when a page needs
/// one, stopped after <see cref="LocalServerConfig.IdleMinutes"/> without use and when kmdoc exits.
/// A server that is already answering on the port (e.g. Houdini's own) is reused and never stopped.
/// </summary>
internal sealed class LocalServers : IDisposable
{
	static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

	sealed class State
	{
		public required LocalServerConfig Config;
		public Task<bool>? Starting;
		public Process? Process;   // only when kmdoc started it
		public DateTime LastUsed = DateTime.UtcNow;
	}

	readonly Dictionary<string, State> _servers = new();
	readonly object _lock = new();
	readonly Timer _idleTimer;

	public LocalServers()
	{
		_idleTimer = new Timer(_ => StopIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
	}

	/// <summary>Makes sure the server is up (and counts as a use). False if it couldn't be started.</summary>
	public Task<bool> EnsureAsync(LocalServerConfig server)
	{
		lock (_lock)
		{
			var key = server.BaseUri.ToString();
			if (!_servers.TryGetValue(key, out var state)) _servers[key] = state = new State { Config = server };
			state.Config = server;
			state.LastUsed = DateTime.UtcNow;
			if (state.Starting is { IsCompleted: false } pending) return pending;
			return state.Starting = Task.Run(() => StartAsync(state));
		}
	}

	async Task<bool> StartAsync(State state)
	{
		var server = state.Config;
		if (await IsUpAsync(server)) return true;
		try
		{
			var psi = new ProcessStartInfo(server.Command, server.Args)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = Path.GetDirectoryName(server.Command) ?? "",
			};
			var p = Process.Start(psi);
			if (p is null) return false;
			lock (_lock) { Stop(state); state.Process = p; }
			Log.Write($"started local server pid {p.Id}: {server.Command} {server.Args}");
		}
		catch (Exception ex)
		{
			Log.Write($"local server failed to start: {server.Command}: {ex.Message}");
			return false;
		}
		var sw = Stopwatch.StartNew();
		while (sw.Elapsed < TimeSpan.FromSeconds(45))
		{
			if (await IsUpAsync(server)) { Log.Write($"local server up after {sw.ElapsedMilliseconds} ms: {server.BaseUri}"); return true; }
			if (state.Process is { HasExited: true }) break;
			await Task.Delay(300);
		}
		Log.Write($"local server did not answer: {server.BaseUri}");
		return false;
	}

	static async Task<bool> IsUpAsync(LocalServerConfig server)
	{
		try
		{
			using var resp = await Http.GetAsync(server.BaseUri, HttpCompletionOption.ResponseHeadersRead);
			return (int)resp.StatusCode < 500;
		}
		catch (Exception) { return false; }
	}

	void StopIdle()
	{
		lock (_lock)
		{
			foreach (var state in _servers.Values)
			{
				if (state.Process is null || state.Starting is { IsCompleted: false } || state.Config.IdleMinutes <= 0) continue;
				var idle = DateTime.UtcNow - state.LastUsed;
				if (idle < TimeSpan.FromMinutes(state.Config.IdleMinutes)) continue;
				Log.Write($"stopping local server after {idle.TotalMinutes:F0} idle minutes: {state.Config.BaseUri}");
				Stop(state);
			}
		}
	}

	static void Stop(State state)
	{
		if (state.Process is not { } p) return;
		try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception) { }
		p.Dispose();
		state.Process = null;
	}

	public void Dispose()
	{
		_idleTimer.Dispose();
		lock (_lock)
			foreach (var state in _servers.Values) Stop(state);
	}
}
