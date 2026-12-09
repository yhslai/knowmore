using System.Text;
using System.Text.RegularExpressions;

namespace Kmdoc.Core.Sources;

/// <summary>
/// A folder of Markdown pages (e.g. Slang's user guide and core-module reference): one entry per ATX heading
/// up to <see cref="SourceConfig.HeadingLevel"/>, anchored at the heading. A heading that starts with a declaration
/// keyword (<c># attribute [vk::binding]</c>, <c># struct Foo</c>) becomes an entry of that kind named after the
/// declaration; a code span in a heading (<c>## `[[vk::location]]`</c>) is searchable on its own.
/// </summary>
public sealed partial class MarkdownSource : IDocSource
{
	public string Type => "markdown";

	[GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
	private static partial Regex HeadingRegex();

	[GeneratedRegex(@"^ {0,3}(=+|-+)\s*$")]
	private static partial Regex SetextRegex();

	[GeneratedRegex(@"^(attribute|typealias|struct|extension|interface|enum|property)\s+(.+)$")]
	private static partial Regex DeclRegex();

	[GeneratedRegex(@"`+([^`]+)`+")]
	private static partial Regex CodeSpanRegex();

	public IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct)
	{
		if (!Directory.Exists(source.Root)) yield break;
		foreach (var file in Directory.EnumerateFiles(source.Root, "*.md", SearchOption.AllDirectories))
		{
			ct.ThrowIfCancellationRequested();
			var rel = Path.GetRelativePath(source.Root, file).Replace('\\', '/');
			if (!Glob.Filter(rel, source.Include, source.Exclude)) continue;

			var dir = Path.GetDirectoryName(rel)!.Replace('\\', '/');
			string? page = null;
			foreach (var (level, raw) in Headings(file))
			{
				if (level > source.HeadingLevel) continue;
				var text = Unescape(raw);
				var (name, kind, boost) = (text, level == 1 ? "page" : "section", level == 1 ? 0 : -2 - level);
				if (DeclRegex().Match(text) is { Success: true } decl)
				{
					kind = decl.Groups[1].Value;
					name = decl.Groups[2].Value.Trim('[', ']');
					boost = 0;
				}
				else if (level == 1 && source.HeadingLevel == 1) kind = "decl";

				var keys = new List<string> { name };
				var generic = name.IndexOf('<');
				if (generic > 0) keys.Add(name[..generic]);
				foreach (Match code in CodeSpanRegex().Matches(raw))
					keys.Add(code.Groups[1].Value.Trim('[', ']', ' '));

				if (level == 1) page = text;
				var anchor = level == 1 ? null : Slug(text);
				var url = SourceUrls.Format(source.OnlineUrl, rel, name);
				yield return new Entry
				{
					Name = name,
					Keys = keys.Distinct().ToArray(),
					Kind = kind,
					SourceId = source.Id,
					Tags = new List<string>(source.Tags) { kind }.Distinct().ToArray(),
					LocalPath = file,
					Anchor = anchor,
					Url = url != null && anchor != null ? url + "#" + anchor : url,
					Detail = level == 1 ? dir : page ?? dir,
					Boost = boost,
					PreferOnline = source.Open == "online",
				};
			}
		}
	}

	/// <summary>ATX (<c>## Title</c>) and setext (<c>Title</c> over <c>===</c> / <c>---</c>) headings, outside code fences and front matter.</summary>
	static IEnumerable<(int level, string text)> Headings(string file)
	{
		var lines = File.ReadAllLines(file);
		var start = 0;
		if (lines.Length > 0 && lines[0].Trim() == "---")
			start = Array.FindIndex(lines, 1, l => l.Trim() == "---") + 1;
		var fenced = false;
		var prev = "";
		foreach (var line in lines.Skip(start))
		{
			if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) { fenced = !fenced; prev = ""; continue; }
			if (fenced) continue;
			// A heading line can't also be the text of the next setext heading.
			if (HeadingRegex().Match(line) is { Success: true } m) { yield return (m.Groups[1].Length, m.Groups[2].Value); prev = ""; }
			else if (prev.Trim().Length > 0 && SetextRegex().Match(line) is { Success: true } s) { yield return (s.Value.TrimStart()[0] == '=' ? 1 : 2, prev.Trim()); prev = ""; }
			else prev = line;
		}
	}

	/// <summary>Drops Markdown escapes and code-span backticks: <c>\_Texture\&lt;T\&gt;</c> → <c>_Texture&lt;T&gt;</c>.</summary>
	static string Unescape(string s) => Regex.Replace(s, @"\\(.)", "$1").Replace("`", "");

	/// <summary>GitHub-style heading id: lower case, punctuation dropped, spaces to hyphens.</summary>
	public static string Slug(string heading)
	{
		var sb = new StringBuilder(heading.Length);
		foreach (var c in heading.ToLowerInvariant())
			if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
			else if (c == ' ') sb.Append('-');
		return sb.ToString();
	}
}
