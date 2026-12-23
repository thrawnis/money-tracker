import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { getTags, createTag, updateTag, deleteTag, type Tag } from '../api/tags';
import { confirmDialog, promptDialog } from '../utils/dialogs';
import styles from '../pages/Categories.module.css';

type ApiError = { response?: { data?: { message?: string } } };
const apiMsg = (err: unknown, fallback: string) => (err as ApiError)?.response?.data?.message ?? fallback;

/**
 * The Tags section of the Categories page: labels that cut across categories
 * ("Hawaii trip 2027", "Tax deductible"). Add tags to transactions in their
 * edit form; here you can add, rename, mark for the tax report, or delete them.
 */
export default function TagsManager() {
  const navigate = useNavigate();
  const [tags, setTags] = useState<Tag[] | null>(null);
  const [error, setError] = useState('');

  const load = useCallback(() => getTags().then(setTags).catch(() => setError('Failed to load tags.')), []);
  useEffect(() => { load(); }, [load]);

  const add = async () => {
    const name = (await promptDialog('Name for the new tag:', { title: 'New tag', confirmLabel: 'Add' }))?.trim();
    if (!name) return;
    setError('');
    try { await createTag(name); await load(); } catch (err) { setError(apiMsg(err, 'Failed to add the tag.')); }
  };

  const rename = async (t: Tag) => {
    const name = (await promptDialog('New name for this tag:', { title: 'Rename tag', defaultValue: t.name, confirmLabel: 'Save' }))?.trim();
    if (!name || name === t.name) return;
    setError('');
    try { await updateTag(t.id, name, t.isTaxRelated); await load(); } catch (err) { setError(apiMsg(err, 'Failed to rename the tag.')); }
  };

  const toggleTax = async (t: Tag, on: boolean) => {
    setTags(prev => prev?.map(x => x.id === t.id ? { ...x, isTaxRelated: on } : x) ?? prev);
    try { await updateTag(t.id, t.name, on); } catch (err) { setError(apiMsg(err, 'Failed to update the tag.')); load(); }
  };

  const remove = async (t: Tag) => {
    const msg = t.transactionCount
      ? `Delete the tag "${t.name}"? It will be taken off ${t.transactionCount} transaction${t.transactionCount === 1 ? '' : 's'} (the transactions themselves stay).`
      : `Delete the tag "${t.name}"?`;
    if (!(await confirmDialog(msg, { confirmLabel: 'Delete', danger: true }))) return;
    setError('');
    try { await deleteTag(t.id); await load(); } catch (err) { setError(apiMsg(err, 'Failed to delete the tag.')); }
  };

  return (
    <section style={{ marginTop: 28 }}>
      <div className={styles.pageHeader}>
        <h2 className={styles.pageTitle}>Tags</h2>
        <button className={styles.btnPrimary} onClick={add}>+ Add Tag</button>
      </div>
      <p style={{ fontSize: 13, color: 'var(--c-555555, #555)', margin: '0 0 10px' }}>
        Tags label transactions across categories, like a trip or a project. Add them in a transaction's edit form.
        The Tags report totals each one; ticking "Tax" also counts it on the Tax report.
      </p>
      {error && <div className={styles.errorMsg}>{error}</div>}
      <div className={styles.list}>
        {tags === null ? <p className={styles.loading}>Loading…</p> : tags.length === 0 ? <p className={styles.empty}>No tags yet.</p> : tags.map(t => (
          <div key={t.id} className={styles.categoryRow}>
            <span
              className={styles.categoryName}
              onDoubleClick={() => navigate(`/transactions?tagId=${t.id}&label=${encodeURIComponent(`Tag: ${t.name}`)}`)}
              title="Double-click to view transactions"
            >{t.name}</span>
            <span className={styles.stats}>{t.transactionCount ? <span>{t.transactionCount} tx</span> : null}</span>
            <div className={styles.rowActions}>
              <label className={styles.taxToggle} title="Count on the year-end tax report">
                <input type="checkbox" checked={t.isTaxRelated} onChange={e => toggleTax(t, e.target.checked)} /> Tax
              </label>
              <button className={styles.btnSm} onClick={() => rename(t)}>Rename</button>
              <button className={styles.btnSmDelete} onClick={() => remove(t)}>Delete</button>
            </div>
          </div>
        ))}
      </div>
    </section>
  );
}
