using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Kmdoc;

/// <summary>
/// Client/daemon protocol: one JSON object per connection, one line back.
/// Request: <c>{"cmd":"show"|"guess"|"reload"|"quit", "text":..., "file":..., "row":n, "col":n, "selection":...}</c>.
/// </summary>
internal static class Ipc
{
	public static readonly string PipeName = "kmdoc-" + Environment.UserName;

	public sealed record Request(string Cmd, string? Text, string? File, int Row, int Col, string? Selection);

	public static byte[] Encode(Request r)
	{
		using var ms = new MemoryStream();
		using (var w = new Utf8JsonWriter(ms))
		{
			w.WriteStartObject();
			w.WriteString("cmd", r.Cmd);
			if (r.Text != null) w.WriteString("text", r.Text);
			if (r.File != null) w.WriteString("file", r.File);
			if (r.Row > 0) w.WriteNumber("row", r.Row);
			if (r.Col > 0) w.WriteNumber("col", r.Col);
			if (r.Selection != null) w.WriteString("selection", r.Selection);
			w.WriteEndObject();
		}
		ms.WriteByte((byte)'\n');
		return ms.ToArray();
	}

	public static Request Decode(string line)
	{
		using var doc = JsonDocument.Parse(line);
		var e = doc.RootElement;
		string? S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
		int I(string n) => e.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;
		return new Request(S("cmd") ?? "show", S("text"), S("file"), I("row"), I("col"), S("selection"));
	}

	/// <summary>Sends a request. Returns false when no daemon is listening.</summary>
	public static bool TrySend(Request r, int connectTimeoutMs)
	{
		try
		{
			using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
			pipe.Connect(connectTimeoutMs);
			pipe.Write(Encode(r));
			pipe.Flush();
			// Wait for the ack so the daemon handles the request while our foreground grant is still valid.
			var buf = new byte[64];
			_ = pipe.ReadAsync(buf).AsTask().Wait(3000);
			return true;
		}
		catch (TimeoutException) { return false; }
		catch (IOException) { return false; }
		catch (InvalidOperationException) { return false; }
	}

	/// <summary>Daemon side: accepts connections forever, handing each request to <paramref name="handle"/>.</summary>
	public static async Task ServeAsync(Func<Request, Task> handle, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			NamedPipeServerStream server;
			try
			{
				server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
					PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
				await server.WaitForConnectionAsync(ct);
			}
			catch (OperationCanceledException) { break; }
			catch (Exception ex) { Log.Write("pipe error: " + ex.Message); await Task.Delay(100, ct).ConfigureAwait(false); continue; }

			// Serve this client concurrently so the next one can connect right away.
			_ = ServeOneAsync(server, handle, ct);
		}
	}

	static async Task ServeOneAsync(NamedPipeServerStream server, Func<Request, Task> handle, CancellationToken ct)
	{
		await using var _ = server;
		try
		{
			var line = await ReadLineAsync(server, ct);
			if (line != null)
			{
				try { await handle(Decode(line)); }
				catch (Exception ex) { Log.Write("request failed: " + ex); }
			}
			await server.WriteAsync("ok\n"u8.ToArray(), ct);
			await server.FlushAsync(ct);
		}
		catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
	}

	static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
	{
		var bytes = new List<byte>(256);
		var buf = new byte[256];
		while (bytes.Count < 1024 * 1024)
		{
			var n = await s.ReadAsync(buf, ct);
			if (n == 0) break;
			for (var i = 0; i < n; i++)
			{
				if (buf[i] == '\n') return Encoding.UTF8.GetString(bytes.ToArray());
				bytes.Add(buf[i]);
			}
		}
		return bytes.Count > 0 ? Encoding.UTF8.GetString(bytes.ToArray()) : null;
	}
}
