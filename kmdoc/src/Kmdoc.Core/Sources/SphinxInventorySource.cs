using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Kmdoc.Core.Sources;

/// <summary>
/// Any Sphinx-built HTML docs (Blender manual, Python docs, ...) via their <c>objects.inv</c>:
/// a zlib-compressed list of <c>name domain:role priority uri dispname</c> lines.
///
/// - <c>std:doc</c> pages become entries named by their title.
/// - <c>std:label</c> targets become entries named by their display text; Blender's
///   <c>bpy.ops.*</c> / <c>bpy.types.*</c> labels also keep the Python path as a search key.
/// - <c>std:term</c> glossary terms and <c>py:*</c> objects are included too.
/// </summary>
public sealed partial class SphinxInventorySource : IDocSource
{
	public string Type => "sphinx";

	// name may contain spaces; role has no spaces; then priority, uri, dispname (rest of line)
	[GeneratedRegex(@"^(.+?)\s+(\S+?:\S+)\s+(-?\d+)\s+(\S*)\s+(.*)$")]
	private static partial Regex LineRegex();

	public IEnumerable<Entry> Extract(SourceConfig source, CancellationToken ct)
	{
		var inv = ResolveInventory(source);

		foreach (var line in ReadInventory(inv))
		{
			ct.ThrowIfCancellationRequested();
			var m = LineRegex().Match(line);
			if (!m.Success) continue;
			var name = m.Groups[1].Value;
			var role = m.Groups[2].Value;
			var uri = m.Groups[4].Value;
			var disp = m.Groups[5].Value.Trim();
			if (uri.EndsWith('$')) uri = uri[..^1] + name;
			if (disp == "-") disp = name;

			var hash = uri.IndexOf('#');
			var page = hash < 0 ? uri : uri[..hash];
			var anchor = hash < 0 ? null : uri[(hash + 1)..];
			if (!Glob.Filter(page, source.Include, source.Exclude)) continue;

			string kind;
			int boost;
			string[] keys;
			string display;
			string detail = Path.ChangeExtension(page, null)!.Replace("/index", "");
			switch (role)
			{
				case "std:doc":
					kind = "page"; boost = -1; display = disp; keys = [disp];
					break;
				case "std:label" when name.StartsWith("bpy.", StringComparison.Ordinal):
					// "Extrude" (bpy.ops.mesh.extrude_move): searchable by UI name and Python path.
					kind = name.StartsWith("bpy.ops.", StringComparison.Ordinal) ? "op" : "prop";
					boost = kind == "op" ? 0 : -1;
					display = disp == name ? name : $"{disp} ({name})";
					keys = [disp, name];
					break;
				case "std:label":
					if (disp == name && name.Contains('-')) continue; // bare anchors like "3dview-fly-walk" without a title
					kind = "section"; boost = -3; display = disp; keys = [disp];
					break;
				case "std:term":
					kind = "term"; boost = -1; display = disp; keys = [disp];
					break;
				default:
					if (!PythonKinds.TryGetValue(role, out var pk)) continue;
					(kind, boost) = pk;
					display = name; keys = [name];
					break;
			}

			yield return new Entry
			{
				Name = display,
				Keys = keys,
				Kind = kind,
				SourceId = source.Id,
				Tags = source.Tags.Concat([kind]).Distinct().ToArray(),
				LocalPath = source.Root.Length == 0 ? null : Path.Combine(source.Root, page.Replace('/', Path.DirectorySeparatorChar)),
				Anchor = anchor,
				Url = SourceUrls.Format(source.OnlineUrl, uri, name)?.Replace("{uri}", uri, StringComparison.Ordinal),
				PreferOnline = source.Open == "online" || source.Root.Length == 0,
				Detail = detail,
				Boost = boost,
			};
		}
	}

	static readonly Dictionary<string, (string kind, int boost)> PythonKinds = new(StringComparer.Ordinal)
	{
		["py:module"] = ("module", 1),
		["py:class"] = ("class", 1),
		["py:exception"] = ("exception", 0),
		["py:function"] = ("function", 1),
		["py:method"] = ("method", 0),
		["py:classmethod"] = ("method", 0),
		["py:staticmethod"] = ("method", 0),
		["py:property"] = ("property", 0),
		["py:decorator"] = ("decorator", 0),
		["py:attribute"] = ("attribute", -1),
		["py:data"] = ("data", -1),
		["c:function"] = ("capi", -3),
		["c:macro"] = ("capi", -4),
		["c:type"] = ("capi", -3),
		["c:member"] = ("capi", -4),
		["c:var"] = ("capi", -4),
	};

	static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
	static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(7);

	/// <summary>
	/// <c>inventory</c> may be a URL (downloaded to %LOCALAPPDATA%\kmdoc\cache, refreshed weekly,
	/// cached copy used when offline), a file path, or omitted (<c>root/objects.inv</c>).
	/// </summary>
	static string ResolveInventory(SourceConfig source)
	{
		var inv = source.Inventory;
		if (string.IsNullOrEmpty(inv))
		{
			var local = Path.Combine(source.Root, "objects.inv");
			return File.Exists(local) ? local : throw new FileNotFoundException("objects.inv not found", local);
		}
		if (!inv.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !inv.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			return File.Exists(inv) ? inv : throw new FileNotFoundException("inventory not found", inv);

		var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "kmdoc", "cache");
		var cached = Path.Combine(cacheDir, source.Id + ".objects.inv");
		var fresh = File.Exists(cached) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cached) < CacheMaxAge;
		if (fresh) return cached;
		try
		{
			var bytes = Http.GetByteArrayAsync(inv).GetAwaiter().GetResult();
			Directory.CreateDirectory(cacheDir);
			File.WriteAllBytes(cached + ".tmp", bytes);
			File.Move(cached + ".tmp", cached, overwrite: true);
			return cached;
		}
		catch (Exception) when (File.Exists(cached))
		{
			return cached; // offline: stale is better than nothing
		}
	}

	static IEnumerable<string> ReadInventory(string path)
	{
		using var fs = File.OpenRead(path);
		// Four plain-text header lines, then zlib data.
		var headerLines = 0;
		while (headerLines < 4)
		{
			var b = fs.ReadByte();
			if (b < 0) yield break;
			if (b == '\n') headerLines++;
		}
		using var z = new ZLibStream(fs, CompressionMode.Decompress);
		using var reader = new StreamReader(z, Encoding.UTF8);
		while (reader.ReadLine() is { } line) yield return line;
	}
}
