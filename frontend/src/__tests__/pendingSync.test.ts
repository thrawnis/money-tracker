import { describe, expect, it } from 'vitest';
import type { NewRow, DuplicateRow, ResumedImportDraft } from '../api/import';
import { pendingSyncRows } from '../utils/pendingSync';

const row = (n: number, over: Partial<NewRow> = {}): NewRow =>
  ({ row: n, date: '2026-12-30', payee: `RAW ${n}`, amount: -n, transfer: false, invalid: false, ...over });
const dup = (id: number, over: Partial<DuplicateRow> = {}): DuplicateRow =>
  ({ row: 100 + id, filePayee: `DUP ${id}`, date: '2026-12-29', amount: -5, payee: 'X', matchedTransactionId: id, strength: 'plain', ...over });
const draft = (newRows: NewRow[], duplicates: DuplicateRow[] = [], over: Partial<ResumedImportDraft> = {}): ResumedImportDraft => ({
  draftId: 1, accountId: 1, fileName: 'f', includeDuplicateIds: [], payeeOverrides: {}, excludedRows: [], fromBankSync: true,
  preview: { total: 0, duplicates, newTransactions: newRows.length, newRows, transferMatches: 0 }, ...over,
});
const lookups = { payeeName: (id: number) => (id === 7 ? 'Amazon' : undefined), payeeCategory: (id: number) => (id === 7 ? 'Shopping' : undefined) };

describe('pendingSyncRows', () => {
  it('leaves out unticked and unreadable rows', () => {
    const rows = pendingSyncRows(draft([row(1), row(2), row(3, { invalid: true }), row(4, { amount: null })], [], { excludedRows: [2] }), lookups);
    expect(rows.map(r => r.key)).toEqual(['new1']);
  });

  it('shows only duplicates ticked for import, never exact ones', () => {
    const rows = pendingSyncRows(draft([], [dup(1), dup(2), dup(3, { strength: 'strong' })], { includeDuplicateIds: [1, 3] }), lookups);
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({ payee: 'DUP 1', possibleDuplicate: true });
  });

  it('applies the payee choices made in the review', () => {
    const rows = pendingSyncRows(draft(
      [row(1, { category: 'Old : Cat' }), row(2), row(3, { mappedPayee: 'Mapped', category: 'Food : Groceries' }), row(4)], [],
      { payeeOverrides: { 'RAW 1': 7 }, payeeNewNames: { 'RAW 2': 'New Name' } }), lookups);
    expect(rows.map(r => r.payee)).toEqual(['Amazon', 'New Name', 'Mapped', 'RAW 4']);
    expect(rows.map(r => r.category)).toEqual(['Shopping', '', 'Food:Groceries', '']);
  });
});
