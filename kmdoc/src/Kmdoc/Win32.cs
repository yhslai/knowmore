using System.Runtime.InteropServices;

namespace Kmdoc;

internal static partial class Win32
{
	public const int WM_HOTKEY = 0x0312;
	public const int WM_QUIT = 0x0012;
	public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
	public const int ASFW_ANY = -1;
	const byte VK_MENU = 0x12;
	const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;

	[StructLayout(LayoutKind.Sequential)]
	public struct MSG
	{
		public nint hwnd;
		public uint message;
		public nuint wParam;
		public nint lParam;
		public uint time;
		public int ptX, ptY;
		public uint lPrivate;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct POINT { public int X, Y; }

	[LibraryImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool UnregisterHotKey(nint hWnd, int id);

	[LibraryImport("user32.dll")]
	public static partial int GetMessageW(out MSG msg, nint hWnd, uint min, uint max);

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool PostThreadMessageW(uint threadId, uint msg, nuint wParam, nint lParam);

	[LibraryImport("kernel32.dll")]
	public static partial uint GetCurrentThreadId();

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool AllowSetForegroundWindow(int processId);

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool SetForegroundWindow(nint hWnd);

	[LibraryImport("user32.dll")]
	public static partial nint GetForegroundWindow();

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool GetCursorPos(out POINT p);

	[LibraryImport("user32.dll")]
	public static partial void keybd_event(byte vk, byte scan, uint flags, nuint extra);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool AttachConsole(int processId);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	struct STARTUPINFOW
	{
		public int cb;
		public nint lpReserved, lpDesktop, lpTitle;
		public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
		public short wShowWindow, cbReserved2;
		public nint lpReserved2, hStdInput, hStdOutput, hStdError;
	}

	[StructLayout(LayoutKind.Sequential)]
	struct PROCESS_INFORMATION { public nint hProcess, hThread; public int dwProcessId, dwThreadId; }

	[LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool CreateProcess(string? app, char[] cmdLine, nint procAttr, nint threadAttr,
		[MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint env, string? cwd, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool CloseHandle(nint h);

	const uint DETACHED_PROCESS = 0x8, CREATE_NEW_PROCESS_GROUP = 0x200, CREATE_BREAKAWAY_FROM_JOB = 0x01000000;

	/// <summary>
	/// Starts a process that outlives the caller and holds none of its handles, so a terminal
	/// (e.g. a Zed task) doesn't wait for it and closing that terminal doesn't kill it.
	/// </summary>
	public static bool StartDetached(string exe, string args)
	{
		var si = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
		var cmd = ($"\"{exe}\" {args}" + "\0").ToCharArray();
		var cwd = Path.GetDirectoryName(exe);
		// Leave the caller's job if allowed; some jobs forbid breakaway, so retry without it.
		foreach (var flags in new[] { DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_BREAKAWAY_FROM_JOB, DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP })
		{
			if (!CreateProcess(null, cmd, 0, 0, false, flags, 0, cwd, ref si, out var pi)) { Log.Write($"CreateProcess(flags=0x{flags:x}) failed: error {Marshal.GetLastPInvokeError()}"); continue; }
			Log.Write($"started pid {pi.dwProcessId}: {exe} {args}");
			CloseHandle(pi.hThread);
			CloseHandle(pi.hProcess);
			return true;
		}
		return false;
	}

	/// <summary>
	/// Brings <paramref name="hwnd"/> to the front. Windows only lets a process do that when it has
	/// foreground rights (it got the hotkey, or the client granted them); otherwise fall back to a
	/// synthetic Alt tap, which makes us "the process that received the last input".
	/// </summary>
	public static string ForceForeground(nint hwnd)
	{
		if (hwnd == 0) return "no-hwnd";
		if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return "direct";
		keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, 0);
		keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
		var ok = SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd;
		return ok ? "alt-trick" : "failed";
	}
}
