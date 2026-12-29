# Product Roadmap

## v0.1 — Workspace foundation

- [x] Local MCP stdio server
- [x] Loopback HTTP MCP transport with bearer-token authentication
- [x] Explicit project-root allowlist
- [x] Project and directory discovery
- [x] Bounded text-file reads
- [x] Source-text search
- [x] GitHub REST API repository adapter (no local Git executable)
- [x] Unit tests for disposable build workspace ownership and cleanup
- [x] Self-test MCP tool with isolated build artifacts and temporary NuGet/CLI caches
- [x] Automatic cleanup of the owned build workspace after success, failure, or timeout
- [ ] Validate end-to-end self-test execution on Windows and Linux
- [ ] Verify end-to-end ChatGPT connection through Secure MCP Tunnel on an eligible workspace

## v0.2 — Safe change workflow

- [x] Stage source edits and return before/after previews
- [x] Explicit user approval before applying staged changes
- [x] GitHub commit checkpoints on isolated test branches

## v0.3 — Build and diagnostics

- [x] Fixed self-build/test profile
- [x] Capture compiler and test output
- [x] Structured .NET compiler and analyzer diagnostics
- [x] Branch-specific GitHub Actions build/test profile for managed test branches
- [ ] Approved build/test profiles for allowlisted user projects
- [ ] Project-aware build configuration

## v0.3.1 — Automated correction loop

- [x] Diagnostic parsing for compiler and analyzer output
- [x] Explicitly approved multi-file correction batches
- [x] Persistent per-branch correction iteration counter
- [x] Bounded correction loop (three iterations per managed branch)
- [x] Re-test after each correction batch
- [x] Clean-base promotion using explicitly selected complete files
- [x] Independent CI verification of the reconstructed promotion branch
- [x] Draft pull request creation only after successful clean-branch verification
- [x] Hunk-level change extraction with deterministic hunk IDs and exact-context application
- [x] Clean-branch reconstruction using only explicitly selected hunks
- [x] Transitive MSBuild ProjectReference dependency discovery
- [x] Changed shared build configuration candidate detection
- [x] Conservative C# type/namespace dependency candidates and dependency-first correction ordering
- [x] Opt-in GitHub-hosted correction worker with secret-backed OpenAI Responses API integration
- [x] Isolated run-specific correction branches, three-iteration cap, allowlisted patch application, and test-gated draft PR creation
- [ ] Validate a real model-backed correction run after adding OPENAI_API_KEY
- [ ] Add durable correction outcome/audit history
- [ ] Add automated regression test generation and before/after test comparison
- [ ] Add non-.NET dependency graph adapters and hunk-level rename/copy handling

## v0.4 — Engine and IDE adapters

- [ ] Godot project and scene inspection
- [ ] Godot debugger integration
- [ ] Visual Studio solution/project diagnostics
- [ ] Adapter capability discovery

## Commercial expansion

- [ ] Remote MCP hosting and secure local-agent relay for ChatGPT web
- [ ] Authentication, device pairing, and per-project permissions
- [ ] Additional IDE and engine adapters
- [ ] Team workspaces and shared project knowledge
- [ ] Licensing and paid professional features
