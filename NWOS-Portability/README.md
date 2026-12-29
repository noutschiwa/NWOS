# NWOS portability boundary

This directory is the language-neutral starting point for the Java/Python
migration. `protocol/module-message.schema.json` defines the version-1 contract
shared with the current .NET host. The Python package mirrors the .NET property
names, numeric permission flags, result values, and four-byte little-endian IPC frame so implementations can be
checked against the same wire format. It also provides OS-independent device
profile classification for PC, laptop, tablet, and phone layouts. The Java
source provides the same classifier without platform APIs or third-party
dependencies. The Python package also contains the first migrated Cardinal
core: a module registry, scope policy, and asynchronous message router.
The router can now be reached over an asynchronous loopback-only IPC client
and server using the existing four-byte little-endian length-prefixed JSON
contract. The server replaces client-supplied source identities with the
configured external-caller identity.

Run the portable contract tests from the repository root:

```powershell
python -m unittest discover -s NWOS-Portability\python
```

From `NWOS-Portability\python`, start the standalone Python core with:

```powershell
python -m nwos_portable
```

On Windows, `NWOS-Setup.exe` (or `Setup.exe`) from GitHub Releases — or the
`NWOS-Setup.bat` wrapper placed beside either file — installs the full WPF
desktop shell and its taskbar by default. The EXEs are built by GitHub Actions
and are not committed to Git. The package includes its .NET runtime, so end
users do not need a separate .NET installation. The setup build still requires
the .NET SDK. Use `Setup.exe --portable` to explicitly install the smaller
Python-only core to `%LOCALAPPDATA%\Programs\NWOS-Portable`.

The portable service accepts authenticated loopback IPC and exposes its
responsive, German-language interface locally on `http://127.0.0.1:47632/`
(Cardinal IPC remains on `127.0.0.1:47631`). The portable service is available for mobile browsers and independent Python
clients. The dashboard now displays System Center metrics and processes and
offers an explicitly confirmed cleanup of top-level temporary files older than
24 hours. Its optional `NWOS-Portable-Desktop.exe` is only a compact status
window; it is not the full NWOS taskbar. The default Setup package instead
bundles the full Windows Cardinal core and WPF taskbar in `Setup.exe`.
Alice can now reversibly quarantine or restore files only inside its explicitly
configured watched directory. These operations are available through the
browser only after a same-origin request and a separate user confirmation;
restore never overwrites an existing file. They are never performed
automatically by a scan. Cardinal IPC continues to hold quarantine and restore
messages for user confirmation rather than executing them directly.
The Python core does not yet start the WPF interface.

The C# and Python chat clients support a local OpenAI-compatible inference
server such as Ollama. Setup checks whether Ollama is already installed. When
it is, the Ollama installer download is skipped and that installation is
activated for the NWOS instance through `Start-NWOS.bat`. To install NWOS with
Ollama and its default model when Ollama is missing, run
`NWOS-Setup.exe --with-local-ai`; this downloads and verifies the official
Ollama installer and downloads `llama3.2`. The large Ollama installer is not
embedded in `Setup.exe`; a local `OllamaSetup.exe` and its matching
`sha256sum.txt` may instead be placed beside Setup.exe for offline installation.
Interactive setup offers the same installation prompt only when Ollama is
missing; `--without-local-ai` skips the check and the prompt.
The default endpoint is `http://127.0.0.1:11434/v1/chat/completions`; optional
`NWOS_LOCAL_AI_URL` and `NWOS_LOCAL_AI_MODEL` values configure a different
loopback server and model. Non-loopback endpoints and redirects are refused so
prompts and selected code context cannot be sent to a remote host in local mode.
Without the provider variable, OpenAI remains the default. Downloading model files requires internet
access; inference then runs locally, without an OpenAI API key.
Alya checks Ollama's `/api/tags` endpoint when its module starts and reports a
missing server or model in its chat status.

On Windows, the Python host can expose an opt-in compatibility endpoint for the
existing `NWOS.Cardinal` named pipe by setting
`NWOS_ENABLE_WINDOWS_NAMED_PIPE=1` before starting it. It uses the shared
length-prefixed JSON contract, replaces caller-supplied module identities, and
keeps the normal permission checks. This is an integration path for migration
work only: the Python host has not replaced the full Cardinal module set, and
the default installer must continue to start the tested .NET host and taskbar.
Do not run both hosts at once; they intentionally compete for the same pipe.
The Python Cardinal now also implements the existing persistent clock-widget
contract (`widget.listTypes`, `widget.list`, `widget.create`, `widget.move`,
`widget.resize`, `widget.setEnabled`, `widget.remove`, and `widget.render`).
Instances share the existing `%LOCALAPPDATA%\\NWOS\\widgets.json` format, so
their configuration can be carried between runtimes.
The portable host also implements the Desktop Shell Cardinal contract for icon
visibility, Smart Boxes, and explicit local filename-index rebuild/search. Its
icon and box state use the existing `icon-visibility.json` and `smartboxes.json`
formats. The WPF taskbar/UI itself is still not ported, and the search index
remains in memory and is only rebuilt on request.
The portable host now also registers Alya: greetings, tone preferences,
Cardinal-mediated security status reports, readiness, and chat messages follow
the existing contract. Tone preferences share `settings.json`; the optional
OpenAI chat uses the standard-library HTTPS client and requires `OPENAI_API_KEY`.
External chat requests receive network scope only while that key is configured.
Marc is now registered for the compatible folder-create, file-rename,
folder-organization, application-launch, and optional chat messages. File
actions retain Cardinal's `FILE_SYSTEM_WRITE` scope requirement and
organization does not recurse or overwrite existing files. Application starts
are queued for explicit same-origin confirmation in the local UI and expire
after two minutes; they never execute directly from an IPC request. Marc's chat
receives network scope only when the API key is configured. Marc can request
closing only an active process it started itself; the local UI lists those
processes and requires confirmation for each close request. It first asks the
process to exit gracefully, then force-terminates it after a five-second
timeout.
The portable Python Marc module does not yet include Cardinal's code-review
handoff or automatic runtime-error review; these workflows are currently
available only in the full Windows host. Neither implementation executes
proposed tests automatically.
The portable System Center module now reports CPU, memory, disk, and process
status; lists processes with protected-system-process labels; performs
non-recursive cleanup of old top-level temporary files; and implements the
reversible current-user Windows Run-key manager. Cardinal still withholds
`SYSTEM_CHANGE` from ordinary portable IPC callers; the local dashboard allows
autostart changes only through its same-origin, explicit confirmation queue.

An Android application is defined under `android/`. The installable debug APK
embeds the portable Python/Cardinal host and opens its local responsive
dashboard. Build it with `Build-Mobile.ps1` after installing JDK 17+, Python
3.13, and Android SDK platform 35/build-tools 35.0.0; set `ANDROID_HOME` or
`ANDROID_SDK_ROOT`. The Gradle 8.13 wrapper is included, and the script writes
`setup.apk` to the repository root.
The mobile app targets Android 7.0+ (API 24+) and currently supports arm64
phones and x86_64 emulators. The APK is debug-signed, so configure a release
signing key before public distribution. It does not replace Android or provide
an iOS app.

The Python host supports Alice's read-only `alice.systemCheck`,
`alice.getRecentEvents`, and `alice.listQuarantined` messages. Set
`NWOS_ALICE_WATCHED_DIRECTORY` to the directory Alice may inspect; new findings
are appended in the compatible JSON Lines format to
`%LOCALAPPDATA%\NWOS\alice-audit-log.jsonl` on Windows. The scan does not modify
or quarantine files. Quarantine, restore, and manual scan operations are not
triggered automatically; quarantine and restore are available in the local
browser UI with explicit confirmation.

The portable Python core does not use .NET. The full Windows taskbar and
Cardinal still use .NET internally, but their runtime is bundled with Setup so
the target PC needs no separate .NET installation. This is a compatibility
step, not completion of the .NET migration. The device classifier accepts the
available display width and device capabilities from its caller, keeping
platform-specific APIs outside shared logic. The checked-in Java source targets
Java 8; compiling it requires a JDK. A Java runtime alone is not sufficient.

The Python IPC transport uses loopback TCP and must not be exposed on a network
interface. Clients and server authenticate with a random, per-user secret:
Windows stores it DPAPI-protected under `%LOCALAPPDATA%\NWOS`, while POSIX
systems restrict the secret file to owner read/write. This prevents other
local user accounts from connecting; processes running as the same user remain
inside the same trust boundary.
