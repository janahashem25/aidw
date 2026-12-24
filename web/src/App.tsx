import { useCallback, useEffect, useState } from "react";
import { api, ApiError, type Me, type Project, type Repository, type Task } from "./api";
import { Review } from "./Review";
import { Search } from "./Search";
import { TaskPage } from "./TaskPage";
import { Field, Form, Mark, Track } from "./ui";

export default function App() {
  const [me, setMe] = useState<Me | null>();
  const [error, setError] = useState("");

  const load = useCallback(async () => {
    try { setMe(await api.me()); setError(""); }
    catch (e) {
      if ((e as ApiError).status !== 401) setError((e as Error).message);
      setMe(null);
    }
  }, []);
  useEffect(() => { void load(); }, [load]);

  if (me === undefined) return null;
  if (!me) return <SignIn startError={error} onDone={load} />;
  return <Workspace me={me} onSignOut={async () => { await api.logout(); setMe(null); }} />;
}

function SignIn({ startError, onDone }: { startError: string; onDone: () => Promise<void> }) {
  const [login, setLogin] = useState("dev");
  return (
    <div className="signin">
      <section className="hero">
        <p className="brand"><Mark />AI Developer Workspace</p>
        <h1>Describe it.<br />Review it.<br />Ship it.</h1>
        <p>AI agents plan, code, test and review your change. Nothing moves forward without your approval.</p>
        <figure className="terminal" aria-label="Example task run">
          <figcaption><i /><i /><i />task run (example)</figcaption>
          <pre>
            <span><b>$</b> aidw task "add a discount field to orders"</span>
            <span className="ok">✓ baseline   build and tests passed</span>
            <span className="ok">✓ planner    plan ready</span>
            <span className="wait">● approval   waiting for you</span>
            <span className="dim">○ coder      next</span>
          </pre>
        </figure>
      </section>
      <main>
      <h2>Sign in</h2>
      <p className="muted">Open your workspace.</p>
      {startError && <p className="error">{startError}</p>}
      <Form submit="Sign in" onSubmit={async () => {
        try { await api.devLogin(login); }
        catch (e) {
          if ((e as ApiError).status === 404)
            throw new Error("Dev login is off. Start the Api with AIDW_ENABLE_DEV_LOGIN=1 in Development.");
          throw e;
        }
        await onDone();
      }}>
        <Field label="Local developer name" value={login} onChange={setLogin} />
      </Form>
      </main>
    </div>
  );
}

function Workspace({ me, onSignOut }: { me: Me; onSignOut: () => void }) {
  const [projects, setProjects] = useState<Project[]>();
  const [selected, setSelected] = useState("");
  const [error, setError] = useState("");
  const [key, setKey] = useState("");
  const [name, setName] = useState("");

  const load = useCallback(async () => {
    try { setProjects(await api.projects()); setError(""); }
    catch (e) { setError((e as Error).message); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  const current = projects?.find((p) => p.projectId === selected);

  return (
    <div className="shell">
      <aside>
        <p className="brand"><Mark />AI Developer Workspace</p>
        <nav aria-label="Projects">
          <h2>Projects</h2>
          {projects?.length === 0 && <p className="muted">No projects yet. Create the first one below.</p>}
          {error && <p className="error">{error}</p>}
          {projects?.map((p) => (
            <button key={p.projectId} className="project" aria-current={p.projectId === selected}
              onClick={() => setSelected(p.projectId)}>
              {p.name}<small>{p.role ?? "Not a member"}</small>
            </button>
          ))}
        </nav>
        {me.platformRole === "Admin" && (
          <details>
            <summary>New project</summary>
            <Form submit="Create project" onSubmit={async () => {
              const created = await api.createProject(key, name);
              setKey(""); setName("");
              await load();
              setSelected(created.projectId);
            }}>
              <Field label="Name" value={name} onChange={setName} />
              <Field label="Key" value={key} onChange={setKey} placeholder="orders-api"
                pattern="[a-z0-9][a-z0-9\-]{1,58}[a-z0-9]" title="3 to 60 lowercase letters, digits and dashes" />
            </Form>
          </details>
        )}
        <footer>
          <span>{me.login}</span>
          <button className="link" onClick={onSignOut}>Sign out</button>
        </footer>
      </aside>
      <main>
        {!current ? <div className="empty"><Mark /><h2>Choose a project</h2><p className="muted">Its tasks and their progress appear here.</p></div>
          : !current.role ? <p className="muted">You are not a member of {current.name}, so its tasks are hidden.</p>
          : <ProjectView key={current.projectId} project={current} />}
      </main>
    </div>
  );
}

function ProjectView({ project }: { project: Project }) {
  const id = project.projectId;
  const owner = project.role === "Owner";
  const [repo, setRepo] = useState<Repository | null>();
  const [tasks, setTasks] = useState<Task[]>();
  const [error, setError] = useState("");
  const [repoOwner, setRepoOwner] = useState("");
  const [repoName, setRepoName] = useState("");
  const [request, setRequest] = useState("");
  // One key per intended task: a retried submit cannot create it twice.
  const [taskKey, setTaskKey] = useState(() => crypto.randomUUID());
  const [openId, setOpenId] = useState("");

  const refresh = useCallback(async () => {
    try {
      const [r, t] = await Promise.all([api.repository(id), api.tasks(id)]);
      setRepo(r); setTasks(t); setError("");
    } catch (e) { setError((e as Error).message); }
  }, [id]);

  useEffect(() => {
    void refresh();
    const timer = setInterval(() => void refresh(), 2000);
    return () => clearInterval(timer);
  }, [refresh]);

  const open = tasks?.find((t) => t.id === openId);
  if (open) return <TaskPage projectId={id} task={open} owner={owner} onBack={() => setOpenId("")} onChange={refresh} />;

  return (
    <>
      <header>
        <h2>{project.name}</h2>
        {repo && <p className="muted">{repo.owner}/{repo.name}, branch {repo.defaultBranch}</p>}
      </header>
      {error && <p className="error">{error}</p>}

      <Search projectId={id} />

      {repo === null && (owner
        ? <section className="panel">
            <h3>Connect a repository</h3>
            <p className="muted">A project needs one before it can take tasks. For now it is only recorded, not checked on GitHub.</p>
            <Form submit="Connect repository" onSubmit={async () => { await api.connectRepository(id, repoOwner, repoName); await refresh(); }}>
              <Field label="Owner" value={repoOwner} onChange={setRepoOwner} />
              <Field label="Repository name" value={repoName} onChange={setRepoName} />
            </Form>
          </section>
        : <p className="muted">An owner needs to connect a repository first.</p>)}

      {repo && owner && (
        <section className="panel">
          <Form submit="Create task" onSubmit={async () => {
            await api.createTask(id, request, taskKey);
            setRequest(""); setTaskKey(crypto.randomUUID());
            await refresh();
          }}>
            <label className="editor">
              <span>What should change?</span>
              <textarea required rows={3} maxLength={20000} value={request}
                placeholder="Add a discount field to orders"
                onChange={(e) => { setRequest(e.target.value); setTaskKey(crypto.randomUUID()); }} />
            </label>
          </Form>
        </section>
      )}

      {!!tasks?.length && (
        <dl className="ledger">
          <div><dt>Tasks</dt><dd>{tasks.length}</dd></div>
          <div><dt>Completed</dt><dd>{tasks.filter((t) => t.state === "Completed").length}</dd></div>
          <div><dt>Awaiting approval</dt><dd>{tasks.filter((t) => t.state.startsWith("Awaiting")).length}</dd></div>
          <div><dt>Spent</dt><dd>${tasks.reduce((sum, t) => sum + t.budget.costUsedUsd, 0).toFixed(2)}</dd></div>
        </dl>
      )}

      <h3>Tasks</h3>
      {tasks?.length === 0 && <p className="muted">No tasks yet.</p>}
      <ul className="tasks">
        {tasks?.map((t) => (
          <li key={t.id}>
            <h4><button className="open" onClick={() => { setOpenId(t.id); window.scrollTo(0, 0); }}>{t.title}<span>View details</span></button></h4>
            <Track state={t.state} endReason={t.endReason} />
            <p className="muted">
              {new Date(t.createdAt).toLocaleString()}, attempt {t.attempt} of {t.maxAttempts},
              {" "}{t.budget.tokensUsed.toLocaleString()} tokens, ${t.budget.costUsedUsd.toFixed(4)}
            </p>
            {t.pendingApproval && owner && (
              <Review key={t.pendingApproval.artifactId} projectId={id} task={t} onDone={refresh} />
            )}
          </li>
        ))}
      </ul>
    </>
  );
}
