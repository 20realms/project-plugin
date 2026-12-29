# Project Intelligence

Project Intelligence is a project-aware AI development bridge. It gives AI assistants structured, permission-bounded access to real software projects so they can understand codebases before helping developers change them.

The product is designed to grow into a provider-neutral platform with integrations for ChatGPT, Godot, Visual Studio, and other development environments.

## Current status

**Early development — v0.1 workspace foundation**

The first implementation is a local C#/.NET MCP server using the official Model Context Protocol C# SDK.

### Available tools

- `list_projects` — discover explicitly allowlisted project roots.
- `list_files` — inspect a project directory.
- `read_file` — read bounded UTF-8 text files.
- `search_text` — search source and documentation files.
- `get_git_status` — inspect Git status using a fixed read-only command.
- `run_self_tests` — run the repository's fixed .NET test command in an isolated, disposable build workspace.

Workspace access is intentionally read-only. The only automatic deletion is cleanup of a uniquely generated, marker-verified build-session directory owned by the build subsystem. It cannot delete project files and it does not expose arbitrary shell commands.

## Requirements

- .NET 10 SDK
- Git (for the Git status tool)
- An MCP-compatible host

## Configure a workspace

Set `PROJECT_INTELLIGENCE_ROOTS` to the absolute directories the assistant is allowed to inspect.

Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_ROOTS = "C:\\Dev\\Part-Time-Gods;C:\\Dev\\MyOtherProject"
dotnet run --project .\\src\\ProjectIntelligence.Server
```

Linux/macOS shells:

```bash
export PROJECT_INTELLIGENCE_ROOTS="$HOME/dev/Part-Time-Gods:$HOME/dev/MyOtherProject"
dotnet run --project ./src/ProjectIntelligence.Server
```

Restart the server after changing the environment variable. The server only exposes the exact configured project roots; it does not scan the rest of the computer.

## Transports

### Local stdio

The default mode uses MCP stdio for local MCP hosts that can launch a process:

```bash
dotnet run --project ./src/ProjectIntelligence.Server
```

### HTTP for ChatGPT-compatible connections

ChatGPT connects to remote MCP servers, not directly to a bare localhost process. Project Intelligence therefore includes an HTTP MCP mode that binds only to loopback and requires a bearer token. Use an approved Secure MCP Tunnel to connect it without publishing the local port to the internet.

Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_HTTP_TOKEN = "<generate-a-long-random-secret>"
$env:PROJECT_INTELLIGENCE_HTTP_PORT = "3001"
dotnet run --project .\\src\\ProjectIntelligence.Server -- --http
```

Linux/macOS shells:

```bash
export PROJECT_INTELLIGENCE_HTTP_TOKEN="<generate-a-long-random-secret>"
export PROJECT_INTELLIGENCE_HTTP_PORT="3001"
dotnet run --project ./src/ProjectIntelligence.Server -- --http
```

The MCP endpoint is `http://127.0.0.1:3001/mcp` by default. Configure the ChatGPT connection to use the secure tunnel and bearer-token authentication. Never expose this listener directly to the public internet.

Custom MCP server connections in ChatGPT are currently available on supported Business and Enterprise/Edu workspaces on ChatGPT web; account and workspace permissions apply. See [OpenAI's connection guide](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt).

## Run the built-in test suite

The MCP tool `run_self_tests` runs a fixed `dotnet test ProjectIntelligence.sln` command. It does not accept arbitrary commands or project paths. Build artifacts, intermediate files, NuGet packages, CLI state, and test results are directed into one unique session directory under the operating system temporary directory. The session directory is deleted after the process exits, including failed tests and timeouts, only after its ownership marker and path are verified.

For manual development, use an external temporary artifacts directory:

```bash
dotnet test ProjectIntelligence.sln --configuration Release --artifacts-path ./temp-build-artifacts
```

The built-in MCP tool uses a stronger per-run isolated directory and automatically cleans it up.

## Architecture and roadmap

- [Architecture and security boundaries](docs/architecture.md)
- [Product roadmap](docs/roadmap.md)
- [Agent/developer instructions](AGENTS.md)

## Security

Project Intelligence starts with least-privilege defaults:

- Explicit project-root allowlist.
- Project-relative paths only.
- Symbolic links and reparse points are not followed.
- Common build and dependency folders are excluded from recursive search.
- Text reads are limited to 1 MB per file.
- Git integration is read-only.
- No project-file writes, deletes, arbitrary shell execution, package installation, commits, or pushes in v0.1.
- The only automatic deletion is the exact temporary build-session directory created by the build subsystem, after marker, path, and reparse-point checks.
- HTTP mode binds to loopback, requires a bearer token, and validates the Host header.

Do not add private keys, passwords, tokens, or other secrets to project files exposed to an AI assistant.

## License

License selection is pending. No license is granted by this repository until a license file is added.
