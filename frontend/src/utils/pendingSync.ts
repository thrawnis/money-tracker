import type { ResumedImportDraft } from '../api/import';

/** A bank-synced transaction still waiting for approval, as the register shows it. */
export interface PendingSyncRow {
  key: string;
  date: string;
  payee: string;
  category: string;
  memo: string;
  amount: number;
  /** Ticked in the review although it resembles a transaction already in the register. */
  possibleDuplicate: boolean;
}

interface Lookups {
  payeeName: (id: number) => string | undefined;
  /** The default category of a payee chosen in the review. */
  payeeCategory: (id: number) => string | undefined;
}

/**
 * The rows of a bank-sync review that importing it now would add, with the
 * review's payee choices applied. Unticked rows, rows that can't be read and
 * duplicates that wouldn't be imported are left out.
 */
export function pendingSyncRows(draft: ResumedImportDraft, { payeeName, payeeCategory }: Lookups): PendingSyncRow[] {
  const excluded = new Set(draft.excludedRows ?? []);
  const ticked = new Set(draft.includeDuplicateIds ?? []);
  const named = (raw: string, mapped?: string | null) => {
    const id = draft.payeeOverrides?.[raw];
    return (id != null ? payeeName(id) : undefined) ?? draft.payeeNewNames?.[raw] ?? mapped ?? raw;
  };

  const rows: PendingSyncRow[] = [];
  for (const r of draft.preview.newRows ?? []) {
    if (r.invalid || r.amount == null || excluded.has(r.row)) continue;
    const chosen = draft.payeeOverrides?.[r.payee];
    const category = r.transfer ? 'Transfer'
      : chosen != null && !r.fileCategory ? payeeCategory(chosen) ?? ''
        : (r.category ?? '').replace(/\s*:\s*/g, ':');
    rows.push({ key: `new${r.row}`, date: r.date, payee: named(r.payee, r.mappedPayee), category, memo: r.memo ?? '', amount: r.amount, possibleDuplicate: false });
  }
  (draft.preview.duplicates ?? []).forEach((d, i) => {
    if (d.strength === 'strong' || !ticked.has(d.matchedTransactionId)) return;
    rows.push({ key: `dup${d.row ?? i}`, date: d.date, payee: named(d.filePayee), category: '', memo: d.fileMemo ?? '', amount: d.amount, possibleDuplicate: true });
  });
  return rows;
}
