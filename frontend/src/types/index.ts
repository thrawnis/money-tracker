export interface Institution {
  id: number;
  name: string;
}

export type AccountType =
  | 'Checking'
  | 'Savings'
  | 'CreditCard'
  | 'Cash'
  | 'Loan'
  | 'Investment'
  | 'Other';

export interface Account {
  id: number;
  name: string;
  type: AccountType;
  openingBalance: number;
  currentBalance?: number;
  /** Set when the balance is the bank's reported value (balance-only bank sync), not a sum of transactions. */
  balanceAsOf?: string | null;
  lastTransactionDate?: string;
  firstTransactionDate?: string;
  transactionCount?: number;
  institutionId?: number;
  institution?: Institution;
  accountNumber?: string;
  notes?: string;
  isActive: boolean;
  createdAt: string;
}

export type TransactionStatus = 'Uncleared' | 'Cleared' | 'Reconciled';

export interface TransactionSplit {
  id: number;
  categoryId?: number;
  category?: Category;
  amount: number;
  memo?: string;
}

export interface Transaction {
  id: number;
  /** Added after a reconciliation checkpoint but dated on or before it: flagged for review. */
  needsReview?: boolean;
  accountId: number;
  date: string;           // ISO date string YYYY-MM-DD
  postDate?: string;      // Date transaction posted to statement (optional)
  checkNumber?: string;
  payeeId?: number;
  payee?: Payee;
  categoryId?: number;
  category?: Category;
  memo?: string;
  amount: number;
  status: TransactionStatus;
  // Voided: stays in the register (dimmed) but is excluded from the running
  // balance, Reports, duplicate detection, and search.
  isVoided: boolean;
  transferTransactionId?: number;
  transferAccountId?: number;
  // Set when this transaction was materialized from a recurring schedule
  // (posted when due, or pre-created ahead of time via the auto-create
  // preference) — shows the recurring (↻) icon in the register.
  scheduledTransactionId?: number;
  /** Labels that cut across categories (see Tags). */
  tags?: { id: number; name: string }[];
  /** "interest" / "escrow": a charge added automatically to a loan for a payment. */
  loanChargeKind?: 'interest' | 'escrow' | null;
  /** What the file / bank said when it was imported (null for hand-entered transactions). */
  imported?: {
    payee?: string | null; memo?: string | null; date?: string | null; amount?: number | null;
    source?: string | null; externalId?: string | null; at?: string | null;
  } | null;
  // Present only when split across multiple categories; categoryId/category
  // are null/undefined in that case — the splits carry the breakdown.
  splits?: TransactionSplit[];
  runningBalance?: number; // server-computed over full account history (date order)
  createdAt: string;
  updatedAt: string;
}

export interface TransactionPage {
  total: number;
  page: number;
  pageSize: number;
  currentBalance: number; // server-computed: opening balance + all transactions
  items: Transaction[];
}

export interface Category {
  id: number;
  name: string;
  parentId?: number;
  subCategories?: Category[];
  /** Counted on the year-end tax report. */
  isTaxRelated?: boolean;
  firstUsed?: string;
  lastUsed?: string;
  transactionCount?: number;
}

export interface Payee {
  id: number;
  name: string;
  defaultCategoryId?: number;
  // When true, the app never auto-sets or auto-backfills defaultCategoryId
  // for this payee (see TransactionForm) — for payees like "Amazon" or "Cash
  // Withdrawal" that legitimately span many categories. Doesn't affect
  // manually setting a default from the Payees page.
  blockAutoDefaultCategory?: boolean;
  firstUsed?: string;
  lastUsed?: string;
  transactionCount?: number;
}

export type FrequencyUnit = 'Days' | 'Weeks' | 'Months' | 'Years';

export interface ScheduledTransaction {
  id: number;
  name?: string;
  accountId: number;
  account?: Account;
  payeeId?: number;
  payee?: Payee;
  categoryId?: number;
  category?: Category;
  memo?: string;
  amount: number;
  frequencyInterval: number;
  frequencyUnit: FrequencyUnit;
  /** Only meaningful when frequencyUnit is 'Weeks': bitmask of specific
   *  weekdays (bit N = JS/CSS Date.getDay() value N, Sunday=1, ... Saturday=64).
   *  Undefined/0 means the plain frequencyInterval-weeks behavior applies. */
  daysOfWeekMask?: number;
  nextDueDate: string;
  reminderDays: number;
  isActive: boolean;
  transferAccountId?: number;
  /** Pre-create upcoming occurrences as real transactions, autoCreateDaysAhead
   *  days before they're due (off by default). */
  autoCreate?: boolean;
  autoCreateDaysAhead?: number;
}
