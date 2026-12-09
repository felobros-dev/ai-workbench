# AI Workbench

An independent AI assistant extension compatible with **Visual Studio™ 2026 on Windows x64**. Chat with AI models, explore your project, and work with source files from a dockable panel inside the IDE.

Developed using **Visual Studio Code™**. Tested with **Visual Studio™ 2026 on Windows x64**.

[Download the beta](https://github.com/felobros-dev/ai-workbench/releases) | [Report an issue](https://github.com/felobros-dev/ai-workbench/issues) | [Build and contribute](docs/DEVELOPMENT.md)

## Features

- Select a provider, authentication method, and model from the expandable **AI** panel.
- Use OpenAI subscription access through Codex and Anthropic subscription access through Claude Code.
- Configure API connections for OpenAI, Anthropic, Google Gemini, Mistral AI, Alibaba Cloud/Qwen, Microsoft Azure OpenAI, DeepSeek, Kimi, and xAI/Grok.
- Connect to local or LAN inference servers exposing an OpenAI-compatible API.
- Save separate profiles with model settings, output limits, and file-access permissions.
- Create, edit, and delete project files through supported API/local models, with three approval levels.
- Copy framed code blocks directly from the rendered chat.
- Use an interface available in English, Italian, Spanish, and French.

Tools, streaming, session history, usage reporting, and file-editing workflows depend on the selected integration. API conversations are currently temporary.

Account usage stays at the bottom of the panel. Codex shows remaining subscription quotas. Claude Code reports its 5-hour and weekly quotas through its documented status line after a response, when supported by the installed CLI and subscription. DeepSeek and Kimi API can show the available balance. Other cloud integrations provide access to the provider's usage portal or official quota guide. Local/LAN servers have no standard account-quota endpoint.

## Installation

1. Download `AIWorkbench-0.3.21.vsix` from **Releases**. The beta package is unsigned.
2. Close Visual Studio™, run the VSIX installer, and select your Visual Studio™ installation.
3. Reopen Visual Studio™ and your solution.
4. Open **View > Other Windows > AI Workbench**.
5. Open **AI**, configure your provider, select a model, and save.

Subscription access through Codex or Claude Code requires the corresponding official Windows CLI. Direct API connections require credentials from the selected provider. Local connections require a running inference server.

Choose the interface language in **Tools > Options > AI Workbench > General**, then restart Visual Studio™. IDE menu translations follow Visual Studio™'s language.

## Provider setup

Choose your provider in **AI**, enter the matching credentials or server address, and use **Retrieve models**. Azure requires the exact deployment name. **Test model** sends a short request using the profile's quota or API credits.

Click **Save** or **AI** again to activate the profile. Detailed settings for each provider are in the [configuration guide](docs/DEVELOPMENT.md#provider-configuration).

For slow local models, increase **Maximum waiting time (minutes)** in the AI panel. The default is 5 minutes; `0` disables the plugin's automatic timeout while keeping **Stop** available. The field's tooltip explains this behavior.

## Testing status

Manual testing by the maintainer has covered the following integrations.

| Integration | Manual testing |
|---|---|
| OpenAI subscription through Codex | Tested |
| Anthropic subscription through Claude Code | Tested |
| Local/LAN OpenAI-compatible connection using Unsloth | Tested |
| Other providers and authentication methods, including cloud API access | Awaiting live-account testing |

Automated tests cover settings, protocol handling, simulated provider responses, file creation/editing/deletion, approval and cancellation, code-block copying, and the localized interface. They provide additional checks for integrations awaiting live-account testing.

The new Claude Code quota collector has automated tests and an isolated CLI initialization check; verification of its quota display with a live subscription is still pending.

This is a **beta**. Please validate your chosen provider with your own account before relying on it, and report compatibility issues through GitHub Issues.

## File access and privacy

Prompts and supplied project content are sent to the configured service. File access and approval depend on the selected permissions; official CLI agents use their own permission workflows.

Direct credentials saved through the panel are protected using Windows DPAPI for the current Windows user. The extension adds no telemetry service of its own. Provider terms and charges apply.

For API/local profiles, choose **Read and write files** and an intervention level in **AI**:

| Level | Behavior |
|---|---|
| Ask for approval | Requests confirmation before each creation, edit, or deletion. |
| Approve for me | Creates and edits automatically; asks before deleting. |
| Full access | Creates, edits, and deletes automatically within the workspace. |

The selected model/server must support tool calls. Codex and official CLI agents retain their own permission workflows. Code-block frames and copy buttons apply to the plugin's rendered chat; embedded CLI terminals retain their own display controls.

Read the [file access and privacy details](docs/DEVELOPMENT.md#file-access-and-privacy) before enabling writes or configuring a server.

## Contributors & acknowledgements

**felobros** is the project creator and maintainer.

Development was assisted by **OpenAI Codex**.

Microsoft, Azure, Visual Studio™, Visual Studio Code™, and Windows are trademarks of the Microsoft group of companies. All other trademarks are the property of their respective owners.

This project is independently maintained by felobros and is not affiliated with, sponsored by, or endorsed by Microsoft, OpenAI, Anthropic, or any other referenced provider.

## License and support

Copyright (c) 2026 felobros. Released under the [MIT License](LICENSE), which permits personal and commercial use, modification, and redistribution subject to its terms. The software is provided as is, without warranty, subject to the MIT License and applicable law. Third-party components retain their own licenses. Access to external services remains subject to each provider's terms.

Dependency licenses and trademark notices are listed in [third-party notices](THIRD-PARTY-NOTICES.txt).

Support is provided as the maintainer's time permits. For bug reports, include the plugin version, Visual Studio™ version, provider, and sanitized reproduction steps.
