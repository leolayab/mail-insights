import { useState, type FormEvent } from 'react';
import { request } from '../../api/client';
import { RULE_TYPES, type CategoryDto, type RuleDto, type RuleRequest, type RuleType } from '../../api/types';
import { QueryState } from '../../components/States';
import { formatCount } from '../../lib/format';
import { useRuleStats, useRules } from '../../lib/queries';
import { errorText, useSettingsWrite } from './write';

export const RULE_TYPE_LABEL: Record<RuleType, string> = {
  SenderDomain: 'Sender domain',
  SenderAddress: 'Sender address',
  SubjectContains: 'Subject contains',
  BodyContains: 'Body contains',
  SubjectRegex: 'Subject regex',
};

const PLACEHOLDER: Record<RuleType, string> = {
  SenderDomain: 'shop.example (subdomains match too)',
  SenderAddress: 'orders@shop.example',
  SubjectContains: 'order confirmation',
  BodyContains: 'total paid',
  SubjectRegex: '^order\\s+#?\\d+$',
};

function RuleForm({ categoryId, rule, onDone, onCancel }: { categoryId: number; rule?: RuleDto; onDone: () => void; onCancel: () => void }) {
  const [type, setType] = useState<RuleType>(rule?.type ?? 'SubjectContains');
  const save = useSettingsWrite((body: RuleRequest) =>
    rule
      ? request<RuleDto>('PUT', `/api/categories/${categoryId}/rules/${rule.id}`, { body })
      : request<RuleDto>('POST', `/api/categories/${categoryId}/rules`, { body }),
  );

  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    save.mutate(
      {
        type,
        value: String(form.get('value') ?? ''),
        weight: Number(String(form.get('weight') ?? '').replace(',', '.')),
        isExclusion: form.get('isExclusion') === 'on',
        isActive: form.get('isActive') === 'on',
        note: String(form.get('note') ?? ''),
      },
      { onSuccess: onDone },
    );
  };

  return (
    <form className="category-form" onSubmit={submit} aria-label={rule ? 'Edit rule' : 'New rule'}>
      <label>
        <span>Type</span>
        <select value={type} onChange={(e) => setType(e.target.value as RuleType)}>
          {RULE_TYPES.map((t) => (
            <option key={t} value={t}>
              {RULE_TYPE_LABEL[t]}
            </option>
          ))}
        </select>
      </label>
      <label className="wide">
        <span>Value</span>
        <input name="value" defaultValue={rule?.value ?? ''} placeholder={PLACEHOLDER[type]} maxLength={200} required />
      </label>
      <label>
        <span>Weight</span>
        <input name="weight" inputMode="decimal" defaultValue={rule?.weight ?? 2} required />
      </label>
      <label className="checkbox">
        <input name="isExclusion" type="checkbox" defaultChecked={rule?.isExclusion ?? false} />
        <span>Exclusion (counts against this category)</span>
      </label>
      <label className="checkbox">
        <input name="isActive" type="checkbox" defaultChecked={rule?.isActive ?? true} />
        <span>Active</span>
      </label>
      <label className="wide">
        <span>Note (only for you)</span>
        <input name="note" defaultValue={rule?.note ?? ''} maxLength={500} />
      </label>
      <p className="hint wide">
        Matching ignores case and accents. Keywords match whole words. A regex runs on the subject and is stopped after 100 ms.
      </p>
      <div className="actions">
        <button type="submit" className="button button-primary button-small" disabled={save.isPending}>
          {rule ? 'Save rule' : 'Add rule'}
        </button>
        <button type="button" className="button button-ghost button-small" onClick={onCancel}>
          Cancel
        </button>
      </div>
      {save.isError && (
        <p className="error-text" role="alert">
          {errorText(save.error, 'Could not save the rule.')}
        </p>
      )}
    </form>
  );
}

/** Rules of one category: what the deterministic code uses before asking the model. */
export function RulesPanel({ category, onClose }: { category: CategoryDto; onClose: () => void }) {
  const rules = useRules(category.id);
  const stats = useRuleStats();
  const [editing, setEditing] = useState<number | 'new' | null>(null);
  const remove = useSettingsWrite((rule: RuleDto) => request<void>('DELETE', `/api/categories/${category.id}/rules/${rule.id}`));
  const fired = new Map((stats.data?.rules ?? []).map((r) => [r.ruleId, r.count]));
  const share = stats.data?.categories.find((c) => c.categoryId === category.id);

  return (
    <section className="rules-panel" aria-label={`Rules of ${category.name}`}>
      <div className="rules-header">
        <h3>
          Rules: <span className="category-badge"><span className="swatch" style={{ background: category.color }} aria-hidden="true" />{category.name}</span>
        </h3>
        <button type="button" className="button button-ghost button-small" onClick={onClose}>
          Close
        </button>
      </div>
      <p className="hint">
        Rules run first. The email gets this category only when the evidence is strong and one-sided (see Thresholds); otherwise the AI
        decides.{' '}
        {share && share.emails > 0 && `Last 30 days: ${share.byRulesPercent}% of its emails decided by rules, ${share.byLlmPercent}% by the AI.`}
      </p>
      <QueryState query={rules} isEmpty={() => false}>
        {(list) => (
          <>
            {list.length === 0 ? (
              <p className="state state-empty">No rules yet: the AI decides every email for this category.</p>
            ) : (
              <div className="table-scroll">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th scope="col">Type</th>
                      <th scope="col">Value</th>
                      <th scope="col" className="num">
                        Weight
                      </th>
                      <th scope="col">Exclusion</th>
                      <th scope="col">Active</th>
                      <th scope="col" className="num">
                        Fired (30 days)
                      </th>
                      <th scope="col">Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {list.map((r) =>
                      editing === r.id ? (
                        <tr key={r.id}>
                          <td colSpan={7}>
                            <RuleForm categoryId={category.id} rule={r} onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
                          </td>
                        </tr>
                      ) : (
                        <tr key={r.id} className={r.isActive ? undefined : 'archived'}>
                          <td className="nowrap">{RULE_TYPE_LABEL[r.type]}</td>
                          <td className="rule-value" title={r.note ?? undefined}>
                            <code>{r.value}</code>
                          </td>
                          <td className="num">{r.isExclusion ? `−${r.weight}` : `+${r.weight}`}</td>
                          <td>{r.isExclusion ? 'Yes' : 'No'}</td>
                          <td>{r.isActive ? 'Yes' : 'No'}</td>
                          <td className="num">{formatCount(fired.get(r.id) ?? 0)}</td>
                          <td className="nowrap">
                            <button type="button" className="button button-small" onClick={() => setEditing(r.id)}>
                              Edit
                            </button>{' '}
                            <button
                              type="button"
                              className="button button-small button-danger"
                              disabled={remove.isPending}
                              onClick={() => {
                                if (window.confirm('Delete this rule?')) remove.mutate(r);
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
              <RuleForm categoryId={category.id} onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
            ) : (
              <button type="button" className="button" onClick={() => setEditing('new')}>
                Add rule
              </button>
            )}
          </>
        )}
      </QueryState>
      {remove.isError && (
        <p className="error-text" role="alert">
          {errorText(remove.error, 'Could not delete the rule.')}
        </p>
      )}
    </section>
  );
}
