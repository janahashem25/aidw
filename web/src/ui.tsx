import { useState, type FormEvent, type ReactNode } from "react";

/** A form that disables itself while submitting and shows the server's error under it. */
export function Form({ submit, onSubmit, children }: { submit: string; onSubmit: () => Promise<void>; children: ReactNode }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  async function handle(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError("");
    try { await onSubmit(); }
    catch (err) { setError((err as Error).message); }
    finally { setBusy(false); }
  }

  return (
    <form onSubmit={handle}>
      {children}
      <button disabled={busy}>{submit}</button>
      {error && <p className="error" role="alert">{error}</p>}
    </form>
  );
}

export function Field({ label, value, onChange, ...rest }: {
  label: string; value: string; onChange: (v: string) => void; placeholder?: string; pattern?: string; title?: string;
}) {
  return (
    <label>
      {label}
      <input required value={value} onChange={(e) => onChange(e.target.value)} {...rest} />
    </label>
  );
}

/** The product mark: code brackets around a cursor. */
export function Mark() {
  return (
    <svg className="mark" viewBox="0 0 32 32" aria-hidden="true">
      <path d="M11 7 3 16l8 9M21 7l8 9-8 9" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" />
      <path d="M16 11v10" stroke="#73d0a0" strokeWidth="3" strokeLinecap="round" />
    </svg>
  );
}

const STAGES = ["Queued", "Baseline", "Plan", "Code", "Test", "Review", "Publish", "Done"];
const STATES: Record<string, { stage: number; text: string }> = {
  Queued: { stage: 0, text: "Queued" },
  PreparingBaseline: { stage: 1, text: "Preparing baseline" },
  Planning: { stage: 2, text: "Planning" },
  AwaitingPlanApproval: { stage: 2, text: "Waiting for plan approval" },
  Coding: { stage: 3, text: "Coding" },
  AwaitingDiffApproval: { stage: 3, text: "Waiting for code approval" },
  Testing: { stage: 4, text: "Testing" },
  Reviewing: { stage: 5, text: "Reviewing" },
  AwaitingPrApproval: { stage: 6, text: "Waiting for pull request approval" },
  Publishing: { stage: 6, text: "Publishing" },
  Completed: { stage: 7, text: "Completed" },
  RolledBack: { stage: 7, text: "Rolled back" },
  Failed: { stage: -1, text: "Failed" },
  Cancelled: { stage: -1, text: "Cancelled" },
};

export const stateText = (state: string) => STATES[state]?.text ?? state;
export const words = (s: string) => s.replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase();

/** Where a task is in the workflow. */
export function Track({ state, endReason }: { state: string; endReason: string }) {
  const { stage, text } = STATES[state] ?? { stage: -1, text: state };
  const tone = state.startsWith("Awaiting") ? "waiting" : state === "Completed" ? "done" : stage < 0 ? "stopped" : "running";
  return (
    <div className={`track ${tone}`}>
      <ol aria-hidden="true">
        {STAGES.map((s, i) => <li key={s} className={i < stage || state === "Completed" ? "past" : i === stage ? "now" : ""}><span>{s}</span></li>)}
      </ol>
      <p>{text}{stage < 0 && endReason !== "None" ? `: ${words(endReason)}` : ""}</p>
    </div>
  );
}
