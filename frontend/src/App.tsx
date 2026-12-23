import DialogHost from './components/DialogHost';
import PwaHost from './components/PwaHost';
import ServerUnreachable from './components/ServerUnreachable';
import { createBrowserRouter, createRoutesFromElements, RouterProvider, Route, Navigate, useLocation } from 'react-router-dom';
import { rememberReturnTo } from './utils/finishSignIn';
import { AuthProvider } from './contexts/AuthContext';
import { useAuth } from './contexts/auth-context';
import Layout from './components/Layout';
import { lazyPage } from './utils/lazyPage';
import { Suspense } from 'react';
import PageLoading from './components/PageLoading';
const Dashboard = lazyPage(() => import('./pages/Dashboard'));
const AccountsList = lazyPage(() => import('./pages/AccountsList'));
const AccountRegister = lazyPage(() => import('./pages/AccountRegister'));
const AccountForm = lazyPage(() => import('./pages/AccountForm'));
const BillsReminders = lazyPage(() => import('./pages/BillsReminders'));
const Reports = lazyPage(() => import('./pages/Reports'));
const Settings = lazyPage(() => import('./pages/Settings'));
const BankSyncReview = lazyPage(() => import('./pages/BankSyncReview'));
const Investments = lazyPage(() => import('./pages/Investments'));
const SecurityDetail = lazyPage(() => import('./pages/SecurityDetail'));
const Utilities = lazyPage(() => import('./pages/Utilities'));
const WhatsNew = lazyPage(() => import('./pages/WhatsNew'));
const Ask = lazyPage(() => import('./pages/Ask'));
const Pay = lazyPage(() => import('./pages/Pay'));
const Categories = lazyPage(() => import('./pages/Categories'));
const Payees = lazyPage(() => import('./pages/Payees'));
const TransactionSearch = lazyPage(() => import('./pages/TransactionSearch'));
const AllTransactions = lazyPage(() => import('./pages/AllTransactions'));
const Ious = lazyPage(() => import('./pages/Ious'));
const Admin = lazyPage(() => import('./pages/Admin'));
import Login from './pages/auth/Login';
import Register from './pages/auth/Register';
import SetupTotp from './pages/auth/SetupTotp';
import MfaChallenge from './pages/auth/MfaChallenge';
import SetupMfa from './pages/auth/SetupMfa';
import RequireTimeZone from './pages/auth/RequireTimeZone';
import VerifyEmail from './pages/auth/VerifyEmail';
import SsoCallback from './pages/auth/SsoCallback';

// Combined auth guard + layout — useAuth is available because AuthProvider wraps RouterProvider
function AppShell() {
  const { user, loading, unreachable, retry, logout } = useAuth();
  const location = useLocation();
  if (loading) return <div style={{ padding: 40, textAlign: 'center' }}>Loading…</div>;
  if (!user && unreachable) return <ServerUnreachable onRetry={retry} />;
  if (!user) {
    // Come back here after signing in (e.g. a "Review" link from an email).
    if (location.pathname !== '/') rememberReturnTo(location.pathname + location.search + location.hash);
    return <Navigate to="/auth/login" replace />;
  }
  // Accounts predating the timezone requirement are held here before anything
  // else renders. Deliberately not a route — there'd be a URL around it — and
  // deliberately not the only enforcement: the API returns 428 for these users
  // regardless of what the client does (see RequireTimeZoneFilter).
  if (!user.timeZoneId) return <RequireTimeZone />;
  return <Layout onLogout={logout} />;
}

const router = createBrowserRouter(
  createRoutesFromElements(
    <>
      {/* Public IOU payment page (private link; no sign-in). */}
      <Route path="/pay/:token"     element={<Suspense fallback={<PageLoading />}><Pay /></Suspense>} />
      <Route path="/auth/login"      element={<Login />} />
      <Route path="/auth/verify-email" element={<VerifyEmail />} />
      <Route path="/auth/sso"        element={<SsoCallback />} />
      <Route path="/auth/register"   element={<Register />} />
      <Route path="/auth/setup-totp" element={<SetupTotp />} />
      <Route path="/auth/mfa"        element={<MfaChallenge />} />
      <Route path="/auth/setup-mfa"  element={<SetupMfa />} />
      {/* Old address of the code-only step, kept for bookmarks/back button. */}
      <Route path="/auth/totp"       element={<MfaChallenge />} />
      <Route element={<AppShell />}>
        <Route index                          element={<Dashboard />} />
        <Route path="accounts"                element={<AccountsList />} />
        <Route path="accounts/new"            element={<AccountForm />} />
        <Route path="accounts/:id"            element={<AccountRegister />} />
        <Route path="bills"                   element={<BillsReminders />} />
        <Route path="reports"                 element={<Reports />} />
        <Route path="categories"              element={<Categories />} />
        <Route path="payees"                  element={<Payees />} />
        <Route path="transactions"            element={<TransactionSearch />} />
        <Route path="all-transactions"        element={<AllTransactions />} />
        {/* Bank sync lives on the Accounts page now; old links land there. */}
        <Route path="bank-sync"               element={<Navigate to="/accounts#bank-sync" replace />} />
        <Route path="bank-sync/review"        element={<BankSyncReview />} />
        <Route path="investments"             element={<Investments />} />
        <Route path="investments/:symbol"     element={<SecurityDetail />} />
        <Route path="ious"                    element={<Ious />} />
        <Route path="utilities"               element={<Utilities />} />
        <Route path="settings"                element={<Settings />} />
        <Route path="admin"                   element={<Admin />} />
        <Route path="whats-new"               element={<WhatsNew />} />
        <Route path="ask"                     element={<Ask />} />
        <Route path="*"                       element={<Navigate to="/" replace />} />
      </Route>
    </>
  )
);

export default function App() {
  return (
    <AuthProvider>
      <RouterProvider router={router} />
      <DialogHost />
      <PwaHost />
    </AuthProvider>
  );
}
