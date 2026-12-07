namespace Kmdoc.Core;

/// <summary>
/// Fuzzy matcher tuned for API names.
///
/// - Query characters match as an ordered subsequence, case-insensitively.
/// - Separators in the query (<c>. _ : space - /</c> ...) are not matched literally: they mean
///   "the next character must start a word" (after a separator, a camelCase hump, or at the start).
///   So <c>SDL.E</c> matches <c>SDL_Event</c>, and <c>hou.node</c> matches <c>hou.Node</c>.
/// - Matches on word starts and runs of consecutive characters score higher, so
///   <c>ROS</c> ranks <c>ReadOnlySpan</c> high.
/// - Uppercase query characters prefer uppercase candidates (cheap "smart case").
/// </summary>
public static class FuzzyMatcher
{
	public const int NoMatch = int.MinValue;
	/// <summary>Matches scoring below this per query character are treated as noise.</summary>
	public const int MinScorePerChar = 15;

	const int CharMatch = 16;
	const int BonusStart = 12;
	const int BonusSeparator = 8;
	const int BonusCamel = 7;
	const int BonusConsecutive = 5;
	const int BonusUpperCase = 6;
	const int BonusLowerCase = 1;
	const int PenaltyCaseMismatch = 4;
	const int GapOpen = 3;
	const int GapExtend = 1;
	/// <summary>Skipping ahead to a letter in the middle of a word ("r" in "Geomet[r]y") is rarely meant.</summary>
	const int PenaltyMidWordJump = 10;
	const int BonusExact = 200;
	const int BonusPrefix = 30;

	public static bool IsSeparator(char c) => c switch
	{
		'_' or '.' or ':' or ' ' or '-' or '/' or '\\' or '(' or ')' or ',' or '<' or '>' or '`' or '#' or '[' or ']' or '*' or '&' => true,
		_ => false,
	};

	/// <summary>Bit per character class: a-z, 0-9, everything else. A candidate can only match a query whose mask is a subset of its own.</summary>
	public static ulong CharBit(char lower) => lower switch
	{
		>= 'a' and <= 'z' => 1UL << (lower - 'a'),
		>= '0' and <= '9' => 1UL << (26 + lower - '0'),
		_ => 1UL << 36 + (lower % 27),
	};

	/// <summary>Preprocessed query. Separators are removed; the char after one is flagged as "must start a word".</summary>
	public sealed class Query
	{
		public readonly string Text;
		public readonly char[] Lower;
		public readonly char[] Original;
		public readonly bool[] NeedsBoundary;
		/// <summary>Lower-case query without separators.</summary>
		public readonly string Compact;
		public readonly ulong Mask;

		public Query(string text)
		{
			Text = text;
			var lower = new List<char>(text.Length);
			var orig = new List<char>(text.Length);
			var needs = new List<bool>(text.Length);
			var pending = false;
			foreach (var c in text)
			{
				if (IsSeparator(c)) { pending = true; continue; }
				orig.Add(c);
				lower.Add(char.ToLowerInvariant(c));
				needs.Add(pending);
				pending = false;
			}
			Lower = lower.ToArray();
			Original = orig.ToArray();
			NeedsBoundary = needs.ToArray();
			Compact = new string(Lower);
			foreach (var c in Lower) Mask |= CharBit(c);
		}

		public bool IsEmpty => Lower.Length == 0;
	}

	/// <summary>Preprocessed candidate string. Build once per entry and reuse for every query.</summary>
	public sealed class Candidate
	{
		public readonly string Text;
		public readonly char[] Lower;
		/// <summary>Word-start bonus per position (0 = not a word start). Separator positions are -1.</summary>
		public readonly sbyte[] Bonus;
		/// <summary>Index of the previous non-separator char, or -1.</summary>
		public readonly short[] PrevNonSep;
		/// <summary>Lower-case text with separators removed, for exact/prefix checks.</summary>
		public readonly string Compact;
		/// <summary>Same as <see cref="Compact"/> but keeping the original case.</summary>
		public readonly string CompactOriginal;
		public readonly ulong Mask;

		public Candidate(string text)
		{
			if (text.Length > short.MaxValue) text = text[..short.MaxValue];
			Text = text;
			var n = text.Length;
			Lower = new char[n];
			Bonus = new sbyte[n];
			PrevNonSep = new short[n];
			var compact = new System.Text.StringBuilder(n);
			var compactOrig = new System.Text.StringBuilder(n);
			short lastNonSep = -1;
			for (var j = 0; j < n; j++)
			{
				var c = text[j];
				Lower[j] = char.ToLowerInvariant(c);
				PrevNonSep[j] = lastNonSep;
				if (IsSeparator(c)) { Bonus[j] = -1; continue; }
				compact.Append(Lower[j]);
				compactOrig.Append(c);
				Mask |= CharBit(Lower[j]);
				Bonus[j] = (sbyte)WordStartBonus(text, j);
				lastNonSep = (short)j;
			}
			Compact = compact.ToString();
			CompactOriginal = compactOrig.ToString();
		}

		static int WordStartBonus(string s, int j)
		{
			if (j == 0) return BonusStart;
			var prev = s[j - 1];
			var c = s[j];
			if (IsSeparator(prev)) return BonusSeparator;
			if (char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev))) return BonusCamel;
			// End of an acronym: "HTTPServer" -> 'S'
			if (char.IsUpper(c) && char.IsUpper(prev) && j + 1 < s.Length && char.IsLower(s[j + 1])) return BonusCamel;
			if (char.IsDigit(c) && !char.IsDigit(prev)) return BonusCamel;
			return 0;
		}
	}

	[ThreadStatic] static int[]? _prevRow;
	[ThreadStatic] static int[]? _curRow;

	/// <summary>Quick rejection: is the query a case-insensitive subsequence of the candidate?</summary>
	public static bool IsSubsequence(Query q, Candidate c)
	{
		var ql = q.Lower;
		var cl = c.Lower;
		var i = 0;
		for (var j = 0; j < cl.Length && i < ql.Length; j++)
			if (cl[j] == ql[i]) i++;
		return i == ql.Length;
	}

	/// <summary>Scores the candidate against the query. Returns <see cref="NoMatch"/> when it doesn't match.</summary>
	public static int Score(Query q, Candidate c)
	{
		var m = q.Lower.Length;
		var n = c.Lower.Length;
		if (m == 0) return 0;
		if (m > n || (q.Mask & ~c.Mask) != 0 || !IsSubsequence(q, c)) return NoMatch;

		var prev = _prevRow is { } p && p.Length >= n ? p : (_prevRow = new int[Math.Max(n, 64)]);
		var cur = _curRow is { } cr && cr.Length >= n ? cr : (_curRow = new int[Math.Max(n, 64)]);

		// Row 0
		for (var j = 0; j < n; j++)
		{
			var s = CharScore(q, 0, c, j);
			// Starting in the middle of a word ("Debugge[r]" for "rigging") is a jump too.
			prev[j] = s == NoMatch ? NoMatch : s - (c.Bonus[j] == 0 ? PenaltyMidWordJump : 0);
		}

		for (var i = 1; i < m; i++)
		{
			// open: best H[i-1][k] - gap penalty for a gap of >= 1 char, k < j-1
			var open = NoMatch;
			for (var j = 0; j < n; j++)
			{
				if (j >= 2)
				{
					var extended = open == NoMatch ? NoMatch : open - GapExtend;
					var opened = prev[j - 2] == NoMatch ? NoMatch : prev[j - 2] - GapOpen;
					open = Math.Max(extended, opened);
				}

				var s = CharScore(q, i, c, j);
				if (s == NoMatch || j < i) { cur[j] = NoMatch; continue; }

				var best = NoMatch;
				// Consecutive (possibly across separators only)
				var pj = c.PrevNonSep[j];
				if (pj >= 0 && prev[pj] != NoMatch)
					best = prev[pj] + s + BonusConsecutive;
				// Adjacent without separator handled above (pj == j-1); now gapped
				if (open != NoMatch)
					best = Math.Max(best, open + s - (c.Bonus[j] == 0 ? PenaltyMidWordJump : 0));
				cur[j] = best;
			}
			(prev, cur) = (cur, prev);
		}

		var result = NoMatch;
		for (var j = 0; j < n; j++) if (prev[j] > result) result = prev[j];
		if (result == NoMatch) return NoMatch;

		// Exact / prefix bonus, unless an uppercase query letter lands on a lowercase one
		// ("ROS" is not a prefix of "Rose" in spirit).
		var compactQuery = q.Compact;
		if (c.Compact.StartsWith(compactQuery, StringComparison.Ordinal) && UppercaseAgrees(q, c))
			result += c.Compact.Length == compactQuery.Length ? BonusExact : BonusPrefix;
		return result;
	}

	static bool UppercaseAgrees(Query q, Candidate c)
	{
		for (var i = 0; i < q.Original.Length; i++)
			if (char.IsUpper(q.Original[i]) && !char.IsUpper(c.CompactOriginal[i])) return false;
		return true;
	}

	static int CharScore(Query q, int i, Candidate c, int j)
	{
		var bonus = c.Bonus[j];
		if (bonus < 0 || c.Lower[j] != q.Lower[i]) return NoMatch;
		if (q.NeedsBoundary[i] && bonus == 0) return NoMatch;
		var s = CharMatch + bonus;
		var qc = q.Original[i];
		var cc = c.Text[j];
		if (qc == cc) s += char.IsUpper(qc) ? BonusUpperCase : BonusLowerCase;
		else if (char.IsUpper(qc)) s -= PenaltyCaseMismatch;
		return s;
	}
}
