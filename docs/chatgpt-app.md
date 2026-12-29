# ChatGPT App: architecture and release checklist

Project Intelligence is moving from a local MCP developer tool to a hosted ChatGPT app. The app uses the Apps SDK and MCP. The existing .NET server remains available for local IDE workflows; the hosted ChatGPT service is a separate deployment with per-user authorization.

## Product milestones

### 1. Apps SDK and MCP foundation

- [x] Add a hosted TypeScript MCP service using Streamable HTTP.
- [x] Add read-only repository discovery through a user-scoped GitHub App installation.
- [x] Add MCP tools for repository listing, secure key setup, and setup status.
- [x] Validate bearer tokens against a configured OAuth issuer/JWKS.
- [ ] Complete an end-to-end ChatGPT Developer Mode connection after production OAuth and HTTPS are configured.
- [ ] Add Apps SDK widgets for repository selection, setup progress, and correction job status.

### 2. GitHub connection and repository management

- [x] Use GitHub App installation tokens rather than a maintainer PAT.
- [x] Restrict repository discovery to repositories selected during GitHub App installation.
- [x] Verify the selected repository is accessible to the installation.
- [ ] Implement the production OAuth 2.1 authorization server that binds the ChatGPT identity to the GitHub App installation.
- [ ] Add installation lifecycle handling and revocation synchronization.
- [ ] Add project-level permissions and explicit write approvals for every repository mutation.

### 3. Secure BYOK onboarding

- [x] Ask the user to configure their key through a dedicated HTTPS setup page, not chat.
- [x] Use a short-lived signed setup link with one-time-use enforcement.
- [x] Encrypt the key using GitHub's repository public key and libsodium sealed boxes.
- [x] Store only the encrypted value in the user's repository Actions secret.
- [x] Propose the reusable worker workflow in a draft pull request, pinned to an immutable commit; the user reviews and merges it.
- [x] Never store the plaintext key in Redis or a database.
- [ ] Run an end-to-end GitHub App installation and secret-provisioning test with a dedicated test repository.
- [ ] Add key rotation and remove-secret controls.

### 4. Hosted correction worker

- [x] Reuse the existing hosted correction worker.
- [x] Use the user's repository secret and short-lived workflow GITHUB_TOKEN.
- [x] Keep the three-iteration cap, C# allowlist, test gate, and draft-PR-only behavior.
- [ ] Add MCP tools to dispatch the workflow and report job status.
- [ ] Add durable correction job history and cancellation.
- [ ] Add project-specific build/test profiles beyond .NET.

### 5. ChatGPT interface

- [ ] Build Apps SDK widgets for onboarding, repository selection, correction requests, and progress.
- [ ] Expose safe read-only tools separately from write tools.
- [ ] Require explicit approval before dispatching correction jobs or changing repository content.
- [ ] Add accessible loading, empty, error, and disconnected states.

### 6. Public app submission preparation

- [x] Add a preliminary app package manifest and MCP server declaration.
- [ ] Publish a stable public HTTPS endpoint and complete domain verification.
- [ ] Publish privacy policy, terms, support contact, and data-retention disclosures.
- [ ] Add review test cases, screenshots, and a walkthrough.
- [ ] Complete organization/developer verification and submit the ZIP for review.
- [ ] Resolve automated findings and wait for approval before publication.

### 7. Additional Git providers

- [x] Keep the app's product language and project model provider-neutral.
- [ ] Define a provider adapter contract and capability model.
- [ ] Add GitLab adapter.
- [ ] Add Azure DevOps adapter.
- [ ] Add Bitbucket adapter.

## OAuth and GitHub App security

The MCP service is a resource server. It verifies an OAuth access token using the configured issuer and JWKS. The authorization server must implement the MCP OAuth 2.1 contract, including protected-resource metadata, authorization-server discovery, PKCE S256, and resource parameter handling. It must verify the user's GitHub App installation and include a trusted numeric `github_installation_id` claim. The MCP service never accepts an installation ID supplied as a tool argument.

GitHub App permissions should be limited to repository metadata read, contents read/write, Actions read/write, and pull requests read/write. Installations should be limited to selected repositories. A per-user installation access token is minted for each request; a global PAT is not used.

## Key setup security

The API key is entered in a dedicated HTTPS page opened from ChatGPT. It is not collected in chat, MCP tool arguments, or app widget state. The setup link is signed, expires after ten minutes, and can be consumed once using Redis. Its token is carried in the URL fragment so it is not sent in the initial HTTP request or ordinary access logs. The plaintext key exists only in the provisioning request and process memory long enough to encrypt and send it to GitHub. The server writes it only as an Actions secret named `OPENAI_API_KEY`. GitHub's sealed-box format ensures the server does not need the GitHub secret's decryption key.

The API key is not stored by Project Intelligence. API usage is billed to the user's OpenAI Platform account. Do not enable HTTP request-body logging for the setup endpoint.

## Current worker pin

The initial workflow is pinned to immutable commit `2d3b89794b5633b14b1be26b966c3014f739ebb3`. Update the pin only after reviewing and testing a new worker release. Never switch customer workflows to `@dev` for production.

## Production environment

See `apps/chatgpt/.env.example`. All secrets belong in the hosting provider's secret manager, not in GitHub source files. Redis stores only setup-link replay identifiers. The deployment requires HTTPS, OAuth/JWKS, GitHub App credentials, Redis, monitoring, and a tested restore/rotation procedure.

## OpenAI app package

The package under `apps/chatgpt/plugin` is a starting point, not a publishable artifact. It must be updated with the real production server URL, OAuth endpoints/client mode, publisher details, privacy/support URLs, logo, screenshots, and review details. OpenAI's submission portal performs domain verification and automated MCP scans. Public app submission also requires a stable public HTTPS endpoint; a localhost URL or temporary tunnel is not a production deployment.
