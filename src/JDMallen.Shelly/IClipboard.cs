using System.Diagnostics;

namespace JDMallen.Shelly;

internal interface IClipboard
{
	/// <summary>
	/// Whether a usable clipboard exists in this environment. False on a
	/// headless/SSH session (no graphical display) or when no clipboard tool is
	/// installed, so the menu can hide the copy option instead of offering one
	/// that would only fail.
	/// </summary>
	bool IsAvailable { get; }

	Task SetTextAsync(
		string text,
		CancellationToken cancellationToken = default);
}

/// <summary>
/// Copies text to the system clipboard by shelling out to a platform-native
/// tool. On Linux this probes for a Wayland (<c>wl-copy</c>) or X11
/// (<c>xclip</c>/<c>xsel</c>) helper at runtime, rather than assuming any one
/// is installed.
/// </summary>
internal sealed class SystemClipboard : IClipboard
{
	public bool IsAvailable =>
		OperatingSystem.IsWindows()
		|| OperatingSystem.IsMacOS()
		|| FindLinuxCommand(out _) is not null;

	public async Task SetTextAsync(
		string text,
		CancellationToken cancellationToken = default)
	{
		ClipboardCommand command = ResolveCommand();
		await PipeToAsync(command, text, cancellationToken);
	}

	private static (bool Wayland, bool X11) DetectDisplays()
	{
		bool hasWayland = !string.IsNullOrEmpty(
			Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
		bool hasX11 =
			!string.IsNullOrEmpty(
				Environment.GetEnvironmentVariable("DISPLAY"));

		return (hasWayland, hasX11);
	}

	private static ClipboardCommand ResolveCommand()
	{
		if (OperatingSystem.IsWindows())
		{
			return new ClipboardCommand("clip", string.Empty);
		}

		if (OperatingSystem.IsMacOS())
		{
			return new ClipboardCommand("pbcopy", string.Empty);
		}

		return FindLinuxCommand(out string unavailableReason)
			?? throw new InvalidOperationException(unavailableReason);
	}

	/// <summary>
	/// The first Linux clipboard helper on PATH for the current display; null,
	/// with the reason for the user, when there is none.
	/// </summary>
	private static ClipboardCommand? FindLinuxCommand(
		out string unavailableReason)
	{
		// The clipboard lives in the GUI session. Without a Wayland/X11
		// display (e.g. over a bare SSH connection) there is nothing to copy
		// into, and the helpers would block trying to reach a compositor.
		(bool hasWayland, bool hasX11) = DetectDisplays();
		if (!hasWayland && !hasX11)
		{
			unavailableReason = Strings.NoGraphicalSession;

			return null;
		}

		unavailableReason = Strings.NoClipboardTool;
		foreach (ClipboardCommand candidate in LinuxCandidates(
					 hasWayland,
					 hasX11))
		{
			if (IsOnPath(candidate.FileName))
			{
				return candidate;
			}
		}

		return null;
	}

	private static IEnumerable<ClipboardCommand> LinuxCandidates(
		bool hasWayland,
		bool hasX11)
	{
		if (hasWayland)
		{
			yield return new ClipboardCommand("wl-copy", string.Empty);
		}

		if (!hasX11)
		{
			yield break;
		}

		yield return new ClipboardCommand("xclip", "-selection clipboard");
		yield return new ClipboardCommand("xsel", "-i --clipboard");
	}

	private static bool IsOnPath(string fileName) =>
		PathLookup.Find(Environment.GetEnvironmentVariable, [fileName])
			is not null;

	private static async Task PipeToAsync(
		ClipboardCommand command,
		string text,
		CancellationToken cancellationToken)
	{
		var startInfo = new ProcessStartInfo
		{
			FileName = command.FileName,
			Arguments = command.Arguments,
			RedirectStandardInput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};

		using var process = new Process();
		process.StartInfo = startInfo;
		process.Start();

		await process.StandardInput.WriteAsync(text);
		process.StandardInput.Close();

		await process.WaitForExitAsync(cancellationToken);

		if (process.ExitCode != 0)
		{
			string error =
				await process.StandardError.ReadToEndAsync(cancellationToken);

			throw new InvalidOperationException(
				Strings.ProcessExited(
					command.FileName,
					process.ExitCode,
					error));
		}
	}

	private readonly record struct ClipboardCommand(
		string FileName,
		string Arguments);
}
