import { useQuery } from '@tanstack/react-query'
import { Route, Routes } from 'react-router'
import { SessionContext } from './components/session'
import { Shell } from './components/Shell'
import { ButtonLink, EmptyState, Loaded } from './components/ui'
import { queries } from './lib/api'
import { LoginPage, SetupPage } from './pages/AuthPage'
import { ActivityPage } from './pages/ActivityPage'
import { ComparisonPage } from './pages/ComparisonPage'
import { ComparisonsPage, NewComparisonPage } from './pages/ComparisonsPage'
import { GitHubPage } from './pages/GitHubPage'
import { OverviewPage } from './pages/OverviewPage'
import { NewPromptPage, PromptPage } from './pages/PromptPage'
import { PromptsPage } from './pages/PromptsPage'
import { ProvidersPage } from './pages/ProvidersPage'
import { RepositoriesPage } from './pages/RepositoriesPage'
import { RepositoryDefaultsPage, RepositoryPage } from './pages/RepositoryPage'
import { ReviewPage } from './pages/ReviewPage'
import { ReviewsPage } from './pages/ReviewsPage'
import { SettingsPage } from './pages/SettingsPage'

export function App() {
  const auth = useQuery(queries.auth)
  return (
    <Loaded query={auth}>
      {({ user, needsSetup, setupTokenRequired, singleSignOn, passwords }) => {
        if (needsSetup) return <SetupPage tokenRequired={setupTokenRequired} />
        if (!user) return <LoginPage singleSignOn={singleSignOn} passwords={passwords} />
        return (
          <SessionContext value={user}>
            <Shell>
              <Routes>
                <Route path="/" element={<OverviewPage />} />
                <Route path="/reviews" element={<ReviewsPage />} />
                <Route path="/reviews/:id" element={<ReviewPage />} />
                <Route path="/repositories" element={<RepositoriesPage />} />
                <Route path="/repositories/defaults" element={<RepositoryDefaultsPage />} />
                <Route path="/repositories/:id" element={<RepositoryPage />} />
                <Route path="/prompts" element={<PromptsPage />} />
                <Route path="/prompts/new" element={<NewPromptPage />} />
                <Route path="/prompts/:id" element={<PromptPage />} />
                <Route path="/compare" element={<ComparisonsPage />} />
                <Route path="/compare/new" element={<NewComparisonPage />} />
                <Route path="/compare/:id" element={<ComparisonPage />} />
                <Route path="/providers" element={<ProvidersPage />} />
                <Route path="/github" element={<GitHubPage />} />
                <Route path="/settings" element={<SettingsPage />} />
                <Route path="/settings/activity" element={<ActivityPage />} />
                <Route path="*" element={<EmptyState title="Page not found" action={<ButtonLink to="/">Go to overview</ButtonLink>} />} />
              </Routes>
            </Shell>
          </SessionContext>
        )
      }}
    </Loaded>
  )
}
