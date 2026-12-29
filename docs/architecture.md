# Architecture

Project Intelligence is designed as a provider-neutral development platform. The first implementation is a local Model Context Protocol (MCP) server written in C#/.NET.

## Initial components

- **MCP server:** exposes project context tools to an MCP-compatible host.
- **Workspace registry:** restricts access to directories explicitly listed in `PROJECT_INTELLIGENCE_ROOTS`.
- **Workspace tools:** list projects, list directory entries, read text files, search source files, and inspect Git status.
- **Future adapters:** Godot, Visual Studio, test runners, build systems, and additional IDEs.

## Initial transport

Version 0.1 uses MCP stdio transport. It is intended for local MCP hosts that can launch a process. A ChatGPT-compatible remote deployment and secure local-agent relay are separate integration work: a local stdio process is not, by itself, a publicly reachable remote MCP endpoint.

## Security boundaries

- No filesystem access outside explicitly allowlisted project roots.
- Paths are project-relative after project selection.
- Symbolic links and filesystem reparse points are not followed.
- Build output and common dependency/cache directories are excluded from recursive search.
- Text reads are limited to 1 MB per file and 50,000 characters per response.
- Git integration runs only the fixed read-only command `git status --short --branch`.
- Version 0.1 exposes no file-write, delete, arbitrary shell, package-install, commit, or push tool.

## Configuration

Set `PROJECT_INTELLIGENCE_ROOTS` to one or more absolute project directories. Separate multiple roots with the platform path separator (semicolon on Windows, colon on Linux/macOS).

Example on Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_ROOTS = "C:\\Dev\\Part-Time-Gods;C:\\Dev\\OtherGame"
dotnet run --project .\\src\\ProjectIntelligence.Server
```

Restart the server after changing the environment variable.
