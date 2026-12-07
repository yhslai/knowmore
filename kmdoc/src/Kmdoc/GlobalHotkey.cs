namespace Kmdoc;

/// <summary>
/// System-wide hotkey via RegisterHotKey on a dedicated thread with its own message loop,
/// so it doesn't depend on any UI framework window.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
	readonly Thread _thread;
	uint _threadId;
	readonly ManualResetEventSlim _started = new();
	public string? Error { get; private set; }

	public GlobalHotkey(string spec, Action onPressed)
	{
		var (mods, vk) = Parse(spec);
		_thread = new Thread(() =>
		{
			_threadId = Win32.GetCurrentThreadId();
			if (!Win32.RegisterHotKey(0, 1, mods | Win32.MOD_NOREPEAT, vk))
			{
				Error = $"could not register hotkey {spec} (in use by another app?)";
				_started.Set();
				return;
			}
			_started.Set();
			while (Win32.GetMessageW(out var msg, 0, 0, 0) > 0)
				if (msg.message == Win32.WM_HOTKEY) onPressed();
			Win32.UnregisterHotKey(0, 1);
		}) { IsBackground = true, Name = "kmdoc-hotkey" };
		_thread.Start();
		_started.Wait(2000);
	}

	public void Dispose()
	{
		if (_threadId != 0) Win32.PostThreadMessageW(_threadId, Win32.WM_QUIT, 0, 0);
	}

	/// <summary>Parses "Ctrl+Alt+Space", "Win+Shift+D", "Alt+F1", ...</summary>
	public static (uint mods, uint vk) Parse(string spec)
	{
		uint mods = 0, vk = 0;
		foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var p = raw.ToLowerInvariant();
			switch (p)
			{
				case "ctrl" or "control": mods |= Win32.MOD_CONTROL; break;
				case "alt": mods |= Win32.MOD_ALT; break;
				case "shift": mods |= Win32.MOD_SHIFT; break;
				case "win" or "super" or "meta": mods |= Win32.MOD_WIN; break;
				default: vk = KeyCode(p) ?? throw new FormatException($"unknown key '{raw}' in hotkey '{spec}'"); break;
			}
		}
		if (vk == 0) throw new FormatException($"hotkey '{spec}' has no key");
		return (mods, vk);
	}

	static uint? KeyCode(string k)
	{
		if (k.Length == 1 && char.IsAsciiLetterOrDigit(k[0])) return char.ToUpperInvariant(k[0]);
		if (k.Length >= 2 && k[0] == 'f' && int.TryParse(k[1..], out var f) && f is >= 1 and <= 24) return (uint)(0x70 + f - 1);
		return k switch
		{
			"space" => 0x20,
			"enter" or "return" => 0x0D,
			"tab" => 0x09,
			"esc" or "escape" => 0x1B,
			"`" or "backtick" or "oem3" => 0xC0,
			";" => 0xBA,
			"/" => 0xBF,
			"." => 0xBE,
			"," => 0xBC,
			"-" => 0xBD,
			"=" => 0xBB,
			"[" => 0xDB,
			"]" => 0xDD,
			"\\" => 0xDC,
			"'" => 0xDE,
			_ => null,
		};
	}
}
