namespace Kmdoc.Core;

public sealed record ParsedQuery(IReadOnlyList<string> Filters, string Text, IReadOnlyList<string> UnknownFilters)
{
	public static readonly ParsedQuery Empty = new([], "", []);
}

/// <summary>
/// Splits user input into filters and search text.
///
/// - <c>\name</c> anywhere is a filter (<c>Render \sop</c>).
/// - Leading words that are known filter names are filters when more input follows them
///   (<c>sop Render</c>, <c>hou sop Render</c>, or <c>sop </c> with a trailing space).
/// - Everything else is the search text; words are joined with a space, which the matcher
///   treats as a word separator.
/// </summary>
public static class QueryParser
{
	public static ParsedQuery Parse(string input, Func<string, bool> isKnownFilter)
	{
		var filters = new List<string>();
		var unknown = new List<string>();
		var words = new List<string>();

		var tokens = Tokenize(input);
		var leading = true;
		for (var t = 0; t < tokens.Count; t++)
		{
			var (token, followedByMore) = tokens[t];
			if (token.Length > 1 && token[0] == '\\')
			{
				var name = token[1..].ToLowerInvariant();
				(isKnownFilter(name) ? filters : unknown).Add(name);
				continue;
			}
			if (token == "\\") continue;

			if (leading && followedByMore && isKnownFilter(token.ToLowerInvariant()))
			{
				filters.Add(token.ToLowerInvariant());
				continue;
			}
			leading = false;
			words.Add(token);
		}

		return new ParsedQuery(filters.Distinct().ToList(), string.Join(' ', words), unknown.Distinct().ToList());
	}

	/// <summary>Whitespace-separated tokens, each with "is there anything (even a space) after it".</summary>
	static List<(string token, bool followedByMore)> Tokenize(string input)
	{
		var result = new List<(string, bool)>();
		var i = 0;
		while (i < input.Length)
		{
			while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
			if (i >= input.Length) break;
			var start = i;
			while (i < input.Length && !char.IsWhiteSpace(input[i])) i++;
			result.Add((input[start..i], i < input.Length));
		}
		return result;
	}
}
