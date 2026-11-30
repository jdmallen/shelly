using System.Text;

namespace JDMallen.Shelly;

/// <summary>
/// Reads piped input in chunks, so shelly can stop at a size limit or when
/// the pipe goes quiet, and carry on later without losing anything.
/// </summary>
internal sealed class PipedInputReader(IConsoleIO io)
{
	internal enum Stop
	{
		/// <summary>
		/// The input ended; <see cref="Text" /> is all of it.
		/// </summary>
		End,

		/// <summary>More than the byte limit has been read.</summary>
		PastLimit,

		/// <summary>
		/// The input is still open, but went quiet or the time ran out.
		/// </summary>
		Idle,
	}

	private readonly StringBuilder _text = new();
	private readonly char[] _buffer = new char[16 * 1024];

	// An Encoder keeps the first half of a surrogate pair split across two
	// chunks, so the byte count stays exact.
	private readonly Encoder _utf8 = Encoding.UTF8.GetEncoder();

	// A read still waiting for data when an idle wait ran out; the next
	// ReadAsync awaits it instead of starting another.
	private Task<int>? _pending;

	/// <summary>What has been read so far.</summary>
	public string Text => _text.ToString();

	/// <summary>UTF-16 characters read so far.</summary>
	public int Length => _text.Length;

	/// <summary>UTF-8 bytes read so far.</summary>
	public long Bytes { get; private set; }

	/// <summary>
	/// Reads until the input ends or more than <paramref name="limitBytes" />
	/// have been read (null: no limit).
	/// </summary>
	public Task<Stop> ReadAsync(
		long? limitBytes,
		CancellationToken cancellationToken) =>
		ReadUntilAsync(limitBytes, null, cancellationToken);

	/// <summary>
	/// As <see cref="ReadAsync" />, but also stops (<see cref="Stop.Idle" />)
	/// once no data has arrived for <paramref name="idleWait" />, or
	/// <paramref name="totalWait" /> has passed: a pipe that never ends
	/// (<c>tail -f</c> on a busy log) may never go quiet either.
	/// </summary>
	public async Task<Stop> ReadBrieflyAsync(
		long? limitBytes,
		TimeSpan idleWait,
		TimeSpan totalWait,
		CancellationToken cancellationToken)
	{
		using var timeUp =
			CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeUp.CancelAfter(totalWait);
		try
		{
			return await ReadUntilAsync(limitBytes, idleWait, timeUp.Token);
		}
		catch (OperationCanceledException)
			when (!cancellationToken.IsCancellationRequested)
		{
			// The read in flight stays pending for the next call.
			return Stop.Idle;
		}
	}

	private async Task<Stop> ReadUntilAsync(
		long? limitBytes,
		TimeSpan? idleWait,
		CancellationToken cancellationToken)
	{
		while (true)
		{
			if (Bytes > limitBytes)
			{
				return Stop.PastLimit;
			}

			_pending ??= io.ReadInputAsync(_buffer);
			if (idleWait is { } wait && !_pending.IsCompleted)
			{
				Task idle = Task.Delay(wait, cancellationToken);
				if (await Task.WhenAny(_pending, idle) != _pending)
				{
					cancellationToken.ThrowIfCancellationRequested();

					return Stop.Idle;
				}
			}

			int read = await _pending.WaitAsync(cancellationToken);
			_pending = null;
			if (read == 0)
			{
				return Stop.End;
			}

			_text.Append(_buffer, 0, read);
			Bytes += _utf8.GetByteCount(_buffer.AsSpan(0, read), false);
		}
	}
}
