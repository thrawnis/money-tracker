import { useId, useState, type KeyboardEvent } from 'react';
import type { Tag } from '../api/tags';
import styles from './TagInput.module.css';

interface Props {
  value: string[];
  onChange: (names: string[]) => void;
  allTags: Tag[];
  tabIndex?: number;
}

/**
 * Tag chips plus a box to add more: pick an existing tag from the list, or
 * type a new name (Enter or comma adds it; new tags are created on save).
 * Matching an existing tag ignores case and uses its spelling.
 */
export default function TagInput({ value, onChange, allTags, tabIndex }: Props) {
  const [text, setText] = useState('');
  const listId = useId();

  const add = (raw: string) => {
    const name = raw.trim().replace(/,+$/, '').trim();
    if (!name) return;
    const existing = allTags.find(t => t.name.toLowerCase() === name.toLowerCase());
    const final = existing?.name ?? name.slice(0, 60);
    if (!value.some(v => v.toLowerCase() === final.toLowerCase())) onChange([...value, final]);
    setText('');
  };

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' || e.key === ',') {
      if (text.trim()) { e.preventDefault(); add(text); }
    } else if (e.key === 'Backspace' && !text && value.length) {
      onChange(value.slice(0, -1));
    }
  };

  const unused = allTags.filter(t => !value.some(v => v.toLowerCase() === t.name.toLowerCase()));

  return (
    <div className={styles.box}>
      {value.map(name => (
        <span key={name} className={styles.chip}>
          {name}
          <button type="button" className={styles.remove} aria-label={`Remove tag ${name}`} onClick={() => onChange(value.filter(v => v !== name))}>×</button>
        </span>
      ))}
      <input
        className={styles.input}
        value={text}
        list={listId}
        placeholder={value.length ? 'Add another…' : 'Add a tag…'}
        aria-label="Add a tag"
        tabIndex={tabIndex}
        onChange={e => {
          const v = e.target.value;
          // Picking from the list fills the whole name: add it straight away.
          if (unused.some(t => t.name === v)) add(v); else setText(v);
        }}
        onKeyDown={onKeyDown}
        onBlur={() => add(text)}
      />
      <datalist id={listId}>
        {unused.map(t => <option key={t.id} value={t.name} />)}
      </datalist>
    </div>
  );
}
