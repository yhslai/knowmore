using System.Xml;

namespace Kmdoc.Core.Sources;

/// <summary>
/// .NET API reference built from the IntelliSense XML files that ship with the SDK
/// (<c>dotnet/packs/Microsoft.NETCore.App.Ref/&lt;version&gt;/ref/net*/*.xml</c>), linked to learn.microsoft.com.
///
/// <c>root</c> may be the pack folder (the highest version is used) or a folder of XML files.
/// One entry per type and per member name (overloads share a page on Learn).
/// </summary>
public sealed class DotnetXmlSource : IDocSource
{
	public string Type => "dotnet-xml";

	const string DefaultUrl = "https://learn.microsoft.com/dotnet/api/{uid}";

	public IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct)
	{
		// Pass 1: all IDs. Types must be known before members, to tell "Namespace.Type" from "Type.Nested".
		var ids = new List<string>();
		foreach (var xml in FindXmlFiles(source.Root))
		{
			ct.ThrowIfCancellationRequested();
			if (Glob.Filter(Path.GetFileName(xml), source.Include, source.Exclude)) ids.AddRange(ReadMemberIds(xml));
		}
		var types = ids.Where(id => id.StartsWith("T:", StringComparison.Ordinal)).Select(id => id[2..]).ToHashSet(StringComparer.Ordinal);

		// Importance prior: how many documented members a type has (ReadOnlySpan<T> ≫ ReadOnlySet<T>).
		var memberCounts = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (var id in ids)
		{
			if (id.StartsWith("T:", StringComparison.Ordinal)) continue;
			var declaring = DeclaringType(id);
			if (declaring != null) memberCounts[declaring] = memberCounts.GetValueOrDefault(declaring) + 1;
		}

		// Pass 2: entries, one per type / member name (overloads share a page on Learn).
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var id in ids)
		{
			var e = ToEntry(source, id, types, memberCounts);
			if (e != null && seen.Add(e.Kind + ":" + e.Url)) yield return e;
		}
	}

	/// <summary>Picks the newest <c>&lt;version&gt;/ref/&lt;tfm&gt;</c> folder when given a pack root.</summary>
	public static IEnumerable<string> FindXmlFiles(string root)
	{
		var direct = Directory.EnumerateFiles(root, "*.xml").ToList();
		if (direct.Count > 0) return direct;

		var versionDir = Directory.EnumerateDirectories(root)
			.Select(d => (dir: d, ver: Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : null))
			.Where(x => x.ver != null)
			.OrderByDescending(x => x.ver)
			.Select(x => x.dir)
			.FirstOrDefault();
		if (versionDir is null) return [];
		var refDir = Path.Combine(versionDir, "ref");
		if (!Directory.Exists(refDir)) return [];
		var tfm = Directory.EnumerateDirectories(refDir).OrderByDescending(d => d, StringComparer.Ordinal).FirstOrDefault();
		return tfm is null ? [] : Directory.EnumerateFiles(tfm, "*.xml");
	}

	static IEnumerable<string> ReadMemberIds(string xml)
	{
		using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreComments = true, IgnoreWhitespace = true });
		while (true)
		{
			bool more;
			try { more = reader.Read(); }
			catch (XmlException) { yield break; }
			if (!more) yield break;
			if (reader.NodeType == XmlNodeType.Element && reader.Name == "member" && reader.GetAttribute("name") is { } name)
				yield return name;
		}
	}

	/// <summary>Turns a doc ID like <c>M:System.String.Split(System.Char[])</c> into an entry.</summary>
	static string? DeclaringType(string docId)
	{
		var full = docId[2..];
		var paren = full.IndexOf('(');
		if (paren >= 0) full = full[..paren];
		var lastDot = full.LastIndexOf('.');
		return lastDot < 0 ? null : full[..lastDot];
	}

	/// <summary>
	/// Ranking prior from the declaring type: more members and a shallower namespace = more central API.
	/// Roughly +5 for System.String / ReadOnlySpan, around 0 for small types deep in the tree.
	/// </summary>
	static int Importance(string typeId, string ns, IReadOnlyDictionary<string, int> memberCounts)
	{
		var members = memberCounts.GetValueOrDefault(typeId);
		var size = (int)Math.Round(Math.Log2(members + 1));
		var depth = ns.Length == 0 ? 0 : ns.Count(c => c == '.') + 1;
		return Math.Clamp(Math.Min(size, 7) - (depth - 1) * 2, -4, 7);
	}

	public static Entry? ToEntry(SourceConfig source, string docId, IReadOnlySet<string> types, IReadOnlyDictionary<string, int>? memberCounts = null)
	{
		if (docId.Length < 3 || docId[1] != ':') return null;
		var prefix = docId[0];
		var full = docId[2..];
		var paren = full.IndexOf('(');
		if (paren >= 0) full = full[..paren];
		// Generic method arity ("Select``2") isn't part of Learn URLs or display names.
		var mArity = full.IndexOf("``", StringComparison.Ordinal);
		if (mArity >= 0) full = full[..mArity];

		string kind;
		switch (prefix)
		{
			case 'T': kind = "type"; break;
			case 'M': kind = "method"; break;
			case 'P': kind = "property"; break;
			case 'F': kind = "field"; break;
			case 'E': kind = "event"; break;
			default: return null;
		}

		string ns, typePath, member;
		if (prefix == 'T')
		{
			(ns, typePath) = SplitNamespace(full, types);
			member = "";
		}
		else
		{
			var lastDot = full.LastIndexOf('.');
			if (lastDot < 0) return null;
			member = full[(lastDot + 1)..];
			(ns, typePath) = SplitNamespace(full[..lastDot], types);
			if (member == "#ctor") { kind = "ctor"; member = ""; }
			else if (member is "#cctor" or "Finalize") return null;
			else if (member.StartsWith("op_", StringComparison.Ordinal)) kind = "operator";
		}

		// Display: ReadOnlySpan<T>.Enumerator, String.Split, String (ctor)
		var typeDisplay = DisplayType(typePath);
		var typeKey = string.Join('.', typePath.Split('.').Select(StripArity));
		var name = member.Length > 0 ? $"{typeDisplay}.{member}" : typeDisplay;
		var shortKey = member.Length > 0 ? $"{typeKey}.{member}" : typeKey;
		var keys = ns.Length > 0 ? new[] { shortKey, $"{ns}.{shortKey}" } : [shortKey];

		var uid = full.Replace('`', '-').Replace("#ctor", "-ctor", StringComparison.Ordinal).ToLowerInvariant();
		var url = (source.OnlineUrl ?? DefaultUrl).Replace("{uid}", uid, StringComparison.Ordinal);

		return new Entry
		{
			Name = kind == "ctor" ? typeDisplay + " (ctor)" : name,
			Keys = keys,
			Kind = kind,
			SourceId = source.Id,
			Tags = source.Tags.Concat([kind]).Distinct().ToArray(),
			Url = url,
			PreferOnline = true,
			Detail = ns,
			Boost = kind switch { "type" => 2, "method" or "property" => 0, "ctor" => -1, "operator" => -3, _ => -1 }
				+ (memberCounts is null ? 0 : (kind == "type" ? 2 : 1) * Importance(ns.Length > 0 ? $"{ns}.{typePath}" : typePath, ns, memberCounts) / 2),
		};
	}

	/// <summary>
	/// Splits <c>System.ReadOnlySpan`1.Enumerator</c> into <c>System</c> + <c>ReadOnlySpan`1.Enumerator</c>:
	/// the namespace ends right before the shortest prefix that is itself a type.
	/// </summary>
	static (string ns, string typePath) SplitNamespace(string full, IReadOnlySet<string> types)
	{
		var parts = full.Split('.');
		for (var i = 1; i < parts.Length; i++)
			if (types.Contains(string.Join('.', parts[..i])))
				return (string.Join('.', parts[..(i - 1)]), string.Join('.', parts[(i - 1)..]));
		return (string.Join('.', parts[..^1]), parts[^1]);
	}

	static string StripArity(string segment)
	{
		var tick = segment.IndexOf('`');
		return tick < 0 ? segment : segment[..tick];
	}

	static string DisplayType(string typePath) => string.Join('.', typePath.Split('.').Select(seg =>
	{
		var tick = seg.IndexOf('`');
		if (tick < 0 || !int.TryParse(seg[(tick + 1)..], out var arity)) return seg;
		var args = arity == 1 ? "T" : string.Join(", ", Enumerable.Range(1, arity).Select(i => "T" + i));
		return $"{seg[..tick]}<{args}>";
	}));
}
