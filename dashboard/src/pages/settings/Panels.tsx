import { useState, type FormEvent } from 'react';
import { request } from '../../api/client';
import { SENDER_KINDS, type ClassificationSettingsDto, type ImportSummary, type SenderKind, type TrustedSenderDto, type TrustedSenderRequest } from '../../api/types';
import { Card } from '../../components/Card';
import { QueryState } from '../../components/States';
import { useClassificationSettings, useTrustedSenders } from '../../lib/queries';
import { errorText, useSettingsWrite } from './write';

function TrustedSenderForm({ sender, onDone, onCancel }: { sender?: TrustedSenderDto; onDone: () => void; onCancel: () => void }) {
  const save = useSettingsWrite((body: TrustedSenderRequest) =>
    sender ? request<TrustedSenderDto>('PUT', `/api/trusted-senders/${sender.id}`, { body }) : request<TrustedSenderDto>('POST', '/api/trusted-senders', { body }),
  );
  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    save.mutate(
      { domain: String(form.get('domain') ?? ''), organizationName: String(form.get('organizationName') ?? ''), kind: String(form.get('kind')) as SenderKind },
      { onSuccess: onDone },
    );
  };
  return (
    <form className="category-form" onSubmit={submit} aria-label={sender ? 'Edit trusted sender' : 'New trusted sender'}>
      <label>
        <span>Domain</span>
        <input name="domain" defaultValue={sender?.domain ?? ''} placeholder="bank.example" required />
      </label>
      <label>
        <span>Organization</span>
        <input name="organizationName" defaultValue={sender?.organizationName ?? ''} maxLength={100} required />
      </label>
      <label>
        <span>Kind</span>
        <select name="kind" defaultValue={sender?.kind ?? 'Store'}>
          {SENDER_KINDS.map((k) => (
            <option key={k}>{k}</option>
          ))}
        </select>
      </label>
      <div className="actions">
        <button type="submit" className="button button-primary button-small" disabled={save.isPending}>
          {sender ? 'Save' : 'Add trusted sender'}
        </button>
        <button type="button" className="button button-ghost button-small" onClick={onCancel}>
          Cancel
        </button>
      </div>
      {save.isError && (
        <p className="error-text" role="alert">
          {errorText(save.error, 'Could not save the trusted sender.')}
        </p>
      )}
    </form>
  );
}

export function TrustedSendersPanel() {
  const senders = useTrustedSenders();
  const [editing, setEditing] = useState<number | 'new' | null>(null);
  const remove = useSettingsWrite((s: TrustedSenderDto) => request<void>('DELETE', `/api/trusted-senders/${s.id}`));
  return (
    <Card title="Trusted senders" subtitle="Domains you trust, and who owns them. They say WHO sent an email, never WHAT it is.">
      <p className="hint">
        A display name that looks like one of these organizations but comes from another domain is marked suspicious and always goes to the
        AI and the review queue. Statement categories can only be decided by rules for a sender of kind Bank. Subdomains are trusted too.
      </p>
      <QueryState query={senders} isEmpty={() => false}>
        {(list) => (
          <>
            {list.length === 0 ? (
              <p className="state state-empty">No trusted senders yet.</p>
            ) : (
              <div className="table-scroll">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th scope="col">Domain</th>
                      <th scope="col">Organization</th>
                      <th scope="col">Kind</th>
                      <th scope="col">Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {list.map((s) =>
                      editing === s.id ? (
                        <tr key={s.id}>
                          <td colSpan={4}>
                            <TrustedSenderForm sender={s} onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
                          </td>
                        </tr>
                      ) : (
                        <tr key={s.id}>
                          <td>
                            <code>{s.domain}</code>
                          </td>
                          <td>{s.organizationName}</td>
                          <td>{s.kind}</td>
                          <td className="nowrap">
                            <button type="button" className="button button-small" onClick={() => setEditing(s.id)}>
                              Edit
                            </button>{' '}
                            <button
                              type="button"
                              className="button button-small button-danger"
                              disabled={remove.isPending}
                              onClick={() => {
                                if (window.confirm(`Stop trusting ${s.domain}?`)) remove.mutate(s);
                              }}
                            >
                              Delete
                            </button>
                          </td>
                        </tr>
                      ),
                    )}
                  </tbody>
                </table>
              </div>
            )}
            {editing === 'new' ? (
              <TrustedSenderForm onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
            ) : (
              <button type="button" className="button" onClick={() => setEditing('new')}>
                Add trusted sender
              </button>
            )}
          </>
        )}
      </QueryState>
    </Card>
  );
}

export function ThresholdsPanel() {
  const settings = useClassificationSettings();
  const save = useSettingsWrite((body: ClassificationSettingsDto) => request<ClassificationSettingsDto>('PUT', '/api/classification-settings', { body }));
  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const n = (name: string) => Number(String(form.get(name) ?? '').replace(',', '.'));
    save.mutate({ minConfidence: n('minConfidence'), minMargin: n('minMargin'), minEvidence: n('minEvidence') });
  };
  return (
    <Card title="Thresholds" subtitle="When the rules may decide without the AI. Higher values: fewer rule decisions, more AI calls.">
      <QueryState query={settings}>
        {(s) => (
          <form className="category-form" onSubmit={submit} aria-label="Thresholds">
            <div className="field">
              <label htmlFor="threshold-minConfidence">Minimum confidence</label>
              <input id="threshold-minConfidence" name="minConfidence" inputMode="decimal" defaultValue={s.minConfidence} aria-describedby="threshold-minConfidence-hint" required />
              <span id="threshold-minConfidence-hint" className="hint">0 to 1. The best category's share of all the evidence (default 0.85).</span>
            </div>
            <div className="field">
              <label htmlFor="threshold-minMargin">Minimum margin</label>
              <input id="threshold-minMargin" name="minMargin" inputMode="decimal" defaultValue={s.minMargin} aria-describedby="threshold-minMargin-hint" required />
              <span id="threshold-minMargin-hint" className="hint">How far ahead of the second category the best one must be (default 0.2).</span>
            </div>
            <div className="field">
              <label htmlFor="threshold-minEvidence">Minimum evidence</label>
              <input id="threshold-minEvidence" name="minEvidence" inputMode="decimal" defaultValue={s.minEvidence} aria-describedby="threshold-minEvidence-hint" required />
              <span id="threshold-minEvidence-hint" className="hint">Total weight below which confidence is scaled down, so one weak rule never decides alone (default 3).</span>
            </div>
            <div className="actions">
              <button type="submit" className="button button-primary button-small" disabled={save.isPending}>
                Save thresholds
              </button>
              {save.isSuccess && <span className="run-done">Saved.</span>}
            </div>
            {save.isError && (
              <p className="error-text" role="alert">
                {errorText(save.error, 'Could not save the thresholds.')}
              </p>
            )}
          </form>
        )}
      </QueryState>
    </Card>
  );
}

/** Downloads the export as a file the browser saves (never stored by the app). */
async function downloadExport() {
  const response = await fetch('/api/config/export', { headers: { Accept: 'application/json' } });
  if (!response.ok) throw new Error(`Export failed (${response.status})`);
  const name = /filename="?([^";]+)"?/.exec(response.headers.get('content-disposition') ?? '')?.[1] ?? 'mailinsights.mailinsights-config.json';
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  URL.revokeObjectURL(url);
}

export function BackupPanel() {
  const [mode, setMode] = useState<'merge' | 'replace'>('merge');
  const [file, setFile] = useState<File | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const importConfig = useSettingsWrite(async (f: File) =>
    request<ImportSummary>('POST', '/api/config/import', { query: { mode }, body: JSON.parse(await f.text()) as unknown }),
  );
  const summary = importConfig.data;
  return (
    <Card title="Backup" subtitle="Export or import your categories, rules, trusted senders and thresholds as one JSON file.">
      <div className="banner banner-error" role="note">
        The file contains your personal configuration (category names, rules, trusted organizations). Keep it private, never commit it or
        share it. Files named *.mailinsights-config.json are ignored by git.
      </div>
      <h3 className="chart-title">Export</h3>
      <div className="actions">
        <button
          type="button"
          className="button"
          onClick={() => {
            setExportError(null);
            downloadExport().catch((e: unknown) => setExportError(errorText(e, 'Export failed.')));
          }}
        >
          Download configuration
        </button>
      </div>
      {exportError && (
        <p className="error-text" role="alert">
          {exportError}
        </p>
      )}
      <h3 className="chart-title">Import</h3>
      <form
        className="category-form"
        aria-label="Import configuration"
        onSubmit={(e) => {
          e.preventDefault();
          if (file) importConfig.mutate(file);
        }}
      >
        <label className="wide">
          <span>File</span>
          <input type="file" accept=".json,application/json" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </label>
        <fieldset className="wide">
          <legend>Mode</legend>
          <label className="checkbox">
            <input type="radio" name="mode" checked={mode === 'merge'} onChange={() => setMode('merge')} />
            <span>Merge: add and update; nothing is removed</span>
          </label>
          <label className="checkbox">
            <input type="radio" name="mode" checked={mode === 'replace'} onChange={() => setMode('replace')} />
            <span>Replace: the file becomes your configuration (missing categories are archived, rules and trusted senders replaced)</span>
          </label>
        </fieldset>
        <div className="actions">
          <button type="submit" className="button button-primary button-small" disabled={!file || importConfig.isPending}>
            Import
          </button>
        </div>
        {importConfig.isError && (
          <p className="error-text" role="alert">
            {errorText(importConfig.error, 'The file could not be imported. Nothing was changed.')}
          </p>
        )}
        {summary && (
          <p className="run-done wide" role="status">
            Imported: {summary.categoriesCreated} categories created, {summary.categoriesUpdated} updated, {summary.categoriesArchived} archived,{' '}
            {summary.categoriesDeleted} deleted; {summary.rulesCreated} rules created, {summary.rulesUpdated} updated, {summary.rulesDeleted} removed;{' '}
            {summary.trustedSendersCreated + summary.trustedSendersUpdated} trusted senders.
          </p>
        )}
      </form>
    </Card>
  );
}
