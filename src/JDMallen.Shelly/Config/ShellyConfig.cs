using System.Text.Json;
using System.Text.Json.Serialization;

using JDMallen.Toolbox.AI.Azure;

namespace JDMallen.Shelly;

/// <summary>The providers <see cref="ShellyConfig.Provider" /> can name.</summary>
internal enum ProviderKind
{
	Anthropic,

	/// <summary>Any OpenAI-compatible server, named "openai" or "local".</summary>
	OpenAI,
	Azure,
}

/// <summary>The methods <see cref="AzureConfig.Auth" /> can name.</summary>
internal enum AzureAuthKind
{
	ApiKey,
	AzureCli,
	AzureIdentity,
}

internal sealed class ShellyConfig
{
	internal const string ANTHROPIC_PROVIDER = "anthropic";
	internal const string AZURE_PROVIDER = "azure";
	internal const string OPENAI_PROVIDER = "openai";

	/// <summary>Accepted in place of <see cref="OPENAI_PROVIDER" />.</summary>
	internal const string LOCAL_PROVIDER_ALIAS = "local";

	public string Provider { get; set; } = ANTHROPIC_PROVIDER;

	/// <summary>
	/// The provider <see cref="Provider" /> names, ignoring case; null when it
	/// names none.
	/// </summary>
	internal ProviderKind? Kind =>
		Provider.Trim().ToLowerInvariant() switch
		{
			ANTHROPIC_PROVIDER                      => ProviderKind.Anthropic,
			OPENAI_PROVIDER or LOCAL_PROVIDER_ALIAS => ProviderKind.OpenAI,
			AZURE_PROVIDER                          => ProviderKind.Azure,
			_                                       => null,
		};

	public AnthropicConfig Anthropic { get; set; } = new();

	public AzureConfig Azure { get; set; } = new();

	[JsonPropertyName("openai")]
	public OpenAIConfig OpenAI { get; set; } = new();

	public PipedInputConfig PipedInput { get; set; } = new();

	/// <summary>
	/// Whether the REPL shows the run's token count after the menu options.
	/// Usage is still added to the lifetime totals when this is off.
	/// </summary>
	public bool ShowTokenUsage { get; set; } = true;

	/// <summary>
	/// Loads the user's config; a file that fails to parse is reported to
	/// <paramref name="writeWarning" /> and yields the defaults.
	/// </summary>
	public static ShellyConfig Load(Action<string> writeWarning)
	{
		string path = ConfigPath();
		ShellyConfig config = Load(path, out string? parseError);
		if (parseError is not null)
		{
			writeWarning(Strings.ConfigParseWarning(path, parseError));
		}

		return config;
	}

	/// <summary>
	/// Loads <paramref name="path" />, writing a default file first if there is
	/// none. A file that fails to parse or read, or a symlink to nothing,
	/// yields the defaults, with the reason in <paramref name="parseError" />,
	/// so a caller about to save can tell the defaults apart from the user's
	/// settings. A symlink's missing target isn't created here: it may be a
	/// dotfiles checkout that isn't there yet.
	/// </summary>
	internal static ShellyConfig Load(string path, out string? parseError)
	{
		parseError = null;
		if (!File.Exists(path))
		{
			var defaults = new ShellyConfig();
			try
			{
				defaults.Save(path);
			}
			catch (Exception ex) when (ex is IOException
										   or UnauthorizedAccessException)
			{
				// Non-fatal: the defaults stay in memory.
			}

			return defaults;
		}

		try
		{
			// File.Exists is true for a symlink whose target is missing.
			string? missingTarget = MissingLinkTarget(path);
			if (missingTarget is not null)
			{
				parseError = Strings.ConfigLinkTargetMissing(missingTarget);

				return new ShellyConfig();
			}

			using FileStream stream = File.OpenRead(path);
			ShellyConfig? loaded = JsonSerializer.Deserialize(
				stream,
				ShellyConfigJsonContext.Default.ShellyConfig);

			return loaded ?? new ShellyConfig();
		}

		// JsonException also covers a null where a value is required (see
		// RespectNullableAnnotations below); an unreadable file is reported
		// the same way rather than crashing.
		catch (Exception ex) when (ex is JsonException
									   or IOException
									   or UnauthorizedAccessException)
		{
			// The message ends in a period, and so will the sentence it's in.
			parseError = ex.Message.TrimEnd('.');

			return new ShellyConfig();
		}
	}

	/// <summary>
	/// The path <paramref name="path" /> finally points to, when it's a
	/// symlink whose target doesn't exist; otherwise null.
	/// </summary>
	/// <exception cref="IOException">A symlink loop.</exception>
	internal static string? MissingLinkTarget(string path)
	{
		var file = new FileInfo(path);
		if (file.LinkTarget is null)
		{
			return null;
		}

		FileSystemInfo? target = file.ResolveLinkTarget(true);

		return target is null || target.Exists ? null : target.FullName;
	}

	/// <summary>
	/// Writes the config to <paramref name="path" /> via a temporary file in
	/// the same directory, so an interrupted write can't leave a truncated
	/// config behind. A symlinked config (e.g. kept in a dotfiles repo) is
	/// written through to its target, so the link survives.
	/// </summary>
	internal void Save(string path)
	{
		var file = new FileInfo(path);
		if (file.LinkTarget is not null)
		{
			path = file.ResolveLinkTarget(true)!.FullName;
		}

		string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
		Directory.CreateDirectory(directory);
		string temporaryPath = Path.Combine(
			directory,
			$".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

		try
		{
			using (FileStream stream = File.Create(temporaryPath))
			{
				JsonSerializer.Serialize(
					stream,
					this,
					ShellyConfigJsonContext.Default.ShellyConfig);
			}

			File.Move(temporaryPath, path, true);
		}
		finally
		{
			File.Delete(temporaryPath);
		}
	}

	/// <summary>
	/// Where an Azure browser or device code sign-in is remembered (account
	/// and tenant ids; the tokens stay in the system keyring): next to
	/// <paramref name="configPath" />.
	/// </summary>
	internal static string AuthenticationRecordPath(string configPath) =>
		Path.Combine(
			Path.GetDirectoryName(Path.GetFullPath(configPath))!,
			"auth-record.json");

	public static string ConfigPath()
	{
		string baseDir =
			Environment.GetFolderPath(
				Environment.SpecialFolder.ApplicationData);
		if (!string.IsNullOrEmpty(baseDir))
		{
			return Path.Combine(baseDir, "shelly", "config.json");
		}

		string? home = Environment.GetEnvironmentVariable("HOME");
		baseDir = string.IsNullOrEmpty(home)
			? "."
			: Path.Combine(home, ".config");

		return Path.Combine(baseDir, "shelly", "config.json");
	}
}

internal sealed class AnthropicConfig
{
	// Models released before Claude Opus 4.7, which accept a temperature.
	// Every later model rejects one other than its default, so this list
	// never needs to grow.
	private static readonly string[] TemperatureModelPrefixes =
	[
		"claude-3",
		"claude-haiku-4-5",
		"claude-opus-4-0",
		"claude-opus-4-1",
		"claude-opus-4-2", // claude-opus-4-20250514
		"claude-opus-4-5",
		"claude-opus-4-6",
		"claude-sonnet-4-0",
		"claude-sonnet-4-2", // claude-sonnet-4-20250514
		"claude-sonnet-4-5",
		"claude-sonnet-4-6",
	];

	public string Model { get; set; } = "claude-haiku-5-5";

	/// <summary>
	/// Whether <see cref="Model" /> accepts shelly's low sampling temperature.
	/// Unknown models are assumed not to, since only older ones do.
	/// </summary>
	internal bool AcceptsTemperature =>
		TemperatureModelPrefixes.Any(prefix =>
			Model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// The generation budget. The newer models think by default, and that
	/// thinking is spent from the same budget, so they need more room than
	/// the older ones to finish the answer.
	/// </summary>
	internal int MaxTokens =>
		AcceptsTemperature
			? ChatProvider.DEFAULT_MAX_TOKENS
			: THINKING_MAX_TOKENS;

	private const int THINKING_MAX_TOKENS = 2048;
}

/// <summary>
/// Azure OpenAI settings that aren't secrets. Only the API key stays in an
/// environment variable.
/// </summary>
internal sealed class AzureConfig
{
	/// <summary>
	/// The resource endpoint, e.g. "https://my-resource.openai.azure.com". When
	/// empty, the deprecated <c>AZURE_OPENAI_ENDPOINT_HOST</c> variable is used.
	/// </summary>
	public string Endpoint { get; set; } = string.Empty;

	/// <summary>
	/// The deployment name. When empty, the deprecated
	/// <c>AZURE_OPENAI_DEPLOYMENT</c> variable is used.
	/// </summary>
	public string Deployment { get; set; } = string.Empty;

	/// <summary>
	/// <see cref="Endpoint" />, or the deprecated environment variable when it
	/// is empty.
	/// </summary>
	internal AzureSetting ResolveEndpoint(
		Func<string, string?> getEnvironmentVariable) =>
		AzureSetting.Resolve(
			Endpoint,
			ChatProvider.AZURE_ENDPOINT_ENV_VAR,
			getEnvironmentVariable);

	/// <summary>
	/// <see cref="Deployment" />, or the deprecated environment variable when
	/// it is empty.
	/// </summary>
	internal AzureSetting ResolveDeployment(
		Func<string, string?> getEnvironmentVariable) =>
		AzureSetting.Resolve(
			Deployment,
			ChatProvider.AZURE_DEPLOYMENT_ENV_VAR,
			getEnvironmentVariable);

	/// <summary>
	/// Generation budget. A reasoning deployment spends its hidden thinking from
	/// this same budget, so raise it (e.g. to 2048) if answers come back empty.
	/// </summary>
	public int MaxTokens { get; set; } = ChatProvider.DEFAULT_MAX_TOKENS;

	/// <summary>
	/// Set for a reasoning deployment (o-series, gpt-5 and later reasoning
	/// models): <c>temperature</c> is then not sent, because those models
	/// reject sampling parameters.
	/// </summary>
	public bool ReasoningModel { get; set; }

	/// <summary>
	/// How long to wait for a reply. A reasoning deployment with a raised
	/// <see cref="MaxTokens" /> can think for longer than the default.
	/// </summary>
	public int TimeoutSeconds { get; set; } =
		ProviderFactory.HOSTED_TIMEOUT_SECONDS;

	/// <summary>
	/// How requests authenticate: <see cref="API_KEY_AUTH" /> (the default)
	/// sends <c>AZURE_OPENAI_API_KEY</c>; <see cref="AZURE_CLI_AUTH" /> sends a
	/// Microsoft Entra ID token from <c>az account get-access-token</c>, for
	/// resources that use RBAC instead of keys; <see cref="AZURE_IDENTITY_AUTH" />
	/// gets the token through Azure.Identity, with the sign-in named by
	/// <see cref="Credential" />.
	/// </summary>
	public string Auth { get; set; } = API_KEY_AUTH;

	/// <summary>
	/// The Azure.Identity sign-in for <see cref="AZURE_IDENTITY_AUTH" />: one
	/// of the <see cref="Credentials" /> names. Empty means a browser sign-in.
	/// </summary>
	public string Credential { get; set; } = INTERACTIVE_BROWSER_CREDENTIAL;

	/// <summary>
	/// The Entra ID tenant to get tokens from, as a GUID or domain. Empty means
	/// az's current tenant (<see cref="AZURE_CLI_AUTH" />) or the credential's
	/// own default (<see cref="AZURE_IDENTITY_AUTH" />).
	/// </summary>
	public string TenantId { get; set; } = string.Empty;

	/// <summary>
	/// The token scope for the Entra ID methods; empty means
	/// <see cref="AzureOpenAIScopes.DEFAULT" />.
	/// </summary>
	public string TokenScope { get; set; } = string.Empty;

	internal const string API_KEY_AUTH = "apiKey";
	internal const string AZURE_CLI_AUTH = "azureCli";
	internal const string AZURE_IDENTITY_AUTH = "azureIdentity";
	internal const string INTERACTIVE_BROWSER_CREDENTIAL = "interactiveBrowser";

	/// <summary>
	/// The <see cref="Credential" /> names, in the order the wizard offers
	/// them.
	/// </summary>
	internal static readonly (string Name, AzureCredentialKind Kind)[]
		Credentials =
		[
			(INTERACTIVE_BROWSER_CREDENTIAL,
				AzureCredentialKind.InteractiveBrowser),
			("deviceCode", AzureCredentialKind.DeviceCode),
			("default", AzureCredentialKind.Default),
			("azureCli", AzureCredentialKind.AzureCli),
			("azd", AzureCredentialKind.AzureDeveloperCli),
		];

	/// <summary>
	/// The <see cref="Auth" /> names, in the order the wizard offers them.
	/// </summary>
	internal static readonly (string Name, AzureAuthKind Kind)[] AuthMethods =
	[
		(API_KEY_AUTH, AzureAuthKind.ApiKey),
		(AZURE_CLI_AUTH, AzureAuthKind.AzureCli),
		(AZURE_IDENTITY_AUTH, AzureAuthKind.AzureIdentity),
	];

	/// <summary>
	/// The method <see cref="Auth" /> names, ignoring case; null when it names
	/// none.
	/// </summary>
	internal AzureAuthKind? AuthKind => Find(AuthMethods, Auth);

	/// <summary>
	/// The credential <see cref="Credential" /> names, or null when it names
	/// none.
	/// </summary>
	internal AzureCredentialKind? CredentialKind =>
		string.IsNullOrWhiteSpace(Credential)
			? AzureCredentialKind.InteractiveBrowser
			: Find(Credentials, Credential.Trim());

	private static TKind? Find<TKind>(
		(string Name, TKind Kind)[] entries,
		string name)
		where TKind : struct =>
		Array.FindIndex(
				entries,
				entry => entry.Name.Equals(
					name,
					StringComparison.OrdinalIgnoreCase))
			is var index and >= 0
			? entries[index].Kind
			: null;

	/// <summary>
	/// Whether this config signs in through a browser or device code (and so
	/// keeps a sign-in next to the config file).
	/// </summary>
	internal bool UsesInteractiveSignIn =>
		AuthKind == AzureAuthKind.AzureIdentity
		&& CredentialKind is { } kind
		&& AzureCredentialFactory.IsInteractive(kind);

	/// <summary>
	/// The Azure.Identity settings for <see cref="AZURE_IDENTITY_AUTH" />, or
	/// null when <see cref="Credential" /> names no credential. shelly runs in
	/// a terminal, so a browser or device code prompt is allowed.
	/// </summary>
	internal AzureCredentialOptions? CredentialOptions(
		string authenticationRecordPath) =>
		CredentialKind is { } kind
			? new AzureCredentialOptions
			{
				Kind = kind,
				TenantId = TokenProviderOptions().TenantId,
				CacheName = "shelly",
				AuthenticationRecordPath = authenticationRecordPath,
			}
			: null;

	/// <summary>
	/// The Azure CLI token options for <see cref="TenantId" /> and
	/// <see cref="TokenScope" />, with empty values left at their defaults.
	/// </summary>
	internal AzureCliTokenProviderOptions TokenProviderOptions() =>
		new()
		{
			Scope = string.IsNullOrWhiteSpace(TokenScope)
				? AzureOpenAIScopes.DEFAULT
				: TokenScope.Trim(),
			TenantId = string.IsNullOrWhiteSpace(TenantId)
				? null
				: TenantId.Trim(),
		};

	/// <summary>
	/// The config key of the token setting the Azure CLI provider would
	/// reject: <c>azure.tokenScope</c> or <c>azure.tenantId</c>; null when
	/// both are valid. Azure.Identity takes the same tenant and scope forms,
	/// so <see cref="AZURE_IDENTITY_AUTH" /> is checked with it too.
	/// </summary>
	internal string? InvalidTokenSetting() =>
		TokenProviderOptions().FindInvalidProperty() switch
		{
			nameof(AzureCliTokenProviderOptions.Scope)    => "azure.tokenScope",
			nameof(AzureCliTokenProviderOptions.TenantId) => "azure.tenantId",

			// Timeout isn't a shelly setting, so it is always the default.
			_ => null,
		};
}

/// <summary>
/// Settings for any server speaking the OpenAI <c>/v1/chat/completions</c> API —
/// openai.com, or a self-hosted runner such as llama.cpp, llama-swap, Ollama, or
/// vLLM. Unlike the hosted providers, both the address and the model name are
/// deployment-specific, so there is no useful default for either.
/// </summary>
internal sealed class OpenAIConfig
{
	/// <summary>
	/// The API root including the version segment, e.g.
	/// "http://10.10.0.20:8080/v1".
	/// </summary>
	public string BaseUrl { get; set; } = string.Empty;

	/// <summary>The model name as the server reports it at <c>/v1/models</c>.</summary>
	public string Model { get; set; } = string.Empty;

	/// <summary>
	/// HTTP timeout. Defaults high because a self-hosted runner may have to load
	/// the weights from disk before it generates a single token, and a large
	/// quantized model can take minutes to answer.
	/// </summary>
	public int TimeoutSeconds { get; set; } = 300;

	/// <summary>
	/// Generation budget. Defaults well above the hosted providers' 500 because
	/// reasoning models spend most of their output on a thinking block that is
	/// discarded before the answer is read — too small a budget truncates the
	/// thought and leaves no answer at all.
	/// </summary>
	public int MaxTokens { get; set; } = 2048;

	/// <summary>
	/// Set for one of OpenAI's reasoning models (o-series, gpt-5): the budget
	/// is then sent as <c>max_completion_tokens</c>, which they require, and
	/// <c>temperature</c> is not sent. Unset (the default, left out of the
	/// file) guesses from <see cref="Model" />; see
	/// <see cref="IsReasoningModel" />.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? ReasoningModel { get; set; }

	/// <summary>
	/// <see cref="ReasoningModel" />, or when unset a guess from
	/// <see cref="Model" />: OpenAI documents no naming rule, so this only
	/// covers today's families (o1, o3, o4, gpt-5, but not the gpt-5 chat
	/// models). Self-hosted model names match none of them.
	/// </summary>
	internal bool IsReasoningModel =>
		ReasoningModel ?? LooksLikeReasoningModel(Model);

	internal static bool LooksLikeReasoningModel(string model)
	{
		string id = model.Trim();
		if (id.Contains("-chat", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		if (id.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		// "o3" or "o3-mini", but not a local model that merely starts with o.
		return id.Length >= 2
			&& char.ToLowerInvariant(id[0]) == 'o'
			&& id[1] is '1' or '3' or '4'
			&& (id.Length == 2 || id[2] == '-');
	}
}

/// <summary>
/// An Azure setting's effective value and where it came from.
/// </summary>
/// <param name="Value">The value, or null when neither source has one.</param>
/// <param name="DeprecatedVariable">
/// The environment variable the value came from, or null when it came from
/// the config file (or is missing).
/// </param>
internal readonly record struct AzureSetting(
	string? Value,
	string? DeprecatedVariable)
{
	public bool IsSet => !string.IsNullOrWhiteSpace(Value);

	internal static AzureSetting Resolve(
		string configValue,
		string deprecatedVariable,
		Func<string, string?> getEnvironmentVariable)
	{
		if (!string.IsNullOrWhiteSpace(configValue))
		{
			return new AzureSetting(configValue.Trim(), null);
		}

		string? fromEnvironment = getEnvironmentVariable(deprecatedVariable);

		return string.IsNullOrWhiteSpace(fromEnvironment)
			? new AzureSetting(null, null)
			: new AzureSetting(fromEnvironment.Trim(), deprecatedVariable);
	}
}

/// <summary>
/// Limits on a prompt piped into shelly (<c>cat big.log | shelly</c>), which
/// is sent whole. A null, zero or negative value means no limit.
/// </summary>
internal sealed class PipedInputConfig
{
	internal const int DEFAULT_CONFIRM_KILOBYTES = 64;

	// About 1M tokens, past any model's context.
	internal const int DEFAULT_MAX_KILOBYTES = 4 * 1024;

	/// <summary>
	/// Past this many KB (UTF-8) someone has to confirm the cost before the
	/// input is sent.
	/// </summary>
	public int? ConfirmKilobytes { get; set; } = DEFAULT_CONFIRM_KILOBYTES;

	/// <summary>
	/// <see cref="ConfirmKilobytes" /> in bytes; null when shelly never asks.
	/// </summary>
	internal long? ConfirmBytes => ToBytes(ConfirmKilobytes);

	/// <summary>
	/// Past this many KB (UTF-8) the input is refused, even after a yes, and
	/// shelly stops reading it (<c>yes | shelly</c> would never end).
	/// </summary>
	public int? MaxKilobytes { get; set; } = DEFAULT_MAX_KILOBYTES;

	/// <summary>
	/// <see cref="MaxKilobytes" /> in bytes; null when there is no maximum.
	/// </summary>
	internal long? MaxBytes => ToBytes(MaxKilobytes);

	private static long? ToBytes(int? kilobytes) =>
		kilobytes > 0 ? kilobytes * 1024L : null;
}

[JsonSourceGenerationOptions(
	WriteIndented = true,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.Never,

	// A hand-edited "provider": null would otherwise load as null and crash
	// later; this makes it a parse error with a message instead.
	RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ShellyConfig))]
internal partial class ShellyConfigJsonContext : JsonSerializerContext;
