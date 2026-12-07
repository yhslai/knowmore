using Kmdoc.Core;

namespace Kmdoc.Tests;

public class MatcherTests
{
	static readonly string[] Names =
	[
		"SDL_Event", "SDL_EventType", "SDL_EVENT_QUIT", "SDL_EVENT_FIRST", "SDL_PollEvent", "SDL_PushEvent",
		"SDL_EventFilter", "SDL_CommonEvent", "SDL_KeyboardEvent", "SDL_Init", "SDL_CreateWindow",
		"SDL_CreateWindowAndRenderer", "SDL_Window", "SDL_WindowFlags", "SDL_RenderPresent", "SDL_Renderer",
		"ReadOnlySpan", "ReadOnlyMemory", "Rose", "ReadOnlySequence", "RuntimeOptions", "Roslyn",
		"hou.Node", "hou.Node.parm", "hou.NodeType", "hou.node", "hou.OpNode",
		"HTTPServer", "HttpClient",
	];

	static DocIndex Index() => new(Names.Select(n => new Entry { Name = n, Kind = "x", SourceId = "t", Tags = ["t"] }));

	static string[] Top(string query, int n = 3) => Index().Search(query, n).Select(h => h.Entry.Name).ToArray();

	[Theory]
	[InlineData("SDL_Ev", "SDL_Event")]
	[InlineData("SDL_Event", "SDL_Event")]
	[InlineData("ROS", "ReadOnlySpan")]
	[InlineData("ROM", "ReadOnlyMemory")]
	[InlineData("SDL.CW", "SDL_CreateWindow")]
	[InlineData("sdl createwin", "SDL_CreateWindow")]
	[InlineData("SDL_EVENT_Q", "SDL_EVENT_QUIT")]
	[InlineData("hou.node", "hou.node")]
	[InlineData("hou.Node", "hou.Node")]
	[InlineData("hou.Node.p", "hou.Node.parm")]
	[InlineData("node.parm", "hou.Node.parm")]
	[InlineData("HServer", "HTTPServer")]
	[InlineData("pollev", "SDL_PollEvent")]
	public void FirstMatch(string query, string expected) => Assert.Equal(expected, Top(query, 1).FirstOrDefault());

	[Fact]
	public void SeparatorQueryListsEventFamily()
	{
		var top = Top("SDL.E", 4);
		Assert.Contains("SDL_Event", top);
		Assert.Contains("SDL_EventType", top);
	}

	[Theory]
	[InlineData("SDL.E", "SDL_Init")]         // 'E' must start a word
	[InlineData("SDL.vent", "SDL_Event")]     // 'v' isn't a word start
	[InlineData("xyz", "SDL_Event")]
	public void DoesNotMatch(string query, string name) => Assert.DoesNotContain(name, Top(query, 100));

	[Fact]
	public void SeparatorMatchesAnySeparatorOrCamelHump()
	{
		var q = new FuzzyMatcher.Query("read.only");
		Assert.NotEqual(FuzzyMatcher.NoMatch, FuzzyMatcher.Score(q, new FuzzyMatcher.Candidate("ReadOnlySpan")));
		Assert.NotEqual(FuzzyMatcher.NoMatch, FuzzyMatcher.Score(q, new FuzzyMatcher.Candidate("read_only")));
		Assert.Equal(FuzzyMatcher.NoMatch, FuzzyMatcher.Score(q, new FuzzyMatcher.Candidate("readonly")));
	}

	[Fact]
	public void DirectWordStartsBeatCamelHumpsAfterSeparator()
	{
		var top = Top("SDL.E", 10).ToList();
		Assert.True(top.IndexOf("SDL_Event") < top.IndexOf("SDL_PollEvent"));
	}

	[Theory]
	[InlineData("pan", "ReadOnlySpan")]   // plain substring search still works
	[InlineData("vent", "SDL_Event")]
	[InlineData("ros", "ReadOnlySpan")]
	public void WeakButIntendedMatchesStayVisible(string query, string name) => Assert.Contains(name, Top(query, 100));

	[Fact]
	public void LowercaseQueryStillFindsAbbreviation() => Assert.Contains("ReadOnlySpan", Top("ros", 5));

	[Fact]
	public void LettersScatteredThroughWordsAreNotShown()
	{
		var idx = new DocIndex(new[] { "Rigging approaches", "Facial Rigging", "hou.GeometryViewportSettings.originGnomonSize", "hou.GeometryViewportSettings.getUseDenoising" }
			.Select(n => new Entry { Name = n, Kind = "x", SourceId = "t", Tags = ["t"] }));
		Assert.Equal(["Rigging approaches", "Facial Rigging"], idx.Search("rigging").Select(h => h.Entry.Name));
	}

	[Fact]
	public void ExactBeatsLongerPrefix()
	{
		var top = Top("SDL_Window", 2);
		Assert.Equal(["SDL_Window", "SDL_WindowFlags"], top);
	}
}
