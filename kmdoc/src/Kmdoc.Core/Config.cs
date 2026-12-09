using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kmdoc.Core;

public sealed class SourceConfig
{
	public required string Id { get; init; }
	public required string Type { get; init; }
	public required string Root { get; init; }
	public IReadOnlyList<Glob> Include { get; init; } = [];
	public IReadOnlyList<Glob> Exclude { get; init; } = [];
	public string[] Tags { get; init; } = [];
	/// <summary>Online URL template. <c>{path}</c> = relative path without extension, <c>{file}</c> = with extension, <c>{name}</c> = entry name.</summary>
	public string? OnlineUrl { get; init; }
	/// <summary>"local" (default) or "online".</summary>
	public string Open { get; init; } = "local";
	public bool Enabled { get; init; } = true;
	/// <summary>Sphinx: URL or path of objects.inv when it isn't at <c>root/objects.inv</c> (URLs are cached).</summary>
	public string? Inventory { get; init; }
	/// <summary>Markdown: deepest heading level that becomes an entry (1 = page titles only).</summary>
	public int HeadingLevel { get; init; } = 3;
	/// <summary>A local HTTP server that renders this source's pages (e.g. Houdini's <c>hhelp serve</c>).</summary>
	public LocalServerConfig? LocalServer { get; init; }
	/// <summary>Extra tags for entries matching path / kind / name conditions (the basis of fine-grained filters).</summary>
	public IReadOnlyList<TagRule> TagRules { get; init; } = [];
}

/// <summary>
/// A help server kmdoc starts on demand (hidden) and stops on exit. If something already answers
/// at <see cref="Url"/>'s address (e.g. Houdini's own help server), it is used as is.
/// </summary>
public sealed class LocalServerConfig
{
	public required string Command { get; init; }
	public string Args { get; init; } = "";
	/// <summary>Page URL template; <c>{path}</c> = path relative to the source root without extension.</summary>
	public required string Url { get; init; }
	/// <summary>Start the server when kmdoc starts, so the first page opens without waiting for it to boot.</summary>
	public bool StartOnLaunch { get; init; }
	/// <summary>Stop a server kmdoc started after this many minutes without opening its pages (0 = never).</summary>
	public int IdleMinutes { get; init; } = 30;

	/// <summary>Scheme + host + port of <see cref="Url"/>, used to check whether the server is up.</summary>
	public Uri BaseUri => new(new Uri(Url.Replace("{path}", "", StringComparison.Ordinal)).GetLeftPart(UriPartial.Authority) + "/");
}

/// <summary>
/// Adds <see cref="Tags"/> to entries that satisfy every condition given:
/// <see cref="Paths"/> (any glob, on the path relative to the source root), <see cref="Kinds"/> (any), <see cref="Name"/> (regex).
/// </summary>
public sealed class TagRule
{
	public IReadOnlyList<Glob> Paths { get; init; } = [];
	public string[] Kinds { get; init; } = [];
	public Regex? Name { get; init; }
	public string[] Tags { get; init; } = [];

	public bool Matches(Entry e, string? relativePath)
	{
		if (Paths.Count > 0 && (relativePath is null || !Paths.Any(g => g.IsMatch(relativePath)))) return false;
		if (Kinds.Length > 0 && !Kinds.Contains(e.Kind)) return false;
		if (Name != null && !Name.IsMatch(e.Name)) return false;
		return true;
	}
}

/// <summary>A rule for guessing filters from the file being edited.</summary>
public sealed class GuessRule
{
	public string[] Extensions { get; init; } = [];
	/// <summary>Regex that must match somewhere in the file content (optional).</summary>
	public Regex? Contains { get; init; }
	public string[] Filters { get; init; } = [];
}

public sealed class KmdocConfig
{
	public string Hotkey { get; init; } = "Ctrl+Alt+Space";
	/// <summary>Start the daemon at Windows login (kept in sync with the registry by the daemon).</summary>
	public bool Autostart { get; init; }
	public IReadOnlyList<SourceConfig> Sources { get; init; } = [];
	public IReadOnlyDictionary<string, string[]> Filters { get; init; } = new Dictionary<string, string[]>();
	public IReadOnlyList<GuessRule> Guess { get; init; } = [];
	public string? Path { get; init; }

	static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

	/// <summary>The installed config: ~/.config/kmdoc/kmdoc.json (created by install.ps1).</summary>
	public static readonly string UserConfigPath = System.IO.Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kmdoc", "kmdoc.json");

	/// <summary>
	/// Finds the config: <c>KMDOC_CONFIG</c>, else <see cref="UserConfigPath"/> (installed), else
	/// <c>kmdoc.json</c> in the exe folder or any parent, also checking a <c>kmdoc/</c> subfolder
	/// (dev builds and tests run from the repo use the repo copy).
	/// </summary>
	public static string? Locate(string? startDir = null)
	{
		var env = Environment.GetEnvironmentVariable("KMDOC_CONFIG");
		if (!string.IsNullOrEmpty(env)) return File.Exists(env) ? env : null;
		if (File.Exists(UserConfigPath)) return UserConfigPath;
		for (var dir = new DirectoryInfo(startDir ?? AppContext.BaseDirectory); dir != null; dir = dir.Parent)
		{
			foreach (var folder in new[] { dir.FullName, System.IO.Path.Combine(dir.FullName, "kmdoc") })
			{
				var p = System.IO.Path.Combine(folder, "kmdoc.json");
				if (File.Exists(p)) return p;
				// First run of a fresh checkout: the local kmdoc.json (git-ignored) starts as a copy of the template.
				var example = System.IO.Path.Combine(folder, "kmdoc.example.json");
				if (File.Exists(example))
				{
					try { File.Copy(example, p); return p; }
					catch (IOException) { return File.Exists(p) ? p : example; }
				}
			}
		}
		return null;
	}

	public static KmdocConfig Load(string path)
	{
		using var doc = JsonDocument.Parse(File.ReadAllText(path), JsonOptions);
		var root = doc.RootElement;
		var vars = BuildVariables(path, root);

		string Expand(string s) => Regex.Replace(s, @"\$\{([A-Za-z0-9_]+)\}", m =>
			vars.TryGetValue(m.Groups[1].Value, out var v) ? v : throw new InvalidDataException($"{path}: unknown variable ${{{m.Groups[1].Value}}}"));

		var sources = new List<SourceConfig>();
		if (root.TryGetProperty("sources", out var srcs))
			foreach (var s in srcs.EnumerateArray())
			{
				var rootDir = Expand(Str(s, "root") ?? "");
				if (rootDir.Length > 0) rootDir = System.IO.Path.GetFullPath(rootDir, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
				sources.Add(new SourceConfig
				{
					Id = Str(s, "id") ?? throw new InvalidDataException($"{path}: source without id"),
					Type = Str(s, "type") ?? throw new InvalidDataException($"{path}: source without type"),
					Root = rootDir,
					Include = StrArray(s, "include").Select(g => new Glob(g)).ToList(),
					Exclude = StrArray(s, "exclude").Select(g => new Glob(g)).ToList(),
					Tags = StrArray(s, "tags").Select(t => t.ToLowerInvariant()).ToArray(),
					OnlineUrl = Str(s, "onlineUrl"),
					Open = Str(s, "open") ?? "local",
					Enabled = !s.TryGetProperty("enabled", out var en) || en.GetBoolean(),
					Inventory = Str(s, "inventory") is { } inv ? Expand(inv) : null,
					HeadingLevel = s.TryGetProperty("headingLevel", out var hl) && hl.TryGetInt32(out var level) ? level : 3,
					LocalServer = s.TryGetProperty("localServer", out var ls) && ls.ValueKind == JsonValueKind.Object
						? new LocalServerConfig
						{
							Command = Expand(Str(ls, "command") ?? throw new InvalidDataException($"{path}: localServer without command")),
							Args = Expand(Str(ls, "args") ?? ""),
							Url = Expand(Str(ls, "url") ?? throw new InvalidDataException($"{path}: localServer without url")),
							StartOnLaunch = ls.TryGetProperty("startOnLaunch", out var sol) && sol.GetBoolean(),
							IdleMinutes = ls.TryGetProperty("idleMinutes", out var idle) && idle.TryGetInt32(out var mins) ? mins : 30,
						}
						: null,
					TagRules = s.TryGetProperty("tagRules", out var rules)
						? rules.EnumerateArray().Select(r => new TagRule
						{
							Paths = StrArray(r, "path").Select(g => new Glob(g)).ToList(),
							Kinds = StrArray(r, "kind").ToArray(),
							Name = Str(r, "name") is { } re ? new Regex(re, RegexOptions.IgnoreCase) : null,
							Tags = StrArray(r, "tags").Select(t => t.ToLowerInvariant()).ToArray(),
						}).ToList()
						: [],
				});
			}

		var filters = new Dictionary<string, string[]>();
		if (root.TryGetProperty("filters", out var f))
			foreach (var p in f.EnumerateObject())
				filters[p.Name.ToLowerInvariant()] = p.Value.ValueKind == JsonValueKind.Array
					? p.Value.EnumerateArray().Select(x => x.GetString()!.ToLowerInvariant()).ToArray()
					: [p.Value.GetString()!.ToLowerInvariant()];

		var guess = new List<GuessRule>();
		if (root.TryGetProperty("guess", out var g))
			foreach (var r in g.EnumerateArray())
				guess.Add(new GuessRule
				{
					Extensions = StrArray(r, "ext").Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant()).ToArray(),
					Contains = Str(r, "contains") is { } re ? new Regex(re, RegexOptions.Multiline) : null,
					Filters = StrArray(r, "filters").Select(x => x.ToLowerInvariant()).ToArray(),
				});

		return new KmdocConfig
		{
			Hotkey = Str(root, "hotkey") ?? "Ctrl+Alt+Space",
			Autostart = root.TryGetProperty("autostart", out var auto) && auto.ValueKind == JsonValueKind.True,
			Sources = sources,
			Filters = filters,
			Guess = guess,
			Path = path,
		};
	}

	/// <summary>
	/// Variables usable as <c>${NAME}</c>: the "vars" object, environment variables, and
	/// <c>SHARED_KB</c> taken from knowmore's config (SHARED_KNOWLEDGE_BASE) when present.
	/// </summary>
	static Dictionary<string, string> BuildVariables(string configPath, JsonElement root)
	{
		var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
			vars[(string)e.Key] = (string?)e.Value ?? "";

		var sharedKb = FindKnowmoreSharedKb(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(configPath))!);
		if (sharedKb != null) vars["SHARED_KB"] = sharedKb;

		if (root.TryGetProperty("vars", out var v))
			foreach (var p in v.EnumerateObject())
				vars[p.Name] = p.Value.GetString() ?? "";
		return vars;
	}

	static string? FindKnowmoreSharedKb(string dir)
	{
		for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
			foreach (var name in new[] { "knowmore.config.json", "knowmore.config.default.json" })
			{
				var p = System.IO.Path.Combine(d.FullName, name);
				if (!File.Exists(p)) continue;
				try
				{
					using var doc = JsonDocument.Parse(File.ReadAllText(p), JsonOptions);
					if (doc.RootElement.TryGetProperty("SHARED_KNOWLEDGE_BASE", out var kb) && kb.ValueKind == JsonValueKind.String)
						return kb.GetString();
				}
				catch (JsonException) { }
			}
		return null;
	}

	/// <summary>
	/// Sets a top-level boolean in the config file by editing the text, so comments and layout survive.
	/// </summary>
	public static void SetBool(string path, string name, bool value)
	{
		var text = File.ReadAllText(path);
		var literal = value ? "true" : "false";
		var re = new Regex("(\"" + Regex.Escape(name) + @"""\s*:\s*)(true|false)");
		text = re.IsMatch(text)
			? re.Replace(text, m => m.Groups[1].Value + literal, 1)
			: new Regex(@"^\s*\{").Replace(text, m => $"{m.Value}\n  \"{name}\": {literal},", 1);
		File.WriteAllText(path, text);
	}

	static string? Str(JsonElement e, string name) =>
		e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

	static IEnumerable<string> StrArray(JsonElement e, string name)
	{
		if (!e.TryGetProperty(name, out var v)) return [];
		if (v.ValueKind == JsonValueKind.String) return [v.GetString()!];
		return v.EnumerateArray().Select(x => x.GetString()!).ToArray();
	}
}
