# Project Intelligence ChatGPT App

This service is the hosted Apps SDK/MCP entry point and secure BYOK setup portal. The existing .NET MCP server remains the local development engine. This app adds a per-user GitHub App integration; it does not use the repository owner's GitHub token.

## What is implemented

- Stateless Streamable HTTP MCP endpoint at `POST /mcp`.
- OAuth bearer-token validation against a configured JWKS issuer/audience.
- User-scoped GitHub App installation tokens (no shared maintainer PAT).
- Repository discovery limited to the user's GitHub App installation.
- Short-lived, signed, single-use OpenAI key setup links.
- Dedicated HTTPS form for entering the OpenAI API key; the key is never a tool argument or chat message.
- GitHub Actions secret encryption with libsodium sealed boxes and GitHub's repository public key.
- Automated installation of the reusable correction workflow, pinned to an immutable worker commit.
- Setup status that reports only whether the secret exists; it never returns secret values.

## Authentication contract

The MCP endpoint expects an OAuth 2.1 access token from the configured authorization server. The token must be signed by the issuer's JWKS and contain:

- `sub`: stable user identifier.
- `github_installation_id`: numeric GitHub App installation ID granted by that user.

The authorization server must implement the MCP OAuth authorization requirements, including protected-resource metadata, authorization-server metadata, PKCE S256, and resource parameter handling. It must not mint an installation claim until the GitHub App installation has been verified for that user. The app rejects tokens without this claim.

The service implements the OAuth authorization-code flow with PKCE S256, CIMD client metadata validation, resource binding, refresh-token rotation, protected-resource metadata, authorization-server metadata, and JWKS publication. The GitHub App installation callback verifies that the installation belongs to this app before issuing a code. Configure the production domain, signing keys, and GitHub App credentials before exposing this endpoint to ChatGPT. Do not replace this with an unauthenticated MCP endpoint or a shared maintainer token.

## GitHub App setup

Create a GitHub App for Project Intelligence and configure:

- Repository permissions: Metadata read, Contents read/write, Workflows write, Secrets read/write, Actions read/write, and Pull requests read/write.
- Subscribe to installation created/deleted events if you later add installation lifecycle synchronization.
- Enable installation on selected repositories, not all repositories by default.
- Set the GitHub App Setup URL to https://mcp.example.com/oauth/github/callback. This callback is used to finish the ChatGPT OAuth authorization flow after the user installs the app.

Store the App ID and private key in the hosting provider's secret manager. Never commit the private key.

## Local development

Requirements: Node.js 22+, npm, and Redis.

```bash
cp .env.example .env
npm install
npm run build
npm test
npm run dev
```

The server listens on port 3000 by default. Configure a real HTTPS origin, OAuth issuer, GitHub App, Redis, and long random setup-link signing secret before testing the complete onboarding flow.

## BYOK data handling

1. ChatGPT calls `create_openai_key_setup_link`; no key is included in the MCP call.
2. The user opens a short-lived HTTPS form and enters the key directly into the app.
3. The server validates the key format and retrieves the repository's GitHub Actions public key.
4. The server encrypts the value in memory using libsodium sealed-box encryption.
5. The encrypted value is sent to GitHub's Actions secret API as `OPENAI_API_KEY`.
6. The key is not written to a database, Redis, a log, a workflow file, a PR, or a tool response. Redis stores only the setup link's one-time-use identifier.
7. The user pays OpenAI Platform API charges directly. ChatGPT subscriptions do not include API credits.

The setup portal should run behind HTTPS. Configure request-body redaction in the hosting platform and never enable request-body logging for `/setup/openai-key`.

## Deployment requirements still external to this repository

- Public production HTTPS domain and TLS.
- Production OAuth 2.1 authorization server with GitHub App installation linking.
- Registered GitHub App ID/private key and approved permission set.
- Redis service.
- Hosting secret configuration and monitoring.
- OpenAI app package metadata, privacy policy, support contact, domain verification, and app-directory review.

See [ChatGPT app architecture and release checklist](../../docs/chatgpt-app.md).
