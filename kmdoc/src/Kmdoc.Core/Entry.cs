namespace Kmdoc.Core;

/// <summary>One searchable doc item: a symbol, a node, an article page, ...</summary>
public sealed class Entry
{
	public required string Name { get; init; }

	/// <summary>Strings matched against the query; defaults to <see cref="Name"/>. The best-scoring key wins.</summary>
	public string[]? Keys { get; init; }

	public IEnumerable<string> SearchKeys => Keys is { Length: > 0 } k ? k : [Name];

	/// <summary>Short kind label such as "fn", "struct", "enum", "category", "article".</summary>
	public required string Kind { get; init; }

	public required string SourceId { get; init; }

	/// <summary>Lower-case tags used by filters. Always contains the source's tags and the kind.</summary>
	public required string[] Tags { get; set; }

	/// <summary>Local file to open, if the doc exists on disk.</summary>
	public string? LocalPath { get; init; }

	/// <summary>Anchor inside the page (without '#').</summary>
	public string? Anchor { get; init; }

	/// <summary>Online URL of the same doc, if known.</summary>
	public string? Url { get; init; }

	/// <summary>The page on a local help server (see <see cref="LocalServerConfig"/>), including the anchor.</summary>
	public string? LocalUrl { get; init; }

	/// <summary>Open <see cref="Url"/> rather than <see cref="LocalPath"/> by default.</summary>
	public bool PreferOnline { get; init; }

	/// <summary>What Enter opens: a local file path / file URI, or a URL.</summary>
	public string? Target(bool online = false)
	{
		online |= PreferOnline;
		if (online && Url != null) return Url;
		if (LocalUrl != null) return LocalUrl;
		if (LocalPath != null)
			return Anchor is null ? LocalPath : new Uri(LocalPath).AbsoluteUri + "#" + Anchor;
		return Url;
	}

	/// <summary>Secondary text shown next to the name (library, category, ...).</summary>
	public string Detail { get; init; } = "";

	/// <summary>Score adjustment applied to every match of this entry (negative = less important).</summary>
	public int Boost { get; init; }

	public bool HasTag(string tag) => Array.IndexOf(Tags, tag) >= 0;

	public override string ToString() => $"{Name} [{Kind}] ({SourceId})";
}
