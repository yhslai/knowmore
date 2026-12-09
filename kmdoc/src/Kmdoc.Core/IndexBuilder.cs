using System.Diagnostics;
using Kmdoc.Core.Sources;

namespace Kmdoc.Core;

public sealed record SourceReport(string SourceId, int Entries, TimeSpan Elapsed, string? Error);

public static class IndexBuilder
{
	static readonly IDocSource[] Known = [new SdlWikiSource(), new HoudiniHelpSource(), new DotnetXmlSource(), new SphinxInventorySource(), new MarkdownSource()];

	public static IDocSource? Find(string type) => Known.FirstOrDefault(s => s.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

	/// <summary>Extracts all enabled sources in parallel. A failing source is reported, not fatal.</summary>
	public static (DocIndex index, IReadOnlyList<SourceReport> reports) Build(KmdocConfig config, CancellationToken ct = default)
	{
		var sources = config.Sources.Where(s => s.Enabled).ToArray();
		var results = new (List<Entry> entries, SourceReport report)[sources.Length];

		Parallel.For(0, sources.Length, new ParallelOptions { CancellationToken = ct }, i =>
		{
			var src = sources[i];
			var sw = Stopwatch.StartNew();
			var list = new List<Entry>();
			string? error = null;
			try
			{
				var impl = Find(src.Type) ?? throw new InvalidDataException($"unknown source type '{src.Type}'");
				if (src.Root.Length > 0 && !Directory.Exists(src.Root)) throw new DirectoryNotFoundException($"root not found: {src.Root}");
				list.AddRange(impl.Extract(src, ct));
				ApplyTagRules(src, list);
			}
			catch (OperationCanceledException) { throw; }
			catch (Exception ex) { error = ex.Message; }
			results[i] = (list, new SourceReport(src.Id, list.Count, sw.Elapsed, error));
		});

		var index = new DocIndex(results.SelectMany(r => r.entries), config.Filters);
		return (index, results.Select(r => r.report).ToList());
	}

	static void ApplyTagRules(SourceConfig src, List<Entry> entries)
	{
		if (src.TagRules.Count == 0) return;
		foreach (var e in entries)
		{
			var rel = e.LocalPath is null || src.Root.Length == 0 ? null : Path.GetRelativePath(src.Root, e.LocalPath).Replace('\\', '/');
			List<string>? extra = null;
			foreach (var rule in src.TagRules)
				if (rule.Matches(e, rel)) (extra ??= []).AddRange(rule.Tags);
			if (extra != null) e.Tags = e.Tags.Concat(extra).Distinct().ToArray();
		}
	}
}
