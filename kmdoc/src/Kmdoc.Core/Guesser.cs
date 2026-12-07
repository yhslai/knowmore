namespace Kmdoc.Core;

public sealed record Guess(IReadOnlyList<string> Filters, string Text);

/// <summary>Works out what the user probably wants to look up from an editor position.</summary>
public static class Guesser
{
	/// <param name="row">1-based line.</param>
	/// <param name="column">1-based column (characters).</param>
	/// <param name="selectedText">Selection, if any; takes priority over the word under the cursor.</param>
	public static Guess FromFile(KmdocConfig config, string? file, int row, int column, string? selectedText = null)
	{
		string content = "";
		if (!string.IsNullOrEmpty(file) && File.Exists(file))
		{
			try { content = File.ReadAllText(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}

		var filters = GuessFilters(config, file, content);
		var text = !string.IsNullOrWhiteSpace(selectedText)
			? selectedText.Trim()
			: IdentifierAt(content, row, column);
		return new Guess(filters, text);
	}

	public static IReadOnlyList<string> GuessFilters(KmdocConfig config, string? file, string content)
	{
		var ext = string.IsNullOrEmpty(file) ? "" : Path.GetExtension(file).ToLowerInvariant();
		foreach (var rule in config.Guess)
		{
			if (rule.Extensions.Length > 0 && !rule.Extensions.Contains(ext)) continue;
			if (rule.Contains != null && !rule.Contains.IsMatch(content)) continue;
			return rule.Filters;
		}
		return [];
	}

	static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$';

	/// <summary>
	/// The dotted identifier under the cursor, e.g. <c>hou.Node.parm</c> or <c>Foo::Bar</c>.
	/// Only extends to the left past dots, so a cursor on <c>Node</c> in <c>hou.Node.parm()</c> gives <c>hou.Node</c>.
	/// </summary>
	public static string IdentifierAt(string content, int row, int column)
	{
		if (row < 1 || content.Length == 0) return "";
		var line = GetLine(content, row);
		if (line is null) return "";
		var col = Math.Clamp(column - 1, 0, line.Length);

		// Cursor just after a word ("SDL_Event|") counts as on it.
		if ((col >= line.Length || !IsIdentChar(line[col])) && col > 0 && IsIdentChar(line[col - 1])) col--;
		if (col >= line.Length || !IsIdentChar(line[col])) return "";

		var end = col;
		while (end < line.Length && IsIdentChar(line[end])) end++;
		var start = col;
		while (true)
		{
			while (start > 0 && IsIdentChar(line[start - 1])) start--;
			// Qualifiers: "a.b", "a::b", "a->b"
			if (start >= 2 && line[start - 1] == '.' && IsIdentChar(line[start - 2])) { start--; continue; }
			if (start >= 3 && line[start - 1] == ':' && line[start - 2] == ':' && IsIdentChar(line[start - 3])) { start -= 2; continue; }
			break;
		}
		return line[start..end];
	}

	static string? GetLine(string content, int row)
	{
		var current = 1;
		var start = 0;
		for (var i = 0; i < content.Length && current < row; i++)
			if (content[i] == '\n') { current++; start = i + 1; }
		if (current != row) return null;
		var end = content.IndexOf('\n', start);
		if (end < 0) end = content.Length;
		return content[start..end].TrimEnd('\r');
	}
}
