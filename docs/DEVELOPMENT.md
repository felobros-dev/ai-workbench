# Development and contributions

AI Workbench is developed using Visual Studio Code™ and tested in Visual Studio™ 2026 on Windows x64. The extension targets .NET Framework 4.8 and packages a WPF tool window in a VSIX.

## Build requirements

- Windows x64.
- Visual Studio™ 2026 with MSBuild and Visual Studio™ extension development tools.
- .NET Framework 4.8 targeting pack.
- .NET 10 SDK for the core test executable.
- Network access for the initial NuGet restore.

Run the following command from the repository root in PowerShell.

~~~powershell
.\build.ps1
~~~

The script compiles Release, runs core and interface checks, validates package contents, and writes the VSIX, SHA-256 checksum, and a synthetic UI snapshot to `artifacts/`.

~~~powershell
.\build.ps1 -NoRestore
.\build.ps1 -ProtocolSmoke
~~~

`-ProtocolSmoke` additionally requires the official Windows Codex CLI. It checks the real local protocol using an isolated CLI home, without making an inference request. VSIX packaging uses Visual Studio™ MSBuild.

## Experimental Visual Studio™ instance

~~~powershell
.\tests\Start-TestIde.ps1
.\tests\Start-TestIde.ps1 -Solution "C:\Projects\Example\Example.sln"
~~~

This builds and installs the extension in the `AIWorkbenchDev` experimental profile, opens Visual Studio™, and checks that the tool window is visible. Save your work and close that experimental instance before updating it. API conversations are temporary, so copy any response you need before restarting.

The experimental instance has its own IDE preferences. Provider accounts and CLI credentials can still belong to the same Windows user. Use a disposable project for file-editing checks.

## Project structure

| Location | Purpose |
|---|---|
| `src/AI Workbench` | Extension, WPF UI, provider integrations, localization resources, package manifest, and icon |
| `tests/AIWorkbench.Tests` | Core and protocol checks with simulated providers |
| `tests/AIWorkbench.UiSmoke` | Interface, persistence, localization, and terminal checks |
| `tests/*.ps1` | Experimental IDE launch and integration checks |
| `build.ps1` | Release build, tests, and package validation |

Codex uses the official app-server over local standard input/output. Claude Code, Grok Build, and Antigravity integrations use official CLI tools. Direct API connections share request and file-tool handling while retaining separate provider profiles.

## Translations

English panel text is in `Localization/Strings.resx`. Italian, Spanish, and French translations are in the corresponding `Strings.<language>.resx` files. Preserve resource keys, placeholders, and significant whitespace when editing values.

IDE menus are defined in `Commands.<language>.vsct`, and option-page resources in `VSPackage.<language>.resx`.

To add a language, create the translated resources, register it in `LanguageChoices.Codes`, add the menu/resource entries to the project following an existing language, and extend localization and packaging checks.

## Contributing

Open an issue for a substantial change so its intended behavior can be discussed. Submit changes through a pull request with a concise explanation and the checks you ran. Submit contributions only when you have the right to license them under this project's MIT License. Identify third-party code and preserve its required notices. Contributors retain copyright in their work.

Keep changes focused. Preserve existing profiles and settings when changing provider behavior. Clearly distinguish simulated tests from live-account testing, and document provider-specific prerequisites.

Run `build.ps1` before submitting. If your change affects authenticated behavior, state which provider, authentication method, CLI version, and model you tested. Keep credentials, account identifiers, private prompts, internal endpoints, IDE caches, generated build outputs, and personal paths out of commits and screenshots.

Use GitHub Issues for sanitized bug reports and feature requests. Support and review are provided as time permits.

## Provider configuration

| Provider | Required settings |
|---|---|
| OpenAI | Choose ChatGPT subscription access through Codex, or API access with an OpenAI API key. |
| Anthropic | Choose Claude Code subscription access, or API access with an Anthropic API key. |
| Local / LAN | Enter the server's base URL including port and API prefix, such as `http://localhost:1234/v1`. Add a key if the server requires one. |
| Google Gemini | Use a Gemini API key. The subscription integration uses the official Antigravity Windows CLI. |
| Mistral AI | Use a Mistral workspace API key. Billing follows the workspace's API allowance and payment settings. |
| Alibaba Cloud / Qwen | Choose API, Token Plan, or Coding Plan. Match the endpoint and region to the key. A workspace-specific endpoint can be entered where supported. |
| Microsoft Azure OpenAI | Enter the HTTPS resource URL and the exact deployment name. Use a resource key, or Entra ID with tenant ID, client ID, and client secret for an application with inference access. |
| DeepSeek | Use a key from DeepSeek Platform and retrieve the available models. |
| Kimi | Choose Moonshot API or Kimi Code subscription access. Use the corresponding key and international or China endpoint. |
| xAI / Grok | Use an xAI API key, or sign in through the official Grok Build Windows CLI for subscription access. |

**Retrieve models** loads the service's catalog. Where manual model entry is available, use the model ID shown in your provider account. Azure requires a deployment name.

**Test model** sends a short request using the chosen profile's quota or API credits. The status indicator beside the active provider/model is orange while connecting, green after connection is confirmed, and red when disconnected or a connection attempt fails; hover over it for localized status details. For API/local profiles, green reflects the last successful model test or response, rather than a continuous server health check.

Click the red indicator to retry the active provider with its saved settings. Codex reconnects through its existing connection workflow; official terminal integrations restart or recheck their session. API/local integrations send the same short test as **Test model**, which can use quota or credit. Unsaved provider selections and edits are not applied by this action. The button is disabled while a retry is running; failure leaves the indicator red and shows details in the panel.

At IDE startup, the extension loads in the background and restores the panel for the last configured provider without activating it over the current document. Each panel makes one initial connection attempt using the saved provider, access method, and model. Claude subscription access launches Claude Code. Codex and official terminals wait until a solution or configured fallback workspace is available; direct API/local profiles can be tested before a solution is opened. Repeated pane load events do not repeat the attempt. A failed initial connection remains available for manual retry. A fresh installation without a configured profile does not connect automatically. API/local restoration uses the same quota-consuming short test as reconnect.

The expandable AI settings area uses a bounded dark gray background and compact controls. Hover over each field or action for localized help. The provider selector labels OpenAI as **ChatGPT (OpenAI)** and Anthropic as **Claude (Anthropic)**; the selected access method still determines subscription or API use.

**Save**, or clicking **AI** again, activates the profile and collapses the settings. If the active profile is not already connected, the plugin automatically retries with the newly saved settings. For API/local profiles this sends the same short test as **Test model** and can use quota or credit. The indicator stays orange until the attempt finishes, then turns green or red. Saving an already verified connection does not send another test. Invalid settings or a storage error leave the panel open and do not start a connection. Switching provider or settings starts a fresh conversation. The plugin does not automatically switch providers or billing methods after a failure.

**Maximum waiting time (minutes)** sets the HTTP request deadline for a direct API or local/LAN profile. Existing profiles default to 5 minutes. Use a longer value for slow local models, or `0` to disable the plugin's automatic deadline. **Stop** still cancels an unlimited request. Values from 0 to 1440 minutes are accepted, including decimals in the current locale. The value is saved separately for each provider profile. Server-side and proxy limits remain independent. This option does not change the official CLI agents' own timeouts.

## Usage and account balance

The usage footer remains below the chat buttons when the AI settings are collapsed. It follows the saved, active provider rather than an unsaved selection in the AI panel.

- Codex subscription access reads account rate limits through the official app-server protocol, including remaining percentages and reset details.
- DeepSeek API reads the available balance using the documented [user balance endpoint](https://api-docs.deepseek.com/api/get-user-balance/).
- Kimi API reads the documented [account balance endpoint](https://platform.kimi.ai/docs/api/balance). The international and China endpoints use their respective credentials, portals, and currencies. Kimi Code subscription usage is separate and opens its own console.
- Claude Code reports remaining 5-hour and weekly subscription quotas through the documented [status-line input](https://code.claude.com/docs/en/statusline#rate-limit-usage). A recent CLI version and a supported subscription are required. The counters normally arrive only after the session's first response; missing or expired windows remain unavailable instead of being inferred from token counts. The official usage page remains available.
- Other cloud integrations open their usage portal, account console, or official quota guide. Terminal integrations also provide their own `/usage` command. These links do not grant the plugin access to the account's browser session.
- Local/LAN servers are identified as having no standard account-quota endpoint. The plugin does not estimate remaining credit from token counts.

Supported balances refresh when the panel loads, the profile is saved, a chat request completes, and every two minutes. **Refresh** performs a read-only quota or balance request without sending an inference prompt. Failures are shown as unavailable, with details in the tooltip; they do not disconnect the chat. Switching profiles cancels the previous balance read and prevents a late result from overwriting the active provider's status.

Balance integrations have automated contract tests. Live testing with DeepSeek or Kimi accounts is still pending. The plugin does not request additional organization-wide administrative credentials to obtain usage for other providers.

For Claude Code, the plugin passes a session-only `--settings` file configuring a local PowerShell status-line collector. This overrides a custom status line only inside the embedded CLI session; global and project settings are not edited. Only quota percentages, reset timestamps, and a collection timestamp are written into an isolated session folder under the current user's local application data. No OAuth token, credential file, transcript, prompt, or response text is read from disk by the collector or retained from its input. Files are removed when the embedded terminal closes.

Updates follow the CLI's status-line events; the plugin makes no additional Anthropic HTTP requests or inference calls for monitoring. **Refresh** rereads the latest local sample, while the tooltip shows when it was collected. Usage from other applications may be newer on the provider's portal. Expired windows disappear automatically. After using **Sign in with Claude**, saving the AI panel starts a new embedded session before quota updates resume, so the previous session's counters are not carried over.

Automated tests run the actual PowerShell collector with synthetic status-line input and verify file notifications, data minimization, quota expiry, session isolation, and localized UI updates. A full authenticated Claude conversation has not been repeated as part of these automated tests.

## File access and privacy

Prompts, attached content, and file content read by the model are sent to the configured service. Provider terms, subscription entitlements, and charges apply.

Codex requests also include the current solution path and project names as automatic IDE context. This technical block is omitted from the rendered user message and from loaded chat history and session previews, including the previous context format. It remains available to the model. User-supplied text, explicit attachments, and assistant answers remain visible.

Direct API and local/LAN profiles offer **Chat only**, **Read-only files**, and **Read and write files**. Write access exposes `list_files`, `read_file`, `propose_edit`, `create_file`, and `delete_file` to a model/server that supports tool calls. Writing code in a chat response alone does not create a file; ask the model to use the project tools.

Write access has a separate, per-profile **Intervention level**:

| Level | Confirmation required |
|---|---|
| Ask for approval (default) | Every creation, edit, and deletion. |
| Approve for me | Deletions; creation and editing are automatic. |
| Full access | None for these file operations within the workspace. |

Pending operations appear with their path and preview in the approval card and **Changes**. Approve once or use **Apply** in Changes; **Decline**, **Discard**, and **Stop** prevent the pending operation. The model receives the actual operation result before its next request. Cancellation does not roll back earlier completed operations.

API/local tools use paths relative to the active solution/workspace. They reject traversal, absolute paths, Windows device paths, links/junctions, directory deletion, and protected metadata/build folders such as `.git`, `.vs`, `bin`, and `obj`. Full access retains those restrictions and does not add shell execution. Creation makes missing parent directories and refuses to overwrite an existing file. Reading and writing support UTF-8 text up to 128,000 bytes; deletion also supports binary files. Edits require a prior read and an unambiguous exact replacement. File changes detected since preparation cause the operation to fail rather than overwrite or delete the changed file.

Save pending editor documents before enabling writes; writes are blocked while the active workspace has unsaved editor changes. A workspace change also blocks pending writes. Files are created on disk; project formats requiring explicit file inclusion may also need their project file updated. Check the resulting changes before building or committing.

Codex and official CLI agents use their own tools and permission workflows. Their access modes can have different scopes and may allow edits without a separate confirmation for each write.

Fenced code blocks in the plugin's rendered chat have a permanent border and **Copy code** button. Copy includes only that block's contents and preserves indentation, text selection, and chat scroll position. Normal response text remains selectable. Embedded official CLI terminals retain their own rendering and clipboard controls.

Direct credentials entered in the panel are stored using Windows DPAPI for the current Windows user. An environment-variable name can be used instead. CLI sign-in and session storage are managed by the respective official tools. Local and private-LAN HTTP connections transmit content and credentials without HTTPS encryption.

The extension adds no telemetry service of its own. Configured providers and CLI tools have their own network behavior. Cancelling a request does not undo changes already made.

## External service terms

Install official CLI tools from their respective providers and authenticate using your own account. CLI binaries are obtained separately and run as supplied by the provider. The plugin does not distribute provider credentials, subscription access, or inference credits.

Provider account terms, usage policies, regional availability, and charges apply independently of this project's MIT License. Each user is responsible for having permission to send project content to the selected service.

The Claude Code integration launches the user's installed official CLI and delegates account sign-in to that tool. Its current terms and supported uses are described in [Anthropic's legal and compliance documentation](https://code.claude.com/docs/en/legal-and-compliance).

When changing integrations, review the provider's current authentication and distribution requirements. Do not copy subscription tokens into API clients, modify provider binaries, or claim that this project conveys third-party service rights.

## Release packaging and attribution

The VSIX includes the project's MIT LICENSE and dependency notices. The Terminal component's pinned upstream revision and full notices are recorded under the extension's ThirdPartyNotices directory. Preserve these files when redistributing the package.

The Release configuration maps compiler-generated source paths to a neutral location so build-machine paths are omitted from the distributed extension. Public screenshots and reports should be checked for personal information before uploading.
