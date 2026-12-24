# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

---

## Working Style

- **Work directly on `main`** and push all changes there. Do not create or use other branches.
- **Quality over speed.** Thoroughly review code — especially frontend — before committing. Read the relevant files, understand the context, and verify the change is correct end-to-end.
- **Accuracy over assumptions.** If the intent of a request is unclear, or a change touches something with non-obvious side effects, ask before proceeding.
- **Consult REQUIREMENTS.md** before implementing features or making structural changes. Keep it updated when requirements change.
- **Update the What's New changelog** (`frontend/src/whatsNew.ts`) with every change users would notice in what the app does — new features or changed behavior — in plain, non-technical language, under that day's date (newest first; add to an existing entry for the same day). Skip purely visual tweaks and behind-the-scenes changes.

---

## Commands

All commands run from their respective directories unless noted.

**Backend** (`/backend`):
```bash
dotnet build
dotnet run
dotnet test                          # xUnit + Testcontainers (requires Docker)
dotnet ef database update            # manual migration (auto-applied on startup)
```

**Frontend** (`/frontend`):
```bash
npm ci
npm run dev      # Vite dev server → http://localhost:3000
npm run build    # TypeScript compile + Vite bundle
npm run lint     # ESLint
npm test         # Vitest unit tests (src/**/*.test.ts)
E2E_BASE_URL=http://localhost:3012 npm run e2e   # Playwright browser tests (e2e/) — ONLY against a DEMO_MODE=true server: they reset the demo account
```

**Full stack (Docker)**:
```bash
./rebuild.sh     # reset to latest origin/main (discards local changes; keeps .env and data/); rebuild + restart only if the running images aren't from the latest commit (--force to always rebuild); before restarting it waits up to 15 min for a running bank sync to finish (GET /api/system/busy, local requests only; --ignore-sync skips); prints exactly one `##DEPLOY_STATUS:UPDATED##` / `##DEPLOY_STATUS:NO_CHANGE##` line for Deployment Helper, before building
docker compose up
```

---

## Architecture

### Stack
- **Backend**: ASP.NET Core 8 · Entity Framework Core 8 · PostgreSQL 16
- **Frontend**: React 19 · React Router 7 (`createBrowserRouter`) · TypeScript · Vite · Axios
- **Auth**: JWT (15-min access tokens) + httpOnly refresh token cookies · required second factor: WebAuthn passkeys (default, Fido2 library) and/or TOTP authenticator app
- **Deployment**: Docker Compose — `api` (port 5012), `frontend` nginx (port 3012), `db` (Postgres)

### Authentication Flow
1. `POST /auth/login` → password check → if MFA enrolled, returns `{ requiresMfa, userId, methods: { passkey, totp } }` → client calls `/auth/passkey/login/*` (default) or `/auth/mfa/totp/verify`; if not enrolled, `{ requiresMfaSetup }` → first-time setup offers a passkey (recommended) or TOTP. Passwordless: `/auth/passkey/signin/begin|complete` signs in with a passkey alone (no allow-list; the credential identifies the user)
2. Tokens issued via `IssueTokensAsync`: JWT access token + refresh token stored in DB, set as httpOnly cookie. Email verification: when SMTP is configured (and `Auth:RequireEmailVerification` isn't false), an account whose `EmailConfirmed` is false gets `{ requiresEmailVerification, email }` instead of tokens and a 6-digit code by email; `/auth/email/verify` (then `IssueTokensAsync`) finishes the sign-in, `/auth/email/resend` resends. Already-signed-in unverified sessions (verification switched on later) are refused with code `email_verification_required` on refresh and on every API request (`EmailVerificationPolicy`, JWT `OnTokenValidated`); the app then opens the verify screen (`openEmailVerification`) and `/auth/email/verify` continues the same session. The frontend routes every sign-in result through `utils/finishSignIn.ts`
3. Silent refresh on app load and tab focus (`AuthContext`). Refresh tokens rotate per use and belong to a per-sign-in family (`FamilyId`): a replayed spent token (outside the 60s grace) revokes only its family, so other devices stay signed in; deliberate sign-outs use `RevokeOutright`/`StillUsable` so the grace window can't revive them
4. Demo user (`demo@example.com`) skips MFA when `DEMO_MODE=true`
5. Optional single sign-on (OpenID Connect, e.g. Authelia; `Oidc:*` from `.env` `OIDC_*`), handled by `OidcService` and the `oidc/*` actions in `AuthController`:
   - **Flow:** `/auth/oidc/signin/begin` returns the provider URL and sets the browser-binding `mt_oidc` cookie. The provider redirects to `/auth/oidc/callback`, which redirects to the frontend `/auth/sso#ticket=…`. That page calls `/auth/oidc/complete`, which then behaves like `/auth/login`'s result (`continueSignIn` in `utils/finishSignIn.ts`).
   - **Accounts:** only linked identities (`UserExternalLogin`, `iss`+`sub`) can sign in. Never match or create accounts by email. An unlinked SSO sign-in is kept in the server session (`oidc/pending*`); after a fresh full sign-in or sign-up in that browser, `SsoLinkPrompt` asks before linking.
   - **Second step:** the app's own passkey/TOTP step is skipped only when `OidcService.ProvesMfa(amr)`.

### Field-Level Encryption
Sensitive fields are encrypted with AES-256-GCM using a **per-user Data Encryption Key (DEK)** that is itself encrypted with a master key (`ENCRYPTION_KEY` env var). Call `IEncryptionService` for all reads/writes of:
- `Transaction.MemoEncrypted`, `Transaction.CheckNumberEncrypted`
- `Payee.NameEncrypted`, `Category.NameEncrypted`
- `Account.AccountNumberEncrypted`, `Account.NotesEncrypted`
- `Transaction.ImportedPayeeEncrypted`, `Transaction.ImportedMemoEncrypted`, `Transaction.ImportSourceEncrypted` (as-imported originals; `ImportedDate`/`ImportedAmount`/`ImportExternalId` are plain)
- `ApplicationUser.PaymentMethodsEncrypted`, `IouPerson.EmailEncrypted`, `ApplicationUser.BackupKeyEncrypted` (the per-user 7z backup password)
- `AiConversation.TitleEncrypted`, `AiMessage.ContentEncrypted`, `AiProposal.PayloadEncrypted`, `AiProposal.ResultEncrypted`
- `Tag.NameEncrypted`
- `InvestmentTrade.SymbolEncrypted`, `InvestmentTrade.NameEncrypted`, `InvestmentTrade.NotesEncrypted` (shares, prices, amounts plaintext; market data in `Security`/`SecurityPrice` is public and plaintext, never linked to a user)

Because payee, category and tag names are encrypted, **DB-level unique constraints are impossible** for those fields — uniqueness is enforced by loading all records and comparing in memory after decryption.

### Transfer Transactions
Transfers are two linked `Transaction` rows. Each row carries:
- `TransferAccountId` — the other account's ID (plain int, for display)
- `TransferTransactionId` — FK to the other transaction row (for delete cascade)

Always create/delete both sides together. See `TransfersController.cs`.

### Unique Name Enforcement
All names (accounts, payees, categories, institutions) must be **case-insensitively unique per user**. Pattern:
- Plaintext fields (accounts, institutions): `db.Table.AnyAsync(x => x.Name.ToLower() == dto.Name.ToLower())`
- Encrypted fields (payees, categories): load all, decrypt, compare in memory
- Return `409 Conflict` with `{ message: "A ... named \"X\" already exists." }` on duplicate

### Frontend Patterns
- **React Router**: uses `createBrowserRouter` (required for `useBlocker` / data router features)
- **API layer**: one file per resource in `src/api/`. All calls go through the Axios client in `src/api/client.ts`, which injects the JWT Bearer token
- **Error handling**: always extract `(err as ApiError)?.response?.data?.message` before falling back to a generic message
- **CSS**: CSS Modules for all component styles (`.module.css` files)
- **Unsaved changes**: use the `useUnsavedChanges(isDirty)` hook on any page with a form. It uses `useBlocker` for in-app navigation and `beforeunload` for browser-level navigation
- **Dialogs**: never use the browser's `confirm()` / `prompt()` / `alert()`. Use the themed `confirmDialog` / `promptDialog` / `alertDialog` from `src/utils/dialogs.ts` (promise-based: `if (!(await confirmDialog('Delete …?'))) return;`), rendered by `DialogHost` in `App.tsx`. The only browser dialog left is the tab-close/refresh warning (`beforeunload`), which browsers don't allow to be replaced
- **Destructive actions**: always require a `confirmDialog` before deleting or deactivating anything
- **Search/filter boxes**: match with `utils/wildcard.ts` (frontend) or `WildcardPattern` (server) — case-insensitive, `*`/`?` wildcards — never a bare `includes`/`Contains`
- **Page titles**: always call `usePageTitle('Money Tracker')` — do not use page-specific titles
- **Pages load on demand**: add page routes in `App.tsx` with `lazyPage(() => import('./pages/X'))`, not a static import
- **Reports**: self-contained reports (forecast, tags, tax, subscriptions) live in `components/*Report.tsx` and are wrapped in `styles.scrollBody` on the Reports page

### AI Assistant
The AI server is configured only in `.env` (`AI_PROVIDER`/`AI_BASE_URL`/`AI_API_KEY`/`AI_MODEL`; receipt scanning uses them too unless `RECEIPT_*` are set) — resolved in `GeneralAi`. `AiAssistant` sends questions to its OpenAI-compatible `/chat/completions` API with read-only tools from `AiTools`. Lookup tools must stay read-only, filter by the user, respect the user's `AiShare*` flags, and never include account numbers or notes. Changes go only through `AiProposals`: a `propose_*` tool records a proposal (no writes); the user applies it from the Ask page, and `ApplyAsync` re-validates everything then.

### Home-screen App (PWA)
`src/pwa/` holds the service worker (`sw.ts`, built into `/sw.js` by the plugin in `vite.config.ts`, production only), its pure rules (`swRules.ts`, tested in `__tests__/pwa.test.ts`), registration/update (`register.ts`), offline detection (`connectivity.ts`) and the install hint. `PwaHost` shows the update prompt, the offline banner, the privacy cover and the hint; `ServerUnreachable` is the signed-out offline screen. **The service worker must never cache `/api/`, user data or uploads**; only the build's static files are precached. Never reload automatically (`hasUnsavedChanges()` guards Reload). Save generated files with `utils/download.ts` `saveFile`, not a hand-rolled `a.download`. Use `env(safe-area-inset-*)` for anything fixed to a screen edge.

### Admin & Backup Check
Admins come from `ADMIN_EMAILS` (`AdminAccess.RoleForTokenAsync`, applied at every token issue/refresh). `AdminController` (`[Authorize(Roles = Admin)]`) shows counts and status only — never anyone's transactions or balances — and can lock (an `AdminAccess.AdminLockUntil` lockout, refused in `IssueTokensAsync` and refresh), unlock, sign out and reset second factors. `RestoreDrillService` restores each user's newest backup monthly into a throwaway `…@restore-drill.invalid` account, compares it with `BackupCompare` and deletes it; throwaway accounts are hidden everywhere (`RestoreDrillService.IsDrillAccount`). When you add user data to backups, add it to `BackupCompare` too.

### Public IOU Payment Pages
`/pay/:token` (frontend `Pay.tsx`, API `PayController`, `[AllowAnonymous]`) is the only signed-out data view. The token is the key: store only its SHA-256 hash (`IouShareLink`), honour expiry/revocation, and return only date, payee and remaining amount per open IOU plus the user's payment options (`IouPaymentPages`). Never add memos, notes, account details or other people's data to it.

### Imports & Duplicates
Every imported or bank-synced transaction keeps its as-imported details (`Transaction.Imported*`, set in `ImportController.RunImportAsync`). `ImportDuplicateMatcher` decides duplicates (strong: same external id; likely: amount + ±3 days + payee matches original or current; plain: date + amount) and is used by both the preview and the commit, so they always agree — change it there, not in either caller.

### Backups & Restore
Daily per-user backups (`DailyBackupService`, 7:45 pm Pacific, before the nightly sync) are verified AES-256 7z files of a plain-values `BackupSnapshot` (`BackupSnapshotBuilder`), stored by `UserBackupService` (7-Zip CLI; keep 7). `UserBackupRestore` applies a snapshot selectively inside ONE DB transaction, after a "before-restore" backup. **When adding a new kind of user data, add it to the snapshot and to the restore**, or backups silently won't cover it. Keep restores all-or-nothing and transfer pairs intact; the round-trip tests (backup → change → restore → compare) must stay exact.

### Investments
`InvestmentTrade` rows (per account; sells carry `InvestmentLotPick`s) are turned into lots, cost basis, realized gains and dividends by the pure `InvestmentLedger` (chosen lots, then FIFO; splits; long-term > 1 year) — change the maths there, with its unit tests. `InvestmentPortfolio` merges trades with bank-reported `HoldingSnapshot`s and prices from `PriceService` (Tiingo, `PRICE_API_KEY`; refreshed by `PriceRefreshService`, kicked via `PriceRefreshQueue`; intraday quotes for stocks/ETFs every `PRICE_REFRESH_MINUTES` by `IntradayQuoteService`, kept as `SecurityQuote` history for `PRICE_INTRADAY_HISTORY_DAYS`). CSV import goes through `InvestmentCsvParser`; `ImportKey` fingerprints keep re-imports from duplicating.

### Loans
`LoanDetails` (per Loan account) drive the loan panel and automatic interest/escrow charges. `LoanService.SyncAsync` recomputes a loan's charges (transactions with `LoanChargeForTransactionId`, cascade-deleted with their payment) from scratch in date order; `AutoLoanChargesFilter` runs it after every successful write request and the bill posting service after posting, so new write paths don't need their own hook. Don't hand-maintain charge rows elsewhere.

### Data Ownership
Every controller action must filter by `UserId` from the JWT claim (`GetUserId()`). Never return or mutate data belonging to a different user.

### Demo Mode
Enabled with `DEMO_MODE=true`. On startup, `DemoSeeder.SeedIfNeededAsync()` creates `demo@example.com` (password `Demo123456!!`) with realistic household data. Password changes are blocked for this account. `POST /api/demo/reset` wipes and re-seeds the demo user.

### Database Migrations
EF Core migrations live in `backend/Migrations/`. They are applied automatically via `db.Database.Migrate()` in `Program.cs` on startup. To add a migration:
```bash
dotnet ef migrations add <MigrationName>
```

---

## Key Invariants to Preserve

- Encrypted fields must never be stored as plaintext
- All controller actions enforce per-user data isolation via `UserId`
- Transfers must always be created and deleted as a pair
- Case-insensitive uniqueness must be enforced for all name fields
- All forms must guard against accidental navigation away with unsaved data
- Destructive UI actions must confirm before proceeding
