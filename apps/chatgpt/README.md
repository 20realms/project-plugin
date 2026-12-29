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
- Automated proposal of the reusable correction workflow as a draft pull request, pinned to an immutable worker commit.
- Setup status that reports only whether the secret exists; it never returns secret values.

## Authentication contract

The MCP endpoint expects an OAuth 2.1 access token from the configured authorization server. The token must be signed by the issuer's JWKS and contain:

- `sub`: stable user identifier.
- `github_installation_id`: numeric GitHub App installation ID granted by that user.

The built-in authorization server implements protected-resource metadata, authorization-server metadata, PKCE S256, resource binding, CIMD validation, and refresh-token rotation. It issues a token only after verifying that the GitHub App installation belongs to this app.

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
npm run package:plugin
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

## Production provisioning sequence

1. Create the GitHub App and grant repository permissions for Metadata read, Contents read/write, Workflows write, Secrets read/write, Actions read/write, and Pull requests read/write. Set its Setup URL to `https://YOUR_MCP_HOST/oauth/github/callback`. Enable selected-repository installation.
2. Generate an RSA signing key pair. The private key must be PKCS#8 PEM and the public key must be SubjectPublicKeyInfo PEM:
   ```bash
   openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out auth-private.pem
   openssl pkey -in auth-private.pem -pubout -out auth-public.pem
   openssl rand -base64 48
   ```
3. Configure the hosting secret manager with the variables in `.env.example`. Set PUBLIC_BASE_URL and AUTH_ISSUER to the same HTTPS origin, AUTH_AUDIENCE to that origin plus `/mcp`, and AUTH_JWKS_URL to `/.well-known/jwks.json`. Never commit private keys or signing secrets.
4. Deploy on Node.js 22+ with Redis and HTTPS. Verify `/healthz`, `/.well-known/oauth-protected-resource`, `/.well-known/oauth-authorization-server`, and `/.well-known/jwks.json`.
5. Replace the example MCP URL and OAuth URLs in `plugin/mcp.json` with the production origin. Build the package ZIP with `npm run package:plugin`.
6. In the OpenAI developer dashboard, upload the ZIP, complete domain verification using the exact challenge token provided by the dashboard, connect the MCP server, and run the automated tool scan.
7. Finish the final privacy/terms review, add screenshots and a video walkthrough, provide a dedicated reviewer account with sample repositories, and submit for review. Publication is a separate step after approval.

## Deployment requirements still external to this repository

- Public production HTTPS domain and TLS.
- Registered GitHub App ID/slug/private key and approved permission set.
- RSA signing key pair and setup-link signing secret in the hosting secret manager.
- Redis service.
- Hosting secret configuration and monitoring.
- OpenAI app package metadata, privacy policy, support contact, domain verification, and app-directory review.

See [ChatGPT app architecture and release checklist](../../docs/chatgpt-app.md).
