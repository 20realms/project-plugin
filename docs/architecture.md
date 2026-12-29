# Architecture

Project Intelligence is designed as a provider-neutral development platform. The first implementation is a local C#/.NET MCP server.

## Initial components

- **MCP server:** exposes project context tools to an MCP-compatible host.
- **Workspace registry:** restricts access to directories explicitly listed in `PROJECT_INTELLIGENCE_ROOTS`.
- **Workspace tools:** list projects, list directory entries, read text files, and search source files.
- **GitHub repository adapter:** reads files, creates isolated test branches, commits approved edits, checks open pull requests, and deletes only marker-verified test branches through the GitHub REST API.
- **Safe editing tools:** stage complete file replacements with previews and blob-SHA concurrency checks; explicit approval is required before a GitHub commit.
- **Diagnostics:** parses .NET compiler and analyzer output into structured file/line/code records.
- **Branch build tools:** wait for GitHub Actions to test managed branches on isolated hosted runners, then retrieve logs and diagnostics. The workflow uses one runner-temp session directory and removes only that directory in an `always()` cleanup step.
- **Build tools:** run the repository's own fixed .NET test suite inside a disposable build workspace.
- **Future adapters:** Godot, Visual Studio, test runners, build systems, and additional IDEs.

## Transports

- **stdio (default):** for local MCP hosts that can launch a process.
- **HTTP (`--http`):** stateless MCP over HTTP at `/mcp`, bound to `127.0.0.1`. Requires `PROJECT_INTELLIGENCE_HTTP_TOKEN` and accepts only loopback Host headers. Use an approved Secure MCP Tunnel to connect a ChatGPT client without exposing the local listener publicly.

ChatGPT cannot connect directly to a bare local MCP process. A remote HTTPS endpoint or supported Secure MCP Tunnel is required. ChatGPT custom MCP connection availability depends on the account plan, workspace policy, and supported client surface.

## Security boundaries

- No filesystem access outside explicitly allowlisted project roots.
- Paths are project-relative after project selection.
- Symbolic links and filesystem reparse points are not followed.
- Build output and common dependency/cache directories are excluded from recursive search.
- Text reads are limited to 1 MB per file and 50,000 characters per response.
- Repository reads, branch creation/deletion, and source commits use the GitHub REST API; the local Git executable is not invoked by Project Intelligence.
- Source writes are restricted to managed test branches, allowlisted file types, staged previews, explicit approval, and blob-SHA concurrency checks.
- The build subsystem may delete only a uniquely named direct child of its dedicated temporary sessions directory, and only after verifying its ownership marker and checking that the target and its ancestors are not reparse points.
- Build output, NuGet package cache, .NET CLI home, and test results are isolated inside that one session directory. Cleanup traverses without following symbolic links. If safe cleanup cannot be established, it refuses to delete.
- HTTP mode is loopback-only and requires a bearer token.

## GitHub configuration

Set `PROJECT_INTELLIGENCE_GITHUB_TOKEN` to a fine-grained token scoped to the target repository with Contents read/write, Actions read, and Pull requests read permissions. Store it in the host environment or a secret manager, never in source control. ChatGPT's connected GitHub account does not automatically pass its credentials to the separately running MCP server.

## Configuration

Set `PROJECT_INTELLIGENCE_ROOTS` to one or more absolute project directories. Separate multiple roots with the platform path separator (semicolon on Windows, colon on Linux/macOS).

Example on Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_ROOTS = "C:\\Dev\\Part-Time-Gods;C:\\Dev\\OtherGame"
dotnet run --project .\\src\\ProjectIntelligence.Server
```

For HTTP mode, also set `PROJECT_INTELLIGENCE_HTTP_TOKEN` to a long random secret. Optionally set `PROJECT_INTELLIGENCE_HTTP_PORT`; the default is 3001.
