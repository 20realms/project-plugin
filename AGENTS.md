# Repository instructions

- Product: Project Intelligence, a project-aware AI development bridge.
- Initial runtime: C# on .NET 10, exposed through the official MCP C# SDK.
- Keep the core provider-neutral. Godot and Visual Studio belong in adapters, not the core workspace layer.
- Preserve the explicit project-root allowlist. Never silently broaden filesystem access.
- Do not add arbitrary shell execution or destructive filesystem tools without a documented approval and security design.
- Keep MCP stdio protocol output on stdout; send logs to stderr.
- Use nullable reference types and implicit usings.
- Add tests for path validation, traversal attempts, symlinks, file-size limits, and tool behavior.
- Update README and docs when tool capabilities or setup instructions change.
