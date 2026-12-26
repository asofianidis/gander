// @vitest-environment jsdom
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, test } from 'vitest'
import { admin, member, renderPage } from '../test/render'
import { SettingsPage } from './SettingsPage'

const settings = { publicUrl: null, pollingEnabled: true, pollIntervalMinutes: 5, monthlyBudgetUsd: 50, retentionDays: 90, spentThisMonthUsd: 12 }
const alerts = { service: 'slack', onCritical: true, onFailure: true, onBudget: true, error: null }

const show = (user = admin, options: { alerts?: object; refuse?: string } = {}) => renderPage(<SettingsPage />, {
  user, refuse: options.refuse, data: { '/settings': settings, '/model-prices': [], '/users': [admin], '/alerts': { ...alerts, ...options.alerts } },
})

// Labels are matched by how they start, because they contain their hint.
/** The form a field belongs to, since most cards have their own Save button. */
const formOf = async (label: RegExp) => within((await screen.findByLabelText(label)).closest('form')!)

test('saving the budget leaves the other settings as they are', async () => {
  const writes = show()
  const budget = await formOf(/^Limit in US dollars/)
  await userEvent.clear(budget.getByLabelText(/^Limit in US dollars/))
  await userEvent.click(budget.getByRole('button', { name: 'Save' }))
  expect(writes).toEqual([{ method: 'PUT', path: '/settings', body: { ...settings, monthlyBudgetUsd: null } }])
  expect(await budget.findByRole('button', { name: 'Saved' })).toBeTruthy()
})

test('a refused change shows the reason', async () => {
  show(admin, { refuse: 'The monthly budget must be more than zero.' })
  const budget = await formOf(/^Limit in US dollars/)
  await userEvent.click(budget.getByRole('button', { name: 'Save' }))
  expect(await budget.findByText('The monthly budget must be more than zero.')).toBeTruthy()
})

test('switching the alert service asks for a new address', async () => {
  const writes = show()
  const form = await formOf(/^Send to/)
  await userEvent.selectOptions(form.getByLabelText(/^Send to/), 'teams')
  expect(form.queryByRole('button', { name: 'Send a test' })).toBeNull()
  await userEvent.click(form.getByRole('button', { name: 'Save' }))
  expect(writes).toEqual([]) // The address is required.
  await userEvent.type(form.getByLabelText(/^Webhook address/), 'https://example.com/hook')
  await userEvent.click(form.getByRole('button', { name: 'Save' }))
  expect(writes[0]).toMatchObject({ path: '/alerts', body: { service: 'teams', url: 'https://example.com/hook' } })
})

test('an alert that was not delivered is pointed out', async () => {
  show(admin, { alerts: { error: 'Could not reach Slack.' } })
  expect(await screen.findByText('The last message was not delivered. Could not reach Slack.')).toBeTruthy()
})

test('members can read the settings but not change them', async () => {
  show(member)
  const budget = await formOf(/^Limit in US dollars/)
  expect(budget.getByLabelText<HTMLInputElement>(/^Limit in US dollars/).disabled).toBe(true)
  await screen.findByLabelText(/^Send to/)
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull()
  expect(screen.queryByLabelText(/^Webhook address/)).toBeNull()
})
