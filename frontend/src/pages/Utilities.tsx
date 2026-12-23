import { useState, useEffect, type FormEvent } from 'react';
import { useSearchParams } from 'react-router-dom';
import { usePageTitle } from '../hooks/usePageTitle';
import { getDuplicates, ignoreDuplicateGroup, unignoreDuplicateGroup, type DuplicateGroup, type DuplicateTransaction } from '../api/duplicates';
import { deleteTransaction, getTransaction } from '../api/transactions';
import { getInstitutions, updateInstitution, deleteInstitution } from '../api/institutions';
import { getAccounts } from '../api/accounts';
import {
  getPayeeMappingRules, createPayeeMappingRule, deletePayeeMappingRule, applyPayeeMappingRules,
  type PayeeMappingRule,
} from '../api/payeeMappingRules';
import { getPayees } from '../api/payees';
import type { Account, Institution, Payee, Transaction } from '../types';
import TransactionDetailPanel from '../components/TransactionDetailPanel';
import DuplicateNamesTab from '../components/DuplicateNamesTab';
import UncategorizedByPayeeTab from '../components/UncategorizedByPayeeTab';
import PossibleTransfersTab from '../components/PossibleTransfersTab';
// Reuses Settings' styling for visual consistency between the two tabbed
// utility-page shells rather than duplicating the same CSS.
import styles from './Settings.module.css';
import { confirmDialog } from '../utils/dialogs';

// ── Duplicate Transactions ──

function formatCurrency(n: number) {
  return new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n);
}

function formatDate(d: string) {
  return new Date(d + 'T00:00:00').toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
}

function DuplicatesTab() {
  const [groups, setGroups] = useState<DuplicateGroup[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [deletingId, setDeletingId] = useState<number | null>(null);
  const [includeMemo, setIncludeMemo] = useState(false);
  const [includeCategory, setIncludeCategory] = useState(false);
  const [showIgnored, setShowIgnored] = useState(false);
  const [accountFilter, setAccountFilter] = useState<number | ''>('');
  const [togglingKey, setTogglingKey] = useState('');
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [selectedTx, setSelectedTx] = useState<{ accountId: number; id: number; accountName: string } | null>(null);
  const [expandedKey, setExpandedKey] = useState<string | null>(null);
  const [expandedTxs, setExpandedTxs] = useState<Transaction[] | null>(null);
  const [expandedLoading, setExpandedLoading] = useState(false);
  const [expandedError, setExpandedError] = useState('');

  const load = () => {
    setLoading(true);
    setError('');
    getDuplicates({ accountId: accountFilter || undefined, includeMemo, includeCategory, showIgnored })
      .then(setGroups)
      .catch(() => setError('Failed to load duplicate transactions.'))
      .finally(() => setLoading(false));
  };

  // eslint-disable-next-line react-hooks/set-state-in-effect -- show loading while refetching after a filter change
  useEffect(load, [accountFilter, includeMemo, includeCategory, showIgnored]);
  useEffect(() => { getAccounts().then(setAccounts).catch(() => {}); }, []);

  const handleDelete = async (accountId: number, id: number) => {
    if (!(await confirmDialog('Delete this transaction? This cannot be undone.'))) return;
    setDeletingId(id);
    try {
      await deleteTransaction(accountId, id);
      // Re-fetch rather than patch in place: deleting one row out of a group of
      // two collapses it below the ">1 transactions" threshold and should
      // disappear entirely, not linger as a single-row "duplicate".
      load();
    } catch {
      setError('Failed to delete transaction.');
    } finally {
      setDeletingId(null);
    }
  };

  const groupKeyOf = (g: DuplicateGroup) => `${g.accountId}-${g.date}-${g.amount}`;

  // Fetches the full record for every transaction in the group at once, so
  // they can all be compared side by side instead of viewing one at a time.
  const toggleCompare = async (g: DuplicateGroup) => {
    const key = groupKeyOf(g);
    if (expandedKey === key) { setExpandedKey(null); setExpandedTxs(null); return; }

    setExpandedKey(key);
    setExpandedTxs(null);
    setExpandedError('');
    setExpandedLoading(true);
    try {
      const full = await Promise.all(g.transactions.map(t => getTransaction(g.accountId, t.id)));
      setExpandedTxs(full);
    } catch {
      setExpandedError('Failed to load full transaction details.');
    } finally {
      setExpandedLoading(false);
    }
  };

  // Mark the group ignored/unignored in place rather than re-fetching — a
  // full reload would drop a newly-ignored group out of the list right away
  // (when "show ignored" is off), shifting everything else on the screen.
  // Dimming it in place and only actually hiding it on the next real reload
  // (page refresh, toggling a filter) keeps the layout stable.
  const handleIgnore = async (g: DuplicateGroup) => {
    const key = groupKeyOf(g);
    setTogglingKey(key);
    try {
      await ignoreDuplicateGroup({ accountId: g.accountId, date: g.date, amount: g.amount });
      setGroups(prev => prev.map(x => groupKeyOf(x) === key ? { ...x, ignored: true } : x));
    } catch {
      setError('Failed to ignore this group.');
    } finally {
      setTogglingKey('');
    }
  };

  const handleUnignore = async (g: DuplicateGroup) => {
    const key = groupKeyOf(g);
    setTogglingKey(key);
    try {
      await unignoreDuplicateGroup({ accountId: g.accountId, date: g.date, amount: g.amount });
      setGroups(prev => prev.map(x => groupKeyOf(x) === key ? { ...x, ignored: false } : x));
    } catch {
      setError('Failed to un-ignore this group.');
    } finally {
      setTogglingKey('');
    }
  };

  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        Transactions in the same account, on the same date, for the same amount are grouped below — a common
        symptom of a file that got imported twice, or genuinely repeated transactions. Review each group and
        delete anything that shouldn't be there; transfers are excluded since linked transfer legs naturally
        share a date and amount. If a group isn't actually a duplicate, you can ignore it — it stays hidden as
        long as nothing about it changes, and reappears automatically if a member transaction is edited or
        another transaction joins the group.
      </p>

      <div style={{ display: 'flex', gap: 20, marginBottom: 14, flexWrap: 'wrap', alignItems: 'center' }}>
        <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          Account
          <select value={accountFilter} onChange={e => setAccountFilter(e.target.value ? Number(e.target.value) : '')}>
            <option value="">All accounts</option>
            {accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        </label>
        <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <input type="checkbox" checked={includeMemo} onChange={e => setIncludeMemo(e.target.checked)} />
          Also match memo
        </label>
        <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <input type="checkbox" checked={includeCategory} onChange={e => setIncludeCategory(e.target.checked)} />
          Also match category
        </label>
        <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <input type="checkbox" checked={showIgnored} onChange={e => setShowIgnored(e.target.checked)} />
          Show ignored groups
        </label>
      </div>

      {loading && <p className={styles.hint}>Loading…</p>}
      {error && <div className={styles.error}>{error}</div>}

      {!loading && !error && groups.length === 0 && (
        <p className={styles.hint}>No likely duplicates found.</p>
      )}

      {groups.map((g, i) => {
        // A field only helps distinguish these rows if the transactions in
        // this group actually disagree on it — highlight just those cells.
        const fields: Array<keyof DuplicateTransaction> = ['payee', 'category', 'memo', 'checkNumber', 'status'];
        const varies = Object.fromEntries(
          fields.map(f => [f, new Set(g.transactions.map(t => t[f] ?? '')).size > 1])
        ) as Record<keyof DuplicateTransaction, boolean>;
        const key = groupKeyOf(g);

        return (
          <div key={`${key}-${i}`} style={{ marginBottom: 16 }}>
          <table
            className={`${styles.dupTable} ${g.ignored ? styles.dupTableIgnored : ''}`}
          >
            <thead>
              <tr>
                <th colSpan={5}>
                  {g.accountName} — {formatDate(g.date)} — {formatCurrency(g.amount)}
                  {g.ignored && <span className={styles.dupIgnoredBadge}>Ignored</span>}
                </th>
                <th>
                  <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                    <button className={styles.btnSecondary} onClick={() => toggleCompare(g)}>
                      {expandedKey === key ? 'Hide Details' : 'Compare Details'}
                    </button>
                    {g.ignored ? (
                      <button
                        className={styles.btnSecondary}
                        onClick={() => handleUnignore(g)}
                        disabled={togglingKey === key}
                      >
                        {togglingKey === key ? 'Un-ignoring…' : 'Un-ignore'}
                      </button>
                    ) : (
                      <button
                        className={styles.btnSecondary}
                        onClick={() => handleIgnore(g)}
                        disabled={togglingKey === key}
                      >
                        {togglingKey === key ? 'Ignoring…' : 'Ignore'}
                      </button>
                    )}
                  </div>
                </th>
              </tr>
              <tr>
                <th>Payee</th>
                <th>Category</th>
                <th>Memo</th>
                <th>Check #</th>
                <th>Status</th>
                <th></th>
              </tr>
            </thead>
            <tbody>
              {g.transactions.map(t => (
                <tr key={t.id}>
                  <td className={varies.payee ? styles.dupDiffCell : undefined}>
                    {t.payee ?? <span className={styles.hint}>—</span>}
                  </td>
                  <td className={varies.category ? styles.dupDiffCell : undefined}>
                    {t.category ?? <span className={styles.hint}>—</span>}
                  </td>
                  <td className={varies.memo ? styles.dupDiffCell : undefined}>{t.memo ?? ''}</td>
                  <td className={varies.checkNumber ? styles.dupDiffCell : undefined}>{t.checkNumber ?? ''}</td>
                  <td className={varies.status ? styles.dupDiffCell : undefined}>{t.status}</td>
                  <td style={{ display: 'flex', gap: 8 }}>
                    <button
                      className={styles.btnSecondary}
                      onClick={() => setSelectedTx({ accountId: g.accountId, id: t.id, accountName: g.accountName })}
                    >
                      Details
                    </button>
                    <button
                      className={styles.btnDanger}
                      onClick={() => handleDelete(g.accountId, t.id)}
                      disabled={deletingId === t.id}
                    >
                      {deletingId === t.id ? 'Deleting…' : 'Delete'}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>

          {expandedKey === key && (
            <div className={styles.dupCompare}>
              {expandedLoading && <p className={styles.hint}>Loading full details…</p>}
              {expandedError && <div className={styles.error}>{expandedError}</div>}
              {expandedTxs && <CompareTable transactions={expandedTxs} onEdit={t => setSelectedTx({ accountId: g.accountId, id: t.id, accountName: g.accountName })} />}
            </div>
          )}
          </div>
        );
      })}

      {selectedTx && (
        <TransactionDetailPanel
          accountId={selectedTx.accountId}
          transactionId={selectedTx.id}
          accountName={selectedTx.accountName}
          accounts={accounts}
          onClose={() => setSelectedTx(null)}
          onChanged={load}
        />
      )}
    </div>
  );
}

// Full side-by-side comparison of every transaction in a duplicate group —
// one column per transaction, one row per field — so they can all be reviewed
// at once instead of opening them one at a time. Differing values per row are
// highlighted the same way the summary table highlights differing columns.
function CompareTable({ transactions, onEdit }: { transactions: Transaction[]; onEdit: (t: Transaction) => void }) {
  const rows: { label: string; values: string[] }[] = [
    { label: 'Date', values: transactions.map(t => formatDate(t.date)) },
    { label: 'Post Date', values: transactions.map(t => t.postDate ? formatDate(t.postDate) : '') },
    { label: 'Payee', values: transactions.map(t => t.payee?.name ?? '') },
    { label: 'Category', values: transactions.map(t => t.splits?.length ? `Split (${t.splits.length})` : (t.category?.name ?? '')) },
    { label: 'Memo', values: transactions.map(t => t.memo ?? '') },
    { label: 'Check #', values: transactions.map(t => t.checkNumber ?? '') },
    { label: 'Amount', values: transactions.map(t => formatCurrency(t.amount)) },
    { label: 'Status', values: transactions.map(t => t.status) },
    { label: 'Created', values: transactions.map(t => new Date(t.createdAt).toLocaleString()) },
    { label: 'Last Updated', values: transactions.map(t => new Date(t.updatedAt).toLocaleString()) },
  ];

  return (
    <table className={styles.dupTable}>
      <thead>
        <tr>
          <th>Field</th>
          {transactions.map(t => (
            <th key={t.id}>
              #{t.id}{' '}
              <button className={styles.btnSecondary} style={{ marginLeft: 6 }} onClick={() => onEdit(t)}>
                Edit
              </button>
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map(row => {
          const differs = new Set(row.values).size > 1;
          return (
            <tr key={row.label}>
              <td style={{ fontWeight: 700 }}>{row.label}</td>
              {row.values.map((v, i) => (
                <td key={i} className={differs ? styles.dupDiffCell : undefined}>
                  {v || <span className={styles.hint}>—</span>}
                </td>
              ))}
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}

// ── Institutions ──

function InstitutionsTab() {
  const [institutions, setInstitutions] = useState<Institution[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [renamingId, setRenamingId] = useState<number | null>(null);
  const [renameValue, setRenameValue] = useState('');

  const load = () => {
    setLoading(true);
    setError('');
    getInstitutions()
      .then(list => setInstitutions([...list].sort((a, b) => a.name.localeCompare(b.name))))
      .catch(() => setError('Failed to load institutions.'))
      .finally(() => setLoading(false));
  };

  // eslint-disable-next-line react-hooks/set-state-in-effect -- show loading while refetching after a filter change
  useEffect(load, []);

  const handleRename = async (id: number) => {
    if (!renameValue.trim()) return;
    const inst = institutions.find(i => i.id === id);
    if (!(await confirmDialog(`Rename "${inst?.name}" to "${renameValue.trim()}"?`))) return;
    try {
      await updateInstitution(id, renameValue.trim());
      setRenamingId(null);
      load();
    } catch (err) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Failed to rename institution.');
    }
  };

  const handleDelete = async (id: number, name: string) => {
    if (!(await confirmDialog(`Delete "${name}"? This cannot be undone.`))) return;
    try {
      await deleteInstitution(id);
      setInstitutions(prev => prev.filter(i => i.id !== id));
    } catch (err) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Failed to delete institution. It may still be assigned to an account.');
    }
  };

  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        Banks and institutions available when creating or editing an account. Rename or delete one here; deleting
        is blocked while it's still assigned to any account.
      </p>

      {loading && <p className={styles.hint}>Loading…</p>}
      {error && <div className={styles.error}>{error}</div>}

      {!loading && !error && institutions.length === 0 && (
        <p className={styles.hint}>No institutions yet — add one from the account creation form.</p>
      )}

      {institutions.length > 0 && (
        <table className={styles.dupTable}>
          <thead>
            <tr>
              <th>Name</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            {institutions.map(inst => (
              <tr key={inst.id}>
                <td>
                  {renamingId === inst.id ? (
                    <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                      <input
                        value={renameValue}
                        onChange={e => setRenameValue(e.target.value)}
                        onKeyDown={e => { if (e.key === 'Enter') handleRename(inst.id); if (e.key === 'Escape') setRenamingId(null); }}
                        autoFocus
                      />
                      <button className={styles.btnSecondary} onClick={() => handleRename(inst.id)}>Save</button>
                      <button className={styles.btnSecondary} onClick={() => setRenamingId(null)}>Cancel</button>
                    </div>
                  ) : (
                    inst.name
                  )}
                </td>
                <td>
                  {renamingId !== inst.id && (
                    <div style={{ display: 'flex', gap: 8 }}>
                      <button
                        className={styles.btnSecondary}
                        onClick={() => { setRenamingId(inst.id); setRenameValue(inst.name); }}
                      >
                        Rename
                      </button>
                      <button className={styles.btnDanger} onClick={() => handleDelete(inst.id, inst.name)}>Delete</button>
                    </div>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

// ── Payee Mapping Rules ──

function PayeeMappingRulesTab() {
  const [rules, setRules] = useState<PayeeMappingRule[]>([]);
  // Sorted by pattern by default; click a header to sort by it (again to reverse).
  const [sortBy, setSortBy] = useState<'pattern' | 'type' | 'target'>('pattern');
  const [sortDir, setSortDir] = useState<'asc' | 'desc'>('asc');
  const [payees, setPayees] = useState<Payee[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [pattern, setPattern] = useState('');
  const [isRegex, setIsRegex] = useState(false);
  const [targetPayeeId, setTargetPayeeId] = useState<number | ''>('');
  const [saving, setSaving] = useState(false);
  const [deletingId, setDeletingId] = useState<number | null>(null);
  const [applying, setApplying] = useState(false);
  const [applyResult, setApplyResult] = useState('');

  const handleApply = async () => {
    if (!(await confirmDialog('Apply these rules to every uncategorized transaction? Matching payees will be renamed and their default category assigned. This cannot be undone.'))) return;
    setApplying(true);
    setError('');
    setApplyResult('');
    try {
      const r = await applyPayeeMappingRules();
      setApplyResult(`Checked ${r.checkedCount} uncategorized transaction${r.checkedCount === 1 ? '' : 's'}: `
        + `${r.renamed} payee${r.renamed === 1 ? '' : 's'} renamed, ${r.categorized} categorized`
        + (r.removedPayees ? `, ${r.removedPayees} unused payee${r.removedPayees === 1 ? '' : 's'} removed.` : '.'));
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Failed to apply rules.');
    } finally {
      setApplying(false);
    }
  };

  const load = () => {
    setLoading(true);
    setError('');
    Promise.all([getPayeeMappingRules(), getPayees()])
      .then(([r, p]) => { setRules(r); setPayees(p); })
      .catch(() => setError('Failed to load payee mapping rules.'))
      .finally(() => setLoading(false));
  };

  // eslint-disable-next-line react-hooks/set-state-in-effect -- show loading while refetching after a filter change
  useEffect(load, []);

  const handleCreate = async (e: FormEvent) => {
    e.preventDefault();
    if (!pattern.trim() || targetPayeeId === '') return;
    setSaving(true);
    setError('');
    try {
      await createPayeeMappingRule({ pattern: pattern.trim(), isRegex, targetPayeeId });
      setPattern('');
      setIsRegex(false);
      setTargetPayeeId('');
      load();
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Failed to create rule.');
    } finally {
      setSaving(false);
    }
  };

  const handleDelete = async (id: number) => {
    if (!(await confirmDialog('Delete this mapping rule?'))) return;
    setDeletingId(id);
    try {
      await deletePayeeMappingRule(id);
      load();
    } catch {
      setError('Failed to delete rule.');
    } finally {
      setDeletingId(null);
    }
  };

  const ruleType = (r: PayeeMappingRule) => (r.isRegex ? 'Regex' : 'Wildcard/Exact');
  const sortedRules = [...rules].sort((a, b) => {
    const key = (r: PayeeMappingRule) => (sortBy === 'pattern' ? r.pattern : sortBy === 'type' ? ruleType(r) : r.targetPayeeName);
    const cmp = key(a).localeCompare(key(b), undefined, { sensitivity: 'base', numeric: true })
      || a.pattern.localeCompare(b.pattern, undefined, { sensitivity: 'base', numeric: true });
    return sortDir === 'desc' ? -cmp : cmp;
  });

  const sortHeader = (col: typeof sortBy, label: string) => (
    <th
      className={styles.sortable}
      onClick={() => {
        if (sortBy === col) setSortDir(d => (d === 'asc' ? 'desc' : 'asc'));
        else { setSortBy(col); setSortDir('asc'); }
      }}
      aria-sort={sortBy === col ? (sortDir === 'asc' ? 'ascending' : 'descending') : 'none'}
    >
      {label}
      {sortBy === col
        ? <span className={styles.sortActive}>{sortDir === 'desc' ? ' ▼' : ' ▲'}</span>
        : <span className={styles.sortIdle}> ⇅</span>}
    </th>
  );

  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        When importing, a raw payee name that matches one of these rules is automatically resolved to the payee you
        choose here, instead of creating a new (often near-duplicate) payee. Patterns are case-insensitive: use{' '}
        <code>*</code> as a wildcard (e.g. <code>Amazon*</code>, <code>*Amazon*</code>), or switch to regex for
        anything more specific.
      </p>

      {error && <div className={styles.error}>{error}</div>}

      <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap', marginBottom: 16 }}>
        <button type="button" className={styles.btnPrimary} onClick={handleApply} disabled={applying}>
          {applying ? 'Applying…' : 'Apply to Uncategorized Transactions'}
        </button>
        <span className={styles.hint} style={{ margin: 0 }}>
          {applyResult || 'Renames matching payees on existing transactions with no category and fills in the payee\'s default category.'}
        </span>
      </div>

      <form onSubmit={handleCreate} style={{ display: 'flex', gap: 10, alignItems: 'flex-end', flexWrap: 'wrap', marginBottom: 16 }}>
        <div>
          <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Pattern</label>
          <input
            type="text"
            value={pattern}
            onChange={e => setPattern(e.target.value)}
            placeholder={isRegex ? '^AMZN\\s?Mktp' : 'Amazon*'}
            style={{ width: 220 }}
          />
        </div>
        <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <input type="checkbox" checked={isRegex} onChange={e => setIsRegex(e.target.checked)} />
          Regex
        </label>
        <div>
          <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Maps to payee</label>
          <select value={targetPayeeId} onChange={e => setTargetPayeeId(e.target.value ? Number(e.target.value) : '')}>
            <option value="">Select…</option>
            {payees.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </div>
        <button className={styles.btnPrimary} disabled={saving || !pattern.trim() || targetPayeeId === ''}>
          {saving ? 'Adding…' : 'Add Rule'}
        </button>
      </form>

      {loading && <p className={styles.hint}>Loading…</p>}
      {!loading && rules.length === 0 && <p className={styles.hint}>No mapping rules yet.</p>}

      {rules.length > 0 && (
        <table className={styles.dupTable}>
          <thead>
            <tr>
              {sortHeader('pattern', 'Pattern')}
              {sortHeader('type', 'Type')}
              {sortHeader('target', 'Maps to')}
              <th></th>
            </tr>
          </thead>
          <tbody>
            {sortedRules.map(r => (
              <tr key={r.id}>
                <td>{r.pattern}</td>
                <td>{ruleType(r)}</td>
                <td>{r.targetPayeeName}</td>
                <td>
                  <button className={styles.btnDanger} onClick={() => handleDelete(r.id)} disabled={deletingId === r.id}>
                    {deletingId === r.id ? 'Deleting…' : 'Delete'}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

// ── Page shell ──

type Tab = 'uncategorized' | 'transfers' | 'duplicates' | 'duplicateNames' | 'institutions' | 'payeeMappingRules';

const TAB_URL: Record<Tab, string> = {
  uncategorized: 'uncategorized',
  transfers: 'transfers',
  duplicates: 'transactions',
  duplicateNames: 'names',
  institutions: 'institutions',
  payeeMappingRules: 'mapping-rules',
};
const TAB_FROM_URL: Record<string, Tab> = Object.fromEntries(
  Object.entries(TAB_URL).map(([t, u]) => [u, t as Tab]));

// Tab order, labels, and what each utility is for (shown on the menu that
// opens when no utility is chosen).
const UTILITIES: { tab: Tab; label: string; description: string }[] = [
  { tab: 'uncategorized', label: 'Uncategorized by Payee', description: 'Every uncategorized transaction grouped by payee — set categories for one transaction, a whole payee, or several payees at once.' },
  { tab: 'transfers', label: 'Possible Transfers', description: 'Transactions that look like the two sides of a transfer between your accounts (same amount out of one and into another within a few days) — link them as transfers.' },
  { tab: 'duplicates', label: 'Duplicate Transactions', description: 'Transactions with the same account, date and amount, e.g. from an import done twice — review and delete them.' },
  { tab: 'duplicateNames', label: 'Duplicate Names', description: 'Payees and categories that are probably the same (store numbers, punctuation, plurals, typos) — merge them.' },
  { tab: 'institutions', label: 'Institutions', description: 'Rename or remove the banks and institutions your accounts are filed under.' },
  { tab: 'payeeMappingRules', label: 'Payee Mapping Rules', description: 'Rules that turn bank payee text (e.g. "AMZN MKTP 123") into your payees, and applying them to uncategorized transactions.' },
];

export default function Utilities() {
  usePageTitle('Utilities');
  // The open tab lives in the address (?tab=…), so a refresh, the back button
  // or a bookmark comes back to it.
  const [searchParams, setSearchParams] = useSearchParams();
  // No ?tab (or an unknown one) shows the menu rather than opening a utility.
  const tab: Tab | null = TAB_FROM_URL[searchParams.get('tab') ?? ''] ?? null;
  const setTab = (t: Tab) => setSearchParams({ tab: TAB_URL[t] }, { replace: true });

  return (
    <div className={styles.page}>
      <div className={styles.pageHeader}>
        <h2 className={styles.pageTitle}>Utilities</h2>
      </div>
      <div className={styles.tabs}>
        {UTILITIES.map(u => (
          <button
            key={u.tab}
            className={`${styles.tab} ${tab === u.tab ? styles.tabActive : ''}`}
            onClick={() => setTab(u.tab)}
          >
            {u.label}
          </button>
        ))}
      </div>
      <div className={styles.tabContent}>
        {tab === null && (
          <div className={styles.tabSection}>
            <p className={styles.hint}>Choose a utility:</p>
            {UTILITIES.map(u => (
              <div key={u.tab} className={styles.prefGroup} style={{ marginBottom: 10 }}>
                <button type="button" className={styles.btnLink} style={{ fontSize: 15, fontWeight: 600, padding: 0 }}
                  onClick={() => setTab(u.tab)}>
                  {u.label}
                </button>
                <p className={styles.hint} style={{ margin: '4px 0 0' }}>{u.description}</p>
              </div>
            ))}
          </div>
        )}
        {tab === 'uncategorized' && <UncategorizedByPayeeTab />}
        {tab === 'transfers' && <PossibleTransfersTab />}
        {tab === 'duplicates' && <DuplicatesTab />}
        {tab === 'duplicateNames' && <DuplicateNamesTab />}
        {tab === 'institutions' && <InstitutionsTab />}
        {tab === 'payeeMappingRules' && <PayeeMappingRulesTab />}
      </div>
    </div>
  );
}
