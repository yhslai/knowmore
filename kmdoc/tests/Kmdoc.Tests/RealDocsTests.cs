using System.Diagnostics;
using Kmdoc.Core;
using Xunit.Abstractions;

namespace Kmdoc.Tests;

/// <summary>
/// Runs against the real repo config and docs on this machine. Each test is skipped (returns early)
/// when its source didn't load, so the suite still passes elsewhere.
/// </summary>
public class RealDocsTests(ITestOutputHelper output)
{
	static readonly Lazy<(DocIndex index, IReadOnlyList<SourceReport> reports)?> Built = new(() =>
	{
		var path = KmdocConfig.Locate();
		return path is null ? null : IndexBuilder.Build(KmdocConfig.Load(path));
	});

	DocIndex? IndexWith(string sourceId)
	{
		if (Built.Value is not { } b) return null;
		var r = b.reports.FirstOrDefault(r => r.SourceId == sourceId);
		if (r is null || r.Error != null || r.Entries == 0) { output.WriteLine($"{sourceId} not available: {r?.Error}"); return null; }
		return b.index;
	}

	static string First(DocIndex idx, string q) => idx.Search(q, 1).FirstOrDefault().Entry?.Name ?? "(none)";

	[Fact]
	public void Sdl()
	{
		if (IndexWith("sdl3") is not { } idx) return;
		Assert.Equal("SDL_Event", First(idx, "SDL_Ev"));
		Assert.Contains("SDL_Event", idx.Search("SDL.E", 5).Select(h => h.Entry.Name));
		var ev = idx.Search("\\sdl SDL_Event", 1)[0].Entry;
		Assert.Equal("struct", ev.Kind);
		Assert.Equal("https://wiki.libsdl.org/SDL3/SDL_Event", ev.Url);
		Assert.True(File.Exists(ev.LocalPath));
		Assert.All(idx.Search("\\sdl \\fn CreateWindow", 20), h => Assert.Equal("fn", h.Entry.Kind));
		Assert.NotEmpty(idx.Search("img load", 20));
		Assert.All(idx.Search("img load", 20), h => Assert.True(h.Entry.HasTag("sdl3_image")));
	}

	[Fact]
	public void Dotnet()
	{
		if (IndexWith("dotnet") is not { } idx) return;
		Assert.Equal("ReadOnlySpan<T>", First(idx, "ROS"));
		Assert.Equal("String.Split", First(idx, "String.Split"));
		Assert.Equal("String.Split", First(idx, "System.String.Split"));
		var span = idx.Search("cs ReadOnlySpan", 1)[0].Entry;
		Assert.Equal("https://learn.microsoft.com/dotnet/api/system.readonlyspan-1", span.Url);
		Assert.Equal("System", span.Detail);
		var nested = idx.Search("cs ReadOnlySpan.Enumerator", 1)[0].Entry;
		Assert.Equal("ReadOnlySpan<T>.Enumerator", nested.Name);
		Assert.Equal("https://learn.microsoft.com/dotnet/api/system.readonlyspan-1.enumerator", nested.Url);
	}

	[Fact]
	public void HoudiniFilters()
	{
		if (IndexWith("houdini") is not { } idx) return;
		var xform = idx.Search("hnode xform", 1)[0].Entry; // internal name finds the "Transform" node
		Assert.Equal("Transform", xform.Name);
		Assert.Equal("https://www.sidefx.com/docs/houdini22.0/nodes/sop/xform.html", xform.Url);
		Assert.Equal("http://127.0.0.1:48626/nodes/sop/xform.html", xform.Target());       // local help server by default
		Assert.Equal(xform.Url, xform.Target(online: true));                               // Ctrl+Enter

		// Current node versions rank above older ones with the same name.
		var copies = idx.Search("hnode copy to points", 5).Select(h => h.Entry).Where(e => e.Name.StartsWith("Copy to Points")).ToList();
		Assert.Equal("Copy to Points", copies[0].Name);
		Assert.EndsWith("nodes/sop/copytopoints.html", copies[0].Url);
		Assert.Contains(copies, e => e.Name == "Copy to Points (v1)" && e.HasTag("hold"));
		var lookat = idx.Search("hnode agentlookat", 3).Select(h => h.Entry).ToList();
		Assert.Equal("Agent Look At", lookat[0].Name);
		Assert.Contains("v3", lookat[0].Detail);
		Assert.Contains(lookat.Skip(1), e => e.Name.StartsWith("Agent Look At (v"));
		Assert.Contains(idx.Search("apex autorigcomponent", 5), h => h.Entry.Detail.Contains("older version"));
		Assert.All(idx.Search("hnode Render", 30), h => Assert.Equal("node", h.Entry.Kind));
		Assert.All(idx.Search("sop Render", 30), h => Assert.True(h.Entry.HasTag("sop")));
		Assert.All(idx.Search("hpy parm", 30), h => Assert.True(h.Entry.HasTag("hpy")));
		Assert.Contains(idx.Search("hpy createNode", 10), h => h.Entry.Name == "hou.Node.createNode"
			&& h.Entry.Url == "https://www.sidefx.com/docs/houdini22.0/hom/hou/Node.html#createNode");
		Assert.All(idx.Search("vex noise", 30), h => Assert.True(h.Entry.HasTag("vex")));
		Assert.Equal("noise", First(idx, "vex noise"));
		Assert.NotEmpty(idx.Search("apex", 5));
		Assert.All(idx.Search("apex add", 30), h => Assert.True(h.Entry.HasTag("apex")));
		Assert.Equal("ch", First(idx, "hscript ch"));
	}

	[Fact]
	public void PythonIsSeparateFromHoudiniPython()
	{
		if (IndexWith("python") is not { } idx) return;
		Assert.Equal("os.path.join", First(idx, "py os.path.join"));
		Assert.StartsWith("https://docs.python.org/3.14/library/os.path.html#os.path.join", idx.Search("py os.path.join", 1)[0].Entry.Url);
		Assert.All(idx.Search("py parm", 30), h => Assert.Equal("python", h.Entry.SourceId));
		if (IndexWith("houdini") is null) return;
		Assert.All(idx.Search("hpy join", 30), h => Assert.Equal("houdini", h.Entry.SourceId));
		Assert.Contains(idx.Search("houpy join", 50), h => h.Entry.SourceId == "python");
	}

	[Fact]
	public void Blender()
	{
		if (IndexWith("blender") is not { } idx) return;
		var hits = idx.Search("blender bpy.ops.mesh.extrude", 10);
		Assert.NotEmpty(hits);
		Assert.All(hits, h => Assert.Equal("blender", h.Entry.SourceId));
		var e = idx.Search("blender extrude to cursor", 1)[0].Entry;
		Assert.True(File.Exists(e.LocalPath), e.LocalPath);
		Assert.StartsWith("https://docs.blender.org/manual/en/4.5/", e.Url);
	}

	[Fact]
	public void Slang()
	{
		if (IndexWith("slang-core") is not { } idx) return;
		var loc = idx.Search("slang vk::location", 1)[0].Entry; // what F1 on [[vk::location(0)]] sends
		Assert.Equal("vk::location", loc.Name);
		Assert.Equal("attribute", loc.Kind);
		Assert.Equal("https://docs.shader-slang.org/en/latest/external/core-module-reference/attributes/vk_location.html", loc.Url);
		Assert.Equal("ConstantBuffer", First(idx, "slang ConstantBuffer").Split('<')[0]);
		if (IndexWith("slang-guide") is null) return;
		var section = idx.Search("sguide Shader Parameter Bindings", 1)[0].Entry;
		Assert.EndsWith("user-guide/09-targets.html#shader-parameter-bindings", section.Url);
	}

	[Fact]
	public void TypingIsFast()
	{
		if (Built.Value is not { } b) return;
		var idx = b.index;
		idx.Search("warmup");
		var worst = 0.0;
		foreach (var q in new[] { "SDL_Ev", "ROS", "String.Split", "hnode Render" })
			for (var n = 1; n <= q.Length; n++)
			{
				var sw = Stopwatch.StartNew();
				idx.Search(q[..n]);
				worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
			}
		output.WriteLine($"{idx.Count} entries, worst keystroke {worst:F1} ms (debug/JIT build)");
		Assert.True(worst < 100, $"worst keystroke {worst:F1} ms");
	}
}
