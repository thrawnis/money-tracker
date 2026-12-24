import { useEffect } from 'react';
import { getSsoPending, linkSsoPending, dismissSsoPending, SSO_LINK_FLAG } from '../api/auth';
import { alertDialog, confirmDialog } from '../utils/dialogs';

/**
 * After someone signed in (or signed up) to connect a single sign-on account
 * that had no Money Tracker account, asks once whether to connect the two.
 * Nothing is linked without a yes.
 */
export default function SsoLinkPrompt() {
  useEffect(() => {
    let flag = false;
    try { flag = sessionStorage.getItem(SSO_LINK_FLAG) === '1'; sessionStorage.removeItem(SSO_LINK_FLAG); } catch { /* no flag */ }
    if (!flag) return;
    void (async () => {
      try {
        const p = await getSsoPending();
        if (!p.pending) return;
        const who = p.username ? ` "${p.username}"` : '';
        const yes = await confirmDialog(
          `Connect your ${p.provider} account${who} to this Money Tracker account? You'll then be able to sign in with the SSO button.`,
          { title: 'Connect single sign-on', confirmLabel: 'Connect', cancelLabel: 'Not now' });
        if (!yes) { await dismissSsoPending(); return; }
        await linkSsoPending();
        await alertDialog(`Connected. Next time, use the SSO button on the sign-in page. You can remove it in Settings → Security.`, { title: 'Single sign-on connected' });
      } catch (err) {
        const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
        if (msg) await alertDialog(msg, { title: 'Couldn\'t connect single sign-on' });
      }
    })();
  }, []);
  return null;
}
