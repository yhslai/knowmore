using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Kmdoc.Core;

namespace Kmdoc;

internal sealed class App : Application
{
	SearchWindow? _window;
	GlobalHotkey? _hotkey;
	KmdocConfig? _config;
	TrayIcon? _tray;
	NativeMenuItem? _autostartItem;
	IDisposable? _configWatcher;
	string? _watchedConfig;
	IDisposable? _buildWatcher;
	readonly LocalServers _servers = new();
	readonly CancellationTokenSource _cts = new();

	public override void Initialize()
	{
		Styles.Add(new FluentTheme());
		RequestedThemeVariant = ThemeVariant.Dark;
	}

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
		_window = new SearchWindow { Opener = OpenEntry };

		CreateTray(desktop);
		_ = Ipc.ServeAsync(HandleRequest, _cts.Token);
		Reload();
		_buildWatcher = Deployment.WatchForNewBuild(() => Dispatcher.UIThread.Post(() => RestartIntoNewBuild(desktop)));

		desktop.Exit += (_, _) =>
		{
			_cts.Cancel();
			_hotkey?.Dispose();
			_configWatcher?.Dispose();
			_buildWatcher?.Dispose();
			_servers.Dispose();
			if (_tray != null) _tray.IsVisible = false;
		};
		base.OnFrameworkInitializationCompleted();
	}

	/// <summary>(Re)loads the config, re-registers the hotkey and rebuilds the index in the background.</summary>
	void Reload()
	{
		try
		{
			var path = KmdocConfig.Locate(Deployment.OriginDir) ?? throw new FileNotFoundException("kmdoc.json not found (set KMDOC_CONFIG)");
			WatchConfig(path);
			_config = KmdocConfig.Load(path);
		}
		catch (Exception ex)
		{
			Log.Write("config error: " + ex.Message);
			_window!.SetStatus("Config error: " + ex.Message);
			return;
		}

		_hotkey?.Dispose();
		try
		{
			_hotkey = new GlobalHotkey(_config.Hotkey, () => Dispatcher.UIThread.Post(() => _window!.Toggle()));
			if (_hotkey.Error != null) { Log.Write(_hotkey.Error); _window!.SetStatus(_hotkey.Error); }
		}
		catch (FormatException ex) { Log.Write(ex.Message); _window!.SetStatus(ex.Message); }

		if (_tray != null) _tray.ToolTipText = $"kmdoc ({_config.Hotkey})";

		try
		{
			var change = Autostart.Apply(_config.Autostart, Deployment.OriginExe);
			if (change != "unchanged") Log.Write($"autostart {change}: {Autostart.CommandFor(Deployment.OriginExe)}");
		}
		catch (Exception ex) { Log.Write("autostart update failed: " + ex.Message); }
		if (_autostartItem != null) _autostartItem.IsChecked = _config.Autostart;

		// Boot local help servers now, so the first page doesn't wait ~10 s for them.
		foreach (var src in _config.Sources)
			if (src.Enabled && src.LocalServer is { StartOnLaunch: true } server) _ = _servers.EnsureAsync(server);

		var config = _config;
		_window!.SetStatus("Indexing…");
		Task.Run(() =>
		{
			var sw = Stopwatch.StartNew();
			var (index, reports) = IndexBuilder.Build(config, _cts.Token);
			foreach (var r in reports) Log.Write($"source {r.SourceId}: {r.Entries} entries in {r.Elapsed.TotalMilliseconds:F0} ms {r.Error}");
			Log.Write($"index ready: {index.Count} entries in {sw.ElapsedMilliseconds} ms");
			var errors = reports.Where(r => r.Error != null).Select(r => $"{r.SourceId}: {r.Error}").ToList();
			Dispatcher.UIThread.Post(() => _window!.SetIndex(index, errors.Count > 0 ? string.Join("; ", errors) : null));
		});
	}

	/// <summary>Opens an entry's page; local-server pages wait for the server, falling back to the online page.</summary>
	async Task OpenEntry(Entry entry, bool online)
	{
		var target = entry.Target(online);
		var server = _config?.Sources.FirstOrDefault(s => s.Id == entry.SourceId)?.LocalServer;
		if (server != null && target != null && target == entry.LocalUrl && !await _servers.EnsureAsync(server))
		{
			Log.Write($"local server unavailable, opening online page for {entry.Name}");
			target = entry.Url ?? target;
		}
		await SearchWindow.OpenInShell(target);
	}

	void WatchConfig(string path)
	{
		if (_watchedConfig == path) return;
		_configWatcher?.Dispose();
		_watchedConfig = path;
		_configWatcher = Deployment.WatchFile(path, () => Dispatcher.UIThread.Post(() =>
		{
			Log.Write("config changed, reloading");
			Reload();
		}));
	}

	/// <summary>A new build was published to the origin folder: start it (it waits for us) and exit.</summary>
	void RestartIntoNewBuild(IClassicDesktopStyleApplicationLifetime desktop)
	{
		Log.Write("new build detected, restarting");
		if (Win32.StartDetached(Deployment.OriginExe, $"daemon --after {Environment.ProcessId}")) desktop.Shutdown();
		else Log.Write("restart failed: could not start " + Deployment.OriginExe);
	}

	Task HandleRequest(Ipc.Request r)
	{
		Log.Write($"request {r.Cmd} file={r.File} row={r.Row} col={r.Col} selection={(r.Selection is null ? "-" : "\"" + r.Selection + "\"")}");
		return Dispatcher.UIThread.InvokeAsync(() =>
		{
			switch (r.Cmd)
			{
				case "show":
					_window!.ShowSearch([], r.Text ?? "", selectAll: false);
					break;
				case "guess":
					var guess = Guesser.FromFile(_config ?? new KmdocConfig(), r.File, r.Row, r.Col, r.Selection);
					_window!.ShowSearch(guess.Filters, guess.Text, selectAll: true);
					break;
				case "hide":
					_window!.Hide();
					break;
				case "reload":
					Reload();
					break;
				case "quit":
					(ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
					break;
			}
		}).GetTask();
	}

	void CreateTray(IClassicDesktopStyleApplicationLifetime desktop)
	{
		var menu = new NativeMenu();
		var show = new NativeMenuItem("Search");
		show.Click += (_, _) => _window!.ShowSearch([], "", false);
		var reload = new NativeMenuItem("Reload config && index");
		reload.Click += (_, _) => Reload();
		_autostartItem = new NativeMenuItem("Start at login") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = _config?.Autostart ?? false };
		_autostartItem.Click += (_, _) =>
		{
			// The config file is the source of truth; saving it triggers a reload, which updates the registry.
			if (_config?.Path is { } p) KmdocConfig.SetBool(p, "autostart", !_config.Autostart);
		};
		var edit = new NativeMenuItem("Edit config");
		edit.Click += (_, _) => { if (_config?.Path is { } p) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); };
		var log = new NativeMenuItem("Open log");
		log.Click += (_, _) => { if (File.Exists(Log.FilePath)) Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); };
		var quit = new NativeMenuItem("Quit");
		quit.Click += (_, _) => desktop.Shutdown();
		menu.Items.Add(show);
		menu.Items.Add(reload);
		menu.Items.Add(edit);
		menu.Items.Add(_autostartItem);
		menu.Items.Add(log);
		menu.Items.Add(new NativeMenuItemSeparator());
		menu.Items.Add(quit);

		_tray = new TrayIcon { Icon = new WindowIcon(MakeIcon()), ToolTipText = "kmdoc", Menu = menu, IsVisible = true };
		_tray.Clicked += (_, _) => _window!.ShowSearch([], "", false);
		TrayIcon.SetIcons(this, [_tray]);
	}

	/// <summary>A 32×32 teal magnifier drawn into a bitmap, so there's no icon asset to ship.</summary>
	static Bitmap MakeIcon()
	{
		const int size = 32;
		var bmp = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
		using var fb = bmp.Lock();
		var pixels = new uint[size * size];
		for (var y = 0; y < size; y++)
			for (var x = 0; x < size; x++)
			{
				double dx = x - 13, dy = y - 13;
				var d = Math.Sqrt(dx * dx + dy * dy);
				var ring = d is >= 7.5 and <= 11.5;
				// Handle: thick diagonal from the ring towards the bottom-right corner
				var t = (x + y) / 2.0;
				var handle = Math.Abs(x - y) <= 2.5 && t >= 21 && t <= 30;
				pixels[y * size + x] = ring || handle ? 0xFF2EC4B6u : 0u;
			}
		unsafe
		{
			fixed (uint* src = pixels)
				for (var y = 0; y < size; y++)
					Buffer.MemoryCopy(src + y * size, (byte*)fb.Address + y * fb.RowBytes, fb.RowBytes, size * 4);
		}
		return bmp;
	}
}
