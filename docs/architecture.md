# Architecture

Project Intelligence is a provider-neutral development platform. The first implementation is a local C#/.NET MCP server.

## Components

- **MCP server:** exposes project context and bounded development tools.
- **Workspace registry:** restricts local access to directories explicitly listed in `PROJECT_INTELLIGENCE_ROOTS`.
- **Workspace tools:** list projects, list directory entries, read text files, and search source files.
- **GitHub repository adapter:** reads files, creates isolated branches, commits approved edits, checks open pull requests, and creates draft pull requests through the GitHub REST API.
- **Safe editing tools:** stage complete-file replacements with previews and blob-SHA concurrency checks; explicit approval is required before applying edits.
- **Diagnostics:** parses .NET compiler and analyzer output into structured file/line/code records.
- **Branch build tools:** wait for GitHub Actions to test managed branches on isolated hosted runners, then retrieve logs and diagnostics.
- **Correction workflow:** applies bounded, explicitly approved batches of AI-proposed edits. The AI agent interprets failures and generates subsequent proposals; the MCP server itself does not invoke an LLM.
- **Change promotion:** creates a fresh branch from the chosen base, copies only explicitly selected complete files from a successful experimental branch, independently tests the reconstructed branch, and creates a draft PR only on success.
- **Build tools:** run the repository's fixed .NET test suite inside a disposable build workspace.
- **Future adapters:** Godot, Visual Studio, test runners, build systems, and additional IDEs.

## Correction lifecycle

1. Create a managed test branch from the selected base.
2. Analyze diagnostics and prepare a proposed patch batch.
3. Apply the batch only after explicit approval and concurrency validation.
4. Run CI on GitHub Actions. Persist an attempt counter before CI so the tested head SHA remains stable.
5. Use the returned diagnostics to prepare another patch, up to three iterations per branch.
6. On success, record the exact tested head SHA.
7. Select the complete files required for the correction. Include project files, interfaces, tests, generated source, or other dependencies when needed.
8. Reconstruct a clean branch from the selected base by copying only those files.
9. Run CI again on that clean branch.
10. Open a draft pull request only after the clean branch passes. Human review and merge remain mandatory.

### Promotion boundary

Promotion is deliberately file-based in this iteration. It does not copy the experimental branch's commit history, marker, correction-session metadata, or unselected files. It does copy the complete contents of every selected file. Therefore, unrelated changes inside a selected file cannot yet be separated automatically. The tool explicitly documents this limitation and requires the agent to select only files whose complete contents are safe to promote.

The engine does not automatically delete the original experimental branch. It remains available for audit and debugging. Cleanup is a separate, explicitly approved operation.

## Transports

- **stdio (default):** for local MCP hosts that can launch a process.
- **HTTP (`--http`):** stateless MCP over HTTP at `/mcp`, bound to `127.0.0.1`. Requires `PROJECT_INTELLIGENCE_HTTP_TOKEN` and accepts only loopback Host headers. Use an approved Secure MCP Tunnel to connect ChatGPT without exposing the listener publicly.

## Security boundaries

- No filesystem access outside explicitly allowlisted project roots.
- Paths are project-relative after project selection.
- Symbolic links and filesystem reparse points are not followed.
- Repository operations use GitHub REST API; local Git is not invoked.
- Source writes are restricted to managed test branches, allowlisted file types, explicit approval, and blob-SHA concurrency checks.
- Correction batches are limited to ten files and 500 KB per proposed file; each managed branch is limited to three correction iterations.
- Promotion accepts at most twenty explicit file paths, rejects traversal and internal metadata paths, and uses a clean base branch.
- A draft pull request is created only after the reconstructed branch passes CI. The engine never merges automatically.
- CI uses an ephemeral GitHub-hosted runner, a dedicated temporary directory, and an always-run cleanup step.
- HTTP mode is loopback-only and requires a bearer token.

## GitHub configuration

Set `PROJECT_INTELLIGENCE_GITHUB_TOKEN` to a fine-grained token scoped to the target repository with:

- Contents: Read and write
- Actions: Read
- Pull requests: Read and write

Store the token in the MCP server environment or a secret manager, never in source control. ChatGPT's connected GitHub account does not automatically pass its credentials to the separately running MCP server.

## Local workspace configuration

Set `PROJECT_INTELLIGENCE_ROOTS` to one or more absolute project directories. Separate multiple roots with the platform path separator (semicolon on Windows, colon on Linux/macOS).

Example on Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_ROOTS = "C:\\Dev\\Part-Time-Gods;C:\\Dev\\OtherGame"
dotnet run --project .\\src\\ProjectIntelligence.Server
```

For HTTP mode, also set `PROJECT_INTELLIGENCE_HTTP_TOKEN` to a long random secret. Optionally set `PROJECT_INTELLIGENCE_HTTP_PORT`; the default is 3001.
