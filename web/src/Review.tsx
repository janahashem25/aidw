import { useEffect, useState } from "react";
import { api, type Artifact, type Task } from "./api";

interface Plan {
  summary: string; testStrategy: string; complexity: string; risks?: string[];
  steps: { order: number; description: string }[];
  files: { path: string; change: string; reason: string }[];
  migrations?: { name: string; reason: string }[];
}
interface ChangeSet { notes?: string; patches: { path: string; unifiedDiff: string }[] }

/** Shows exactly the artifact that will be approved, then records the decision against its hash. */
export function Review({ projectId, task, onDone }: { projectId: string; task: Task; onDone: () => Promise<void> }) {
  const pending = task.pendingApproval!;
  const [artifact, setArtifact] = useState<Artifact>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [rejecting, setRejecting] = useState(false);
  const [reviewed, setReviewed] = useState(false);
  const [key] = useState(() => crypto.randomUUID());
  const needsMigrationCheck = pending.gate === "Diff" && pending.hasMigrations;

  useEffect(() => {
    api.artifact(projectId, task.id, pending.artifactId).then(setArtifact, (e: Error) => setError(e.message));
  }, [projectId, task.id, pending.artifactId]);

  async function decide(decision: "Approve" | "Reject") {
    setBusy(true);
    setError("");
    try {
      await api.decide(projectId, task.id, {
        gate: pending.gate, artifactHash: pending.artifactHash, decision, migrationReviewed: reviewed,
      }, `${key}-${decision}`);
      await onDone();
    } catch (e) {
      setError((e as Error).message);
      setBusy(false);
    }
  }

  return (
    <div className="review">
      {!artifact && !error && <p className="muted">Loading…</p>}
      {artifact && <ArtifactView artifact={artifact} />}

      {needsMigrationCheck && (
        <label className="check">
          <input type="checkbox" checked={reviewed} onChange={(e) => setReviewed(e.target.checked)} />
          I reviewed the database migrations in this change
        </label>
      )}
      <div className="actions">
        <button disabled={busy || !artifact || (needsMigrationCheck && !reviewed)} onClick={() => void decide("Approve")}>
          Approve {pending.gate === "Plan" ? "plan" : pending.gate === "Diff" ? "code" : "pull request"}
        </button>
        <button className="secondary" disabled={busy || !artifact}
          onClick={() => (rejecting ? void decide("Reject") : setRejecting(true))}>
          {rejecting ? "Confirm reject" : "Reject"}
        </button>
      </div>
      {error && <p className="error" role="alert">{error}</p>}
    </div>
  );
}

interface Finding { severity: string; category: string; path: string; line: number; message: string; suggestion?: string }

export function ArtifactView({ artifact }: { artifact: Artifact }) {
  if (artifact.kind === "Plan") return <PlanView plan={artifact.content as Plan} />;
  if (artifact.kind === "ChangeSet") return <Changes set={artifact.content as ChangeSet} />;
  if (artifact.kind === "ReviewReport") {
    const { findings = [] } = artifact.content as { findings?: Finding[] };
    if (!findings.length) return <p>The reviewer reported no findings.</p>;
    return (
      <ul>{findings.map((f, i) => (
        <li key={i}><strong>{f.severity}</strong> {f.category.toLowerCase()} in <code>{f.path}:{f.line}</code>: {f.message}
          {f.suggestion && <p className="muted">{f.suggestion}</p>}</li>
      ))}</ul>
    );
  }
  return <pre>{JSON.stringify(artifact.content, null, 2)}</pre>;
}

function PlanView({ plan }: { plan: Plan }) {
  return (
    <>
      <p>{plan.summary}</p>
      <h5>Steps</h5>
      <ol>{plan.steps.map((s) => <li key={s.order}>{s.description}</li>)}</ol>
      <h5>Files</h5>
      <ul>{plan.files.map((f) => <li key={f.path}><code>{f.path}</code> ({f.change.toLowerCase()}): {f.reason}</li>)}</ul>
      {!!plan.migrations?.length && <><h5>Migrations</h5><ul>{plan.migrations.map((m) => <li key={m.name}>{m.name}: {m.reason}</li>)}</ul></>}
      {!!plan.risks?.length && <><h5>Risks</h5><ul>{plan.risks.map((r) => <li key={r}>{r}</li>)}</ul></>}
      <h5>Testing</h5>
      <p>{plan.testStrategy}</p>
    </>
  );
}

function Changes({ set }: { set: ChangeSet }) {
  return (
    <>
      {set.notes && <p>{set.notes}</p>}
      {set.patches.map((p) => (
        <figure key={p.path}>
          <figcaption><code>{p.path}</code></figcaption>
          <pre>{p.unifiedDiff.split("\n").map((line, i) => (
            <span key={i} className={line.startsWith("+") ? "add" : line.startsWith("-") ? "del" : ""}>{line + "\n"}</span>
          ))}</pre>
        </figure>
      ))}
    </>
  );
}
