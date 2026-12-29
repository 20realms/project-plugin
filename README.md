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

Version 0.1 is intentionally read-only. It does not modify or delete project files and does not execute arbitrary shell commands.

## Requirements

- .NET 10 SDK
- Git (for the Git status tool)
- An MCP-compatible host that supports local stdio servers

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

## Build

```bash
dotnet restore ProjectIntelligence.sln
dotnet build ProjectIntelligence.sln
```

## Architecture and roadmap

- [Architecture and security boundaries](docs/architecture.md)
- [Product roadmap](docs/roadmap.md)
- [Agent/developer instructions](AGENTS.md)

## ChatGPT integration

The current executable uses MCP stdio transport for local MCP hosts. This is not by itself a remote MCP endpoint for ChatGPT web. A supported ChatGPT deployment will require a secure remote MCP endpoint and a paired local agent/relay so ChatGPT can request access without exposing a developer's machine directly to the public internet. That integration is planned separately.

## Security

Project Intelligence starts with least-privilege defaults:

- Explicit project-root allowlist.
- Project-relative paths only.
- Symbolic links and reparse points are not followed.
- Common build and dependency folders are excluded from recursive search.
- Text reads are limited to 1 MB per file.
- Git integration is read-only.
- No file writes, deletes, arbitrary shell execution, package installation, commits, or pushes in v0.1.

Do not add private keys, passwords, tokens, or other secrets to project files exposed to an AI assistant.

## License

License selection is pending. No license is granted by this repository until a license file is added.
