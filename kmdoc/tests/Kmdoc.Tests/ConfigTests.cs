using Kmdoc.Core;

namespace Kmdoc.Tests;

public class ConfigTests
{
	static string Temp(string content)
	{
		var p = Path.Combine(Path.GetTempPath(), $"kmdoc-test-{Guid.NewGuid():N}.json");
		File.WriteAllText(p, content);
		return p;
	}

	[Fact]
	public void SetBoolKeepsCommentsAndLayout()
	{
		var p = Temp("{\n  // hotkey\n  \"hotkey\": \"Ctrl+Alt+Space\",\n  // login\n  \"autostart\":  true,\n  \"sources\": []\n}\n");
		KmdocConfig.SetBool(p, "autostart", false);
		Assert.Equal("{\n  // hotkey\n  \"hotkey\": \"Ctrl+Alt+Space\",\n  // login\n  \"autostart\":  false,\n  \"sources\": []\n}\n", File.ReadAllText(p));
		Assert.False(KmdocConfig.Load(p).Autostart);
		KmdocConfig.SetBool(p, "autostart", true);
		Assert.True(KmdocConfig.Load(p).Autostart);
		File.Delete(p);
	}

	[Fact]
	public void SetBoolInsertsMissingKey()
	{
		var p = Temp("{\n  \"sources\": []\n}\n");
		KmdocConfig.SetBool(p, "autostart", true);
		Assert.True(KmdocConfig.Load(p).Autostart);
		File.Delete(p);
	}
}
