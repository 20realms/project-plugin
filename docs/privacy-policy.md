# Project Intelligence Privacy Policy (Draft)

**Status:** Draft for product development. Review and publish a final policy before public release.

## Information processed

Project Intelligence processes information needed to connect ChatGPT to a GitHub repository and run user-requested development workflows:

- Account identity and GitHub App installation identifier supplied by the configured OAuth authorization service.
- Repository names, default branches, repository metadata, workflow status, and pull-request links.
- Source code and build/test output read by the hosted correction worker when a user requests a correction.
- The user's OpenAI API key, entered on a dedicated HTTPS setup page and transmitted to GitHub as an encrypted Actions secret.

## OpenAI API key handling

The API key is not requested in ChatGPT messages or MCP tool arguments. It is submitted directly to the Project Intelligence HTTPS setup endpoint. The service encrypts it in memory using the selected GitHub repository's public key and sends the encrypted value to GitHub's Actions secrets API. Project Intelligence does not intentionally persist the plaintext key in its database, Redis, source control, workflow files, pull requests, or application logs.

The setup capability link expires after ten minutes and can be used once. Its token is placed in the URL fragment so browsers do not send it in the initial HTTP request. Redis stores only a short-lived one-time-use marker.

## Repository and source-code access

GitHub access is limited to repositories selected for the Project Intelligence GitHub App installation. The service obtains short-lived installation tokens and uses them for repository operations. Hosted correction jobs run on GitHub Actions runners and use the repository's own encrypted OPENAI_API_KEY secret. The worker may send relevant source code, task instructions, and diagnostic output to the OpenAI API under the user's own API account and applicable OpenAI API terms.

Correction workers create isolated branches and draft pull requests after successful tests. They do not merge changes automatically.

## Service providers

Project Intelligence relies on ChatGPT/OpenAI, GitHub, the configured OAuth authorization provider, the hosting provider, and Redis hosting. Each provider processes information under its own terms and privacy documentation.

## Retention

The setup-link replay marker expires after ten minutes. The app does not intentionally retain plaintext OpenAI API keys. GitHub repository data, Actions logs, workflow runs, branches, pull requests, and the user's API usage records are retained according to the user's GitHub and OpenAI account settings and policies. Hosting and security logs may be retained according to the final deployment configuration.

## Security

The service uses HTTPS in production, OAuth bearer-token validation, GitHub App installation tokens, repository-scoped permissions, encrypted GitHub Actions secrets, and short-lived setup links. No system can guarantee absolute security. Users should revoke compromised keys and remove the repository secret if they suspect exposure.

## User controls

Users can revoke or uninstall the GitHub App, remove the OPENAI_API_KEY Actions secret, rotate their OpenAI API key, or stop using the service. A future self-service disconnect flow will automate cleanup.

## Contact

For support or privacy questions, open an issue at https://github.com/20realms/project-plugin/issues.

Before public launch, replace this draft with a reviewed policy that identifies the legal operator, business address, applicable jurisdictions, subprocessors, retention periods, data-subject rights, and a dedicated privacy contact.
