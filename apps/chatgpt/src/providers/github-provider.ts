import type { Octokit } from "@octokit/rest";
import type { GitProviderAdapter, GitProviderCapability, GitRepositorySummary } from "./git-provider.js";

const githubCapabilities: ReadonlySet<GitProviderCapability> = new Set([
  "repositories.read",
  "files.read",
  "branches.write",
  "repository_secrets.write",
  "pipelines.dispatch",
  "pipelines.read",
  "merge_requests.write",
  "pipelines.cancel"
]);

export class GitHubProviderAdapter implements GitProviderAdapter {
  readonly providerId = "github";
  readonly capabilities = githubCapabilities;

  constructor(private readonly octokit: Octokit) {}

  async listRepositories(): Promise<GitRepositorySummary[]> {
    const repositories = await this.octokit.paginate(
      this.octokit.rest.apps.listReposAccessibleToInstallation,
      { per_page: 100 }
    );
    return repositories.map(repository => ({
      fullName: repository.full_name,
      private: repository.private,
      defaultBranch: repository.default_branch
    }));
  }
}
