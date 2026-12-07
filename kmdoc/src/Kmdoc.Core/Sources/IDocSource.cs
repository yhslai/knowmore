namespace Kmdoc.Core.Sources;

/// <summary>Turns one configured source into entries. One implementation per doc format.</summary>
public interface IDocSource
{
	/// <summary>The "type" value in kmdoc.json.</summary>
	string Type { get; }

	IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct);
}

public static class SourceUrls
{
	public static string? Format(string? template, string relativePath, string name)
	{
		if (string.IsNullOrEmpty(template)) return null;
		var noExt = Path.ChangeExtension(relativePath, null)!.Replace('\\', '/');
		return template
			.Replace("{path}", noExt, StringComparison.Ordinal)
			.Replace("{file}", relativePath.Replace('\\', '/'), StringComparison.Ordinal)
			.Replace("{name}", Uri.EscapeDataString(name), StringComparison.Ordinal);
	}
}
