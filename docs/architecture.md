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
- **Hunk promotion:** computes deterministic line-level hunks against Git's merge base, applies only selected hunks with exact-context validation, and independently tests the clean reconstruction.
- **Dependency analysis:** builds a transitive MSBuild ProjectReference graph, identifies shared build configuration, and performs bounded lexical C# type/namespace reference analysis. It returns dependency-first ordering and changed-file candidates; results are advisory, not compiler-grade semantic bindings.
- **Build tools:** run the repository's fixed .NET test suite inside a disposable build workspace.
- **Future adapters:** Godot, Visual Studio, test runners, build systems, and additional IDEs.

## Correction lifecycle

1. Create a managed test branch from the selected base.
2. Analyze diagnostics and prepare a proposed patch batch.
3. Apply the batch only after explicit approval and concurrency validation.
4. Run CI on GitHub Actions. Persist an attempt counter before CI so the tested head SHA remains stable.
5. Use the returned diagnostics to prepare another patch, up to three iterations per branch.
6. On success, record the exact tested head SHA.
7. Analyze the successful branch against its Git merge base and enumerate individual changed hunks.
8. Inspect the dependency closure derived from MSBuild project references and identify changed project/build files that may be required.
9. Select hunk IDs explicitly. Added/deleted files require explicit whole-file structural selection.
10. Create a clean branch from the selected base. Apply hunks in descending base-line order after validating exact original lines.
11. Run CI on the reconstructed branch. Open a draft pull request only if the independent test passes. Human review and merge remain mandatory.

### Promotion boundary

Promotion reconstructs changes from the Git merge base, not from the experimental branch's commit history. Each hunk has a deterministic ID and contains exact original lines plus replacement lines. Selected hunks are applied to a clean branch in descending line order. A mismatch in original context aborts promotion rather than applying a fuzzy patch. Large files beyond the bounded LCS diff budget fall back to one whole-file hunk.

Added and deleted files are structural changes and require explicit whole-file selection. Rename/copy changes are not automatically promoted. The dependency analyzer follows transitive MSBuild ProjectReference edges, flags changed files in those projects and shared build files (global.json, Directory.Build.props, Directory.Build.targets, Directory.Packages.props, and NuGet.Config), and scans up to 500 C# files (1 MB each) for declared type identifiers and using-namespace references. It returns a dependency-first ordering and only marks changed files in that closure as promotion candidates. The C# scan is lexical and conservative: aliases, generated symbols, reflection, partial semantic resolution, and some language constructs may be missed, while same-named types can create false positives. Deleted C# files are absent from the source snapshot. Package-level dependency impact, generated-code dependencies, and Godot/JavaScript project graphs remain future work. Dependency candidates are recommendations for agent review, not silently selected changes.

The source branch must have a completed successful CI run for its exact current head SHA. The promotion branch is created from the current target base, and exact hunk context is checked again; if the base has changed in a conflicting area, promotion stops. The experimental branch remains available for audit and debugging.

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
- Hunk promotion accepts at most 100 explicit hunk IDs and 20 structural paths, rejects traversal and internal metadata paths, and uses a clean base branch.
- Hunk application validates exact original lines and refuses fuzzy or ambiguous patching.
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
