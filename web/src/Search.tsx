import { useState } from "react";
import { api, type SearchResult } from "./api";
import { Field, Form } from "./ui";

export function Search({ projectId }: { projectId: string }) {
  const [query, setQuery] = useState("");
  const [result, setResult] = useState<SearchResult>();

  return (
    <section>
      <h3>Search code</h3>
      <Form submit="Search" onSubmit={async () => {
        setResult(undefined);
        setResult(await api.search(projectId, query));
      }}>
        <Field label="Words to find" value={query} onChange={setQuery} placeholder="discount order" />
      </Form>
      {result && (
        <>
          <p className="muted" role="status">
            {result.hits.length === 0
              ? `No match in ${result.files} files.`
              : `${result.hits.length} results from ${result.files} files. As context for an agent: about ${result.contextTokens.toLocaleString()} of ${result.contextBudget.toLocaleString()} tokens.`}
            {result.truncated && " The folder is too large, so only part of it was searched."}
          </p>
          <ul className="hits">
            {result.hits.map((hit, i) => (
              <li key={`${hit.filePath}:${hit.startLine}`}>
                <details open={i === 0}>
                  <summary>{hit.filePath}<span>{hit.symbol ? `${hit.symbol}, ` : ""}lines {hit.startLine} to {hit.endLine}</span></summary>
                  <pre>{hit.content}</pre>
                </details>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}
