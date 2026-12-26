import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, render } from '@testing-library/react'
import { type ReactNode } from 'react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, vi } from 'vitest'
import { SessionContext } from '../components/session'
import type { User } from '../lib/types'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

export const admin: User = { id: 1, email: 'a@example.com', name: 'Ada', role: 'admin', createdAt: '2026-12-01T00:00:00Z', canReview: true, repositoryIds: null }
export const member: User = { ...admin, id: 2, role: 'member', canReview: false }

/**
 * Shows a page as it looks to somebody, with canned answers for each GET path. Returns the writes it makes.
 * Writes succeed unless `refuse` gives a message.
 */
export function renderPage(page: ReactNode, { user = admin, path = '/', route = '/', data = {}, refuse }: {
  user?: User
  path?: string
  route?: string
  data?: Record<string, unknown>
  refuse?: string
}) {
  const writes: { method: string; path: string; body: unknown }[] = []
  vi.stubGlobal('fetch', async (url: string, init: RequestInit) => {
    const key = url.replace(/^\/api/, '')
    if (init.method === 'GET') return key in data ? Response.json(data[key]) : Response.json({ detail: `No test data for ${key}` }, { status: 404 })
    writes.push({ method: init.method!, path: key, body: init.body ? JSON.parse(init.body as string) : undefined })
    return refuse ? Response.json({ detail: refuse }, { status: 400 }) : Response.json({ id: 42 })
  })
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <SessionContext value={user}>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path={route} element={page} />
            <Route path="*" element={<p>Another page</p>} />
          </Routes>
        </MemoryRouter>
      </SessionContext>
    </QueryClientProvider>,
  )
  return writes
}
