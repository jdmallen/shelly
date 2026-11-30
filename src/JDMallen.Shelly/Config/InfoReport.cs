using System.Globalization;
using System.Text;

using InfoRow = (string Label, string Value);

namespace JDMallen.Shelly;

/// <summary>
/// The <c>--info</c> report: which provider shelly would use and where it
/// would send requests, plus lifetime token usage. Diagnostic output, so it
/// stays in English like <c>--version</c>. API keys are reported as set or not
/// set, never shown.
/// </summary>
internal static class InfoReport
{
	internal const string ANTHROPIC_ENDPOINT =
		"https://api.anthropic.com/v1/messages";

	public static string Build(
		string versionLine,
		string configPath,
		ShellyConfig config,
		Shell shell,
		Func<string, string?> getEnvironmentVariable,
		UsageReport? usage = null,
		bool azureIdentitySupported = true)
	{
		var rows = new List<InfoRow>
		{
			("config", configPath),
			("provider", config.Provider),
		};

		switch (config.Kind)
		{
			case ProviderKind.Azure:
				rows.Add(
					(
						"endpoint",
						Describe(
							config.Azure.ResolveEndpoint(
								getEnvironmentVariable),
							"azure.endpoint")));
				rows.Add(
					(
						"deployment",
						Describe(
							config.Azure.ResolveDeployment(
								getEnvironmentVariable),
							"azure.deployment")));
				rows.Add(
					("reasoning",
						config.Azure.ReasoningModel
							? "yes (temperature not sent)"
							: "no"));
				rows.Add(
					("max tokens",
						config.Azure.MaxTokens.ToString(
							CultureInfo.CurrentCulture)));
				rows.Add(("timeout", $"{config.Azure.TimeoutSeconds}s"));
				AddAzureAuthRows(
					rows,
					config.Azure,
					getEnvironmentVariable,
					ShellyConfig.AuthenticationRecordPath(configPath),
					Features.AzureIdentity && azureIdentitySupported);

				break;
			case ProviderKind.Anthropic:
				rows.Add(("endpoint", ANTHROPIC_ENDPOINT));
				rows.Add(("model", config.Anthropic.Model));
				rows.Add(
					("temperature",
						config.Anthropic.AcceptsTemperature
							? "sent"
							: "not sent"));
				rows.Add(
					("max tokens",
						config.Anthropic.MaxTokens.ToString(
							CultureInfo.CurrentCulture)));
				rows.Add(
					("api key",
						KeyStatus(
							ChatProvider.ANTHROPIC_API_KEY_ENV_VAR,
							getEnvironmentVariable)));

				break;
			case ProviderKind.OpenAI:
				rows.Add(
					("endpoint",
						OrNotSet(config.OpenAI.BaseUrl, "openai.baseUrl")));
				rows.Add(
					("model", OrNotSet(config.OpenAI.Model, "openai.model")));
				rows.Add(("reasoning", DescribeReasoning(config.OpenAI)));
				rows.Add(
					("max tokens",
						config.OpenAI.MaxTokens.ToString(
							CultureInfo.CurrentCulture)));
				rows.Add(("timeout", $"{config.OpenAI.TimeoutSeconds}s"));
				rows.Add(
					(
						"api key",
						$"{KeyStatus(ChatProvider.OPEN_AI_API_KEY_ENV_VAR, getEnvironmentVariable)} (optional)"));

				break;
			default:
				rows.Add(
					("error",
						"unknown provider; expected anthropic, azure, openai or local"));

				break;
		}

		rows.Add(
			("shell",
				$"{shell.DisplayName} ({string.Join(' ', [shell.Executable, .. shell.CommandFlags])})"));
		rows.Add(("stdin", DescribePipedInput(config.PipedInput)));

		StringBuilder report =
			new StringBuilder(versionLine).AppendLine().AppendLine();
		AppendRows(report, rows);

		if (usage is null)
		{
			return report.ToString().TrimEnd();
		}

		report.AppendLine();
		AppendRows(
			report,
			UsageRows(usage.Value, config.ShowTokenUsage));

		return report.ToString().TrimEnd();
	}

	/// <summary>
	/// The auth method and what it depends on. For the Azure CLI that's the
	/// tenant, scope and az's location; no token is fetched or shown.
	/// </summary>
	private static void AddAzureAuthRows(
		List<InfoRow> rows,
		AzureConfig azure,
		Func<string, string?> getEnvironmentVariable,
		string authenticationRecordPath,
		bool azureIdentitySupported)
	{
		switch (azure.AuthKind)
		{
			case AzureAuthKind.AzureIdentity when !azureIdentitySupported:
				rows.Add(
					("auth",
						AzureConfig.AZURE_IDENTITY_AUTH
						+ " (not in this build)"));

				return;
			case AzureAuthKind.AzureIdentity:
				AddAzureIdentityRows(rows, azure, authenticationRecordPath);

				return;
			case AzureAuthKind.ApiKey:
				rows.Add(("auth", "api key"));
				rows.Add(
					("api key",
						KeyStatus(
							ChatProvider.AZURE_API_KEY_ENV_VAR,
							getEnvironmentVariable)));

				return;
			case AzureAuthKind.AzureCli:
				AddAzureCliRows(rows, azure, getEnvironmentVariable);

				return;
			case null:
				rows.Add(
					("auth",
						$"{azure.Auth} (unknown; expected {AzureConfig.API_KEY_AUTH}, {AzureConfig.AZURE_CLI_AUTH} or {AzureConfig.AZURE_IDENTITY_AUTH})"));

				return;
		}
	}

	/// <summary>
	/// The Azure CLI sign-in: tenant, scope and az's location; no token is
	/// fetched or shown.
	/// </summary>
	private static void AddAzureCliRows(
		List<InfoRow> rows,
		AzureConfig azure,
		Func<string, string?> getEnvironmentVariable)
	{
		rows.Add(("auth", "Microsoft Entra ID via the Azure CLI"));
		if (azure.InvalidTokenSetting() is { } invalidKey)
		{
			rows.Add(("error", $"{invalidKey} is not valid"));
		}

		AzureCliTokenProviderOptions options = azure.TokenProviderOptions();
		rows.Add(("tenant", options.TenantId ?? "(az's current tenant)"));
		rows.Add(("scope", options.Scope));
		rows.Add(
			("az",
				AzureCli.Find(getEnvironmentVariable)
				?? $"not found on PATH (install: {AzureCli.INSTALL_URL})"));
		rows.Add(("sign in", AzureCli.SignInCommand(azure)));
	}

	/// <summary>
	/// The Azure.Identity sign-in and what it depends on; no token is fetched
	/// or shown.
	/// </summary>
	private static void AddAzureIdentityRows(
		List<InfoRow> rows,
		AzureConfig azure,
		string authenticationRecordPath)
	{
		rows.Add(("auth", "Microsoft Entra ID via Azure.Identity"));
		rows.Add(
			("credential",
				azure.CredentialKind is null
					? $"{azure.Credential} (unknown; expected {string.Join(", ", AzureConfig.Credentials.Select(entry => entry.Name))})"
					: string.IsNullOrWhiteSpace(azure.Credential)
						? AzureConfig.INTERACTIVE_BROWSER_CREDENTIAL
						: azure.Credential.Trim()));
		if (azure.InvalidTokenSetting() is { } invalidKey)
		{
			rows.Add(("error", $"{invalidKey} is not valid"));
		}

		AzureCliTokenProviderOptions options = azure.TokenProviderOptions();
		rows.Add(("tenant", options.TenantId ?? "(the credential's default)"));
		rows.Add(("scope", options.Scope));
		if (azure.UsesInteractiveSignIn)
		{
			rows.Add(
				("signed in",
					File.Exists(authenticationRecordPath)
						? $"yes, saved in {authenticationRecordPath}"
						: "no; the first request signs in"));
		}
	}

	private static void AppendRows(
		StringBuilder report,
		List<InfoRow> rows)
	{
		int labelWidth = rows.Max(row => row.Label.Length) + 1;
		foreach ((string label, string value) in rows)
		{
			report.AppendLine(
				CultureInfo.CurrentCulture,
				$"  {$"{label}:".PadRight(labelWidth)} {value}");
		}
	}

	/// <summary>
	/// When piped input needs a yes before it's sent, and when it's refused.
	/// </summary>
	private static string DescribePipedInput(PipedInputConfig pipedInput)
	{
		string confirm = pipedInput.ConfirmBytes is null
			? "piped input sent without asking"
			: string.Create(
				CultureInfo.CurrentCulture,
				$"piped input over {pipedInput.ConfirmKilobytes:N0} KB asks first");
		string max = pipedInput.MaxBytes is null
			? "no maximum"
			: string.Create(
				CultureInfo.CurrentCulture,
				$"over {pipedInput.MaxKilobytes:N0} KB refused");

		return $"{confirm}, {max}";
	}

	private static List<InfoRow> UsageRows(
		UsageReport usage,
		bool showTokenUsage)
	{
		var rows = new List<InfoRow>
		{
			("usage log", usage.Path),
			("footer",
				showTokenUsage
					? "shown after the menu (showTokenUsage)"
					: "hidden (showTokenUsage: false)"),
		};

		if (usage.Totals is not { } totals)
		{
			rows.Add(("total", $"(unreadable: {usage.Error})"));

			return rows;
		}

		if (totals.Runs == 0)
		{
			rows.Add(("total", "none recorded yet"));

			return rows;
		}

		string since = totals.Since is { } sinceDate
			? $" since {sinceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
			: string.Empty;
		string runs = totals.Runs == 1
			? "1 run"
			: $"{Count(totals.Runs)} runs";
		rows.Add(
			("total",
				$"{Count(totals.TotalTokens)} tokens ({Count(totals.InputTokens)} in, {Count(totals.OutputTokens)} out) over {runs}{since}"));
		TokenUsageAverages average = totals.AveragePerRun()!;
		rows.Add(
			("average",
				$"{Count(average.TotalTokens)} tokens per run ({Count(average.InputTokens)} in, {Count(average.OutputTokens)} out)"));

		return rows;
	}

	private static string Count(long value) =>
		value.ToString("N0", CultureInfo.CurrentCulture);

	/// <summary>The usage block's inputs.</summary>
	/// <param name="Path">Where the totals live.</param>
	/// <param name="Totals">The totals, or null when the file is unreadable.</param>
	/// <param name="Error">Why the file is unreadable, when it is.</param>
	internal readonly record struct UsageReport(
		string Path,
		TokenUsageTotals? Totals,
		string? Error);

	private static string Describe(AzureSetting setting, string configKey) =>
		!setting.IsSet
			? $"(not set: {configKey})"
			: setting.DeprecatedVariable is null
				? setting.Value!
				: $"{setting.Value} (deprecated: from {setting.DeprecatedVariable})";

	private static string DescribeReasoning(OpenAIConfig openAI)
	{
		string answer = openAI.IsReasoningModel
			? "yes (max_completion_tokens, temperature not sent)"
			: "no";

		return openAI.ReasoningModel is null
			? $"{answer}, guessed from the model name (openai.reasoningModel)"
			: answer;
	}

	private static string OrNotSet(string value, string setting) =>
		string.IsNullOrWhiteSpace(value) ? $"(not set: {setting})" : value;

	private static string KeyStatus(
		string variable,
		Func<string, string?> getEnvironmentVariable) =>
		string.IsNullOrEmpty(getEnvironmentVariable(variable))
			? $"{variable} is not set"
			: $"{variable} is set";
}
