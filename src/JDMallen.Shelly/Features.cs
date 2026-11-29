using System.Diagnostics.CodeAnalysis;

namespace JDMallen.Shelly;

/// <summary>Parts of shelly a build can leave out.</summary>
internal static class Features
{
	private const string AZURE_IDENTITY = "JDMallen.Shelly.AzureIdentity";

	/// <summary>
	/// Whether this build includes the azureIdentity sign-in (Azure.Identity
	/// and MSAL, about 6.5 MB of the AOT binary). On unless published with
	/// <c>-p:ShellyAzureIdentity=false</c>; then it's a constant false and
	/// the trimmer drops that code. Callers that take an
	/// <c>azureIdentitySupported</c> flag for tests check
	/// <c>Features.AzureIdentity &amp;&amp; azureIdentitySupported</c>, which
	/// keeps the constant visible to the trimmer.
	/// </summary>
	[FeatureSwitchDefinition(AZURE_IDENTITY)]
	internal static bool AzureIdentity =>
		!AppContext.TryGetSwitch(AZURE_IDENTITY, out bool enabled) || enabled;
}
