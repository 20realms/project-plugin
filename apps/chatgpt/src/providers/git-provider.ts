export type GitProviderCapability =
  | "repositories.read"
  | "files.read"
  | "branches.write"
  | "repository_secrets.write"
  | "pipelines.dispatch"
  | "pipelines.read"
  | "merge_requests.write"
  | "pipelines.cancel";

export type GitRepositorySummary = {
  fullName: string;
  private: boolean;
  defaultBranch: string;
};

export interface GitProviderAdapter {
  readonly providerId: string;
  readonly capabilities: ReadonlySet<GitProviderCapability>;
  listRepositories(): Promise<GitRepositorySummary[]>;
}

/**
 * Provider-neutral contract. Provider-specific details (Actions workflows,
 * merge requests, repository secrets) are exposed as capabilities so a future
 * GitLab/Azure DevOps/Bitbucket adapter can implement the supported subset.
 */
