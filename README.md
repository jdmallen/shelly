# shelly

[Video demo of shelly in use in a BASH shell](https://github.com/user-attachments/assets/393cd4bc-a8dd-453f-a964-23ec077d9aac)

A tiny CLI that turns plain-English descriptions into shell commands using an
LLM. Modeled on the (now-discontinued) GitHub Copilot `suggest` / `explain`
CLI, with provider-swappable backends — Anthropic (Claude), Azure OpenAI, or any
OpenAI-compatible endpoint, including models you host yourself.

```text
$ shelly "find the five largest files in this directory"
Thinking...

Suggestion:
du -ah . | sort -rh | head -n 5

e[x]ecute  [e]dit  ex[p]lain  [c]opy  [r]etry  [q]uit
```

## Install

### Download a release

Grab the archive for your platform from the
[Releases](https://github.com/jdmallen/shelly/releases) page and extract the
binary onto your `PATH`. Each archive contains a single self-contained
executable — no .NET runtime needed.

| OS      | Architecture | Archive                               |
|---------|--------------|---------------------------------------|
| Linux   | x64          | `shelly-<version>-linux-x64.tar.gz`   |
| Linux   | arm64        | `shelly-<version>-linux-arm64.tar.gz` |
| macOS   | x64 (Intel)  | `shelly-<version>-osx-x64.tar.gz`     |
| macOS   | arm64 (M1+)  | `shelly-<version>-osx-arm64.tar.gz`   |
| Windows | x64          | `shelly-<version>-win-x64.zip`        |
| Windows | arm64        | `shelly-<version>-win-arm64.zip`      |

The x64 builds need a CPU that supports x86-64-v2 (roughly 2009 or newer:
Intel Nehalem or AMD Bulldozer onward), the minimum for .NET 11. On an older
CPU, shelly exits with "The current CPU is missing one or more of the baseline
instruction sets." For an older x64 CPU, use
[1.8.1](https://github.com/jdmallen/shelly/releases/tag/1.8.1), the last
release built on .NET 10.

Verify the download against `SHA256SUMS.txt` published alongside the release.

**Linux / macOS:**

```sh
tar -xzf shelly-<version>-<rid>.tar.gz
chmod +x shelly
sudo mv shelly /usr/local/bin/
```

**macOS only:** the first run will be blocked by Gatekeeper because the binary
is unsigned. Either right-click → Open once, or run:

```sh
xattr -d com.apple.quarantine /usr/local/bin/shelly
```

**Windows:** extract `shelly.exe` and place it somewhere on `%PATH%`.

**Linux clipboard:** the `[c]opy` action shells out to a system clipboard tool.
Install one of `wl-clipboard` (Wayland), `xclip`, or `xsel` (X11) — whichever
your desktop uses. The clipboard lives in the graphical session, so copy only
works from a local desktop terminal where `WAYLAND_DISPLAY` or `DISPLAY` is set;
over a headless/SSH session there's no clipboard to copy into and `shelly` will
say so. Either way, every other action still works.

### Build from source

Requires the **.NET 11 SDK** (https://dotnet.microsoft.com/download).

```sh
git clone https://github.com/jdmallen/shelly.git
cd shelly
dotnet build -c Release
```

Release binaries are Native AOT: a single self-contained executable with no
JIT and no .NET runtime to install. To build one like the released ones:

```sh
dotnet publish src/JDMallen.Shelly -c Release -r <rid> -o ./out
```

To leave out the `azureIdentity` sign-in, add `-p:ShellyAzureIdentity=false`.
Azure.Identity and MSAL are about 6.5 MB, so on linux-x64 the binary is
8.1 MB instead of 14.6 MB. `apiKey` and `azureCli` still work; a config set to
`azureIdentity` gets an error saying it isn't in the build. Release binaries
include it.

Native AOT links with the platform's own toolchain and cannot cross-compile
between operating systems, so build each OS on that OS:

- **Linux:** `clang` and `zlib1g-dev` (`sudo apt install clang zlib1g-dev`).
- **Windows:** Visual Studio 2022 (or Build Tools) with the "Desktop
  development with C++" workload. For `win-arm64`, also add "MSVC v143 ARM64
  build tools".
- **macOS:** Xcode command line tools (`xcode-select --install`).

Replace `<rid>` with one of `linux-x64`, `linux-arm64`, `osx-x64`,
`osx-arm64`, `win-x64`, `win-arm64`.

To produce archives for every supported platform at once:

```sh
scripts/publish.sh 0.1.0
```

Artifacts land in `dist/`.

## Configure

### Interactive setup

```sh
shelly --config
```

The wizard asks which provider to use (Anthropic, an OpenAI-compatible
server, or Azure OpenAI), then prompts for that provider's settings, showing
each setting's current value in brackets: press Enter to keep it. It
finishes by checking the provider's API key variable and asking before it
saves. Running `shelly` with no arguments opens a menu that offers the same
wizard, alongside asking a question (the default) and `--info`. If the
active provider is missing anything (a setting or its API key variable), the
menu lists it next to Configure:

```
  2) Configure (needs setup: ANTHROPIC_API_KEY_SHELLY)
```

The wizard writes the config file described below; you can still edit that
file by hand.

### API keys (environment variables)

API keys are never stored in the config file. Each provider reads its key from
one environment variable:

| Provider          | Variable                   |
|-------------------|----------------------------|
| Anthropic         | `ANTHROPIC_API_KEY_SHELLY` |
| Azure OpenAI      | `AZURE_OPENAI_API_KEY`     |
| OpenAI-compatible | `OPENAI_API_KEY_SHELLY` (optional: self-hosted runners usually accept anonymous requests) |

Azure OpenAI can skip the key and sign in with Microsoft Entra ID instead; see
[Keyless sign-in](#keyless-sign-in-microsoft-entra-id).

> The Anthropic key is named `ANTHROPIC_API_KEY_SHELLY` (not
> `ANTHROPIC_API_KEY`) so it doesn't collide with other tools, notably Claude
> Code, that read the generic name.

**Windows:** `shelly --config` offers to save the key as a user environment
variable for you (typing shows `*`). It's saved along with the config, so
answering no to "Save changes?" leaves it unset. Terminals opened afterwards
see it.

**Linux / macOS:** shelly doesn't edit your shell's startup files. If the key
isn't set, the wizard prints the line for the shell you're running it from
and the file it belongs in, for example:

```sh
# ~/.zshrc or ~/.bashrc
export ANTHROPIC_API_KEY_SHELLY='<your-key>'
```

```fish
# fish: run once; universal variables persist without a startup file
set -Ux ANTHROPIC_API_KEY_SHELLY '<your-key>'
```

### Config file

A config file is auto-created on first run at:

- **Linux / macOS:** `~/.config/shelly/config.json`
- **Windows:** `%APPDATA%\shelly\config.json`

Default contents:

```json
{
  "provider": "anthropic",
  "anthropic": {
    "model": "claude-haiku-5-5"
  },
  "azure": {
    "endpoint": "",
    "deployment": "",
    "maxTokens": 500,
    "reasoningModel": false,
    "timeoutSeconds": 30,
    "auth": "apiKey",
    "tenantId": "",
    "tokenScope": ""
  },
  "openai": {
    "baseUrl": "",
    "model": "",
    "timeoutSeconds": 300,
    "maxTokens": 2048
  },
  "pipedInput": {
    "confirmKilobytes": 64,
    "maxKilobytes": 4096
  },
  "showTokenUsage": true
}
```

`provider` is `"anthropic"`, `"azure"` or `"openai"` (`"local"` is accepted
as an alias). You can pin a different Anthropic model with `anthropic.model`.

### Azure OpenAI

Set `provider` to `"azure"` and fill in the `azure` block:

- `azure.endpoint`: the resource host only, e.g.
  `https://<your-resource>.openai.azure.com` or
  `https://<your-resource>.services.ai.azure.com`. A trailing `/openai` or
  `/openai/v1` pasted from the portal is ignored.
- `azure.deployment`: your deployment name.
- `azure.maxTokens`: the generation budget, sent as `max_completion_tokens`.
- `azure.reasoningModel`: set `true` for a reasoning deployment (o-series,
  gpt-5 and later reasoning models). These reject sampling parameters, so
  shelly then stops sending `temperature`.
- `azure.timeoutSeconds`: how long to wait for a reply, default `30`. Raise
  it for a reasoning deployment with a larger `maxTokens` if requests time
  out.

A reasoning deployment spends its hidden thinking from the same budget, so
pair `reasoningModel: true` with a larger `maxTokens`, e.g. `2048`; too small
a budget returns an empty answer ("No suggestion received").

**Deprecated:** the `AZURE_OPENAI_ENDPOINT_HOST` and `AZURE_OPENAI_DEPLOYMENT`
environment variables still work when `azure.endpoint` / `azure.deployment`
are empty, but shelly prints a warning when it falls back to them. Running
`shelly --config` once offers their values as the defaults, so saving moves
them into the config file; you can then unset them.

#### Keyless sign-in (Microsoft Entra ID)

For resources that use role-based access instead of API keys, set
`azure.auth` to `"azureCli"` (or pick it in `shelly --config`). shelly then
gets a Microsoft Entra ID token from the Azure CLI and sends it in place of
`AZURE_OPENAI_API_KEY`, which no longer needs to be set:

```json
"azure": {
  "endpoint": "https://<your-resource>.openai.azure.com",
  "deployment": "gpt-6-luna",
  "reasoningModel": true,
  "maxTokens": 2048,
  "auth": "azureCli",
  "tenantId": "",
  "tokenScope": ""
}
```

1. Install the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli)
   2.54 or later, so `az` is on your PATH.
2. Sign in once (shelly never runs this for you):

   ```sh
   az login --scope https://ai.azure.com/.default
   ```

3. Your account needs the **Cognitive Services OpenAI User** role on the
   resource. Owner and Contributor are not enough, and a new role assignment
   can take up to 5 minutes to apply.

Settings:

- `azure.auth`: `"apiKey"` (the default), `"azureCli"`, or `"azureIdentity"`
  (below).
- `azure.tenantId`: the tenant to sign in to, as a GUID or a domain such as
  `contoso.onmicrosoft.com`. Leave it empty to use az's current tenant. Set it
  when your account belongs to more than one tenant, and pass the same value
  to `az login --tenant`.
- `azure.tokenScope`: leave empty for `https://ai.azure.com/.default`.
  `https://cognitiveservices.azure.com/.default` also works.

shelly asks az for a token on the first request of a run (about half a
second) and reuses it until shortly before it expires. `shelly --info` shows
the tenant, the scope, where az was found, and the matching `az login`
command; it never shows a token. If a request fails with 401 or 403, the
error lists the usual causes (role, propagation delay, endpoint, scope).

#### Keyless sign-in without the Azure CLI

Set `azure.auth` to `"azureIdentity"` (or pick "browser sign-in" in
`shelly --config`) to sign in through your browser instead, with no `az`
needed. The first request of the first run opens the sign-in page; after that
shelly remembers the sign-in and gets tokens silently. The role in step 3
above still applies. Release binaries include this sign-in; a build from
source with `-p:ShellyAzureIdentity=false` leaves it out.

```json
"azure": {
  "endpoint": "https://<your-resource>.openai.azure.com",
  "deployment": "gpt-6-luna",
  "auth": "azureIdentity",
  "credential": "interactiveBrowser",
  "tenantId": "<your tenant id>"
}
```

`azure.credential` picks the sign-in:

| Value                          | Signs in with                                                      |
|--------------------------------|--------------------------------------------------------------------|
| `interactiveBrowser` (default) | A browser window.                                                  |
| `deviceCode`                   | A code you enter at a sign-in page on any device (no local browser needed). |
| `default`                      | Azure.Identity's `DefaultAzureCredential`: environment variables, managed identity, then developer tools. |
| `azureCli` / `azd`             | The signed-in Azure CLI or Azure Developer CLI.                    |

**A personal Microsoft account (outlook.com, or a gmail address added to a
tenant) needs `azure.tenantId`**, or sign-in fails with "Selected user account
does not exist in tenant 'Microsoft Services'". `az account show --query
tenantId` prints it.

Where things are kept:

- **Tokens:** in an encrypted cache in your system keyring (libsecret on
  Linux, Keychain on macOS, DPAPI on Windows), never in plain text. Without a
  keyring (over SSH, or in a container), use `"azureCli"` instead.
- **The account and tenant ids** (no tokens): `auth-record.json` next to
  `config.json`. Delete it to sign in again.

`shelly --info` shows the credential, tenant, scope, and whether a sign-in is
saved.

### Local and other OpenAI-compatible models

Set `provider` to `"openai"` (`"local"` is accepted as an alias) and fill in the
`openai` block. This works with anything that speaks the OpenAI
`/v1/chat/completions` API — openai.com itself, or a self-hosted runner such as
llama.cpp, llama-swap, Ollama, vLLM, or LM Studio:

```json
{
  "provider": "openai",
  "openai": {
    "baseUrl": "http://10.10.0.20:8080/v1",
    "model": "thinkingcap-27b-q4km",
    "timeoutSeconds": 300,
    "maxTokens": 2048
  }
}
```

| Field            | Notes                                                                                                    |
|------------------|----------------------------------------------------------------------------------------------------------|
| `baseUrl`        | API root **including** the version segment, excluding `/chat/completions`. Required.                     |
| `model`          | The model name as your server reports it — check `curl <baseUrl>/models`. Required.                      |
| `timeoutSeconds` | Default `300`. A cold model has to load its weights from disk before generating, which can take minutes. |
| `maxTokens`      | Default `2048`, versus `500` for the hosted providers. See the note on reasoning models below.           |
| `reasoningModel` | Optional. For OpenAI's own reasoning models; see below. Leave it out for self-hosted runners.            |

**OpenAI reasoning models (o-series, gpt-5).** openai.com expects their budget
as `max_completion_tokens` rather than `max_tokens`, and they don't take a
`temperature`. shelly sends that form when `reasoningModel` is `true`. Left
out, it guesses from `model`: ids starting with `o1`, `o3`, `o4` or `gpt-5`
count, except the `gpt-5` chat models. Set it to `true` or `false` if the
guess is wrong, e.g. for a fine-tune with its own name. `shelly --info` shows
what was decided.

**Reasoning ("thinking") models work, with two caveats.** Their thinking block
is stripped before you see the suggestion, whether the server splits it into
`reasoning_content` or inlines it as `<think>…</think>`. But the block is still
generated, and it is spent from the same `maxTokens` budget — so if you set
`maxTokens` too low, generation is cut off mid-thought and shelly reports "No
suggestion received from API" rather than passing raw reasoning off as a shell
command. Raise `maxTokens` if you see that, or pick a non-reasoning model.

**Note on quality:** output quality tracks the model you point at, and a small
quantized model follows instructions less reliably than the hosted providers.
Use `ex[p]lain` before `e[x]ecute` on anything you didn't expect.

## Use

```sh
shelly describe what you want to do
```

Or run `shelly` with no arguments for a menu: ask a question (the default;
press Enter), configure, show `--info`, or exit (`0` or Esc). In the wizard,
`0` or Esc at the provider menu goes back without changing anything. When
input is piped in, the menu is skipped and shelly reads the prompt directly, as
before. Piped input is sent whole; past 64 KB shelly shows its size and an
estimated token count and asks on the terminal before sending it (with no
terminal to ask, as under cron, it sends nothing and exits 1). If the input is
still arriving after a moment (`tail -f app.log | shelly`), it asks with the
size so far instead of waiting for the end, and a yes sends what has arrived
within about another second. A slow pipe that pauses can be cut short that
way; to send all of it, save it to a file first (`shelly < big.log`). Past
4 MB (about a million tokens) shelly stops reading and sends nothing, even
after a yes, so `yes | shelly` exits 1 right away. The limits are
`pipedInput.confirmKilobytes` and `pipedInput.maxKilobytes` in
`config.json`; `0`, `null` or a negative value removes that limit.

With a prompt in the arguments, piped input is sent along as context for it,
within the same limits:

```sh
cat error.log | shelly fix the permission problem in this
```

If piped input hasn't ended after a second, shelly says it's still waiting,
on stderr or, when that's captured, on the terminal itself, so a pipe that
stays open doesn't hang it in silence; Ctrl+C stops it. With a prompt in the
arguments, no terminal at all and nothing piped after 3 seconds, as when an
editor plugin runs shelly with a stdin it never writes to, shelly sends the
prompt on its own and says so on stderr.

In a loop that reads its own input (`while read f; do ... done < list`),
shelly would read the rest of the list too, as `ssh` does without `-n`. Give
it `< /dev/null` there: `shelly describe "$f" < /dev/null`.

Quotation marks around the prompt are optional — `shelly` joins all positional
arguments into a single prompt. Use quotes only when the prompt contains
characters your shell would otherwise interpret (pipes, redirects, semicolons,
`!`, glob patterns, etc.):

```sh
shelly "find files modified in the last 24h and pipe to wc -l"
```

Options are only read before the prompt starts: once the first prompt word
appears, everything after it is prompt text, so `shelly find files with grep
-r` needs no quoting (and `shelly list files --help` asks the model rather
than showing help). A prompt that starts with a dash would be read as an
option. Put `--` first to end option parsing; everything after it is the
prompt:

```sh
shelly -- -la but sorted by size
```

To check which provider, endpoint and model shelly will use (and which shell
it detected) without sending anything:

```sh
shelly --info
```

API keys are reported only as set or not set, never shown.

shelly exits `1` when the model request fails or returns no suggestion, so
scripts can tell an error from a normal quit.

At the suggestion menu:

| Key       | Action                                                                                                                                                         |
|-----------|----------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `x`       | Execute the suggested command in the shell you ran `shelly` from ([see below](#shell-detection))                                                              |
| `e`       | Edit — drop the command onto your next prompt, unexecuted, to tweak before running (requires [shell integration](#edit-on-the-command-line-shell-integration)) |
| `p`       | Explain what the command does                                                                                                                                  |
| `c`       | Copy the command to the clipboard and quit                                                                                                                     |
| `r`       | Retry — optionally type a refinement to nudge the model                                                                                                        |
| `q` / Esc | Quit without doing anything                                                                                                                                    |

The `[e]dit` and `[c]opy` options only appear when they can actually work:
`edit` requires the shell wrapper below, and `copy` requires a graphical
session with a clipboard tool (so it's hidden over headless/SSH sessions).

### Token usage

After the menu options, shelly shows in faded text how many tokens this run
has used so far, counting every suggestion, retry and explanation. Nothing is
shown when the provider doesn't report usage (some self-hosted runners don't).
Set `"showTokenUsage": false` in `config.json` to hide it; usage is still
added to the lifetime totals.

When the run ends, its tokens are added to lifetime totals in `usage.json`
(`~/.local/share/shelly/` on Linux, `%LOCALAPPDATA%\shelly\` on Windows,
`~/Library/Application Support/shelly/` on macOS). `shelly --info` shows the
total and the average per run:

```text
  usage log: /home/me/.local/share/shelly/usage.json
  footer:    shown after the menu (showTokenUsage)
  total:     12,345 tokens (10,000 in, 2,345 out) over 42 runs since 2026-11-06
  average:   294 tokens per run (238 in, 56 out)
```

Runs whose provider reported no usage are not counted, so they don't pull the
average down. Delete `usage.json` to start the totals over.

### Shell detection

shelly writes commands for the shell you run it from, and `[x]` executes them
in that same shell. Run it from fish and you get fish syntax; from PowerShell,
cmdlets; from `dash` or `sh`, POSIX-only commands with no bashisms. Detected
shells: bash, zsh, POSIX sh (`sh`, `dash`, `ash`, `yash`, `posh`), KornShell,
fish, tcsh/csh, PowerShell 7 (`pwsh`), Windows PowerShell 5.1, `cmd.exe`,
Nushell and Elvish.

shelly finds the shell by walking up its parent processes to the nearest known
shell, so `sudo`, `env` or `dotnet run` in between don't hide it. This is the
shell you're actually in, which can differ from your login shell: typing `bash`
inside a zsh session makes shelly answer for bash. If no shell is found among
its ancestors, it falls back to `$SHELL` (`%ComSpec%` on Windows).

To force a shell, set `SHELLY_SHELL` to a name or path:

```sh
SHELLY_SHELL=fish shelly list files by size
```

A shell shelly doesn't know is still passed to the model by name and run with
`-c`.

### Language

shelly's interface is translated into 19 languages, and in those languages
`[p]` (explain) answers in your language too. The menu keys (`x`, `e`, `p`,
`c`, `r`, `q`) are the same in every language. shelly picks the language from
your UI culture: `LC_ALL`, then `LC_MESSAGES`, then `LANG` on Linux and macOS;
the display language on Windows. Anything without a translation uses English.

| Culture   | Language              | Culture | Language   |
|-----------|-----------------------|---------|------------|
| `zh-Hans` | Chinese (Simplified)  | `it`    | Italian    |
| `zh-Hant` | Chinese (Traditional) | `pl`    | Polish     |
| `es`      | Spanish               | `tr`    | Turkish    |
| `pt-BR`   | Portuguese (Brazil)   | `uk`    | Ukrainian  |
| `de`      | German                | `vi`    | Vietnamese |
| `ja`      | Japanese              | `nl`    | Dutch      |
| `fr`      | French                | `cs`    | Czech      |
| `ru`      | Russian               | `sv`    | Swedish    |
| `ko`      | Korean                | `th`    | Thai       |
| `id`      | Indonesian            |         |            |

`LC_ALL` overrides `LANG`, so `LC_ALL=C.UTF-8` keeps shelly in English even
with `LANG=ja_JP.UTF-8`. To try another language for one run:

```sh
LC_ALL=ja_JP.UTF-8 shelly list files by size
```

### Color

shelly colors its menu and messages on a terminal. Set `NO_COLOR` to any
value to turn color off. Output that is piped or captured is never colored.

### Edit on the command line (shell integration)

The `[e]dit` action puts the suggested command onto your **next prompt**
without running it, so you can adjust it first. A program can't type into its
parent shell's input line on its own, so this needs a small wrapper function
that shelly ships with.

**zsh** — source the wrapper from your `~/.zshrc`:

```sh
source /path/to/shelly/shell/shelly.zsh
```

(If you installed only the binary, grab `shell/shelly.zsh` from this repo.) The
wrapper runs the real `shelly`, and when you press `e` it pushes the command
onto your next prompt via zsh's `print -z`. Once it's sourced, the `[e]dit`
option appears automatically.

**bash / fish:** not supported yet. Neither can reliably prefill the next
prompt from a plain function call the way zsh's `print -z` does, so the edit
option simply won't show. `copy` remains the portable alternative.

## Develop

```sh
# Restore + build everything
dotnet build

# Run tests (xunit v3)
dotnet test

# Run locally without publishing
dotnet run --project src/JDMallen.Shelly -- "list files newer than yesterday"
```

Layout:

```
src/JDMallen.Shelly/       # main app
test/JDMallen.Shelly.Tests # xunit v3 unit tests
shell/shelly.zsh           # zsh wrapper enabling the [e]dit action
scripts/publish.sh         # multi-RID release script
.github/workflows/         # CI + release automation
```

### Releasing

A release happens when a commit lands on `main` with a `<Version>` in
`Directory.Build.props` that hasn't been tagged yet. To cut one:

1. Bump `<Version>` in `Directory.Build.props`.
2. Rename the `Unreleased` heading in `CHANGELOG.md` to that version (for
   example `## [1.2.0]`). Its section becomes the release notes.
3. Merge to `main`.

The `release.yml` workflow then builds Native AOT binaries on native
Linux, Windows, and macOS runners (AOT can't cross-compile between operating
systems), packages each RID, generates `SHA256SUMS.txt`, and creates the
GitHub release and the tag (the raw version, no `v` prefix). If the version is
already tagged, the run does nothing.

To try the builds without releasing, run the workflow manually from the
Actions tab (**workflow_dispatch**) with `dry_run` enabled, the default. It
builds every RID and uploads one artifact per RID, without tagging or
releasing, even if the version is already tagged:

```sh
gh workflow run release.yml --ref <branch> -f dry_run=true
```

## LLM Usage Disclaimer
Any prompt you send to the model is sent to your configured LLM provider
(Anthropic, Azure OpenAI, or local) to generate a response. Be mindful of what
you send: secrets or proprietary code in a prompt will be transmitted to that
provider's API. Review your organization's data-handling policies before use.

Generative LLM tools were used to help develop this project; mostly Claude Opus
5.5. That said, every line of code, commit message, and documentation was
reviewed and edited by a human (yours truly) before being committed to the
repository.

## License

MIT
