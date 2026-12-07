using System.Text.RegularExpressions;
using Kmdoc.Core;

namespace Kmdoc.Tests;

public class GuesserTests
{
	const string Code = "#include <SDL3/SDL.h>\n\nint main() {\n    SDL_Event ev;\n    node = hou.node(\"/obj\").parm(\"tx\");\n    std::vector<int> v;\n}\n";

	[Theory]
	[InlineData(4, 5, "SDL_Event")]   // start of word
	[InlineData(4, 10, "SDL_Event")]  // middle
	[InlineData(4, 14, "SDL_Event")]  // just after the word
	[InlineData(5, 18, "hou.node")]   // on "node" after "hou."
	[InlineData(5, 14, "hou")]        // on "hou": does not extend right
	[InlineData(6, 11, "std::vector")]
	[InlineData(2, 1, "")]            // empty line
	[InlineData(99, 1, "")]
	public void IdentifierAt(int row, int col, string expected) => Assert.Equal(expected, Guesser.IdentifierAt(Code, row, col));

	[Fact]
	public void FiltersFromExtensionAndContent()
	{
		var config = new KmdocConfig
		{
			Guess =
			[
				new GuessRule { Extensions = [".c", ".cpp"], Contains = new Regex("#include\\s*<SDL3"), Filters = ["sdl"] },
				new GuessRule { Extensions = [".cs"], Filters = ["cs"] },
			],
		};
		Assert.Equal(["sdl"], Guesser.GuessFilters(config, "main.cpp", Code));
		Assert.Empty(Guesser.GuessFilters(config, "main.cpp", "int main(){}"));
		Assert.Equal(["cs"], Guesser.GuessFilters(config, "Foo.CS", ""));
		Assert.Empty(Guesser.GuessFilters(config, "foo.py", ""));
	}

	[Fact]
	public void SelectionWins()
	{
		var g = Guesser.FromFile(new KmdocConfig(), null, 1, 1, "  ReadOnlySpan ");
		Assert.Equal("ReadOnlySpan", g.Text);
	}
}
