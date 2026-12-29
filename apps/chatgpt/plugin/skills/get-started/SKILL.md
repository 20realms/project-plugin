---
name: project-intelligence-get-started
description: Connect a GitHub repository, configure the user's own OpenAI API key securely, and verify hosted correction setup.
---

# Project Intelligence onboarding

Use this workflow when the user is setting up Project Intelligence or connecting a new repository.

1. Call list_github_repositories to show repositories available to the connected GitHub App installation.
2. Ask the user which repository they want to connect if one is not already selected.
3. Call get_project_setup_status for the selected repository.
4. If the API key secret is missing, call create_openai_key_setup_link and provide the returned HTTPS link.
5. Never ask the user to paste an OpenAI API key into ChatGPT, a tool argument, a code block, or a repository file.
6. Explain that the key is saved as the repository's encrypted OPENAI_API_KEY Actions secret and API usage is billed to the user's OpenAI Platform account.
7. The secure setup page opens a draft pull request for the workflow file. The user must review and merge that pull request before hosted correction can run.
8. Call get_project_setup_status again after the workflow PR is merged.
9. Before starting any correction, summarize the repository and task, explain that API usage is billed to the user, and obtain explicit approval.
10. Call dispatch_correction only after explicit approval. Use list_correction_runs to report progress.
11. Never merge a pull request automatically. A human must review and merge every proposed change.
