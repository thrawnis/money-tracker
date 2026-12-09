import { useEffect } from 'react';
import { useBlocker } from 'react-router-dom';
import { confirmDialog } from '../utils/dialogs';

const MSG = 'You have unsaved changes. Leave anyway?';

// How many mounted forms currently have unsaved changes. Read by the
// "Update available — Reload" prompt so an app update never reloads over
// unsaved work (iPhone home-screen apps ignore the beforeunload warning).
let dirtyForms = 0;
export const hasUnsavedChanges = () => dirtyForms > 0;

export function useUnsavedChanges(isDirty: boolean) {
  // Block in-app navigation (sidebar links, back button, navigate() calls)
  const blocker = useBlocker(isDirty);

  useEffect(() => {
    if (blocker.state !== 'blocked') return;
    void confirmDialog(MSG, { confirmLabel: 'Leave', cancelLabel: 'Stay', danger: true })
      .then(ok => { if (ok) blocker.proceed?.(); else blocker.reset?.(); });
  }, [blocker]);

  // Block browser refresh / tab close (browsers only allow their own dialog here)
  useEffect(() => {
    if (!isDirty) return;
    dirtyForms++;
    const handler = (e: BeforeUnloadEvent) => { e.preventDefault(); };
    window.addEventListener('beforeunload', handler);
    return () => { dirtyForms--; window.removeEventListener('beforeunload', handler); };
  }, [isDirty]);
}
