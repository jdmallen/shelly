using System.Text;

namespace JDMallen.Shelly.Tests.Fakes;

internal sealed class FakeConsoleIO : IConsoleIO
{
	public bool IsInteractive { get; set; } = true;

	public bool IsInputRedirected { get; set; }

	public bool IsOutputRedirected { get; set; }

	public bool IsErrorRedirected { get; set; }

	/// <summary>
	/// The rest of stdin, for <see cref="ReadInputAsync" />: the part that
	/// arrives at once.
	/// </summary>
	public string StdinRemainder { get; set; } = string.Empty;

	/// <summary>
	/// True: after <see cref="StdinRemainder" /> the pipe stays open and quiet
	/// (<c>tail -f</c>) until <see cref="ConfirmOnTerminal" /> is answered,
	/// then <see cref="StdinAfterAnswer" /> arrives and the input ends, or
	/// with <see cref="StdinStaysOpenAfterAnswer" />, goes quiet for good.
	/// </summary>
	public bool StdinStaysOpen { get; set; }

	public string StdinAfterAnswer { get; set; } = string.Empty;

	public bool StdinStaysOpenAfterAnswer { get; set; }

	/// <summary>
	/// Set: after <see cref="StdinRemainder" />, the pipe stays quiet this
	/// long, then sends <see cref="StdinAfterQuiet" /> and ends (a slow
	/// producer).
	/// </summary>
	public TimeSpan? StdinQuietFor { get; set; }

	public string StdinAfterQuiet { get; set; } = string.Empty;

	/// <summary>
	/// Set: stdin never ends, a little of this character at a time with a
	/// short pause before each (<c>tail -f</c> on a busy log).
	/// </summary>
	public char? StdinEndless { get; set; }

	private TaskCompletionSource? _stdinQuietUntilAnswer;

	private bool _stdinAnswered;

	public Queue<string?> ReadLines { get; } = new();

	public Queue<ConsoleKey> ReadKeys { get; } = new();

	public Queue<string?> ReadSecrets { get; } = new();

	public StringBuilder Output { get; } = new();

	public void Write(string text, ConsoleColor? color = null)
		=> Output.Append(text);

	public StringBuilder Errors { get; } = new();

	public void WriteLine(string text = "", ConsoleColor? color = null)
		=> Output.AppendLine(text);

	public void WriteError(string text) => Errors.AppendLine(text);

	public void WriteErrorInline(string text) => Errors.Append(text);

	public string? ReadLine()
		=> ReadLines.Count == 0 ? null : ReadLines.Dequeue();

	public async Task<int> ReadInputAsync(Memory<char> buffer)
	{
		if (StdinEndless is { } endless)
		{
			await Task.Delay(1);
			int chunk = Math.Min(buffer.Length, 1024);
			buffer.Span[..chunk].Fill(endless);

			return chunk;
		}

		if (StdinRemainder.Length == 0 && StdinStaysOpen)
		{
			if (_stdinAnswered)
			{
				// Quiet for good.
				await new TaskCompletionSource().Task;
			}

			_stdinQuietUntilAnswer ??= new TaskCompletionSource();
			await _stdinQuietUntilAnswer.Task;
			_stdinAnswered = true;
			StdinStaysOpen = StdinStaysOpenAfterAnswer;
			StdinRemainder = StdinAfterAnswer;
		}

		if (StdinRemainder.Length == 0 && StdinQuietFor is { } quiet)
		{
			StdinQuietFor = null;
			await Task.Delay(quiet);
			StdinRemainder = StdinAfterQuiet;
		}

		int count = Math.Min(buffer.Length, StdinRemainder.Length);
		StdinRemainder.AsSpan(0, count).CopyTo(buffer.Span);
		StdinRemainder = StdinRemainder[count..];

		return count;
	}

	/// <summary>Characters of stdin not read yet.</summary>
	public int UnreadStdin => StdinRemainder.Length;

	/// <summary>
	/// The terminal's answer to <see cref="ConfirmOnTerminal" />; null means
	/// there is no terminal.
	/// </summary>
	public bool? TerminalAnswer { get; set; }

	public List<string> TerminalMessages { get; } = [];

	/// <summary>
	/// Whether <see cref="WriteToTerminal" /> finds a terminal. Separate from
	/// <see cref="TerminalAnswer" />, whose null default means none.
	/// </summary>
	public bool HasTerminal { get; set; } = true;

	public List<string> TerminalNotices { get; } = [];

	public bool WriteToTerminal(string message)
	{
		if (HasTerminal)
		{
			TerminalNotices.Add(message);
		}

		return HasTerminal;
	}

	public bool? ConfirmOnTerminal(string message, string question)
	{
		TerminalMessages.Add(message);
		_stdinQuietUntilAnswer?.TrySetResult();

		return TerminalAnswer;
	}

	/// <summary>
	/// Runs before each <see cref="ReadKey" />, e.g. a Ctrl+C.
	/// </summary>
	public Action? BeforeReadKey { get; set; }

	public ConsoleKey ReadKey()
	{
		BeforeReadKey?.Invoke();

		return ReadKeys.Dequeue();
	}

	public string? ReadSecret()
		=> ReadSecrets.Count == 0 ? null : ReadSecrets.Dequeue();
}
