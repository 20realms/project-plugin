import "dotenv/config";
import crypto from "node:crypto";
import { readFileSync } from "node:fs";
import express, { type NextFunction, type Request, type Response } from "express";
import { createAppAuth } from "@octokit/auth-app";
import { Octokit } from "@octokit/rest";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { registerAppResource, registerAppTool, RESOURCE_MIME_TYPE } from "@modelcontextprotocol/ext-apps/server";
import { StreamableHTTPServerTransport } from "@modelcontextprotocol/sdk/server/streamableHttp.js";
import { jwtVerify, createRemoteJWKSet, SignJWT, importPKCS8, importSPKI, exportJWK } from "jose";
import { Redis } from "ioredis";
import { z } from "zod";
import { encryptForGitHub, validateOpenAiApiKey } from "./github-secrets.js";
import { GitHubProviderAdapter } from "./providers/github-provider.js";

type UserContext = {
  subject: string;
  installationId: number;
  scopes: ReadonlySet<string>;
};

type SetupClaims = {
  sub: string;
  installationId: number;
  repository: string;
  defaultBranch: string;
  jti: string;
};

const required = (name: string): string => {
  const value = process.env[name];
  if (!value) throw new Error(`Missing required environment variable: ${name}`);
  return value;
};

const publicBaseUrl = required("PUBLIC_BASE_URL").replace(/\/$/, "");
if (process.env.NODE_ENV === "production" && !publicBaseUrl.startsWith("https://")) throw new Error("PUBLIC_BASE_URL must use HTTPS in production.");
const setupSecret = new TextEncoder().encode(required("SETUP_LINK_SIGNING_SECRET"));
if (setupSecret.length < 32) throw new Error("SETUP_LINK_SIGNING_SECRET must be at least 32 bytes.");
const authIssuer = required("AUTH_ISSUER").replace(/\/$/, "");
const authAudience = process.env.AUTH_AUDIENCE ?? publicBaseUrl + "/mcp";
if (authIssuer !== publicBaseUrl || authAudience !== publicBaseUrl + "/mcp") throw new Error("AUTH_ISSUER must equal PUBLIC_BASE_URL and AUTH_AUDIENCE must equal PUBLIC_BASE_URL/mcp.");
const authSigningKid = required("AUTH_SIGNING_KID");
const authPrivateKey = await importPKCS8(required("AUTH_SIGNING_PRIVATE_KEY").replace(/\\n/g, "\n"), "RS256");
const authPublicKey = await importSPKI(required("AUTH_SIGNING_PUBLIC_KEY").replace(/\\n/g, "\n"), "RS256");
const authPublicJwk = await exportJWK(authPublicKey);
authPublicJwk.kid = authSigningKid;
authPublicJwk.use = "sig";
authPublicJwk.alg = "RS256";
const signingProbe = await new SignJWT({ probe: true }).setProtectedHeader({ alg: "RS256", kid: authSigningKid }).setIssuer(authIssuer).setAudience(authAudience).setIssuedAt().setExpirationTime("1m").sign(authPrivateKey);
await jwtVerify(signingProbe, authPublicKey, { issuer: authIssuer, audience: authAudience, algorithms: ["RS256"] });
const jwks = createRemoteJWKSet(new URL(process.env.AUTH_JWKS_URL ?? publicBaseUrl + "/.well-known/jwks.json"));
const redisUrl = required("REDIS_URL");
if (process.env.NODE_ENV === "production" && !redisUrl.startsWith("rediss://")) throw new Error("REDIS_URL must use TLS (rediss://) in production.");
const redis = new Redis(redisUrl, { maxRetriesPerRequest: 2, enableReadyCheck: true });
const appId = required("GITHUB_APP_ID");
const appSlug = required("GITHUB_APP_SLUG");
const appPrivateKey = required("GITHUB_APP_PRIVATE_KEY").replace(/\\n/g, "\n");
const workerCommit = process.env.WORKER_RELEASE_SHA ?? "2d3b89794b5633b14b1be26b966c3014f739ebb3";
const workerRepository = process.env.WORKER_REPOSITORY ?? "20realms/project-plugin";
const maximumBodyBytes = "8kb";

function htmlEscape(value: string): string {
  return value.replace(/[&<>"']/g, (character) => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
  })[character] ?? character);
}

async function verifySetupToken(token: string): Promise<SetupClaims> {
  const { payload } = await jwtVerify(token, setupSecret, {
    issuer: "project-intelligence-setup",
    audience: "github-secret-provisioning",
    algorithms: ["HS256"]
  });
  if (typeof payload.sub !== "string" ||
      typeof payload.installationId !== "number" ||
      typeof payload.repository !== "string" ||
      typeof payload.defaultBranch !== "string" ||
      typeof payload.jti !== "string") {
    throw new Error("Invalid setup token.");
  }
  return payload as unknown as SetupClaims;
}

async function getInstallationOctokit(installationId: number): Promise<Octokit> {
  const auth = createAppAuth({ appId, privateKey: appPrivateKey, installationId });
  const installation = await auth({ type: "installation" });
  return new Octokit({ auth: installation.token });
}

function authMiddleware() {
  return async (request: Request, response: Response, next: NextFunction) => {
    try {
      const header = request.header("authorization") ?? "";
      const match = /^Bearer ([A-Za-z0-9._~-]+)$/.exec(header);
      if (!match) {
        response.setHeader("WWW-Authenticate", `Bearer resource_metadata="${publicBaseUrl}/.well-known/oauth-protected-resource", scope="projects:read projects:write"`);
        response.status(401).json({ error: "Authentication required." });
        return;
      }
      const { payload } = await jwtVerify(match[1]!, jwks, {
        issuer: required("AUTH_ISSUER"),
        audience: required("AUTH_AUDIENCE"),
        algorithms: ["RS256"]
      });
      if (typeof payload.sub !== "string" || typeof payload.github_installation_id !== "number" || typeof payload.scope !== "string") {
        response.status(403).json({ error: "The connected identity is not linked to a GitHub App installation." });
        return;
      }
      (request as Request & { user: UserContext }).user = {
        subject: payload.sub,
        installationId: payload.github_installation_id,
        scopes: new Set(payload.scope.split(/\s+/))
      };
      next();
    } catch {
      response.status(401).json({ error: "The access token is invalid or expired." });
    }
  };
}

async function enforceRateLimit(request: Request, response: Response, bucket: string, limit: number, windowSeconds: number, identity?: string): Promise<boolean> {
  const subject = identity ?? request.ip ?? "unknown";
  const key = "rate-limit:" + bucket + ":" + subject;
  const count = await redis.incr(key);
  if (count === 1) await redis.expire(key, windowSeconds);
  if (count > limit) {
    response.setHeader("Retry-After", String(windowSeconds));
    response.status(429).json({ error: "Rate limit exceeded. Try again shortly." });
    return false;
  }
  return true;
}

function userOf(request: Request): UserContext {
  return (request as Request & { user: UserContext }).user;
}

function requireScope(user: UserContext, scope: string): void {
  if (!user.scopes.has(scope)) throw new Error("The connected account is missing the required permission: " + scope);
}

function createMcpServer(user: UserContext): McpServer {
  const server = new McpServer({ name: "project-intelligence", version: "0.1.0" });
  const dashboardUri = "ui://project-intelligence/dashboard-v1.html";
  const dashboardScript = readFileSync(new URL("./dashboard.js", import.meta.url), "utf8");
  registerAppResource(server, "project-intelligence-dashboard", dashboardUri, {}, async () => ({
    contents: [{
      uri: dashboardUri,
      mimeType: RESOURCE_MIME_TYPE,
      text: '<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Project Intelligence</title><body><div id="root"></div><script type="module">' + dashboardScript + '</script></body></html>',
      _meta: { ui: { prefersBorder: true, domain: publicBaseUrl } }
    }]
  }));

  registerAppTool(server, "open_project_dashboard", {
    title: "Open project dashboard",
    description: "Opens the Project Intelligence dashboard to select a GitHub repository, configure BYOK, and monitor correction runs.",
    inputSchema: {},
    _meta: { ui: { resourceUri: dashboardUri } }
  }, async () => {
    requireScope(user, "projects:read");
    return { content: [{ type: "text", text: "Project Intelligence dashboard loaded." }] };
  });

  server.registerTool("list_github_repositories", {
    title: "List GitHub repositories",
    description: "Lists repositories accessible to the connected Project Intelligence GitHub App installation.",
    inputSchema: {}
  }, async () => {
    requireScope(user, "projects:read");
    const octokit = await getInstallationOctokit(user.installationId);
    const provider = new GitHubProviderAdapter(octokit);
    const repositories = await provider.listRepositories();
    return { structuredContent: { repositories }, content: [{ type: "text", text: JSON.stringify({ repositories }) }] };
  });

  server.registerTool("create_openai_key_setup_link", {
    title: "Configure OpenAI API key",
    description: "Creates a short-lived secure setup link for entering the user's own OpenAI API key. The key is entered on a dedicated HTTPS page, never in chat or a tool argument.",
    inputSchema: {
      repository: z.string().regex(/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/),
      defaultBranch: z.string().min(1).max(255).regex(/^[A-Za-z0-9._/-]+$/)
    }
  }, async ({ repository, defaultBranch }) => {
    requireScope(user, "projects:write");
    const octokit = await getInstallationOctokit(user.installationId);
    const [owner, repoName] = repository.split("/");
    const { data: repo } = await octokit.rest.repos.get({ owner: owner!, repo: repoName! });
    if (repo.default_branch !== defaultBranch) throw new Error("Select the repository's current default branch or refresh repository details.");
    const jti = crypto.randomUUID();
    const token = await new SignJWT({
      installationId: user.installationId, repository, defaultBranch, jti
    }).setProtectedHeader({ alg: "HS256" })
      .setIssuer("project-intelligence-setup")
      .setAudience("github-secret-provisioning")
      .setSubject(user.subject)
      .setIssuedAt()
      .setExpirationTime("10m")
      .sign(setupSecret);
    const setup = {
      setupUrl: publicBaseUrl + "/setup/openai-key#token=" + encodeURIComponent(token),
      expiresInSeconds: 600,
      repository,
      instructions: "Open this secure link to enter your OpenAI API key. Do not paste the key into ChatGPT."
    };
    return { structuredContent: setup, content: [{ type: "text", text: JSON.stringify(setup) }] };
  });

  server.registerTool("get_project_setup_status", {
    title: "Check project setup",
    description: "Checks whether the selected repository has the Project Intelligence workflow and an OpenAI Actions secret configured. Secret values are never returned.",
    inputSchema: { repository: z.string().regex(/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/) }
  }, async ({ repository }) => {
    requireScope(user, "projects:read");
    const octokit = await getInstallationOctokit(user.installationId);
    const [owner, repoName] = repository.split("/");
    const [secrets, workflow] = await Promise.all([
      octokit.rest.actions.listRepoSecrets({ owner: owner!, repo: repoName! }),
      octokit.rest.repos.getContent({
        owner: owner!, repo: repoName!, path: ".github/workflows/project-intelligence-correction.yml"
      }).catch(() => null)
    ]);
    const configured = secrets.data.secrets.some(secret => secret.name === "OPENAI_API_KEY");
    const status = {
      repository, githubSecretConfigured: configured,
      workflowInstalled: workflow !== null, ready: configured && workflow !== null
    };
    return { structuredContent: status, content: [{ type: "text", text: JSON.stringify(status) }] };
  });

  server.registerTool("dispatch_correction", {
    title: "Start hosted correction",
    description: "Starts a GitHub Actions correction run for the selected repository. This consumes the user's OpenAI API credits and creates a test branch and possibly a draft pull request. Call only after the user explicitly approves the task.",
    annotations: { destructiveHint: true },
    inputSchema: {
      repository: z.string().regex(/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/),
      task: z.string().min(10).max(2000)
    }
  }, async ({ repository, task }) => {
    requireScope(user, "projects:write");
    const octokit = await getInstallationOctokit(user.installationId);
    const [owner, repoName] = repository.split("/");
    const { data: secrets } = await octokit.rest.actions.listRepoSecrets({ owner: owner!, repo: repoName! });
    if (!secrets.secrets.some(secret => secret.name === "OPENAI_API_KEY")) {
      throw new Error("OPENAI_API_KEY is not configured. Complete the secure BYOK setup first.");
    }
    await octokit.rest.repos.getContent({
      owner: owner!, repo: repoName!, path: ".github/workflows/project-intelligence-correction.yml"
    });
    const { data: repositoryInfo } = await octokit.rest.repos.get({ owner: owner!, repo: repoName! });
    await octokit.rest.actions.createWorkflowDispatch({
      owner: owner!, repo: repoName!, workflow_id: "project-intelligence-correction.yml",
      ref: repositoryInfo.default_branch, inputs: { task }
    });
    const dispatch = {
      dispatched: true, repository, task,
      workflowUrl: "https://github.com/" + repository + "/actions/workflows/project-intelligence-correction.yml",
      message: "Correction workflow dispatched. Use list_correction_runs to monitor progress. No changes are merged automatically."
    };
    return { structuredContent: dispatch, content: [{ type: "text", text: JSON.stringify(dispatch) }] };
  });

  server.registerTool("list_correction_runs", {
    title: "List correction runs",
    description: "Lists recent Project Intelligence hosted correction workflow runs for a repository.",
    inputSchema: { repository: z.string().regex(/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/) }
  }, async ({ repository }) => {
    requireScope(user, "projects:read");
    const octokit = await getInstallationOctokit(user.installationId);
    const [owner, repoName] = repository.split("/");
    const { data } = await octokit.rest.actions.listWorkflowRuns({
      owner: owner!, repo: repoName!, workflow_id: "project-intelligence-correction.yml", per_page: 10
    });
    const runs = data.workflow_runs.map(run => ({
      id: run.id, runNumber: run.run_number, status: run.status, conclusion: run.conclusion,
      branch: run.head_branch, createdAt: run.created_at, url: run.html_url
    }));
    return { structuredContent: { runs }, content: [{ type: "text", text: JSON.stringify({ runs }) }] };
  });

  server.registerTool("cancel_correction_run", {
    title: "Cancel correction run",
    description: "Cancels a running Project Intelligence correction workflow. Requires explicit user approval.",
    annotations: { destructiveHint: true },
    inputSchema: {
      repository: z.string().regex(/^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/),
      runId: z.number().int().positive()
    }
  }, async ({ repository, runId }) => {
    requireScope(user, "projects:write");
    const octokit = await getInstallationOctokit(user.installationId);
    const [owner, repoName] = repository.split("/");
    await octokit.rest.actions.cancelWorkflowRun({ owner: owner!, repo: repoName!, run_id: runId });
    const result = { repository, runId, cancelled: true };
    return { structuredContent: result, content: [{ type: "text", text: JSON.stringify(result) }] };
  });

  return server;
}
const app = express();
app.disable("x-powered-by");
const trustProxyHops = Number(process.env.TRUST_PROXY_HOPS ?? 0);
if (!Number.isSafeInteger(trustProxyHops) || trustProxyHops < 0 || trustProxyHops > 5) throw new Error("TRUST_PROXY_HOPS must be an integer from 0 to 5.");
app.set("trust proxy", trustProxyHops);
const expectedHost = new URL(publicBaseUrl).host;
app.use((request, response, next) => {
  if (request.get("host") !== expectedHost) {
    response.status(421).send("Misdirected request.");
    return;
  }
  next();
});
app.use((request, response, next) => {
  response.setHeader("Cache-Control", "no-store");
  response.setHeader("Referrer-Policy", "no-referrer");
  response.setHeader("X-Content-Type-Options", "nosniff");
  response.setHeader("Content-Security-Policy", "default-src 'none'; form-action 'self'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'");
  next();
});

app.get("/healthz", (_request, response) => response.json({ status: "ok" }));

app.get("/.well-known/openai-apps-challenge", (_request, response) => {
  const challenge = process.env.OPENAI_DOMAIN_VERIFICATION_TOKEN;
  if (!challenge) {
    response.status(404).type("text").send("Not configured.");
    return;
  }
  response.type("text").send(challenge);
});

app.get("/.well-known/oauth-authorization-server", (_request, response) => {
  response.json({
    issuer: authIssuer,
    authorization_endpoint: authIssuer + "/oauth2/authorize",
    token_endpoint: authIssuer + "/oauth2/token",
    jwks_uri: authIssuer + "/.well-known/jwks.json",
    client_id_metadata_document_supported: true,
    authorization_response_iss_parameter_supported: true,
    token_endpoint_auth_methods_supported: ["none"],
    code_challenge_methods_supported: ["S256"],
    scopes_supported: ["projects:read", "projects:write", "offline_access"]
  });
});

app.get("/.well-known/jwks.json", (_request, response) => {
  response.json({ keys: [authPublicJwk] });
});

app.get("/oauth2/authorize", async (request, response) => {
  if (!await enforceRateLimit(request, response, "oauth-authorize", 30, 60)) return;
  try {
    const clientId = String(request.query.client_id ?? "");
    const redirectUri = String(request.query.redirect_uri ?? "");
    const responseType = String(request.query.response_type ?? "");
    const codeChallenge = String(request.query.code_challenge ?? "");
    const challengeMethod = String(request.query.code_challenge_method ?? "");
    const state = String(request.query.state ?? "");
    const resource = String(request.query.resource ?? "");
    const scope = String(request.query.scope ?? "projects:read projects:write offline_access");
    const clientUrl = new URL(clientId);
    if (clientUrl.protocol !== "https:" || clientUrl.hostname !== "chatgpt.com" || clientUrl.username || clientUrl.password || clientUrl.search || clientUrl.hash || clientUrl.username || clientUrl.password || clientUrl.search || clientUrl.hash ||
        !/^\/oauth\/(?:[A-Za-z0-9_-]+\/)?client\.json$/.test(clientUrl.pathname)) {
      throw new Error("Unsupported OAuth client metadata URL.");
    }
    if (responseType !== "code" || challengeMethod !== "S256" ||
        !/^[A-Za-z0-9_-]{43,128}$/.test(codeChallenge) ||
        !state || state.length > 512 || resource !== publicBaseUrl + "/mcp") {
      throw new Error("Invalid OAuth authorization request.");
    }
    const requestedScopes = scope.split(/\s+/).filter(Boolean);
    const supportedScopes = new Set(["projects:read", "projects:write", "offline_access"]);
    if (!requestedScopes.includes("projects:read") || !requestedScopes.includes("projects:write") ||
        requestedScopes.some(value => !supportedScopes.has(value))) {
      throw new Error("Requested OAuth scopes are not supported.");
    }
    const metadataResponse = await fetch(clientUrl, { signal: AbortSignal.timeout(5000), redirect: "error" });
    if (!metadataResponse.ok) throw new Error("Could not validate the OAuth client metadata.");
    const clientMetadata = await metadataResponse.json() as { client_id?: unknown; redirect_uris?: unknown };
    if (clientMetadata.client_id !== undefined && clientMetadata.client_id !== clientId) throw new Error("OAuth client metadata identifier mismatch.");
    if (!Array.isArray(clientMetadata.redirect_uris) ||
        !clientMetadata.redirect_uris.includes(redirectUri)) {
      throw new Error("The redirect URI is not registered by this OAuth client.");
    }
    const redirect = new URL(redirectUri);
    if (redirect.protocol !== "https:" || redirect.username || redirect.password || redirect.hash) {
      throw new Error("Only registered HTTPS redirect URIs are permitted.");
    }
    const transactionId = crypto.randomBytes(24).toString("base64url");
    await redis.set("oauth-transaction:" + transactionId, JSON.stringify({
      clientId, redirectUri, codeChallenge, state, resource, scope
    }), "EX", 600);
    response.redirect(302, "https://github.com/apps/" + encodeURIComponent(appSlug) +
      "/installations/new?state=" + encodeURIComponent(transactionId));
  } catch (error) {
    response.status(400).json({ error: "invalid_request", error_description: error instanceof Error ? error.message : "Invalid OAuth request.", iss: authIssuer });
  }
});

app.get("/oauth/github/callback", async (request, response) => {
  try {
    const installationId = Number(request.query.installation_id);
    const setupAction = String(request.query.setup_action ?? "");
    const transactionId = String(request.query.state ?? "");
    if (!Number.isSafeInteger(installationId) || installationId <= 0 ||
        !["install", "update"].includes(setupAction) || !transactionId) {
      throw new Error("GitHub App installation was not completed.");
    }
    const transactionJson = await redis.getdel("oauth-transaction:" + transactionId);
    if (!transactionJson) throw new Error("OAuth authorization expired. Start the connection again.");
    const transaction = JSON.parse(transactionJson) as {
      clientId: string; redirectUri: string; codeChallenge: string; state: string; resource: string; scope: string;
    };
    const appAuth = createAppAuth({ appId, privateKey: appPrivateKey });
    const appCredentials = await appAuth({ type: "app" });
    const appOctokit = new Octokit({ auth: appCredentials.token });
    const { data: installation } = await appOctokit.rest.apps.getInstallation({ installation_id: installationId });
    if (installation.app_id !== Number(appId)) throw new Error("The installation does not belong to Project Intelligence.");
    const code = crypto.randomBytes(32).toString("base64url");
    await redis.set("oauth-code:" + code, JSON.stringify({
      clientId: transaction.clientId, redirectUri: transaction.redirectUri,
      codeChallenge: transaction.codeChallenge, installationId,
      resource: transaction.resource, scope: transaction.scope
    }), "EX", 90);
    const callback = new URL(transaction.redirectUri);
    callback.searchParams.set("code", code);
    callback.searchParams.set("state", transaction.state);
    callback.searchParams.set("iss", authIssuer);
    response.redirect(302, callback.toString());
  } catch (error) {
    response.status(400).type("text").send(error instanceof Error ? error.message : "GitHub authorization failed.");
  }
});

app.post("/oauth2/token", express.urlencoded({ extended: false, limit: "16kb" }), async (request, response) => {
  if (!await enforceRateLimit(request, response, "oauth-token", 60, 60)) return;
  try {
    const grantType = String(request.body?.grant_type ?? "");
    const clientId = String(request.body?.client_id ?? "");
    const resource = String(request.body?.resource ?? "");
    const redirectUri = String(request.body?.redirect_uri ?? "");
    let installationId: number;
    let scope: string;

    if (grantType === "authorization_code") {
      const code = String(request.body?.code ?? "");
      const verifier = String(request.body?.code_verifier ?? "");
      const recordJson = await redis.getdel("oauth-code:" + code);
      if (!recordJson) throw new Error("Authorization code is invalid or expired.");
      const record = JSON.parse(recordJson) as {
        clientId: string; redirectUri: string; codeChallenge: string;
        installationId: number; resource: string; scope: string;
      };
      const challenge = crypto.createHash("sha256").update(verifier).digest("base64url");
      if (record.clientId !== clientId || record.resource !== resource || record.redirectUri !== redirectUri ||
          record.codeChallenge !== challenge || !verifier) {
        throw new Error("Authorization code verification failed.");
      }
      installationId = record.installationId;
      scope = record.scope;
    } else if (grantType === "refresh_token") {
      const refreshToken = String(request.body?.refresh_token ?? "");
      const refreshKey = crypto.createHash("sha256").update(refreshToken).digest("hex");
      const recordJson = await redis.getdel("oauth-refresh:" + refreshKey);
      if (!recordJson) throw new Error("Refresh token is invalid or expired.");
      const record = JSON.parse(recordJson) as { clientId: string; installationId: number; resource: string; scope: string };
      if (record.clientId !== clientId || record.resource !== resource) throw new Error("Refresh token client or resource mismatch.");
      installationId = record.installationId;
      scope = record.scope;
    } else {
      throw new Error("Unsupported OAuth grant type.");
    }

    const accessToken = await new SignJWT({ github_installation_id: installationId, scope })
      .setProtectedHeader({ alg: "RS256", kid: authSigningKid })
      .setIssuer(authIssuer)
      .setAudience(authAudience)
      .setSubject("github-installation:" + installationId)
      .setIssuedAt()
      .setExpirationTime("15m")
      .sign(authPrivateKey);
    let refreshToken: string | undefined;
    if (scope.split(/\s+/).includes("offline_access")) {
      refreshToken = crypto.randomBytes(32).toString("base64url");
      const refreshKey = crypto.createHash("sha256").update(refreshToken).digest("hex");
      await redis.set("oauth-refresh:" + refreshKey, JSON.stringify({
        clientId, installationId, resource, scope
      }), "EX", 60 * 60 * 24 * 30);
    }
    response.json({
      access_token: accessToken, token_type: "Bearer", expires_in: 900,
      ...(refreshToken ? { refresh_token: refreshToken } : {}), scope
    });
  } catch (error) {
    response.status(400).json({ error: "invalid_grant", error_description: error instanceof Error ? error.message : "OAuth token exchange failed." });
  }
});

app.get("/.well-known/oauth-protected-resource", (_request, response) => {
  response.json({
    resource: `${publicBaseUrl}/mcp`,
    authorization_servers: [authIssuer],
    scopes_supported: ["projects:read", "projects:write", "offline_access"],
    resource_documentation: `${publicBaseUrl}/docs`
  });
});

app.get("/setup/openai-key", async (request, response) => {
  if (!await enforceRateLimit(request, response, "setup-page", 20, 60)) return;
  const nonce = crypto.randomBytes(18).toString("base64");
  response.setHeader("Content-Security-Policy", `default-src 'none'; script-src 'nonce-${nonce}'; form-action 'self'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'`);
  response.type("html").send(`<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Project Intelligence setup</title><body style="font:16px system-ui;max-width:640px;margin:48px auto;padding:0 20px"><h1>Connect your OpenAI API key</h1><p>Enter your API key for the repository you selected in ChatGPT. The key is sent to GitHub as an encrypted Actions secret. Project Intelligence does not retain the key. API usage is billed to your OpenAI Platform account, separately from ChatGPT.</p><form method="post" action="/setup/openai-key"><input type="hidden" id="token" name="token"><label for="apiKey">OpenAI API key</label><br><input id="apiKey" name="apiKey" type="password" autocomplete="off" required minlength="20" maxlength="512" style="box-sizing:border-box;width:100%;padding:12px;margin:8px 0 20px"><label for="solutionPath">Solution file (.sln)</label><br><input id="solutionPath" name="solutionPath" type="text" required placeholder="YourGame.sln" style="box-sizing:border-box;width:100%;padding:12px;margin:8px 0 20px"><button type="submit" style="padding:12px 18px">Save encrypted secret and prepare workflow PR</button></form><p><small>Setup link expires in 10 minutes and can be used once. Do not share it.</small></p><script nonce="${nonce}">const token = new URLSearchParams(location.hash.slice(1)).get("token"); if (token) { document.getElementById("token").value = token; history.replaceState(null, "", location.pathname); } else { document.body.insertAdjacentText("afterbegin", "Invalid setup link. Request a new one in ChatGPT."); document.querySelector("form").remove(); }</script></body></html>`);
});
app.post("/setup/openai-key", express.urlencoded({ extended: false, limit: maximumBodyBytes }), async (request, response) => {
  if (!await enforceRateLimit(request, response, "setup-submit", 10, 60)) return;
  const token = String(request.body?.token ?? "");
  let apiKey = String(request.body?.apiKey ?? "");
  const solutionPath = String(request.body?.solutionPath ?? "");
  try {
    const claims = await verifySetupToken(token);
    validateOpenAiApiKey(apiKey);
    if (!/^[A-Za-z0-9._/-]+\.sln$/.test(solutionPath) || solutionPath.startsWith("/") ||
        solutionPath.split("/").some(part => part === ".." || part === "." || part === "")) {
      throw new Error("Provide a valid repository-relative .sln path.");
    }
    const wasUsed = await redis.set(`setup-used:${claims.jti}`, "1", "EX", 600, "NX");
    if (wasUsed !== "OK") {
      apiKey = "";
      request.body.apiKey = "";
      response.status(410).send("This setup link has already been used. Request a new link in ChatGPT.");
      return;
    }

    const octokit = await getInstallationOctokit(claims.installationId);
    const [owner, repoName] = claims.repository.split("/");
    const { data: repo } = await octokit.rest.repos.get({ owner: owner!, repo: repoName! });
    if (repo.default_branch !== claims.defaultBranch) throw new Error("The repository default branch changed. Start setup again.");
    await octokit.rest.repos.getContent({ owner: owner!, repo: repoName!, path: solutionPath, ref: claims.defaultBranch });

    const { data: publicKey } = await octokit.rest.actions.getRepoPublicKey({ owner: owner!, repo: repoName! });
    const encryptedValue = await encryptForGitHub(publicKey.key, apiKey);
    await octokit.rest.actions.createOrUpdateRepoSecret({
      owner: owner!, repo: repoName!, secret_name: "OPENAI_API_KEY",
      encrypted_value: encryptedValue, key_id: publicKey.key_id
    });

    const workflow = `name: Project Intelligence correction\n\non:\n  workflow_dispatch:\n    inputs:\n      task:\n        description: "Describe the correction to perform"\n        required: true\n        type: string\n\npermissions:\n  contents: read\n\njobs:\n  correction:\n    permissions:\n      contents: write\n      pull-requests: write\n    uses: ${workerRepository}/.github/workflows/hosted-correction-reusable.yml@${workerCommit}\n    with:\n      task: ${"${{ inputs.task }}"}\n      base_branch: "${claims.defaultBranch}"\n      solution_path: "${solutionPath}"\n      worker_ref: ${workerCommit}\n    secrets:\n      OPENAI_API_KEY: ${"${{ secrets.OPENAI_API_KEY }}"}\n`;
    const workflowPath = ".github/workflows/project-intelligence-correction.yml";
    const setupBranch = `project-intelligence/setup-${claims.jti.slice(0, 8)}`;
    const { data: baseRef } = await octokit.rest.git.getRef({
      owner: owner!, repo: repoName!, ref: `heads/${claims.defaultBranch}`
    });
    await octokit.rest.git.createRef({
      owner: owner!, repo: repoName!, ref: `refs/heads/${setupBranch}`, sha: baseRef.object.sha
    });
    let existingSha: string | undefined;
    try {
      const existing = await octokit.rest.repos.getContent({ owner: owner!, repo: repoName!, path: workflowPath, ref: claims.defaultBranch });
      if (!Array.isArray(existing.data) && existing.data.type === "file") existingSha = existing.data.sha;
    } catch { /* new workflow */ }
    await octokit.rest.repos.createOrUpdateFileContents({
      owner: owner!, repo: repoName!, path: workflowPath,
      message: "chore: configure Project Intelligence hosted correction",
      content: Buffer.from(workflow, "utf8").toString("base64"),
      branch: setupBranch,
      ...(existingSha ? { sha: existingSha } : {})
    });
    const pullRequest = await octokit.rest.pulls.create({
      owner: owner!, repo: repoName!, head: setupBranch, base: claims.defaultBranch,
      title: "chore: configure Project Intelligence hosted correction",
      body: "Installs the Project Intelligence hosted correction workflow. The API key is stored separately as an encrypted GitHub Actions secret. Review the workflow before merging.",
      draft: true
    });

    apiKey = "";
    request.body.apiKey = "";
    response.type("html").send(`<!doctype html><html lang="en"><meta charset="utf-8"><title>Setup prepared</title><body style="font:16px system-ui;max-width:640px;margin:48px auto;padding:0 20px"><h1>Project Intelligence setup prepared</h1><p>The OpenAI API key was encrypted and saved as the repository Actions secret OPENAI_API_KEY. The workflow was proposed in a draft pull request so you can review it before enabling automation.</p><p><a href="${htmlEscape(pullRequest.data.html_url)}">Review setup pull request</a></p><p>Return to ChatGPT after merging the pull request and ask Project Intelligence to check your project setup.</p></body></html>`);
  } catch (error) {
    apiKey = "";
    request.body.apiKey = "";
    const message = error instanceof Error ? error.message : "Setup failed.";
    response.status(400).type("text").send(message);
  }
});

app.post("/mcp", authMiddleware(), express.json({ limit: "1mb" }), async (request, response) => {
  if (!await enforceRateLimit(request, response, "mcp", 120, 60, userOf(request).subject)) return;
  const transport = new StreamableHTTPServerTransport({ sessionIdGenerator: undefined, enableJsonResponse: true });
  const server = createMcpServer(userOf(request));
  response.on("close", () => { void transport.close(); void server.close(); });
  try {
    await server.connect(transport);
    await transport.handleRequest(request, response, request.body);
  } catch {
    if (!response.headersSent) response.status(500).json({ error: "MCP request failed." });
  }
});

app.get("/mcp", (_request, response) => response.status(405).send("MCP GET is not enabled."));
app.delete("/mcp", (_request, response) => response.status(405).send("MCP sessions are stateless."));

const port = Number(process.env.PORT ?? 3000);
if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error("PORT must be a valid TCP port.");
app.listen(port, "0.0.0.0", () => process.stdout.write(`Project Intelligence ChatGPT MCP app listening on port ${port}\n`));

process.on("SIGTERM", async () => {
  await redis.quit();
  process.exit(0);
});
