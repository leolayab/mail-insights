import { NavLink, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { CategorySetupPrompt } from './components/CategorySetup';
import { ConnectionBanner } from './components/ConnectionBanner';
import { FilterBar } from './components/FilterBar';
import { RunButton } from './components/RunButton';
import { SettingsNavLink } from './components/SettingsNavLink';
import { RunTrackerProvider } from './lib/runTracker';
import { EmailsPage } from './pages/Emails';
import { OverviewPage } from './pages/Overview';
import { ReviewQueuePage } from './pages/ReviewQueue';
import { RunsPage } from './pages/Runs';
import { SettingsPage } from './pages/Settings';

function Layout() {
  const { search, pathname } = useLocation();
  // Keep the filters when moving between pages; paging is per page.
  const keep = new URLSearchParams(search);
  keep.delete('page');
  keep.delete('reviewStatus');
  keep.delete('view');
  keep.delete('tab');
  keep.delete('reason');
  const qs = keep.toString() ? `?${keep.toString()}` : '';
  return (
    <div className="app">
      <header className="app-header">
        <div className="brand">MailInsights</div>
        <nav className="nav" aria-label="Main">
          <NavLink to={`/${qs}`} end>
            Overview
          </NavLink>
          <NavLink to={`/emails${qs}`}>Emails</NavLink>
          <NavLink to={`/review${qs}`}>Review queue</NavLink>
          <NavLink to={`/runs${qs}`}>Runs</NavLink>
          <SettingsNavLink />
        </nav>
        <RunButton />
      </header>
      <ConnectionBanner />
      {pathname !== '/runs' && pathname !== '/settings' && <FilterBar />}
      <main className="content">
        {(pathname === '/' || pathname === '/settings') && <CategorySetupPrompt />}
        <Outlet />
      </main>
    </div>
  );
}

export function App() {
  return (
    <RunTrackerProvider>
      <Routes>
      <Route element={<Layout />}>
        <Route index element={<OverviewPage />} />
        <Route path="emails" element={<EmailsPage />} />
        <Route path="review" element={<ReviewQueuePage />} />
        <Route path="runs" element={<RunsPage />} />
        <Route path="settings" element={<SettingsPage />} />
        <Route path="*" element={<p className="state state-empty">Page not found.</p>} />
        </Route>
      </Routes>
    </RunTrackerProvider>
  );
}
