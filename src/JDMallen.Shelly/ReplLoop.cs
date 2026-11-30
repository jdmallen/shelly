namespace JDMallen.Shelly;

internal sealed class ReplLoop
{
	private readonly IChatProvider _provider;
	private readonly IConsoleIO _io;
	private readonly IClipboard _clipboard;
	private readonly bool _editEnabled;
	private readonly bool _clipboardEnabled;
	private readonly bool _showTokenUsage;
	private readonly PipedInputConfig _pipedInput;
	private readonly ShellContext _context;

	internal ReplLoop(
		IChatProvider provider,
		IConsoleIO io,
		IClipboard clipboard,
		bool editEnabled = false,
		ShellContext? context = null,
		bool showTokenUsage = true,
		PipedInputConfig? pipedInput = null)
	{
		_provider = provider;
		_context = context ?? ShellContext.Detect();
		_io = io;
		_clipboard = clipboard;
		_editEnabled = editEnabled;
		_clipboardEnabled = clipboard.IsAvailable;
		_showTokenUsage = showTokenUsage;
		_pipedInput = pipedInput ?? new PipedInputConfig();
	}

	public ReplLoop(
		IChatProvider provider,
		IConsoleIO io,
		ShellContext context,
		bool showTokenUsage = true,
		PipedInputConfig? pipedInput = null)
		: this(
			provider,
			io,
			new SystemClipboard(),
			EditHandoff.IsEnabled,
			context,
			showTokenUsage,
			pipedInput)
	{
	}

	/// <summary>
	/// Token usage of every model request this loop has made so far.
	/// </summary>
	public TokenUsageTally SessionUsage { get; } = new();

	// Ctrl+C records SessionUsage from another thread.
	private readonly Lock _usageLock = new();

	/// <summary>
	/// Passes <see cref="SessionUsage" /> to <paramref name="read" /> while no
	/// request's usage is being added to it.
	/// </summary>
	public void ReadUsage(Action<TokenUsageTally> read)
	{
		lock (_usageLock)
		{
			read(SessionUsage);
		}
	}

	private void AddUsage(TokenUsage? usage)
	{
		lock (_usageLock)
		{
			SessionUsage.Add(usage);
		}
	}

	public async Task<ReplResult> RunAsync(
		string? initialPrompt,
		CancellationToken cancellationToken = default)
	{
		string? prompt = initialPrompt;
		if (!string.IsNullOrWhiteSpace(prompt) && _io.IsInputRedirected)
		{
			// The request came as arguments, so piped input is context for it
			// (cat error.log | shelly "fix this"), within the same limits.
			string? pipedInput =
				await ReadPipedInputAsync(true, cancellationToken);
			if (pipedInput is null)
			{
				return new ReplResult.Failed();
			}

			if (!string.IsNullOrWhiteSpace(pipedInput))
			{
				prompt = Prompts.WithPipedInput(prompt, pipedInput.Trim());
			}
		}

		while (true)
		{
			// Piped input gets only the command on stdout, so it composes with
			// other tools: no progress line, no menu.
			bool interactive = _io.IsInteractive;
			if (string.IsNullOrWhiteSpace(prompt))
			{
				if (interactive)
				{
					_io.Write($"{Strings.WhatToDo} ", ConsoleColor.Cyan);
				}
				else if (!_io.IsInputRedirected)
				{
					// Only stdout is captured (x=$(shelly)): someone is
					// typing, so ask on stderr, out of the captured output.
					_io.WriteErrorInline($"{Strings.WhatToDo} ");
				}

				string? line;
				if (_io.IsInputRedirected)
				{
					// Piped input is read whole: a prompt may span several
					// lines. Null means refused or declined, already said.
					line = await ReadPipedInputAsync(false, cancellationToken);
					if (line is null)
					{
						return new ReplResult.Failed();
					}
				}
				else
				{
					line = _io.ReadLine();
				}

				if (string.IsNullOrWhiteSpace(line))
				{
					return new ReplResult.Quit();
				}

				prompt = line.Trim();
			}

			if (interactive)
			{
				_io.WriteLine(Strings.Thinking, ConsoleColor.Cyan);
			}

			string suggestion;
			try
			{
				ChatReply reply = await _provider.GetSuggestionAsync(
					prompt,
					_context,
					cancellationToken);
				AddUsage(reply.Usage);
				if (reply.Truncated)
				{
					return Fail(Strings.ResponseTruncated, interactive);
				}

				suggestion = reply.Text;
			}
			catch (Exception ex)
			{
				return Fail(Strings.Error(ex.Message), interactive);
			}

			if (string.IsNullOrWhiteSpace(suggestion))
			{
				return Fail(Strings.NoSuggestion, interactive);
			}

			if (!interactive)
			{
				// Captured output is data and stays exact; on a terminal
				// (only stdin piped) someone reads it, so escape it.
				_io.WriteLine(
					_io.IsOutputRedirected
						? suggestion
						: TerminalText.Escape(suggestion));
				if (TerminalText.HasHiddenCharacters(suggestion))
				{
					// stderr, so it never becomes part of a captured command.
					_io.WriteError(Strings.HiddenCharactersWarning);
				}

				return new ReplResult.Quit();
			}

			switch (await ActOnSuggestionAsync(
						suggestion,
						_context,
						cancellationToken))
			{
				case ReplResult result:
					return result;
				case Retry retry:
					prompt = Prompts.Retry(
						prompt,
						suggestion,
						retry.Refinement);

					break;
			}
		}
	}

	/// <summary>
	/// How long piped input past the confirm limit may go quiet before shelly
	/// asks with what it has so far (<c>tail -f app.log | shelly</c>).
	/// </summary>
	internal TimeSpan PipedInputIdleWait { get; init; } =
		TimeSpan.FromMilliseconds(250);

	/// <summary>
	/// The longest shelly reads ahead in one go past the confirm limit: a busy
	/// pipe that never ends may never go quiet either.
	/// </summary>
	internal TimeSpan PipedInputReadAheadTime { get; init; } =
		TimeSpan.FromSeconds(1);

	/// <summary>
	/// How long piped input may take to end before shelly says it's still
	/// waiting.
	/// </summary>
	internal TimeSpan PipedInputNoticeWait { get; init; } =
		TimeSpan.FromSeconds(1);

	/// <summary>
	/// With no terminal, how long context for a prompt given as arguments
	/// may take to start before shelly gives up on it: a program that opened
	/// stdin and never writes to it. Long enough for a slow first line
	/// (<c>ssh host cat app.log</c>); counted from the start of the read.
	/// </summary>
	internal TimeSpan PipedInputCutoffWait { get; init; } =
		TimeSpan.FromSeconds(3);

	/// <summary>
	/// Reads piped input. Past <see cref="PipedInputConfig.ConfirmKilobytes" />
	/// it reads on briefly, so the question can usually give the full size,
	/// then asks on the terminal. After a yes, input still arriving gets one
	/// more brief read and what has arrived is sent. Past
	/// <see cref="PipedInputConfig.MaxKilobytes" /> it stops reading and
	/// refuses. Null when nothing is to be sent; the reason is on stderr.
	/// </summary>
	/// <param name="isContext">
	/// True when the input is context for a prompt given as arguments. With
	/// no terminal (an editor plugin, cron) and none arrived after
	/// <see cref="PipedInputCutoffWait" />, the prompt goes alone, as when
	/// shelly ignored stdin there. With a terminal, someone sees the notice
	/// instead, so a slow producer (<c>make | shelly "fix this"</c>) isn't
	/// cut off.
	/// </param>
	private async Task<string?> ReadPipedInputAsync(
		bool isContext,
		CancellationToken cancellationToken)
	{
		var reader = new PipedInputReader(_io);
		long? confirmBytes = _pipedInput.ConfirmBytes;
		long? maxBytes = _pipedInput.MaxBytes;

		// The smaller limit first; null is no limit.
		long? firstLimit = confirmBytes <= maxBytes || maxBytes is null
			? confirmBytes
			: maxBytes;
		PipedInputReader.Stop stop = await reader.ReadBrieflyAsync(
			firstLimit,
			Timeout.InfiniteTimeSpan,
			PipedInputNoticeWait,
			cancellationToken);
		if (stop == PipedInputReader.Stop.Idle)
		{
			// Otherwise a pipe that stays open would wait in silence. With
			// stderr captured, the terminal itself, if there is one.
			string notice = Strings.StillWaitingForPipedInput(
				(int)((reader.Bytes + 1023) / 1024));
			bool hasTerminal = true;
			if (!_io.IsErrorRedirected)
			{
				_io.WriteError(notice);
			}
			else
			{
				hasTerminal = _io.WriteToTerminal(notice);
			}

			if (isContext && reader.Length == 0 && !hasTerminal)
			{
				stop = await reader.ReadBrieflyAsync(
					firstLimit,
					Timeout.InfiniteTimeSpan,
					PipedInputCutoffWait - PipedInputNoticeWait,
					cancellationToken);
				if (stop == PipedInputReader.Stop.Idle && reader.Length == 0)
				{
					_io.WriteError(
						Strings.NoPipedInputArrived(
							(int)Math.Ceiling(
								PipedInputCutoffWait.TotalSeconds)));

					return string.Empty;
				}
			}

			if (stop == PipedInputReader.Stop.Idle)
			{
				stop = await reader.ReadAsync(firstLimit, cancellationToken);
			}
		}

		if (stop == PipedInputReader.Stop.End)
		{
			return reader.Text;
		}

		if (reader.Bytes > maxBytes)
		{
			return RefuseTooLarge();
		}

		stop = await reader.ReadBrieflyAsync(
			maxBytes,
			PipedInputIdleWait,
			PipedInputReadAheadTime,
			cancellationToken);
		if (stop == PipedInputReader.Stop.PastLimit)
		{
			return RefuseTooLarge();
		}

		// Only the confirm limit gets here: past the maximum was refused.
		// About 4 characters per token for English text: a rough guide to
		// the cost, not a count.
		int sizeKilobytes = (int)((reader.Bytes + 1023) / 1024);
		int estimatedTokens = (reader.Length + 3) / 4;
		int limitKilobytes = (int)(confirmBytes!.Value / 1024);
		string warning = stop == PipedInputReader.Stop.End
			? Strings.PipedInputLarge(
				sizeKilobytes,
				estimatedTokens,
				limitKilobytes)
			: Strings.PipedInputStillArriving(
				sizeKilobytes,
				estimatedTokens,
				limitKilobytes);
		switch (_io.ConfirmOnTerminal(warning, Strings.SendAnywayPrompt))
		{
			case true:
				break;
			case false:
				_io.WriteError(Strings.PipedInputNotSent);

				return null;
			default:
				_io.WriteError(warning);
				_io.WriteError(Strings.NoTerminalToConfirm);

				return null;
		}

		// Still arriving: take what came in meanwhile, the same brief way,
		// then send it without asking again (tail -f never ends).
		if (stop == PipedInputReader.Stop.Idle
			&& await reader.ReadBrieflyAsync(
				maxBytes,
				PipedInputIdleWait,
				PipedInputReadAheadTime,
				cancellationToken)
			== PipedInputReader.Stop.PastLimit)
		{
			return RefuseTooLarge();
		}

		return reader.Text;

		string? RefuseTooLarge()
		{
			_io.WriteError(
				Strings.PipedInputTooLarge(_pipedInput.MaxKilobytes!.Value));

			return null;
		}
	}

	/// <summary>
	/// Reports a failed request: in red on the terminal, or on stderr when
	/// stdout is piped or captured, so it never passes for a command.
	/// </summary>
	private ReplResult.Failed Fail(string message, bool interactive)
	{
		// The message may carry a server's error body.
		message = TerminalText.Escape(message);
		if (interactive)
		{
			_io.WriteLine(message, ConsoleColor.Red);
		}
		else
		{
			_io.WriteError(message);
		}

		return new ReplResult.Failed();
	}

	private async Task<MenuOutcome> ActOnSuggestionAsync(
		string suggestion,
		ShellContext context,
		CancellationToken cancellationToken)
	{
		while (true)
		{
			_io.WriteLine();
			_io.WriteLine(Strings.SuggestionHeader, ConsoleColor.Green);

			// Escaped for display only: x, e and c use the exact text.
			_io.WriteLine(TerminalText.Escape(suggestion), ConsoleColor.Yellow);
			if (TerminalText.HasHiddenCharacters(suggestion))
			{
				// Copy keeps them too, and a raw CR pasted into a shell
				// without bracketed paste (e.g. tcsh) acts as Enter.
				_io.WriteLine(
					Strings.HiddenCharactersWarning,
					ConsoleColor.Red);
			}

			_io.WriteLine();
			WriteOptions();

			ConsoleKey choice = _io.ReadKey();
			_io.WriteLine();

			// ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
			switch (choice)
			{
				case ConsoleKey.X:
					return new ReplResult.Execute(suggestion);

				case ConsoleKey.E when _editEnabled:
					return new ReplResult.Edit(suggestion);

				case ConsoleKey.P:
					_io.WriteLine(Strings.Explaining, ConsoleColor.Cyan);
					string explanation;
					try
					{
						ChatReply reply = await _provider.ExplainCommandAsync(
							suggestion,
							context,
							cancellationToken);
						AddUsage(reply.Usage);
						if (reply.Truncated)
						{
							_io.WriteLine(
								Strings.ResponseTruncated,
								ConsoleColor.Red);

							continue;
						}

						explanation = reply.Text;
					}
					catch (Exception ex)
					{
						_io.WriteLine(
							TerminalText.Escape(Strings.Error(ex.Message)),
							ConsoleColor.Red);

						continue;
					}

					_io.WriteLine();
					_io.WriteLine(
						Strings.ExplanationHeader,
						ConsoleColor.Green);
					_io.WriteLine(TerminalText.Escape(explanation));

					continue;

				case ConsoleKey.C when _clipboardEnabled:
					try
					{
						await _clipboard.SetTextAsync(
							suggestion,
							cancellationToken);
						_io.WriteLine(
							Strings.CopiedToClipboard,
							ConsoleColor.Green);

						return new ReplResult.Quit();
					}
					catch (Exception ex)
					{
						_io.WriteLine(
							TerminalText.Escape(
								Strings.ClipboardUnavailable(ex.Message)),
							ConsoleColor.Red);
						if (OperatingSystem.IsLinux())
						{
							_io.WriteLine(
								Strings.InstallClipboardToolLinux,
								ConsoleColor.Yellow);
						}

						continue;
					}

				case ConsoleKey.R:
					_io.Write(
						$"{Strings.WhatShouldBeDifferent} ",
						ConsoleColor.Cyan);
					string? refinement = _io.ReadLine();

					return new Retry(refinement);

				case ConsoleKey.Q:
				case ConsoleKey.Escape:
					_io.WriteLine(Strings.Goodbye);

					return new ReplResult.Quit();

				default:
					_io.WriteLine(
						Strings.InvalidChoice,
						ConsoleColor.Yellow);

					continue;
			}
		}
	}

	private void WriteOptions()
	{
		var first = true;

		Option('x', Strings.MenuExecute);
		if (_editEnabled)
		{
			Option('e', Strings.MenuEdit);
		}

		Option('p', Strings.MenuExplain);
		if (_clipboardEnabled)
		{
			Option('c', Strings.MenuCopy);
		}

		Option('r', Strings.MenuRetry);
		Option('q', Strings.MenuQuit);

		// Faded, so it reads as a footnote to the menu rather than an option.
		if (_showTokenUsage && SessionUsage.HasUsage)
		{
			_io.Write(
				$"   {Strings.TokensUsed(SessionUsage.TotalTokens)}",
				ConsoleColor.DarkGray);
		}

		_io.Write(" ");

		return;

		// Each label carries its key as "[k]" (e.g. "e[x]ecute", "[x] ausführen");
		// the key is fixed across languages, so only the label around it varies.
		void Option(char key, string label)
		{
			if (!first)
			{
				_io.Write("  ");
			}

			first = false;
			var marker = $"[{key}]";
			int markerIndex = label.IndexOf(marker, StringComparison.Ordinal);
			(string before, string after) = markerIndex < 0
				? (string.Empty, $" {label}")
				: (label[..markerIndex],
					label[(markerIndex + marker.Length)..]);

			_io.Write($"{before}[");
			_io.Write(key.ToString(), ConsoleColor.Green);
			_io.Write($"]{after}");
		}
	}

	// What the menu leads to: the end of the run, or another request with
	// the user's refinement.
	private union MenuOutcome(ReplResult, Retry);

	private sealed record Retry(string? Refinement);
}

/// <summary>How a run of the loop ended.</summary>
internal closed record ReplResult
{
	public sealed record Quit : ReplResult;

	/// <summary>
	/// The model call failed or gave no suggestion; exit non-zero.
	/// </summary>
	public sealed record Failed : ReplResult;

	public sealed record Execute(string Command) : ReplResult;

	public sealed record Edit(string Command) : ReplResult;
}
