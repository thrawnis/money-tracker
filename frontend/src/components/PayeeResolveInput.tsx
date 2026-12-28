import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import type { Payee } from '../types';
import styles from './TransactionForm.module.css';
import { matchesWildcard } from '../utils/wildcard';

/** How one raw payee name from an import file is resolved. */
export type PayeeChoice =
  | { mode: 'file'; remember: boolean }                       // use the file's name as-is
  | { mode: 'existing'; payeeId: number; remember: boolean }  // map to an existing payee
  | { mode: 'new'; name: string; remember: boolean };         // create a payee with a custom name

interface Props {
  rawText: string;
  payees: Payee[];
  /** Likely matches for the raw text, shown before anything is typed. */
  suggestions: { id: number; name: string }[];
  value: PayeeChoice;
  onChange: (choice: PayeeChoice) => void;
}

type Option =
  | { kind: 'file' }
  | { kind: 'existing'; payee: { id: number; name: string } }
  | { kind: 'new'; name: string };

/**
 * Payee picker for the import review: type to search every payee (like the
 * transaction form's payee box), or create a new payee with a custom name,
 * or keep the name from the file.
 */
export default function PayeeResolveInput({ rawText, payees, suggestions, value, onChange }: Props) {
  const shown = value.mode === 'existing'
    ? payees.find(p => p.id === value.payeeId)?.name ?? ''
    : value.mode === 'new' ? value.name : '';
  // null: not editing — the box shows the current choice.
  const [draft, setDraft] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const [highlight, setHighlight] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const text = draft ?? shown;

  // The list floats above the page (fixed, in a portal) so the review table's
  // scrolling box and the tables below can't cut it off. It sits under the
  // box, or above it when there isn't room below, and follows it on scroll.
  const [place, setPlace] = useState<CSSProperties | null>(null);
  useEffect(() => {
    if (!open) return;
    const update = () => {
      const r = inputRef.current?.getBoundingClientRect();
      if (!r) return;
      const below = window.innerHeight - r.bottom - 8;
      const above = r.top - 8;
      const up = below < 180 && above > below;
      setPlace({
        position: 'fixed', left: r.left, width: Math.max(r.width, 260), zIndex: 1500,
        maxHeight: Math.max(120, Math.min(320, up ? above : below)), overflowY: 'auto',
        ...(up ? { top: 'auto', bottom: window.innerHeight - r.top, borderTop: '1px solid var(--c-b0b0b0)' } : { top: r.bottom }),
        right: 'auto',
      });
    };
    update();
    window.addEventListener('scroll', update, true);
    window.addEventListener('resize', update);
    return () => { window.removeEventListener('scroll', update, true); window.removeEventListener('resize', update); };
  }, [open]);

  const options = useMemo<Option[]>(() => {
    const q = (draft ?? '').trim();
    const opts: Option[] = [{ kind: 'file' }];
    if (!q) {
      for (const s of suggestions) opts.push({ kind: 'existing', payee: s });
      return opts;
    }
    const matches = payees.filter(p => matchesWildcard(p.name, q)).slice(0, 8);
    for (const p of matches) opts.push({ kind: 'existing', payee: p });
    if (!payees.some(p => p.name.toLowerCase() === q.toLowerCase())) opts.push({ kind: 'new', name: q });
    return opts;
  }, [draft, payees, suggestions]);

  const choose = (o: Option) => {
    const remember = value.remember;
    if (o.kind === 'file') onChange({ mode: 'file', remember });
    else if (o.kind === 'existing') onChange({ mode: 'existing', payeeId: o.payee.id, remember });
    else onChange({ mode: 'new', name: o.name, remember });
    setDraft(null);
    setOpen(false);
  };

  // Leaving the box commits what was typed: nothing -> keep the file's name,
  // an existing payee's exact name -> that payee, anything else -> new payee.
  const commitTyped = () => {
    if (draft == null) return;
    const q = draft.trim();
    const exact = payees.find(p => p.name.toLowerCase() === q.toLowerCase());
    if (!q) choose({ kind: 'file' });
    else if (exact) choose({ kind: 'existing', payee: exact });
    else choose({ kind: 'new', name: q });
  };

  const onKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); setOpen(true); setHighlight(h => (h + 1) % options.length); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setOpen(true); setHighlight(h => (h - 1 + options.length) % options.length); }
    else if (e.key === 'Enter') { e.preventDefault(); if (open && options[highlight]) choose(options[highlight]); else commitTyped(); }
    else if (e.key === 'Escape') { setDraft(null); setOpen(false); }
  };

  const optionLabel = (o: Option) =>
    o.kind === 'file' ? <>Don't map — use “{rawText}” from the file</>
      : o.kind === 'existing' ? o.payee.name
        : <>Create new payee “{o.name}”</>;

  return (
    <div className={styles.fieldRelative} style={{ minWidth: 260 }}>
      <input
        ref={inputRef}
        type="text"
        className={styles.input}
        value={text}
        placeholder={`Use “${rawText}” from the file — or type to search`}
        aria-label={`Payee for ${rawText}`}
        onChange={e => {
          setDraft(e.target.value);
          setOpen(true);
          // While typing, Enter picks the first match (or "create new"), like
          // the transaction form; with the box cleared it's "use the file's name".
          setHighlight(e.target.value.trim() ? 1 : 0);
        }}
        onFocus={() => { setOpen(true); setHighlight(0); }}
        onBlur={() => setTimeout(() => { commitTyped(); setOpen(false); }, 150)}
        onKeyDown={onKeyDown}
        autoComplete="off"
      />
      {open && place && createPortal(
        <ul className={styles.suggestions} style={place}>
          {options.map((o, i) => (
            <li
              key={o.kind === 'existing' ? `p${o.payee.id}` : o.kind}
              onMouseDown={() => choose(o)}
              className={i === highlight ? `${styles.suggestion} ${styles.suggestionActive}` : styles.suggestion}
              style={o.kind !== 'existing' ? { fontStyle: 'italic' } : undefined}
            >
              {optionLabel(o)}
            </li>
          ))}
        </ul>,
        document.body,
      )}
    </div>
  );
}
