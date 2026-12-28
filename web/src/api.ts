export interface Me { id: string; login: string; name: string | null; platformRole: "Admin" | "Member" }
export interface Project { projectId: string; key: string; name: string; status: string; role: "Owner" | "Viewer" | null }
export interface Repository { owner: string; name: string; defaultBranch: string }
export interface Task {
  id: string; title: string; request: string; state: string; endReason: string;
  attempt: number; maxAttempts: number; createdAt: string;
  budget: { tokensUsed: number; costUsedUsd: number };
  pendingApproval: PendingApproval | null;
}
export interface SearchHit { filePath: string; startLine: number; endLine: number; symbol: string | null; content: string }
export interface SearchResult { files: number; truncated: boolean; contextTokens: number; contextBudget: number; hits: SearchHit[] }
export interface PendingApproval { gate: "Plan" | "Diff" | "PullRequest"; artifactId: string; artifactHash: string; hasMigrations: boolean }
export interface Artifact { id: string; kind: string; content: unknown }
export interface ArtifactRef { id: string; kind: string; attempt: number; createdAt: string }
export interface TimelineEvent { kind: "Transition" | "AgentRun" | "SandboxRun" | "Approval"; at: string; data: Record<string, unknown> }
export interface Decision { gate: string; artifactHash: string; decision: "Approve" | "Reject"; migrationReviewed: boolean }

export class ApiError extends Error {
  constructor(readonly status: number, message: string) { super(message); }
}

async function call<T>(path: string, body?: unknown, headers: Record<string, string> = {}): Promise<T> {
  let res: Response;
  try {
    res = await fetch(path, {
      method: body === undefined ? "GET" : "POST",
      headers: body === undefined ? headers : { "Content-Type": "application/json", ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(0, "Can't reach the web server. Is npm run dev still running?");
  }
  if (res.ok) return (res.status === 204 ? undefined : await res.json()) as T;

  const problem = await res.json().catch(() => null);
  const fields = problem?.errors ? Object.values(problem.errors).flat().join(" ") : "";
  const fallback = res.status >= 500
    ? "The Api did not answer. Check that it is running on port 5080."
    : `Request failed (${res.status}).`;
  throw new ApiError(res.status, fields || problem?.error || problem?.detail || fallback);
}

const project = (id: string) => `/api/projects/${id}`;

export const api = {
  me: () => call<Me>("/api/me"),
  devLogin: (login: string) => call<unknown>("/auth/dev-login", { login }),
  logout: () => call<void>("/auth/logout", {}),
  projects: () => call<Project[]>("/api/projects"),
  createProject: (key: string, name: string) => call<Project>("/api/projects", { key, name }),
  repository: (id: string) =>
    call<Repository>(`${project(id)}/repository`).catch((e: ApiError) => {
      if (e.status === 404) return null;
      throw e;
    }),
  // Phase 1 only records the connection, so the GitHub IDs are placeholders.
  connectRepository: (id: string, owner: string, name: string) =>
    call<Repository>(`${project(id)}/repository`, {
      installationId: 1,
      gitHubRepositoryId: 100000 + Math.floor(Math.random() * 900000000),
      owner, name, defaultBranch: "main", isBenchmarkFixture: false,
    }),
  search: (id: string, q: string) => call<SearchResult>(`${project(id)}/search?q=${encodeURIComponent(q)}`),
  tasks: (id: string) => call<Task[]>(`${project(id)}/tasks`),
  createTask: (id: string, request: string, key: string) =>
    call<Task>(`${project(id)}/tasks`, { request }, { "Idempotency-Key": key }),
  timeline: (id: string, taskId: string) => call<TimelineEvent[]>(`${project(id)}/tasks/${taskId}/timeline`),
  artifacts: (id: string, taskId: string) => call<ArtifactRef[]>(`${project(id)}/tasks/${taskId}/artifacts`),
  retry: (id: string, taskId: string) => call<unknown>(`${project(id)}/tasks/${taskId}/retry`, {}),
  cancel: (id: string, taskId: string) => call<unknown>(`${project(id)}/tasks/${taskId}/cancel`, {}),
  artifact: (id: string, taskId: string, artifactId: string) =>
    call<Artifact>(`${project(id)}/tasks/${taskId}/artifacts/${artifactId}`),
  decide: (id: string, taskId: string, decision: Decision, key: string) =>
    call<unknown>(`${project(id)}/tasks/${taskId}/approvals`, decision, { "Idempotency-Key": key }),
};
