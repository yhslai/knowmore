using Kmdoc.Core;

namespace Kmdoc.Tests;

public class FilterTests
{
	static DocIndex Index() => new(
	[
		new Entry { Name = "Render", Kind = "node", SourceId = "hou", Tags = ["hou", "sop", "node"] },
		new Entry { Name = "Render", Kind = "node", SourceId = "hou", Tags = ["hou", "rop", "node"] },
		new Entry { Name = "hou.RopNode.render", Kind = "method", SourceId = "hou", Tags = ["hou", "hom", "method"] },
		new Entry { Name = "SDL_RenderPresent", Kind = "fn", SourceId = "sdl3", Tags = ["sdl", "c", "fn"] },
		new Entry { Name = "SDL_Renderer", Kind = "struct", SourceId = "sdl3", Tags = ["sdl", "c", "struct"] },
	], new Dictionary<string, string[]> { ["cs"] = ["dotnet"], ["houdini"] = ["hou"], ["node"] = ["sop", "rop"] });

	[Theory]
	[InlineData("hou Render", new[] { "hou" }, "Render")]
	[InlineData("sop Render", new[] { "sop" }, "Render")]
	[InlineData("Render \\sop", new[] { "sop" }, "Render")]
	[InlineData("\\sop Render", new[] { "sop" }, "Render")]
	[InlineData("hou sop Render", new[] { "hou", "sop" }, "Render")]
	[InlineData("sop ", new[] { "sop" }, "")]
	[InlineData("sop", new string[0], "sop")]           // still typing: not a filter yet
	[InlineData("hou.Node", new string[0], "hou.Node")]  // no space: plain text
	[InlineData("Render sop", new string[0], "Render sop")] // only leading words become filters
	public void Parse(string input, string[] filters, string text)
	{
		var p = Index().Parse(input);
		Assert.Equal(filters, p.Filters);
		Assert.Equal(text, p.Text);
		Assert.Empty(p.UnknownFilters);
	}

	[Fact]
	public void UnknownBackslashFilterIsReportedAndMatchesNothing()
	{
		var idx = Index();
		var p = idx.Parse("Render \\nope");
		Assert.Equal(["nope"], p.UnknownFilters);
		Assert.Empty(idx.Search(p));
	}

	[Fact]
	public void UnknownLeadingWordIsText()
	{
		var p = Index().Parse("nope Render");
		Assert.Empty(p.Filters);
		Assert.Equal("nope Render", p.Text);
	}

	[Fact]
	public void FilterRestrictsResults()
	{
		var idx = Index();
		Assert.Equal(3, idx.Search("hou Render").Count);
		var sop = idx.Search("sop Render");
		Assert.Single(sop);
		Assert.True(sop[0].Entry.HasTag("sop"));
		Assert.Equal(2, idx.Search("sdl Render").Count);
		Assert.Equal(2, idx.Search("Render \\sdl").Count);
	}

	[Fact]
	public void AliasExpandsToAnyOfItsTags()
	{
		var idx = Index();
		Assert.Equal(3, idx.Search("houdini Render").Count);
		Assert.Equal(2, idx.Search("node Render").Count);   // sop or rop
		Assert.Empty(idx.Search("cs Render"));
	}

	[Fact]
	public void FiltersCombineWithAnd()
	{
		Assert.Single(Index().Search("sdl struct Render"));
	}

	[Fact]
	public void TopKWithManyTiesMatchesFullSort()
	{
		var rnd = new Random(42);
		var entries = Enumerable.Range(0, 5000).Select(i => new Entry
		{
			Name = new string((char)('a' + rnd.Next(26)), 1 + rnd.Next(30)) + i,
			Kind = "x",
			SourceId = "t",
			Tags = ["t"],
			Boost = rnd.Next(3),
		}).ToList();
		var idx = new DocIndex(entries);
		foreach (var query in new[] { "\\t", "\\t a", "\\t 1" })
		{
			var top = idx.Search(query, 50);
			var expected = entries
				.Select(e => (e, s: FuzzyMatcher.Score(new FuzzyMatcher.Query(idx.Parse(query).Text), new FuzzyMatcher.Candidate(e.Name))))
				.Where(x => x.s != FuzzyMatcher.NoMatch)
				.Select(x => new SearchHit(x.e, x.s + x.e.Boost))
				.ToList();
			expected.Sort(DocIndex.Compare);
			Assert.Equal(expected.Take(50).Select(h => h.Entry.Name), top.Select(h => h.Entry.Name));
		}
	}

	[Fact]
	public void IncrementalNarrowingMatchesFreshSearch()
	{
		var rnd = new Random(7);
		var words = new[] { "Read", "Only", "Span", "Event", "Poll", "SDL", "Create", "Window", "node", "parm" };
		var entries = Enumerable.Range(0, 3000).Select(i => new Entry
		{
			Name = string.Join(rnd.Next(2) == 0 ? "_" : "", Enumerable.Range(0, 1 + rnd.Next(4)).Select(_ => words[rnd.Next(words.Length)])) + i,
			Kind = "x",
			SourceId = "t",
			Tags = ["t"],
		}).ToList();
		var typed = new DocIndex(entries);
		foreach (var q in new[] { "ROS", "SDL.E", "createwin", "node.p" })
			for (var n = 1; n <= q.Length; n++)
			{
				var incremental = typed.Search(q[..n], 30).Select(h => h.Entry.Name).ToList();
				var fresh = new DocIndex(entries).Search(q[..n], 30).Select(h => h.Entry.Name).ToList();
				Assert.Equal(fresh, incremental);
			}
	}

	[Fact]
	public void FilterOnlyListsEverythingInIt()
	{
		Assert.Equal(2, Index().Search("\\sdl").Count);
	}
}
