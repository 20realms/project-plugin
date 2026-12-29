# Hosted correction worker — bring your own key

Project Intelligence uses a Bring Your Own Key (BYOK) model for hosted correction runs. Each user configures an OpenAI API key in the GitHub repository that owns the project being corrected. The Project Intelligence maintainers do not receive, store, or pay for that key.

## User setup

1. Create an OpenAI API key in your own OpenAI Platform account: https://platform.openai.com/api-keys
2. Open the GitHub repository containing the project you want Project Intelligence to work on.
3. Go to **Settings → Secrets and variables → Actions → New repository secret**.
4. Set the secret name to `OPENAI_API_KEY` and paste your key into GitHub's secret field.
5. (Optional) Under **Variables**, create `OPENAI_MODEL` with a model ID available to your OpenAI API account. The default is `gpt-6.3-astra`.
6. Add the caller workflow below to your project repository as `.github/workflows/project-intelligence-correction.yml`.

The API key stays in the user's own GitHub repository secret store. It is passed only to the correction job at runtime, and is not written into source files, workflow inputs, commits, or pull requests. GitHub Actions masks secrets in logs, but users should still avoid printing environment variables or enabling shell tracing. API usage is billed directly to the user's OpenAI Platform account; ChatGPT subscriptions do not include API credits.

## Caller workflow

Replace `YourSolution.sln` with the path to your .NET solution. Set `base_branch` to the branch you want to correct (for example, `main` or `dev`).

```yaml
name: Project Intelligence correction

on:
  workflow_dispatch:
    inputs:
      task:
        description: "Describe one bounded coding task or test failure"
        required: true
        type: string

permissions:
  contents: read

jobs:
  correction:
    permissions:
      contents: write
      pull-requests: write
    uses: 20realms/project-plugin/.github/workflows/hosted-correction-reusable.yml@dev
    with:
      task: ${{ inputs.task }}
      base_branch: main
      solution_path: YourSolution.sln
      worker_ref: dev
      worker_ref: dev
    secrets:
      OPENAI_API_KEY: ${{ secrets.OPENAI_API_KEY }}
```

For production use, pin the reusable workflow reference to a reviewed release tag or immutable commit SHA rather than a moving branch. The `@dev` reference is for initial integration testing.

## Run a correction

1. Open **Actions → Project Intelligence correction** in your own repository.
2. Select **Run workflow**.
3. Enter one bounded task or a concise description of the failure.
4. Start the run.
5. Review the generated branch and draft pull request if tests pass.

The workflow runs against the caller's repository. Its GitHub token is the short-lived token issued for that repository's workflow run, not the Project Intelligence maintainers' token.

## Permissions and safety

- The reusable workflow is called from the user's repository; the user's repository supplies the API key and GitHub token context.
- The API key is never stored in the Project Intelligence repository.
- The worker runs on an ephemeral GitHub-hosted runner.
- It creates a run-specific branch from the selected base.
- It allows at most three correction/test iterations.
- Model patches are limited to existing C# files under `src/` and `tests/`.
- Workflow files, scripts, project configuration, dependencies, generated files, deletions, binary changes, and paths outside the allowlist are rejected.
- The solution path must identify an existing `.sln` file inside the checked-out repository.
- Tests run after each correction using the fixed `dotnet test` command.
- A draft PR is created only after tests pass.
- Failed branches are retained for inspection.
- The workflow never merges automatically or writes to the base branch.

## Current scope

The hosted worker currently targets .NET solutions and C# source files. Other languages and project types need dedicated, reviewed build/test profiles and patch allowlists before they can be enabled.
