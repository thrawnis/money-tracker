import { Fragment, useState } from 'react';
import PayeeResolveInput, { type PayeeChoice } from './PayeeResolveInput';
import type { DuplicateRow, NewRow, PreviewResult } from '../api/import';
import type { Payee } from '../types';
import styles from '../pages/Settings.module.css';

interface Props {
  preview: PreviewResult;
  payees: Payee[];
  categoryLabels: Map<number, string>;
  payeeChoices: Record<string, PayeeChoice>;
  onPayeeChoice: (rawText: string, choice: PayeeChoice) => void;
  /** Possible duplicates (by matched transaction id) ticked to import anyway. */
  checkedDups: Set<number>;
  onToggleDup: (matchedTransactionId: number) => void;
  /** New rows (by file position) unticked — not imported. */
  excludedRows: Set<number>;
  onExcludedRows: (rows: Set<number>) => void;
  /** Show an Account column (a file whose rows name their own accounts). */
  showAccountColumn?: boolean;
  fromBankSync?: boolean;
  /** Everything read-only (e.g. after this batch was imported). */
  disabled?: boolean;
  /** Scroll the rows past this height (px); none = no inner scrolling. */
  maxHeight?: number;
}

/**
 * The body of an import review: warnings, payee names to resolve, and every
 * new row and possible duplicate with its checkbox. Used by the file import
 * (Settings → Import) and the bank sync review (one per account).
 */
export default function ImportReviewTables({
  preview, payees, categoryLabels, payeeChoices, onPayeeChoice, checkedDups, onToggleDup,
  excludedRows, onExcludedRows, showAccountColumn = false, fromBankSync = false, disabled = false, maxHeight = 520,
}: Props) {
  const [comparing, setComparing] = useState<Set<number>>(new Set());
  const toggleCompare = (id: number) => setComparing(prev => {
    const next = new Set(prev);
    if (next.has(id)) next.delete(id); else next.add(id);
    return next;
  });
  const toggleRow = (row: number) => {
    const next = new Set(excludedRows);
    if (next.has(row)) next.delete(row); else next.add(row);
    onExcludedRows(next);
  };
  const toggleDup = onToggleDup;
  const setExcludedRows = onExcludedRows;
  const setPayeeChoice = onPayeeChoice;
  const choiceFor = (rawText: string): PayeeChoice => payeeChoices[rawText] ?? { mode: 'file', remember: true };

  // The category a new row will get, reflecting payee choices made here: a
  // picked existing payee brings its default category; a new payee has none.
  const rowCategory = (r: NewRow): string | null | undefined => {
    if (r.fileCategory) return r.category;
    const choice = payeeChoices[r.payee];
    if (choice?.mode === 'existing') {
      const id = payees.find(p => p.id === choice.payeeId)?.defaultCategoryId;
      return id != null ? categoryLabels.get(id) : null;
    }
    if (choice?.mode === 'new') return null;
    return r.category;
  };

  // The payee name a new row will end up with, when it differs from the raw
  // text: a payee picked or created here, else a saved mapping rule's target.
  const rowPayee = (r: NewRow): string | null => {
    const choice = payeeChoices[r.payee];
    const final = choice?.mode === 'existing' ? payees.find(p => p.id === choice.payeeId)?.name
      : choice?.mode === 'new' ? choice.name
        : r.mappedPayee;
    return final && final.toLowerCase() !== r.payee.toLowerCase() ? final : null;
  };

  const newRows = preview.newRows ?? [];
  const dups = preview.duplicates;
  const accountCol = showAccountColumn && newRows.some(x => x.account);
  // New rows and possible duplicates together, in file order.
  const reviewItems: ({ kind: 'new'; row: number; r: NewRow } | { kind: 'dup'; row: number; d: DuplicateRow })[] = [
    ...newRows.map(r => ({ kind: 'new' as const, row: r.row, r })),
    ...dups.map(d => ({ kind: 'dup' as const, row: d.row ?? Number.MAX_SAFE_INTEGER, d })),
  ].sort((a, b) => a.row - b.row);
  const selectedCount = newRows.filter(r => !excludedRows.has(r.row)).length;
  const allSelected = selectedCount === newRows.length;

  return (
    // A disabled fieldset makes every checkbox, picker and button inside read-only at once.
    <fieldset disabled={disabled} style={{ border: 0, padding: 0, margin: 0, minWidth: 0 }}>
        {preview.warnings && preview.warnings.length > 0 && (
          <div className={styles.resultErrors}>
            <div className={styles.resultErrorTitle}>Warnings:</div>
            <ul>{preview.warnings.map((w, i) => <li key={i}>{w}</li>)}</ul>
          </div>
        )}

        {preview.unmatchedPayees && preview.unmatchedPayees.length > 0 && (
          <>
            <p className={styles.hint}>
              These payee names in the file don't match an existing payee. Type to search all your payees, create a new
              payee with a name of your choosing, or leave the box empty to use the name from the file. Tick Remember
              to apply the same choice automatically in future imports.
            </p>
            <div style={{ overflowX: 'auto' }}>
            <table className={styles.dupTable}>
              <thead>
                <tr>
                  <th>Raw name (from file)</th>
                  <th>Resolve to</th>
                  <th>Remember</th>
                </tr>
              </thead>
              <tbody>
                {preview.unmatchedPayees.map(u => {
                  const choice = choiceFor(u.rawText);
                  return (
                    <tr key={u.rawText}>
                      <td>{u.rawText}</td>
                      <td>
                        <PayeeResolveInput
                          rawText={u.rawText}
                          payees={payees}
                          suggestions={u.suggestions}
                          value={choice}
                          onChange={c => setPayeeChoice(u.rawText, c)}
                        />
                        <span className={styles.hint}>
                          {choice.mode === 'file' ? 'Uses the name from the file'
                            : choice.mode === 'existing' ? 'Existing payee'
                              : 'Will create this new payee'}
                        </span>
                      </td>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Remember the choice for ${u.rawText}`}
                          disabled={choice.mode === 'file'}
                          checked={choice.mode !== 'file' && choice.remember}
                          onChange={e => setPayeeChoice(u.rawText, { ...choice, remember: e.target.checked })}
                        />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
            </div>
          </>
        )}

        {(newRows.length > 0 || dups.length > 0) && (
          <>
            <p className={styles.hint}>
              <strong>{selectedCount + checkedDups.size}</strong> of {newRows.length + dups.length} transactions selected.
              Untick any you don't want imported.
              {dups.length > 0 && <> Rows that match a transaction already in the account are marked:{' '}
                <strong>✓ Already imported</strong> (same bank transaction ID — always skipped),{' '}
                <strong>⚠ Likely duplicate</strong> (same amount within a few days and the same payee, as it is now or as first imported — left unticked), or{' '}
                <strong>Possible duplicate</strong> (same date and amount only — ticked, but check it). Use Compare to see the match.</>}
              {fromBankSync && <> Unticked bank transactions won't be offered by later syncs; you can restore them under Accounts → Bank Sync.</>}
            </p>
            <div style={maxHeight ? { maxHeight, overflow: 'auto', marginBottom: 12 } : { overflowX: 'auto', marginBottom: 12 }}>
              <table className={styles.dupTable}>
                <thead>
                  <tr>
                    <th>
                      <input
                        type="checkbox"
                        aria-label="Select all new transactions"
                        checked={allSelected}
                        ref={el => { if (el) el.indeterminate = selectedCount > 0 && !allSelected; }}
                        onChange={() => setExcludedRows(allSelected ? new Set(newRows.map(r => r.row)) : new Set())}
                        title="Selects the new transactions; possible duplicates are ticked one by one"
                      />
                    </th>
                    <th>Date</th>
                    {accountCol && <th>Account</th>}
                    <th>Payee</th>
                    <th>Amount</th>
                    <th>Category</th>
                    <th>Memo</th>
                  </tr>
                </thead>
                <tbody>
                  {reviewItems.map(item => item.kind === 'new' ? (() => {
                    const r = item.r;
                    return (
                    <tr key={`n${r.row}`} style={excludedRows.has(r.row) ? { opacity: 0.5 } : undefined}>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Import ${r.date} ${r.payee}`}
                          checked={!excludedRows.has(r.row)}
                          onChange={() => toggleRow(r.row)}
                        />
                      </td>
                      <td style={{ whiteSpace: 'nowrap' }}>{r.date}</td>
                      {accountCol && <td>{r.account}</td>}
                      <td>
                        {rowPayee(r) ? (
                          <span title={`"${r.payee}" will be imported as "${rowPayee(r)}"`}>
                            <span className={styles.hint} style={{ margin: 0 }}>{r.payee}</span>
                            {' '}<span aria-label="becomes">→</span>{' '}
                            <strong>{rowPayee(r)}</strong>
                          </span>
                        ) : r.payee}
                        {r.transfer && <span className={styles.hint} style={{ margin: 0 }}> (transfer)</span>}
                      </td>
                      <td style={{ color: r.amount == null ? undefined : r.amount < 0 ? '#cc0000' : '#006600', whiteSpace: 'nowrap' }}>
                        {r.amount == null ? <em>unreadable</em> : r.amount.toFixed(2)}
                      </td>
                      <td>{rowCategory(r) ?? <span className={styles.hint}>—</span>}</td>
                      <td>{r.memo}</td>
                    </tr>
                    );
                  })() : (() => {
                    const d = item.d;
                    const strong = d.strength === 'strong';
                    const included = !strong && checkedDups.has(d.matchedTransactionId);
                    const open = comparing.has(d.matchedTransactionId);
                    return (
                    <Fragment key={`d${d.matchedTransactionId}`}>
                      <tr className={styles.dupRow} style={included ? undefined : { opacity: 0.75 }}>
                        <td>
                          <input
                            type="checkbox"
                            aria-label={`Import possible duplicate ${d.date} ${d.filePayee}`}
                            checked={included}
                            disabled={strong}
                            title={strong ? 'Already imported — this exact bank transaction is in the account' : undefined}
                            onChange={() => toggleDup(d.matchedTransactionId)}
                          />
                        </td>
                        <td style={{ whiteSpace: 'nowrap' }}>{d.date}</td>
                        {accountCol && <td></td>}
                        <td>
                          {d.filePayee}
                          <div className={styles.dupBadgeLine}>
                            <span className={`${styles.dupBadge} ${d.strength === 'plain' ? styles.dupBadgePlain : ''} ${strong ? styles.dupBadgeStrong : ''}`}
                              title={d.reason}>
                              {strong ? '✓ Already imported' : d.strength === 'plain' ? 'Possible duplicate' : '⚠ Likely duplicate'}
                            </span>
                            <button
                              type="button"
                              className={styles.btnLink}
                              aria-expanded={open}
                              onClick={() => toggleCompare(d.matchedTransactionId)}
                            >
                              {open ? 'Hide' : 'Compare'}
                            </button>
                          </div>
                        </td>
                        <td style={{ color: d.amount < 0 ? '#cc0000' : '#006600', whiteSpace: 'nowrap' }}>{d.amount.toFixed(2)}</td>
                        <td>{included ? <span className={styles.hint}>—</span> : <span className={styles.hint}>skipped</span>}</td>
                        <td>{d.fileMemo}</td>
                      </tr>
                      {open && (
                        <tr className={styles.dupCompare}>
                          <td></td>
                          <td colSpan={accountCol ? 6 : 5}>
                            <strong>Already in this account:</strong>{' '}
                            {d.matchedDate ?? d.date} · {d.payee || '—'} · <span style={{ whiteSpace: 'nowrap' }}>{(d.matchedAmount ?? d.amount).toFixed(2)}</span>
                            {' · '}{d.matchedCategory ?? 'Uncategorized'}
                            {' · '}{d.matchedStatus}{d.matchedVoided ? ' (void)' : ''}
                            {d.memo && <> · “{d.memo}”</>}
                            {d.matchedOriginalPayee && (
                              <div>
                                <strong>First imported as:</strong> {d.matchedOriginalPayee}
                                {d.matchedImportedDate && <> · {d.matchedImportedDate}</>}
                                {d.matchedImportedFrom && <> · from {d.matchedImportedFrom}</>}
                              </div>
                            )}
                            <div className={styles.hint}>
                              {d.reason ? `${d.reason}.` : 'Same account, date and amount.'}{' '}
                              {strong ? 'It will be skipped.'
                                : 'Leave it unticked if this is the same transaction; tick it to import it as a separate one.'}
                            </div>
                          </td>
                        </tr>
                      )}
                    </Fragment>
                    );
                  })())}
                </tbody>
              </table>
            </div>
          </>
        )}

    </fieldset>
  );
}
