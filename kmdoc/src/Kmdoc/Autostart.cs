using Microsoft.Win32;

namespace Kmdoc;

/// <summary>
/// Login autostart via HKCU\Software\Microsoft\Windows\CurrentVersion\Run: Explorer runs every
/// command listed there when the user logs in. Per-user, no admin needed. It shows up in
/// Task Manager → Startup apps; disabling it there is recorded separately under
/// ...\Explorer\StartupApproved\Run and wins over our value.
/// </summary>
internal static class Autostart
{
	const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
	const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
	const string ValueName = "kmdoc";

	public static string CommandFor(string exe) => $"\"{exe}\" daemon";

	/// <summary>Makes the registry match <paramref name="enabled"/>. Returns a short description of what changed.</summary>
	public static string Apply(bool enabled, string exe)
	{
		using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
		var current = key.GetValue(ValueName) as string;
		if (enabled)
		{
			var wanted = CommandFor(exe);
			if (current == wanted) return "unchanged";
			key.SetValue(ValueName, wanted, RegistryValueKind.String);
			return "registered";
		}
		if (current is null) return "unchanged";
		key.DeleteValue(ValueName, throwOnMissingValue: false);
		return "removed";
	}

	public static string Status()
	{
		using var key = Registry.CurrentUser.OpenSubKey(RunKey);
		var current = key?.GetValue(ValueName) as string;
		if (current is null) return "autostart: off";
		using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
		// First byte: even = enabled, odd (0x03) = disabled by the user in Task Manager / Settings.
		var disabled = approved?.GetValue(ValueName) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
		return $"autostart: on{(disabled ? " (but DISABLED in Task Manager → Startup apps)" : "")}\n  {current}";
	}
}
