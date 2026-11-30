import { signed, pct } from '../utils/investmentFormat';
import styles from '../pages/Investments.module.css';

/** A gain or loss, marked by sign and arrow as well as colour. */
export default function GainChange({ value, percent }: { value?: number | null; percent?: number | null }) {
  if (value == null) return <span className={styles.muted}>—</span>;
  const cls = value > 0 ? styles.up : value < 0 ? styles.down : styles.muted;
  return <span className={cls}>{value > 0 ? '▲ ' : value < 0 ? '▼ ' : ''}{signed(value)}{percent != null && <> ({pct(percent)})</>}</span>;
}
