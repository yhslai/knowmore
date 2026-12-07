using System.Text.RegularExpressions;

namespace Kmdoc.Core.Sources;

/// <summary>
/// SideFX's help source (the wiki-markup <c>.txt</c> files behind <c>sidefx.com/docs/houdini</c>).
/// Each page starts with <c>= Title =</c> and <c>#key: value</c> headers; <c>#type</c> gives the kind.
/// HOM class pages also list their methods as <c>::`name(self, ...)` -> ...:</c>, which become
/// <c>hou.Class.method</c> entries pointing at the method's anchor.
///
/// The .txt files can't be rendered locally, so entries open the online page (set
/// <c>onlineUrl</c>, e.g. <c>https://www.sidefx.com/docs/houdini22.0/{path}.html</c>).
/// </summary>
public sealed partial class HoudiniHelpSource : IDocSource
{
	public string Type => "houdini";

	[GeneratedRegex(@"^=\s*(.+?)\s*=\s*$")]
	private static partial Regex TitleRegex();

	// Older versions of a node: "copytopoints-.txt" (v1), "agentlookat-2.0.txt"; the plain name is current.
	// ("apex--addgroom" is the apex:: namespace, not a version.)
	[GeneratedRegex(@"^(.*?[^-])-(\d+(?:\.\d+)*)?$")]
	private static partial Regex OldVersionRegex();

	[GeneratedRegex(@"^#\s*([A-Za-z_]+)\s*:\s*(.*?)\s*$")]
	private static partial Regex HeaderRegex();

	// ::`parm(self, name)` -> ...:     ::`static name(...)`:     ::`@property foo`:
	[GeneratedRegex(@"^::\s*`(?:static\s+|@\w+\s+)?([A-Za-z_][A-Za-z0-9_]*)")]
	private static partial Regex MethodRegex();

	/// <summary>Display names for node contexts (the folder under nodes/).</summary>
	static readonly Dictionary<string, string> ContextNames = new(StringComparer.OrdinalIgnoreCase)
	{
		["sop"] = "SOP", ["obj"] = "OBJ", ["dop"] = "DOP", ["cop"] = "COP", ["cop2"] = "COP2", ["lop"] = "LOP",
		["top"] = "TOP", ["vop"] = "VOP", ["chop"] = "CHOP", ["out"] = "ROP", ["shop"] = "SHOP", ["apex"] = "APEX",
		["manager"] = "Manager", ["vex"] = "VEX",
	};

	/// <summary>Tie-breaker between same-named nodes in different contexts (SOP Transform before COP2 Transform).</summary>
	static int ContextBoost(string context) => context switch
	{
		"sop" => 2,
		"obj" or "dop" or "lop" or "vop" or "top" or "cop" or "apex" => 1,
		"cop2" or "shop" or "pop" or "popnet" => -2,
		_ => 0,
	};

	public IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct)
	{
		foreach (var file in Directory.EnumerateFiles(source.Root, "*.txt", SearchOption.AllDirectories))
		{
			ct.ThrowIfCancellationRequested();
			var rel = Path.GetRelativePath(source.Root, file).Replace('\\', '/');
			if (!Glob.Filter(rel, source.Include, source.Exclude)) continue;
			var fileName = Path.GetFileNameWithoutExtension(file);
			// "_common" includes, "Foo@bar" sub-pages and index pages aren't useful targets.
			if (fileName.StartsWith('_') || fileName.Contains('@') || fileName == "index") continue;

			foreach (var e in ExtractFile(source, file, rel)) yield return e;
		}
	}

	IEnumerable<Entry> ExtractFile(SourceConfig source, string file, string rel)
	{
		string? title = null;
		var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var methods = new List<string>();
		var inHeader = true;

		foreach (var line in File.ReadLines(file))
		{
			if (inHeader)
			{
				if (title is null && TitleRegex().Match(line) is { Success: true } t) { title = t.Groups[1].Value; continue; }
				if (HeaderRegex().Match(line) is { Success: true } h) { headers.TryAdd(h.Groups[1].Value, h.Groups[2].Value); continue; }
				if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
				if (title != null) inHeader = false;
				else continue;
			}
			if (line.StartsWith("::", StringComparison.Ordinal) && MethodRegex().Match(line) is { Success: true } m)
				methods.Add(m.Groups[1].Value);
		}
		if (title is null) yield break;

		var type = headers.GetValueOrDefault("type", "").Trim().ToLowerInvariant();
		var url = SourceUrls.Format(source.OnlineUrl, rel, title);
		var localUrl = source.LocalServer is { } server ? SourceUrls.Format(server.Url, rel, title) : null;
		var online = source.Open != "local";
		var top = rel.Contains('/') ? rel[..rel.IndexOf('/')] : "";

		Entry Make(string name, string kind, string detail, int boost, string[]? keys = null, string[]? extraTags = null, string? anchor = null) => new()
		{
			Name = name,
			Keys = keys,
			Kind = kind,
			SourceId = source.Id,
			Tags = source.Tags.Concat([kind]).Concat(extraTags ?? []).Distinct().ToArray(),
			LocalPath = file,
			Anchor = anchor,
			Url = anchor is null || url is null ? url : url + "#" + anchor,
			LocalUrl = anchor is null || localUrl is null ? localUrl : localUrl + "#" + anchor,
			Detail = detail,
			Boost = boost,
			PreferOnline = online && localUrl is null || source.Open == "online",
		};

		switch (type)
		{
			case "node":
			{
				var context = headers.GetValueOrDefault("context", rel.Split('/').ElementAtOrDefault(1) ?? "").ToLowerInvariant();
				var internalName = headers.GetValueOrDefault("internal", Path.GetFileNameWithoutExtension(file).TrimEnd('-'));
				var ctxName = ContextNames.GetValueOrDefault(context, context.ToUpperInvariant());
				var version = headers.GetValueOrDefault("version", "").Trim();
				// Old versions keep their page and stay searchable, but rank well below the current one.
				var old = OldVersionRegex().Match(Path.GetFileNameWithoutExtension(file));
				if (old.Success)
				{
					var oldVersion = version.Length > 0 ? version : old.Groups[2].Success ? old.Groups[2].Value : "1.0";
					yield return Make($"{title} (v{oldVersion.TrimEnd('0').TrimEnd('.')})", "node", $"{ctxName} node · {internalName} · older version",
						ContextBoost(context) - 10, keys: [title, internalName], extraTags: [context, "hold"]);
					break;
				}
				var detail = $"{ctxName} node · {internalName}{(version.Length > 0 ? " v" + version.TrimEnd('0').TrimEnd('.') : "")}";
				yield return Make(title, "node", detail, ContextBoost(context), keys: [title, internalName], extraTags: [context]);
				break;
			}
			case "homclass":
			case "pyclass":
			{
				yield return Make(title, "class", type == "homclass" ? "HOM class" : "Python class", 0, extraTags: ["hom"]);
				foreach (var method in methods.Distinct())
					yield return Make($"{title}.{method}", "method", title, -1, extraTags: ["hom"], anchor: method);
				break;
			}
			case "homfunction":
			case "pyfunction":
				yield return Make(title, "function", type == "homfunction" ? "HOM function" : "Python function", 0, extraTags: ["hom"]);
				break;
			case "hommodule":
			case "pymodule":
			case "pypackage":
				yield return Make(title, "module", "HOM module", -1, extraTags: ["hom"]);
				foreach (var method in methods.Distinct())
					yield return Make($"{title}.{method}", "function", title, -1, extraTags: ["hom"], anchor: method);
				break;
			case "vex":
				yield return Make(title, "vexfn", "VEX function", 0, extraTags: ["vex"]);
				break;
			case "vexcontext":
			case "vexstatement":
				yield return Make(title, "vex", "VEX " + type[3..], -2, extraTags: ["vex"]);
				break;
			case "expression":
				yield return Make(title, "expr", "HScript expression", -1, extraTags: ["hscript"]);
				break;
			case "hscript":
				yield return Make(title, "command", "HScript command", -2, extraTags: ["hscript"]);
				break;
			case "include":
			case "properties":
				break;
			default:
				// Guides and reference pages: findable by title, ranked below API entries.
				yield return Make(title, "guide", top, -4);
				break;
		}
	}
}
