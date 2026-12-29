# Hosted correction worker

This opt-in GitHub Actions workflow is manually started from Actions and restricted to the dev branch.

## Provider credential

Create an OpenAI API key in the OpenAI developer platform, then add it to this repository:

1. Open Settings → Secrets and variables → Actions.
2. Under Repository secrets, choose New repository secret.
3. Name it OPENAI_API_KEY and paste the key into GitHub's secret field.
4. Never paste the key into ChatGPT, a commit, an issue, or a workflow input.

Optional: add an Actions repository variable named OPENAI_MODEL to override the default model ID. The default is gpt-6.3-astra. API usage is billed by the provider and is separate from a ChatGPT subscription.

## Run it

1. Open Actions → Hosted autonomous correction.
2. Choose Run workflow on the dev branch.
3. Keep base branch set to dev.
4. Enter one bounded coding task or describe the failing build/test.
5. Start the workflow and inspect its run logs.

## Safety boundaries

- Uses a GitHub-hosted ephemeral runner; no local PC or persistent MCP server is required.
- Creates a run-specific branch under project-intelligence/auto-correction/.
- Makes at most three model-proposed correction iterations.
- The model can propose unified diffs only for existing C# files under src/ and tests/.
- Workflow files, scripts, project configuration, dependencies, deletions, binary changes, and paths outside the allowlist are rejected.
- Applies patches with git apply --check, then checks paths and whitespace before committing.
- Runs the fixed repository test command after every proposed correction.
- Pushes the isolated branch for inspection. Creates a draft PR only after tests pass.
- Never merges, writes to dev or main, or accepts model-generated commands.
- Failed branches are retained for inspection; cleanup is a separate action.

The workflow has write permission only because it must push an isolated correction branch and open a draft PR. The OpenAI key is exposed only to the worker step. The GitHub token is the short-lived workflow-scoped GITHUB_TOKEN.
