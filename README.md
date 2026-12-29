# Project Intelligence

Project Intelligence is a project-aware AI development bridge. It gives AI assistants structured, permission-bounded access to real software projects so they can understand codebases before helping developers change them.

The product is designed to grow into a provider-neutral platform with integrations for ChatGPT, Godot, Visual Studio, and other development environments.

## Current status

**Early development — GitHub-backed safe editing, dependency-aware promotion, and an opt-in hosted correction worker**

The first implementation is a C#/.NET MCP server using the official Model Context Protocol C# SDK. A separate GitHub Actions worker can perform bounded, model-backed corrections without requiring a local MCP server to stay online.

### Available tools

- `list_projects`, `list_files`, `read_file`, `search_text` — inspect explicitly allowlisted local workspaces.
- `create_test_branch` — create an isolated, marker-verified GitHub test branch.
- `read_repository_file` — read source directly from a GitHub branch.
- `stage_file_edit` / `apply_staged_edit` — preview and approval-gate individual source changes.
- `run_branch_tests` — wait for GitHub Actions to build and test a managed branch on an isolated runner.
- `run_correction_iteration` — apply one approved batch of AI-proposed fixes, run CI, and return structured diagnostics. A branch is limited to three iterations.
- `analyze_promotion_changes` — compare a successful test branch to its Git merge base, split file changes into deterministic hunks, and identify dependency candidates.
- `promote_selected_hunks` — apply only selected hunks to a clean branch with exact-context checks, run CI independently, and open a draft pull request only after it passes.
- `promote_verified_correction_by_whole_files` — legacy whole-file fallback; avoid when hunk-level promotion is available.
- `delete_test_branch` — delete only marker-verified Project Intelligence test branches without open pull requests.
- `analyze_build_output` — convert compiler output into structured diagnostics.
- `run_self_tests` — run the repository's fixed .NET test command in an isolated, disposable build workspace.

The MCP correction loop remains approval-gated and agent-orchestrated. The hosted worker is a separate opt-in reusable workflow. Each user's own GitHub repository supplies its own OpenAI API key as an Actions secret (BYOK). It proposes bounded C# patches, tests each correction, and opens a draft PR only after tests pass. It never merges.

## ChatGPT app (in development)

A hosted Apps SDK/MCP app foundation is under development in [apps/chatgpt](apps/chatgpt/README.md). It includes GitHub App installation-scoped repository discovery, OAuth 2.1 authorization with PKCE, a secure BYOK setup page, encrypted GitHub Actions secret provisioning, a reviewable workflow pull request, correction dispatch, and run monitoring. Production hosting, domain verification, a final privacy/terms review, and public app-directory review remain launch requirements. See [ChatGPT app architecture and release checklist](docs/chatgpt-app.md).

## Hosted correction worker

See [Hosted correction worker setup](docs/hosted-correction-worker.md). Each user stores their own `OPENAI_API_KEY` in their own project repository's Actions secrets and invokes the reusable workflow. The worker creates a run-specific branch and is limited to three correction/test iterations. Only existing C# files under `src/` and `tests/` are eligible for model-generated edits. Workflow files, scripts, project configuration, dependency changes, and deletions are blocked.

## Correction and promotion workflow

1. Create an isolated test branch from `dev` or another chosen base.
2. Inspect diagnostics and prepare a proposed set of complete-file edits.
3. Apply each correction batch only with explicit approval. The managed MCP branch allows at most three correction iterations.
4. If tests pass, record the exact tested source head SHA.
5. Run `analyze_promotion_changes` to compare the source branch to the Git merge base and inspect individual hunks.
6. Review dependency candidates, including MSBuild project references and conservative C# type/namespace relationships.
7. Select only correction-related hunk IDs, plus any necessary added/deleted files (which require explicit whole-file selection).
8. Project Intelligence creates a fresh branch from the clean target base, validates each selected hunk against exact original lines, and applies only those hunks.
9. The reconstructed branch runs CI independently. A draft pull request is created only if it passes.
10. A human reviews and merges the draft PR. Project Intelligence never automatically merges into `dev` or `main`.

**Dependency-analysis boundary:** C# scanning is lexical and advisory, not compiler-grade semantic analysis. Package-level dependency impact, generated code, and non-.NET project graphs still require agent review. If a hunk cannot be matched exactly against the clean base, promotion stops rather than guessing.

## Requirements

- .NET 10 SDK
- A GitHub fine-grained token for local MCP GitHub operations, scoped to the target repository with Contents: Read and write, Actions: Read, and Pull requests: Read and write.
- An MCP-compatible host for the local server.
- An OpenAI API key in the user's own GitHub repository Actions secrets to run the hosted correction worker. A ChatGPT subscription does not include API credits.

## Configure a workspace

Set `PROJECT_INTELLIGENCE_ROOTS` to the absolute project directories the assistant is allowed to inspect.

Windows PowerShell:

```powershell
$env:PROJECT_INTELLIGENCE_ROOTS = "C:\\Dev\\Part-Time-Gods;C:\\Dev\\MyOtherGame"
dotnet run --project .\\src\\ProjectIntelligence.Server
```

Linux/macOS shells:

```bash
export PROJECT_INTELLIGENCE_ROOTS="$HOME/dev/Part-Time-Gods:$HOME/dev/MyOtherGame"
dotnet run --project ./src/ProjectIntelligence.Server
```

For local GitHub-backed editing, configure `PROJECT_INTELLIGENCE_GITHUB_TOKEN` in the MCP server's environment or a secret manager. Do not commit the token. The connected GitHub account in ChatGPT does not automatically share its credentials with a separately running MCP server.

## Transports

### Local stdio

```bash
dotnet run --project ./src/ProjectIntelligence.Server
```

### HTTP for ChatGPT-compatible connections

HTTP mode binds only to loopback and requires `PROJECT_INTELLIGENCE_HTTP_TOKEN`. Use an approved Secure MCP Tunnel; never expose the local listener directly to the public internet.

```powershell
$env:PROJECT_INTELLIGENCE_HTTP_TOKEN = "<long-random-secret>"
$env:PROJECT_INTELLIGENCE_HTTP_PORT = "3001"
dotnet run --project .\\src\\ProjectIntelligence.Server -- --http
```

The MCP endpoint is `http://127.0.0.1:3001/mcp` by default. Custom MCP server connection availability depends on ChatGPT plan, workspace policy, and supported client surface.

## Documentation

- [Architecture and security boundaries](docs/architecture.md)
- [Product roadmap](docs/roadmap.md)
- [Hosted correction worker setup](docs/hosted-correction-worker.md)
- [Agent/developer instructions](AGENTS.md)

## Security principles

- Explicit local project-root allowlist.
- No arbitrary shell execution or local Git invocation by the MCP server.
- Source edits restricted to managed test branches, allowlisted file types, explicit approval, and blob-SHA concurrency checks.
- Correction iterations are bounded.
- The hosted worker uses an isolated GitHub runner, a short-lived workflow-scoped GitHub token, and a secret-scoped model API key.
- The hosted worker can edit only allowlisted C# source files and creates a draft PR only after tests pass.
- Promotion reconstructs from a clean base and re-tests before opening a draft PR.
- No automatic merge to `dev` or `main`.
- CI uses isolated GitHub-hosted runners and removes its dedicated temporary workspace after each run.
- HTTP mode is loopback-only and bearer-token protected.

## License

License selection is pending. No license is granted by this repository until a license file is added.
