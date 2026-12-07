using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Kmdoc.Core;

namespace Kmdoc;

/// <summary>
/// The popup: filter chips + query box + live results. Built in code (no XAML) to stay AOT-simple.
/// Created once and hidden/shown, so opening it costs nothing.
/// </summary>
internal sealed partial class SearchWindow : Window
{
	const int ResultLimit = 100;

	readonly TextBox _input;
	readonly WrapPanel _chipsPanel;
	readonly ListBox _list;
	readonly TextBlock _status;
	IReadOnlyList<SearchHit> _results = [];
	readonly List<string> _chips = [];

	DocIndex? _index;
	string? _indexError;
	string _baseStatus = "";
	int _searchVersion;
	long _shownAt;

	static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#1E1F22"));
	static readonly IBrush BorderBrushColor = new SolidColorBrush(Color.Parse("#3C3F45"));
	static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#8B8F98"));
	static readonly IBrush KindBrush = new SolidColorBrush(Color.Parse("#2EC4B6"));
	static readonly IBrush ChipBg = new SolidColorBrush(Color.Parse("#2B4F4C"));
	static readonly IBrush ChipBad = new SolidColorBrush(Color.Parse("#6B2B2B"));

	public SearchWindow()
	{
		Title = "kmdoc";
		Width = 780;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		ShowInTaskbar = false;
		Topmost = true;
		WindowDecorations = Avalonia.Controls.WindowDecorations.None;
		Background = Brushes.Transparent;
		TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

		_chipsPanel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
		_input = new TextBox
		{
			FontSize = 20,
			PlaceholderText = "Search docs…   (\\filter, e.g. \\sdl \\fn)",
			BorderThickness = new Thickness(0),
			Background = Brushes.Transparent,
			Padding = new Thickness(6, 6),
			VerticalContentAlignment = VerticalAlignment.Center,
		};
		// Keep the box flat in every state (Fluent paints a dark fill + accent border on focus/hover).
		foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
			"TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
			_input.Resources[key] = Brushes.Transparent;
		_input.TextChanged += (_, _) => OnTextChanged();
		_input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);

		var inputRow = new DockPanel();
		DockPanel.SetDock(_chipsPanel, Dock.Left);
		inputRow.Children.Add(_chipsPanel);
		inputRow.Children.Add(_input);

		_list = new ListBox
		{
			MaxHeight = 460,
			Background = Brushes.Transparent,
			ItemTemplate = new FuncDataTemplate<SearchHit>((hit, _) => BuildRow(hit), supportsRecycling: false),
		};
		_list.Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>())
		{
			Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(10, 5)), new Avalonia.Styling.Setter(ListBoxItem.MinHeightProperty, 0.0) },
		});
		_list.DoubleTapped += (_, _) => OpenSelected(online: false);

		_status = new TextBlock { Foreground = Dim, FontSize = 12, Margin = new Thickness(8, 4, 8, 2) };

		var root = new DockPanel();
		DockPanel.SetDock(inputRow, Dock.Top);
		DockPanel.SetDock(_status, Dock.Bottom);
		root.Children.Add(inputRow);
		root.Children.Add(_status);
		root.Children.Add(_list);

		Content = new Border
		{
			Background = Bg,
			BorderBrush = BorderBrushColor,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(10),
			Padding = new Thickness(8),
			Child = root,
		};

		Deactivated += (_, _) =>
		{
			// Ignore the focus flicker right after showing.
			if (Stopwatch.GetElapsedTime(_shownAt).TotalMilliseconds > 300) Hide();
		};
		SetStatus("Loading…");
	}

	Control BuildRow(SearchHit hit)
	{
		if (hit.Entry is null) return new TextBlock();
		var e = hit.Entry;
		var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
		var name = new TextBlock { Text = e.Name, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
		var detail = new TextBlock { Text = e.Detail, Foreground = Dim, FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
		var kind = new TextBlock
		{
			Text = e.Kind, Foreground = KindBrush, FontSize = 12, Margin = new Thickness(12, 0, 0, 0), MinWidth = 64,
			TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
			Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent,
		};
		ToolTip.SetTip(kind, $"Filter by kind: \\{e.Kind}");
		// Click the kind to narrow the list to that kind (same as typing \kind).
		kind.PointerPressed += (_, args) => { args.Handled = true; AddChip(e.Kind); };
		Grid.SetColumn(detail, 1);
		Grid.SetColumn(kind, 2);
		grid.Children.Add(name);
		grid.Children.Add(detail);
		grid.Children.Add(kind);
		return grid;
	}

	// ---------------------------------------------------------------- show / hide

	public void Toggle()
	{
		Log.Write($"hotkey: visible={IsVisible} active={IsActive}");
		if (IsVisible && IsActive) Hide();
		else ShowSearch([], "", selectAll: false); // always a fresh, empty box
	}

	/// <param name="text">Query to put in the box; null keeps the previous query.</param>
	public void ShowSearch(IReadOnlyList<string> filters, string? text, bool selectAll)
	{
		if (text != null)
		{
			_chips.Clear();
			_chips.AddRange(filters.Distinct());
			RenderChips();
			_input.Text = text;
		}
		_shownAt = Stopwatch.GetTimestamp();
		PlaceOnCursorScreen();
		Show();
		PlaceOnCursorScreen();
		Activate();
		var how = Win32.ForceForeground(TryGetPlatformHandle()?.Handle ?? 0);
		Log.Write("show: foreground " + how);
		_input.Focus();
		if (selectAll) _input.SelectAll();
		else _input.CaretIndex = _input.Text?.Length ?? 0;
		RunSearch();
	}

	void PlaceOnCursorScreen()
	{
		Win32.GetCursorPos(out var p);
		var screen = Screens.ScreenFromPoint(new PixelPoint(p.X, p.Y)) ?? Screens.Primary;
		if (screen is null) return;
		var area = screen.WorkingArea;
		var width = (int)((Bounds.Width > 0 ? Bounds.Width : Width) * screen.Scaling);
		Position = new PixelPoint(area.X + (area.Width - width) / 2, area.Y + area.Height / 5);
	}

	// ---------------------------------------------------------------- index / status

	public void SetIndex(DocIndex index, string? error)
	{
		_index = index;
		_indexError = error;
		SetStatus($"{index.Count:N0} entries" + (error is null ? "" : $"  ⚠ {error}"));
		if (IsVisible) RunSearch();
	}

	public void SetStatus(string text)
	{
		_baseStatus = text;
		_status.Text = text;
	}

	// ---------------------------------------------------------------- input

	[GeneratedRegex(@"^\\?(\S+)\s")]
	private static partial Regex LeadingWord();

	[GeneratedRegex(@"(^|\s)\\(\S+)\s")]
	private static partial Regex BackslashFilter();

	bool _rewriting;

	void OnTextChanged()
	{
		if (_rewriting) return;
		PromoteChips();
		RunSearch();
	}

	/// <summary>
	/// Turns finished filter words into chips: a known word at the start followed by a space
	/// ("sop ") or "\name " anywhere. Unfinished ones ("Render \sop") still filter via the parser.
	/// </summary>
	void PromoteChips()
	{
		if (_index is null) return;
		var text = _input.Text ?? "";
		var changed = false;
		while (true)
		{
			var m = LeadingWord().Match(text);
			if (!m.Success) break;
			var name = m.Groups[1].Value.ToLowerInvariant();
			var backslash = text.StartsWith('\\');
			if (!_index.IsKnownFilter(name) && !backslash) break;
			if (!_index.IsKnownFilter(name) && backslash) break; // keep unknown "\foo" visible as text
			_chips.Add(name);
			text = text[m.Length..];
			changed = true;
		}
		foreach (Match m in BackslashFilter().Matches(text))
		{
			var name = m.Groups[2].Value.ToLowerInvariant();
			if (!_index.IsKnownFilter(name)) continue;
			_chips.Add(name);
			text = text.Replace(m.Value, m.Groups[1].Value, StringComparison.Ordinal);
			changed = true;
		}
		if (!changed) return;

		var distinct = _chips.Distinct().ToList();
		_chips.Clear();
		_chips.AddRange(distinct);
		RenderChips();
		_rewriting = true;
		_input.Text = text;
		_input.CaretIndex = text.Length;
		_rewriting = false;
	}

	void RenderChips()
	{
		_chipsPanel.Children.Clear();
		foreach (var chip in _chips)
		{
			var known = _index?.IsKnownFilter(chip) ?? true;
			_chipsPanel.Children.Add(new Border
			{
				Background = known ? ChipBg : ChipBad,
				CornerRadius = new CornerRadius(4),
				Padding = new Thickness(6, 2),
				Margin = new Thickness(2, 0, 4, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Child = new TextBlock { Text = chip, FontSize = 14 },
			});
		}
	}

	void OnInputKeyDown(object? sender, KeyEventArgs e)
	{
		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		switch (e.Key)
		{
			case Key.Escape:
				Hide();
				e.Handled = true;
				break;
			case Key.Enter:
				OpenSelected(online: ctrl);
				e.Handled = true;
				break;
			case Key.Down:
				MoveSelection(+1);
				e.Handled = true;
				break;
			case Key.Up:
				MoveSelection(-1);
				e.Handled = true;
				break;
			case Key.PageDown:
				MoveSelection(+10);
				e.Handled = true;
				break;
			case Key.PageUp:
				MoveSelection(-10);
				e.Handled = true;
				break;
			case Key.N when ctrl:
				MoveSelection(+1);
				e.Handled = true;
				break;
			case Key.P when ctrl:
				MoveSelection(-1);
				e.Handled = true;
				break;
			case Key.Tab:
				CompleteFilter();
				e.Handled = true; // never move focus out of the box
				break;
			case Key.Back when _chips.Count > 0 && _input.CaretIndex == 0 && _input.SelectionStart == _input.SelectionEnd:
				_chips.RemoveAt(_chips.Count - 1);
				RenderChips();
				RunSearch();
				e.Handled = true;
				break;
		}
	}

	void AddChip(string filter)
	{
		if (!_chips.Contains(filter)) _chips.Add(filter);
		RenderChips();
		RunSearch();
		_input.Focus();
	}

	[GeneratedRegex(@"(?:^|\s)\\(\S*)$")]
	private static partial Regex PartialFilterRegex();

	/// <summary>A "\gu" being typed at the end of the box: (prefix, start index of the backslash).</summary>
	static (string prefix, int start)? PartialFilter(string text)
	{
		var m = PartialFilterRegex().Match(text);
		return m.Success ? (m.Groups[1].Value.ToLowerInvariant(), m.Groups[1].Index - 1) : null;
	}

	/// <summary>Filter names for a partial "\gu": prefix matches first, then names containing it.</summary>
	List<string> FilterSuggestions(string prefix)
	{
		if (_index is null) return [];
		var names = _index.FilterNames.ToList();
		return names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
			.Concat(names.Where(n => !n.StartsWith(prefix, StringComparison.Ordinal) && n.Contains(prefix, StringComparison.Ordinal)))
			.ToList();
	}

	/// <summary>Tab: complete the partial "\gu" to the first suggestion and turn it into a chip.</summary>
	bool CompleteFilter()
	{
		var text = _input.Text ?? "";
		if (PartialFilter(text) is not { } partial) return false;
		var first = FilterSuggestions(partial.prefix).FirstOrDefault();
		if (first is null) return false;
		_input.Text = text[..partial.start] + "\\" + first + " "; // PromoteChips turns it into a chip
		_input.CaretIndex = _input.Text.Length;
		return true;
	}

	void MoveSelection(int delta)
	{
		if (_results.Count == 0) return;
		var i = Math.Clamp((_list.SelectedIndex < 0 ? 0 : _list.SelectedIndex) + delta, 0, _results.Count - 1);
		_list.SelectedIndex = i;
		_list.ScrollIntoView(i);
	}

	// ---------------------------------------------------------------- search

	void RunSearch()
	{
		var version = ++_searchVersion;
		var index = _index;
		var text = _input.Text ?? "";
		if (index is null) return;
		if (_chips.Count == 0 && string.IsNullOrWhiteSpace(text))
		{
			SetResults([]);
			_status.Text = _baseStatus;
			return;
		}

		// A filter still being typed ("rigging \gu") isn't applied yet; suggest completions instead.
		var partial = PartialFilter(text);
		string? suggestion = null;
		if (partial is { } p)
		{
			var names = FilterSuggestions(p.prefix);
			suggestion = names.Count == 0
				? $"No filter starting with \\{p.prefix}"
				: $"Filters: {string.Join("  ", names.Take(12).Select(n => "\\" + n))}{(names.Count > 12 ? "  …" : "")}   (Tab completes)";
			text = text[..p.start];
		}

		var query = string.Join(' ', _chips.Select(c => "\\" + c)) + " " + text;
		Task.Run(() =>
		{
			if (version != _searchVersion) return; // superseded before it started (fast typing)
			var sw = Stopwatch.StartNew();
			var parsed = index.Parse(query);
			var hits = index.Search(parsed, ResultLimit);
			var ms = sw.Elapsed.TotalMilliseconds;
			Dispatcher.UIThread.Post(() =>
			{
				if (version != _searchVersion) return;
				SetResults(hits);
				_status.Text = suggestion ?? (parsed.UnknownFilters.Count > 0
					? "Unknown filter: " + string.Join(", ", parsed.UnknownFilters.Select(f => "\\" + f))
					: $"{hits.Count}{(hits.Count == ResultLimit ? "+" : "")} matches · {ms:F1} ms · Enter open · Ctrl+Enter online · click a kind to filter");
			});
		});
	}

	/// <summary>Swaps the whole list in one go (one reset instead of a notification per row).</summary>
	void SetResults(IReadOnlyList<SearchHit> hits)
	{
		_results = hits;
		_list.ItemsSource = hits;
		if (hits.Count > 0)
		{
			_list.SelectedIndex = 0;
			_list.ScrollIntoView(0);
		}
	}

	/// <summary>Opens an entry (set by the app: it knows about local help servers). Defaults to the shell.</summary>
	public Func<Entry, bool, Task>? Opener { get; set; }

	async void OpenSelected(bool online)
	{
		var hit = _list.SelectedItem is SearchHit h ? h : _results.FirstOrDefault();
		if (hit.Entry is null) return;
		var open = Opener?.Invoke(hit.Entry, online) ?? OpenInShell(hit.Entry.Target(online));
		// Usually instant. If a local help server has to boot first, say so instead of vanishing.
		if (await Task.WhenAny(open, Task.Delay(150)) != open)
		{
			_status.Text = "Starting local help server… (Ctrl+Enter opens the online page)";
			await open;
		}
		Hide();
	}

	public static Task OpenInShell(string? target)
	{
		if (target is null) return Task.CompletedTask;
		try
		{
			Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
		}
		catch (Exception ex)
		{
			Log.Write($"open failed: {target}: {ex.Message}");
		}
		return Task.CompletedTask;
	}
}
