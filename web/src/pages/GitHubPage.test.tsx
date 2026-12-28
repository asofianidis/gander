// @vitest-environment jsdom
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, test, vi } from 'vitest'
import { admin, member, renderPage } from '../test/render'
import { GitHubPage } from './GitHubPage'

const app = (id: number, owner: string, missingAccess = '') => ({
  id, appId: id * 10, name: `Gander ${owner}`, slug: owner, ownerLogin: owner, htmlUrl: '', webhookActive: true, createdAt: '2026-12-01T00:00:00Z', installUrl: `https://github.com/apps/${owner}/installations/new`,
  installations: [{ id, accountLogin: owner, accountType: 'Organization', avatarUrl: null, suspended: false, missingAccess, repositoryCount: 2 }],
})
const show = (apps: object[], user = admin) => renderPage(<GitHubPage />, { user, data: { '/github': { apps }, '/settings': { publicUrl: 'https://gander.example.com' } } })

test('each app is shown and disconnected on its own', async () => {
  vi.stubGlobal('confirm', () => true)
  const writes = show([app(1, 'acme'), app(2, 'globex', 'Checks: Read and write')])
  const globex = within(await screen.findByRole('region', { name: 'Gander globex' }))
  expect(globex.getByText("Update the app's access")).toBeTruthy()
  expect(within(screen.getByRole('region', { name: 'Gander acme' })).queryByText("Update the app's access")).toBeNull()
  await userEvent.click(globex.getByRole('button', { name: 'Disconnect' }))
  expect(writes).toEqual([{ method: 'DELETE', path: '/github/apps/2', body: undefined }])
})

test('an admin can connect another app', async () => {
  show([app(1, 'acme')])
  await userEvent.click(await screen.findByRole('button', { name: 'Connect another app' }))
  expect(screen.getByLabelText(/^Organization name/)).toBeTruthy()
  expect(await screen.findByDisplayValue('https://gander.example.com')).toBeTruthy()
})

test('a member sees the app without buttons', async () => {
  show([app(1, 'acme')], member)
  await screen.findByRole('region', { name: 'Gander acme' })
  expect(screen.queryByRole('button')).toBeNull()
})
