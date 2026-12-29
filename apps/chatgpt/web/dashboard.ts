import { App } from "@modelcontextprotocol/ext-apps";

type Repository = {
  fullName: string;
  private: boolean;
  defaultBranch: string;
};

const app = new App({ name: "Project Intelligence dashboard", version: "0.1.0" });
const root = document.getElementById("root");
if (!root) throw new Error("Dashboard root element is missing.");

root.innerHTML = `
  <main style="font:14px system-ui,sans-serif;color:var(--color);padding:16px;max-width:760px;margin:auto">
    <header style="display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap">
      <div><h2 style="margin:0 0 4px">Project Intelligence</h2><p style="margin:0;opacity:.7">GitHub project workspace</p></div>
      <button id="refresh" type="button">Refresh</button>
    </header>
    <section style="margin-top:20px">
      <label for="repository"><strong>GitHub repository</strong></label>
      <select id="repository" style="display:block;width:100%;padding:10px;margin-top:6px"></select>
      <p id="repo-meta" style="opacity:.7"></p>
    </section>
    <section style="border-top:1px solid var(--border);padding-top:16px;margin-top:16px">
      <h3 style="margin:0 0 8px">Setup</h3>
      <p id="setup-status" aria-live="polite">Checking connection…</p>
      <div id="setup-action"></div>
    </section>
    <section style="border-top:1px solid var(--border);padding-top:16px;margin-top:16px">
      <h3 style="margin:0 0 8px">Hosted correction</h3>
      <label for="task">Describe the change or problem to investigate</label>
      <textarea id="task" rows="3" maxlength="2000" style="box-sizing:border-box;display:block;width:100%;padding:10px;margin-top:6px"></textarea>
      <label style="display:block;margin-top:10px"><input id="approve" type="checkbox"> I approve using my OpenAI API credits and creating an isolated test branch and draft pull request.</label>
      <button id="start" type="button" style="margin-top:10px" disabled>Start correction run</button>
      <p id="run-status" aria-live="polite"></p>
      <button id="runs" type="button">Refresh recent runs</button>
      <ul id="run-list"></ul>
    </section>
    <p style="border-top:1px solid var(--border);padding-top:12px;margin-top:18px;opacity:.7;font-size:12px">API usage is billed to your OpenAI Platform account. Project Intelligence never asks you to paste an API key into this dashboard or chat.</p>
  </main>`;

const repositorySelect = document.getElementById("repository") as HTMLSelectElement;
const repoMeta = document.getElementById("repo-meta")!;
const setupStatus = document.getElementById("setup-status")!;
const setupAction = document.getElementById("setup-action")!;
const taskInput = document.getElementById("task") as HTMLTextAreaElement;
const startButton = document.getElementById("start") as HTMLButtonElement;
const approvalCheckbox = document.getElementById("approve") as HTMLInputElement;
let setupReady = false;
const runStatus = document.getElementById("run-status")!;
const runList = document.getElementById("run-list")!;

let repositories: Repository[] = [];

async function callTool(name: string, args: Record<string, unknown> = {}): Promise<Record<string, unknown>> {
  const result = await app.callServerTool({ name, arguments: args });
  if (result.structuredContent && typeof result.structuredContent === "object") {
    return result.structuredContent as Record<string, unknown>;
  }
  const first = result.content?.find(item => item.type === "text");
  if (first && first.type === "text") {
    try { return JSON.parse(first.text) as Record<string, unknown>; } catch { /* show below */ }
  }
  throw new Error("The server returned an unexpected response.");
}

function selectedRepository(): Repository | undefined {
  return repositories.find(repo => repo.fullName === repositorySelect.value);
}

async function refreshSetup(): Promise<void> {
  const repository = selectedRepository();
  if (!repository) return;
  setupStatus.textContent = "Checking repository setup…";
  setupAction.replaceChildren();
  try {
    const status = await callTool("get_project_setup_status", { repository: repository.fullName });
    const ready = status.ready === true;
    setupStatus.textContent = ready
      ? "API key secret and workflow are configured."
      : `API key secret: ${status.githubSecretConfigured ? "configured" : "missing"} · Workflow: ${status.workflowInstalled ? "installed" : "missing"}`;
    if (!ready) {
      const button = document.createElement("button");
      button.type = "button";
      button.textContent = "Configure OpenAI API key";
      button.addEventListener("click", async () => {
        button.disabled = true;
        try {
          const link = await callTool("create_openai_key_setup_link", {
            repository: repository.fullName, defaultBranch: repository.defaultBranch
          });
          if (typeof link.setupUrl !== "string") throw new Error("Setup link was not returned.");
          const anchor = document.createElement("a");
          anchor.href = link.setupUrl;
          anchor.target = "_blank";
          anchor.rel = "noopener noreferrer";
          anchor.textContent = "Open secure API key setup";
          setupAction.replaceChildren(anchor);
          setupStatus.textContent = "Secure setup link created. It expires in 10 minutes and can be used once.";
        } catch (error) {
          setupStatus.textContent = error instanceof Error ? error.message : "Could not create setup link.";
          button.disabled = false;
        }
      });
      setupAction.append(button);
    }
    setupReady = ready;
    startButton.disabled = !setupReady || !approvalCheckbox.checked;
  } catch (error) {
    setupStatus.textContent = error instanceof Error ? error.message : "Unable to check setup.";
    setupReady = false;
    startButton.disabled = true;
  }
}

async function refreshRuns(): Promise<void> {
  const repository = selectedRepository();
  if (!repository) return;
  runList.replaceChildren();
  try {
    const result = await callTool("list_correction_runs", { repository: repository.fullName });
    const runs = Array.isArray(result.runs) ? result.runs : [];
    for (const item of runs) {
      if (!item || typeof item !== "object") continue;
      const run = item as Record<string, unknown>;
      const li = document.createElement("li");
      const link = document.createElement("a");
      link.href = typeof run.url === "string" ? run.url : "#";
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      link.textContent = `Run #${String(run.runNumber)} — ${String(run.status)} / ${String(run.conclusion ?? "pending")}`;
      li.append(link);
      runList.append(li);
    }
    if (runs.length === 0) runList.textContent = "No correction runs found.";
  } catch (error) {
    runList.textContent = error instanceof Error ? error.message : "Unable to load runs.";
  }
}

async function refreshRepositories(): Promise<void> {
  setupStatus.textContent = "Loading repositories…";
  const result = await callTool("list_github_repositories");
  const list = Array.isArray(result.repositories) ? result.repositories : [];
  repositories = list.filter((value): value is Repository =>
    !!value && typeof value === "object" &&
    typeof (value as Repository).fullName === "string" &&
    typeof (value as Repository).defaultBranch === "string"
  );
  repositorySelect.replaceChildren();
  for (const repository of repositories) {
    const option = document.createElement("option");
    option.value = repository.fullName;
    option.textContent = repository.fullName;
    repositorySelect.append(option);
  }
  if (repositories.length === 0) {
    setupReady = false;
    setupStatus.textContent = "No repositories are available to this GitHub App installation.";
    startButton.disabled = true;
    return;
  }
  await refreshSelected();
}

async function refreshSelected(): Promise<void> {
  const repository = selectedRepository();
  repoMeta.textContent = repository ? `Default branch: ${repository.defaultBranch}` : "";
  await refreshSetup();
  await refreshRuns();
}

repositorySelect.addEventListener("change", () => { approvalCheckbox.checked = false; void refreshSelected(); });
taskInput.addEventListener("input", () => { approvalCheckbox.checked = false; startButton.disabled = true; });
document.getElementById("refresh")!.addEventListener("click", () => void refreshRepositories());
document.getElementById("runs")!.addEventListener("click", () => void refreshRuns());
approvalCheckbox.addEventListener("change", () => { startButton.disabled = !setupReady || !approvalCheckbox.checked; });

startButton.addEventListener("click", async () => {
  const repository = selectedRepository();
  const task = taskInput.value.trim();
  if (!repository || task.length < 10 || !approvalCheckbox.checked) {
    runStatus.textContent = "Choose a repository and enter a task of at least 10 characters.";
    return;
  }
  startButton.disabled = true;
  runStatus.textContent = "Dispatching correction…";
  try {
    const result = await callTool("dispatch_correction", { repository: repository.fullName, task });
    runStatus.textContent = typeof result.workflowUrl === "string" ? "Correction dispatched. " + result.workflowUrl : "Correction dispatched.";
    await refreshRuns();
  } catch (error) {
    runStatus.textContent = error instanceof Error ? error.message : "Unable to dispatch correction.";
  } finally {
    approvalCheckbox.checked = false;
    await refreshSetup();
  }
});

await app.connect();
await refreshRepositories();
