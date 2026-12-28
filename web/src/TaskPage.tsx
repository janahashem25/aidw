import { useEffect, useState } from "react";
import { api, type Artifact, type ArtifactRef, type Task, type TimelineEvent } from "./api";
import { ArtifactView, Review } from "./Review";
import { stateText, Track, words } from "./ui";

const FINISHED = ["Completed", "Failed", "Cancelled", "RolledBack"];
const KINDS: Record<string, string> = {
  ContextPack: "Context", Plan: "Plan", ChangeSet: "Code changes", TestReport: "Test report", ReviewReport: "Review",
};

export function TaskPage({ projectId, task, owner, onBack, onChange }: {
  projectId: string; task: Task; owner: boolean; onBack: () => void; onChange: () => Promise<void>;
}) {
  const [timeline, setTimeline] = useState<TimelineEvent[]>();
  const [artifacts, setArtifacts] = useState<ArtifactRef[]>([]);
  const [error, setError] = useState("");
  const [cancelling, setCancelling] = useState(false);
  const [retrying, setRetrying] = useState(false);

  // The task is polled by the parent; reload the history whenever it changes.
  useEffect(() => {
    let stale = false;
    Promise.all([api.timeline(projectId, task.id), api.artifacts(projectId, task.id)]).then(
      ([t, a]) => { if (!stale) { setTimeline(ordered(t)); setArtifacts(a); setError(""); } },
      (e: Error) => { if (!stale) setError(e.message); });
    return () => { stale = true; };
  }, [projectId, task.id, task.state, task.attempt, task.budget.tokensUsed]);

  async function retry() {
    setRetrying(true);
    try { await api.retry(projectId, task.id); await onChange(); setError(""); }
    catch (e) { setError((e as Error).message); }
    setRetrying(false);
  }

  async function cancel() {
    if (!cancelling) return setCancelling(true);
    try { await api.cancel(projectId, task.id); await onChange(); }
    catch (e) { setError((e as Error).message); }
    setCancelling(false);
  }

  return (
    <>
      <button className="link" onClick={onBack}>Back to tasks</button>
      <header>
        <h2>{task.title}</h2>
        {task.request !== task.title && <p>{task.request}</p>}
      </header>
      {error && <p className="error" role="alert">{error}</p>}

      <section className="panel">
        <Track state={task.state} endReason={task.endReason} />
        {task.pendingApproval && owner && (
          <Review key={task.pendingApproval.artifactId} projectId={projectId} task={task} onDone={onChange} />
        )}
      </section>

      <dl className="ledger">
        <div><dt>Attempt</dt><dd>{task.attempt} of {task.maxAttempts}</dd></div>
        <div><dt>Tokens</dt><dd>{task.budget.tokensUsed.toLocaleString()}</dd></div>
        <div><dt>Cost</dt><dd>${task.budget.costUsedUsd.toFixed(4)}</dd></div>
      </dl>

      {!!artifacts.length && <h3>Results</h3>}
      {artifacts.map((a) => <Result key={a.id} projectId={projectId} taskId={task.id} item={a} />)}

      <h3>History</h3>
      <p className="muted">Proposed code is never applied to your files. Builds, tests, review and publishing are simulated.</p>
      <ol className="history">
        {timeline?.map((e, i) => (
          <li key={i}>
            <time>{new Date(e.at).toLocaleTimeString()}</time>
            <span>{describe(e)}</span>
          </li>
        ))}
      </ol>

      {owner && task.state === "Failed" && task.endReason === "StepFailed" && (
        <button onClick={() => void retry()} disabled={retrying}>Retry</button>
      )}

      {owner && !FINISHED.includes(task.state) && (
        <button className="secondary" onClick={() => void cancel()}>{cancelling ? "Confirm cancel" : "Cancel task"}</button>
      )}
    </>
  );
}

// An approval is saved just after the step it unlocks; show it before that step.
function ordered(events: TimelineEvent[]) {
  const list = [...events];
  for (let i = 1; i < list.length; i++)
    if (list[i].kind === "Approval" && list[i - 1].kind === "Transition" && !String(list[i - 1].data.to).startsWith("Awaiting")) [list[i - 1], list[i]] = [list[i], list[i - 1]];
  return list;
}

function Result({ projectId, taskId, item }: { projectId: string; taskId: string; item: ArtifactRef }) {
  const [artifact, setArtifact] = useState<Artifact>();
  const [error, setError] = useState("");

  return (
    <details className="result" onToggle={(e) => {
      if (e.currentTarget.open && !artifact)
        api.artifact(projectId, taskId, item.id).then(setArtifact, (x: Error) => setError(x.message));
    }}>
      <summary>{KINDS[item.kind] ?? item.kind}<small>attempt {item.attempt}</small></summary>
      <div className="review">
        {artifact ? <ArtifactView artifact={artifact} /> : <p className={error ? "error" : "muted"}>{error || "Loading…"}</p>}
      </div>
    </details>
  );
}

function describe({ kind, data }: TimelineEvent): string {
  const d = data as Record<string, string | number | boolean | null>;
  switch (kind) {
    case "Transition": return stateText(String(d.to));
    case "AgentRun": return `${d.agent} agent: ${words(String(d.status))}, ${Number(d.tokensIn) + Number(d.tokensOut)} tokens`;
    case "SandboxRun": return `${d.runKind} build and tests: ${d.exitCode === 0 ? "passed" : `failed (exit ${d.exitCode})`}, ${(Number(d.durationMs) / 1000).toFixed(1)} s`;
    case "Approval": return `${d.gate === "PullRequest" ? "Pull request" : d.gate === "Diff" ? "Code" : d.gate} ${String(d.decision).toLowerCase()}${d.comment ? `: ${d.comment}` : ""}`;
  }
}
