import { useEffect, useState } from 'react';
import type { PayeeChoice } from '../components/PayeeResolveInput';
import type { Payee } from '../types';
import { getPayees } from '../api/payees';
import { getCategories } from '../api/categories';

/** Splits review choices into the three things the import API takes. */
export function payeeChoicePayload(choices: Record<string, PayeeChoice>) {
  const entries = Object.entries(choices);
  return {
    payeeOverrides: Object.fromEntries(entries.flatMap(([raw, c]) => c.mode === 'existing' ? [[raw, c.payeeId]] : [])),
    payeeNewNames: Object.fromEntries(entries.flatMap(([raw, c]) => c.mode === 'new' ? [[raw, c.name]] : [])),
    rememberPayeeMappings: entries.filter(([, c]) => c.mode !== 'file' && c.remember).map(([raw]) => raw),
  };
}

/** Choices restored from a saved draft. */
export function choicesFromDraft(payeeOverrides: Record<string, number>, payeeNewNames?: Record<string, string>) {
  const choices: Record<string, PayeeChoice> = {};
  for (const [raw, payeeId] of Object.entries(payeeOverrides)) choices[raw] = { mode: 'existing', payeeId, remember: true };
  for (const [raw, name] of Object.entries(payeeNewNames ?? {})) choices[raw] = { mode: 'new', name, remember: true };
  return choices;
}

/** Every payee (for the payee picker) and category labels ("Parent : Child"), loaded once. */
export function useReviewLookups() {
  const [payees, setPayees] = useState<Payee[]>([]);
  const [categoryLabels, setCategoryLabels] = useState<Map<number, string>>(new Map());
  useEffect(() => {
    getPayees().then(setPayees).catch(() => {});
    getCategories().then(cats => {
      const labels = new Map<number, string>();
      for (const c of cats) {
        labels.set(c.id, c.name);
        for (const sub of c.subCategories ?? []) labels.set(sub.id, `${c.name} : ${sub.name}`);
      }
      setCategoryLabels(labels);
    }).catch(() => {});
  }, []);
  return { payees, categoryLabels };
}
