import { hasUnsavedChanges } from '../hooks/useUnsavedChanges';

/** A page's code couldn't be loaded (new version deployed, or offline). */
export default function StaleVersion() {
  return (
    <div style={{ padding: 40, textAlign: 'center' }} role="alert">
      <p>This page couldn't be loaded. A new version of Money Tracker may be available, or the connection dropped.</p>
      <button
        type="button"
        onClick={() => { if (!hasUnsavedChanges()) window.location.reload(); }}
        style={{ padding: '8px 18px', fontSize: 14, fontWeight: 600, cursor: 'pointer' }}
      >Reload</button>
    </div>
  );
}
