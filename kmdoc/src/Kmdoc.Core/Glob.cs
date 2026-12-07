using System.Text;
using System.Text.RegularExpressions;

namespace Kmdoc.Core;

/// <summary>Minimal glob matcher for forward-slash relative paths: <c>**</c>, <c>*</c>, <c>?</c>. Case-insensitive.</summary>
public sealed class Glob
{
	readonly Regex _regex;
	public string Pattern { get; }

	public Glob(string pattern)
	{
		Pattern = pattern;
		var sb = new StringBuilder("^");
		for (var i = 0; i < pattern.Length; i++)
		{
			var c = pattern[i];
			if (c == '*')
			{
				if (i + 1 < pattern.Length && pattern[i + 1] == '*')
				{
					i++;
					// "**/" matches zero or more directories
					if (i + 1 < pattern.Length && pattern[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }
					else sb.Append(".*");
				}
				else sb.Append("[^/]*");
			}
			else if (c == '?') sb.Append("[^/]");
			else sb.Append(Regex.Escape(c.ToString()));
		}
		sb.Append('$');
		_regex = new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}

	public bool IsMatch(string relativePath) => _regex.IsMatch(relativePath);

	/// <summary>True when the path matches any include (or there are no includes) and no exclude.</summary>
	public static bool Filter(string relativePath, IReadOnlyList<Glob> include, IReadOnlyList<Glob> exclude)
	{
		if (include.Count > 0 && !include.Any(g => g.IsMatch(relativePath))) return false;
		return !exclude.Any(g => g.IsMatch(relativePath));
	}
}
