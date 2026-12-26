// @vitest-environment jsdom
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, test } from 'vitest'
import { renderPage } from '../test/render'
import { NewComparisonPage } from './ComparisonsPage'

const show = () => renderPage(<NewComparisonPage />, {
  path: '/compare/new', route: '/compare/new',
  data: {
    '/repositories': [{ id: 3, fullName: 'acme/widgets', accessible: true }, { id: 4, fullName: 'acme/gone', accessible: false }],
    '/reviews?repositoryId=3': { total: 3, pageSize: 25, items: [{ prNumber: 9 }, { prNumber: 9 }, { prNumber: 7 }] },
    '/prompts': [{ id: 2, name: 'Strict' }],
    '/providers': [],
  },
})

const pickRepository = async () => {
  await screen.findByRole('option', { name: 'acme/widgets' })
  await userEvent.selectOptions(screen.getByLabelText('Repository'), 'acme/widgets')
}
const numbers = () => screen.getByLabelText<HTMLInputElement>(/^Pull requests/)

test('starts with recent pull requests and opens the result', async () => {
  const writes = show()
  await pickRepository()
  await waitFor(() => expect(numbers().value).toBe('9, 7'))
  expect(screen.queryByRole('option', { name: 'acme/gone' })).toBeNull()
  const b = within(screen.getAllByLabelText('Prompt')[1])
  await b.findByRole('option', { name: 'Strict' })
  await userEvent.selectOptions(screen.getAllByLabelText('Prompt')[1], 'Strict')
  await userEvent.click(screen.getByRole('button', { name: 'Start' }))
  const same = { promptId: null, providerId: null, model: '' }
  expect(writes).toEqual([{ method: 'POST', path: '/comparisons', body: { repositoryId: 3, prNumbers: [9, 7], a: same, b: { ...same, promptId: 2 } } }])
  expect(await screen.findByText('Another page')).toBeTruthy()
})

test('explains pull request numbers it cannot read', async () => {
  const writes = show()
  await pickRepository()
  await waitFor(() => expect(numbers().value).toBe('9, 7'))
  await userEvent.clear(numbers())
  await userEvent.type(numbers(), 'nine')
  await userEvent.click(screen.getByRole('button', { name: 'Start' }))
  expect(await screen.findByText('Enter pull request numbers, separated by commas.')).toBeTruthy()
  expect(writes).toEqual([])
})
