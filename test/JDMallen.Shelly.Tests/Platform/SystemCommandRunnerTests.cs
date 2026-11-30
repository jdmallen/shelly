using Xunit;

namespace JDMallen.Shelly.Tests;

public class SystemCommandRunnerTests
{
	private static readonly Shell Sh = new("sh", "sh", "sh", ["-c"], null);

	private static Task<int?> RunAsync(string command, Shell? shell = null)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");

		return new SystemCommandRunner().RunAsync(command, shell ?? Sh);
	}

	[Fact]
	public async Task ExitCode_IsReturned() =>
		Assert.Equal(3, await RunAsync("exit 3"));

	[Fact]
	public async Task KilledBySignal_Reports128PlusSignal() =>
		Assert.Equal(130, await RunAsync("kill -INT $$"));

	[Fact]
	public async Task MissingShell_ReturnsNull() => Assert.Null(
		await RunAsync(
			"exit 0",
			Sh with { Executable = "/nonexistent/shelly-no-such-shell" }));
}
