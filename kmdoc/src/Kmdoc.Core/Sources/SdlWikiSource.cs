using System.Text.RegularExpressions;

namespace Kmdoc.Core.Sources;

/// <summary>
/// The pandoc-rendered SDL wiki (one HTML page per symbol, e.g. <c>SDL3/SDL_Event.html</c>).
/// The page name is the symbol; the kind comes from the <c>CategoryAPI*</c> links at the bottom.
/// Each top-level folder (SDL3, SDL3_image, ...) becomes a tag.
/// </summary>
public sealed partial class SdlWikiSource : IDocSource
{
	public string Type => "sdlwiki";

	[GeneratedRegex(@"Category([A-Za-z0-9]+)")]
	private static partial Regex CategoryRegex();

	static readonly Dictionary<string, (string kind, int boost)> ApiKinds = new(StringComparer.Ordinal)
	{
		["APIFunction"] = ("fn", 0),
		["APIStruct"] = ("struct", 0),
		["APIEnum"] = ("enum", 0),
		["APIEnumerators"] = ("enumerator", -2),
		["APIMacro"] = ("macro", -1),
		["APIDatatype"] = ("type", 0),
	};

	public IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct)
	{
		if (!Directory.Exists(source.Root)) yield break;
		foreach (var file in Directory.EnumerateFiles(source.Root, "*.html", SearchOption.AllDirectories))
		{
			ct.ThrowIfCancellationRequested();
			var rel = Path.GetRelativePath(source.Root, file).Replace('\\', '/');
			if (!Glob.Filter(rel, source.Include, source.Exclude)) continue;

			var name = Path.GetFileNameWithoutExtension(file);
			var lib = rel.Contains('/') ? rel[..rel.IndexOf('/')] : "";
			var (kind, boost, category) = Classify(name, file);

			var tags = new List<string>(source.Tags) { kind };
			if (lib.Length > 0) tags.Add(lib.ToLowerInvariant());

			yield return new Entry
			{
				Name = name,
				Kind = kind,
				SourceId = source.Id,
				Tags = tags.Distinct().ToArray(),
				LocalPath = file,
				Url = SourceUrls.Format(source.OnlineUrl, rel, name),
				Detail = category is null ? lib : $"{lib} · {category}",
				Boost = boost,
				PreferOnline = source.Open == "online",
			};
		}
	}

	static (string kind, int boost, string? category) Classify(string name, string file)
	{
		if (name.StartsWith("Category", StringComparison.Ordinal)) return ("category", -6, null);

		// Category links are at the end of the page; reading the tail is enough.
		var tail = ReadTail(file, 6 * 1024);
		string? kind = null;
		var boost = 0;
		string? category = null;
		foreach (Match m in CategoryRegex().Matches(tail))
		{
			var cat = m.Groups[1].Value;
			if (ApiKinds.TryGetValue(cat, out var k)) { kind = k.kind; boost = k.boost; }
			else if (!cat.StartsWith("API", StringComparison.Ordinal) && category is null) category = cat;
		}
		return kind is null ? ("article", -4, category) : (kind, boost, category);
	}

	static string ReadTail(string file, int bytes)
	{
		using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.SequentialScan);
		if (fs.Length > bytes) fs.Seek(-bytes, SeekOrigin.End);
		using var sr = new StreamReader(fs);
		return sr.ReadToEnd();
	}
}
