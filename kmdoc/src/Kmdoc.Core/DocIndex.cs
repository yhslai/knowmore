using System.Buffers;

namespace Kmdoc.Core;

public readonly record struct SearchHit(Entry Entry, int Score);

/// <summary>In-memory index over all entries. Thread-safe for concurrent searches.</summary>
public sealed class DocIndex
{
	readonly Entry[] _entries;
	readonly FuzzyMatcher.Candidate[][] _candidates;
	/// <summary>Union of the char masks of an entry's keys, in a flat array for a cache-friendly first pass.</summary>
	readonly ulong[] _masks;
	readonly Dictionary<string, int[]> _filterCache = new(StringComparer.Ordinal);
	readonly HashSet<string> _tags;
	/// <summary>Tag → bit index; each entry's tags as a bitset of <see cref="_tagWords"/> ulongs, so filtering is bit tests.</summary>
	readonly Dictionary<string, int> _tagIds = new(StringComparer.Ordinal);
	readonly int _tagWords;
	readonly ulong[] _tagBits;
	readonly Dictionary<string, string[]> _aliases;

	// Incremental narrowing: when a query only appends characters to the previous one (same filters),
	// every new match was already a match, so only the previous matches need scoring.
	readonly object _cacheLock = new();
	const int BelowFloor = int.MinValue + 1;
	string? _lastFilterKey;
	string? _lastText;
	int[]? _lastMatches;

	public DocIndex(IEnumerable<Entry> entries, IReadOnlyDictionary<string, string[]>? filterAliases = null)
	{
		_entries = entries.ToArray();
		_candidates = new FuzzyMatcher.Candidate[_entries.Length][];
		for (var i = 0; i < _entries.Length; i++)
			_candidates[i] = _entries[i].SearchKeys.Distinct().Select(k => new FuzzyMatcher.Candidate(k)).ToArray();
		_masks = new ulong[_entries.Length];
		for (var i = 0; i < _entries.Length; i++)
			foreach (var c in _candidates[i]) _masks[i] |= c.Mask;
		_tags = _entries.SelectMany(e => e.Tags).ToHashSet(StringComparer.Ordinal);
		foreach (var t in _tags.Order()) _tagIds[t] = _tagIds.Count;
		_tagWords = Math.Max(1, (_tagIds.Count + 63) / 64);
		_tagBits = new ulong[_entries.Length * _tagWords];
		for (var i = 0; i < _entries.Length; i++)
			foreach (var t in _entries[i].Tags)
			{
				var id = _tagIds[t];
				_tagBits[i * _tagWords + id / 64] |= 1UL << (id % 64);
			}
		_aliases = new Dictionary<string, string[]>(StringComparer.Ordinal);
		if (filterAliases != null)
			foreach (var (alias, tags) in filterAliases)
				_aliases[alias.ToLowerInvariant()] = tags.Select(t => t.ToLowerInvariant()).ToArray();
	}

	public int Count => _entries.Length;
	public IReadOnlyList<Entry> Entries => _entries;

	/// <summary>All names usable as filters: every tag plus configured aliases.</summary>
	public IEnumerable<string> FilterNames => _tags.Concat(_aliases.Keys).Distinct().Order();

	public bool IsKnownFilter(string name) => _tags.Contains(name) || _aliases.ContainsKey(name);

	public ParsedQuery Parse(string input) => QueryParser.Parse(input, IsKnownFilter);

	public IReadOnlyList<SearchHit> Search(string input, int limit = 100) => Search(Parse(input), limit);

	public IReadOnlyList<SearchHit> Search(ParsedQuery query, int limit = 100)
	{
		// Unknown filters match nothing: better an empty list than silently ignoring the filter.
		if (query.UnknownFilters.Count > 0) return [];

		// Each filter is a set of acceptable tags (an alias can expand to several); all filters must hold.
		var filterSets = query.Filters.Select(f => _aliases.TryGetValue(f, out var tags) ? tags : [f]).ToArray();
		var filterKey = string.Join('\u0001', query.Filters.Order());
		var q = new FuzzyMatcher.Query(query.Text);

		int[]? scope = null;
		lock (_cacheLock)
		{
			if (_lastMatches != null && _lastFilterKey == filterKey && _lastText != null
				&& query.Text.StartsWith(_lastText, StringComparison.Ordinal))
				scope = _lastMatches;
			else if (filterSets.Length > 0)
				scope = EntriesPassing(filterKey, filterSets);
		}
		var filtersApplied = scope != null; // both scopes above only contain entries that pass the filters

		var count = scope?.Length ?? _entries.Length;
		if (count == 0) return [];
		// Quality floor (15/letter): real matches average 20+ points per query letter; letters picked out of the
		// middle of unrelated words ("rigging" in "GeometryViewportSettings.originGnomonSize") score far less.
		var minScore = q.Lower.Length * FuzzyMatcher.MinScorePerChar;
		var scores = ArrayPool<int>.Shared.Rent(count);
		var chunk = Math.Max(1024, count / (Environment.ProcessorCount * 4) + 1);
		Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, chunk), range =>
		{
			for (var k = range.Item1; k < range.Item2; k++)
			{
				var i = scope?[k] ?? k;
				if ((q.Mask & ~_masks[i]) != 0 || (!filtersApplied && !PassesFilters(_entries[i], filterSets)))
					scores[k] = FuzzyMatcher.NoMatch;
				else
				{
					var s = BestScore(q, _candidates[i]);
					// Below the floor: still a match (a longer query may lift it), just not shown.
					scores[k] = s == FuzzyMatcher.NoMatch ? s : s < minScore ? BelowFloor : s + _entries[i].Boost;
				}
			}
		});

		// All matches (scope for the next, narrower keystroke) and the shown ones + their score range.
		var matches = new int[count];
		var all = 0;
		var shown = ArrayPool<int>.Shared.Rent(count);
		var matchScores = ArrayPool<int>.Shared.Rent(count);
		var n = 0;
		int min = int.MaxValue, max = int.MinValue;
		for (var k = 0; k < count; k++)
		{
			var s = scores[k];
			if (s == FuzzyMatcher.NoMatch) continue;
			var i = scope?[k] ?? k;
			matches[all++] = i;
			if (s == BelowFloor) continue;
			shown[n] = i;
			matchScores[n++] = s;
			if (s < min) min = s;
			if (s > max) max = s;
		}
		Array.Resize(ref matches, all);

		lock (_cacheLock)
		{
			_lastFilterKey = filterKey;
			_lastText = query.Text;
			_lastMatches = matches;
		}

		ArrayPool<int>.Shared.Return(scores);
		var top = TopK(shown, matchScores, n, min, max, limit);
		ArrayPool<int>.Shared.Return(matchScores);
		ArrayPool<int>.Shared.Return(shown);
		return top;
	}

	/// <summary>
	/// Top <paramref name="limit"/> hits, sorted. Scores are small integers, so a histogram finds the
	/// cut-off score in O(n); only hits at or above it are materialized and sorted.
	/// (A short query can match most of the 100k entries, so sorting them all would dominate.)
	/// </summary>
	List<SearchHit> TopK(int[] matches, int[] matchScores, int n, int min, int max, int limit)
	{
		if (n == 0) return [];
		var threshold = min;
		if (n > limit)
		{
			var histogram = new int[max - min + 1];
			for (var k = 0; k < n; k++) histogram[matchScores[k] - min]++;
			var seen = 0;
			for (var s = max; s >= min; s--)
			{
				seen += histogram[s - min];
				if (seen >= limit) { threshold = s; break; }
			}
		}
		// Many hits can tie at the threshold (an empty query under a filter ties everything).
		// The next sort key is name length, so a second histogram picks how many ties to keep.
		var above = 0;
		var ties = 0;
		for (var k = 0; k < n; k++)
		{
			if (matchScores[k] > threshold) above++;
			else if (matchScores[k] == threshold) ties++;
		}
		var maxTieLength = int.MaxValue;
		var needTies = limit - above;
		if (ties > needTies * 2 && needTies > 0)
		{
			var byLength = new int[257];
			for (var k = 0; k < n; k++)
				if (matchScores[k] == threshold) byLength[Math.Min(_entries[matches[k]].Name.Length, 256)]++;
			var seen = 0;
			for (var len = 0; len <= 256; len++)
			{
				seen += byLength[len];
				if (seen >= needTies) { maxTieLength = len; break; }
			}
		}

		var hits = new List<SearchHit>(Math.Min(n, limit * 2));
		for (var k = 0; k < n; k++)
		{
			var s = matchScores[k];
			if (s > threshold || (s == threshold && _entries[matches[k]].Name.Length <= maxTieLength))
				hits.Add(new SearchHit(_entries[matches[k]], s));
		}
		hits.Sort(Compare);
		if (hits.Count > limit) hits.RemoveRange(limit, hits.Count - limit);
		return hits;
	}

	/// <summary>Entries passing a filter combination, cached (chips change rarely). Call under _cacheLock.</summary>
	int[] EntriesPassing(string filterKey, string[][] filterSets)
	{
		if (_filterCache.TryGetValue(filterKey, out var cached)) return cached;
		// One bitmask per filter: an entry passes when it shares at least one bit with every mask.
		var masks = filterSets.Select(set =>
		{
			var m = new ulong[_tagWords];
			foreach (var tag in set)
				if (_tagIds.TryGetValue(tag, out var id)) m[id / 64] |= 1UL << (id % 64);
			return m;
		}).ToArray();
		var list = new List<int>();
		for (var i = 0; i < _entries.Length; i++)
		{
			var ok = true;
			foreach (var m in masks)
			{
				var any = false;
				for (var w = 0; w < _tagWords && !any; w++) any = (_tagBits[i * _tagWords + w] & m[w]) != 0;
				if (!any) { ok = false; break; }
			}
			if (ok) list.Add(i);
		}
		if (_filterCache.Count > 64) _filterCache.Clear();
		return _filterCache[filterKey] = list.ToArray();
	}

	static int BestScore(FuzzyMatcher.Query q, FuzzyMatcher.Candidate[] keys)
	{
		var best = FuzzyMatcher.NoMatch;
		foreach (var c in keys)
		{
			var s = FuzzyMatcher.Score(q, c);
			if (s > best) best = s;
		}
		return best;
	}

	static bool PassesFilters(Entry e, string[][] filterSets)
	{
		foreach (var set in filterSets)
		{
			var ok = false;
			foreach (var tag in set)
				if (e.HasTag(tag)) { ok = true; break; }
			if (!ok) return false;
		}
		return true;
	}

	/// <summary>Higher score first, then shorter name, then name, then source.</summary>
	public static int Compare(SearchHit a, SearchHit b)
	{
		var c = b.Score.CompareTo(a.Score);
		if (c != 0) return c;
		c = a.Entry.Name.Length.CompareTo(b.Entry.Name.Length);
		if (c != 0) return c;
		c = string.CompareOrdinal(a.Entry.Name, b.Entry.Name);
		if (c != 0) return c;
		return string.CompareOrdinal(a.Entry.SourceId, b.Entry.SourceId);
	}
}
