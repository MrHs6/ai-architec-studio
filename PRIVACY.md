# AI Archi-Tec Studio — Windows desktop privacy policy

Effective 1 January 2027 · Applies to Studio 1.2.0 for Windows. Published by Hasan Sharif Askari (AI Archi-Tec).

Studio connects local design applications to AI services. Using the desktop app does not require a website account. An AI request leaves your computer even when you work on a local file. Use only material you have permission to share. Remove personal details, confidential plans and secrets before sending anything.

## What happens when you use Studio

- **Setup.** Studio uses your OpenRouter API key to verify access, retrieve model information and authenticate requests billed to your OpenRouter account. Studio sends the key as an authorization credential to OpenRouter. Do not paste it into conversations.
- **Chat and Build.** Local connectors inspect the active application, document and selection. When you ask a question or request a change, Studio can send prompts, previous conversation messages, file or layer names, units, object properties, geometry summaries, selections, command results and errors to OpenRouter. OpenRouter routes content to model providers for inference. Tool results can be included in follow-up calls. Build can change the host document and create exports.
- **Images, files and voice.** Supported attachments or their extracted content can accompany requests. With active-view sharing enabled in Chat, a viewport image may also be included. Check what is visible before sending. Voice input records a temporary WAV and sends audio through OpenRouter for transcription using the OpenAI Whisper model. Avoid recording bystanders.
- **Network services.** GitHub handles release checks and downloads. Services can receive network information such as IP address, request time and client headers. Opening the optional [web workspace](https://ai-arch.ir/privacy) uses a separate session and website policy. Host applications have their own privacy settings.

## Recipients, subprocessors and remote retention

OpenRouter and downstream inference or transcription providers process the submitted content to return results. The actual provider can change with the model, routing and availability. Check the model's provider list and [OpenRouter privacy controls](https://openrouter.ai/settings/privacy) before sharing project data.

Providers may keep usage, billing and security records. Content logging, training use and retention periods depend on account settings, provider policies, safety reviews and legal obligations. Studio cannot guarantee zero retention. See [OpenRouter data handling](https://openrouter.ai/docs/guides/privacy/data-collection), [OpenRouter privacy policy](https://openrouter.ai/privacy) and [GitHub privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). Contact the relevant service for access or deletion of remote records. Removing local data does not recall prior requests.

## Local retention and deletion

Local records can persist across upgrades and uninstall. There is no fixed expiry for saved conversations. Close Studio and the affected host before deleting files. Back up anything you want to keep. Enter these paths in Windows File Explorer.

| Data | How to remove it |
| --- | --- |
| History, drafts, replies and copied references | Under `%LOCALAPPDATA%\AIArchiTec\History`, remove the relevant conversation JSON and matching References folder. Removing the entire History folder clears all local Studio histories for this Windows user. Treat these files as readable project material. |
| Remembered key, model choices and terms acceptance | Windows user protection (DPAPI) protects these settings in `%LOCALAPPDATA%\AIArchiTec\Studio Preview\Preferences\LocalStudio`. Use **Studio settings → Forget and change OpenRouter key** or remove that folder to reset local setup. Revoke exposed keys separately in [OpenRouter](https://openrouter.ai/settings/keys). |
| Connector context and sessions | Review and remove obsolete files in `%LOCALAPPDATA%\AIArchiTec\HostContext` and `%LOCALAPPDATA%\AIArchiTec\Sessions`. |
| Web sessions and temporary audio | Sign out and remove the relevant profile under `%LOCALAPPDATA%\AIArchiTec\Studio Preview\WebWorkspace`. Check Windows `%TEMP%` for leftover Studio recordings after an interruption. |
| Original files, exports and backups | Manage these separately in the host application, export destination, recycle bin and any synced storage. Clearing chat does not undo edits. |

## Privacy requests

Email [Hasan Sharif Askari](mailto:hasansh7664@gmail.com) about access, correction, deletion or privacy questions. Include the Studio version and the service concerned. Never send API keys or confidential files. The publisher cannot directly erase data on your PC or in your independent provider accounts.
