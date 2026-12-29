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
- [x] Stage proposed edits without applying them
- [x] Explicit user approval before applying staged changes
- [ ] Backups and operation audit log
- [x] GitHub commit checkpoints on isolated test branches

## v0.3 — Build and diagnostics

- [x] Fixed self-build/test profile for Project Intelligence
- [x] Capture compiler and test output
- [x] Structured .NET compiler and analyzer diagnostics
- [x] Branch-specific .NET build/test profile for managed test branches
- [ ] Approved build/test profiles for allowlisted user projects
- [ ] Project-aware build configuration

## v0.3.1 — Automated correction loop

- [x] Diagnostic parsing for compiler and analyzer output
- [x] GitHub source inspection and approval-gated edit staging
- [ ] Multi-error correction planning with dependency ordering
- [ ] Iterative repair/test loop with bounded attempts
- [ ] Persistent audit trail for applied corrections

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
