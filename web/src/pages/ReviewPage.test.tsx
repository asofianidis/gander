// @vitest-environment jsdom
import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, test } from 'vitest'
import type { Finding, ReviewDetail, ReviewItem } from '../lib/types'
import { admin, member, renderPage } from '../test/render'
import { ReviewPage } from './ReviewPage'

const finding: Finding = {
  id: 5, path: 'src/app.cs', startLine: null, line: 4, severity: 'critical', category: 'bug', title: 'Null deref', body: 'Crashes when `x` is null.',
  suggestion: null, commentUrl: null, thumbsUp: 0, thumbsDown: 0, state: 'open', fixedInSha: null, replyError: null,
}

function show(review: Partial<ReviewItem>, detail: Partial<ReviewDetail> = {}, user = admin) {
  const full: ReviewDetail = {
    review: {
      id: 1, repositoryId: 3, repository: 'acme/widgets', prNumber: 7, prTitle: 'Add a thing', prAuthor: 'dev', prUrl: 'https://github.com/acme/widgets/pull/7',
      headSha: 'abc1234567', trigger: 'opened', status: 'completed', dryRun: false, risk: null, model: 'm', costUsd: 1, queuedAt: '2026-12-24T00:00:00Z',
      startedAt: null, completedAt: null, findings: { critical: 0, major: 0, minor: 0, nit: 0 }, ...review,
    },
    summary: null, error: null, warning: null, additions: 1, deletions: 0, filesReviewed: 1, filesSkipped: 0, skippedFiles: [], promptId: null, promptName: null,
    promptVersion: null, providerKind: null, inputTokens: 0, outputTokens: 0, attempts: 1, nextAttemptAt: null, textRemovedAt: null, requestedBy: null, droppedFindings: [], fallbackReason: null, paused: false, findings: [], earlierFindings: [],
    otherReviews: [], ...detail,
  }
  return renderPage(<ReviewPage />, { user, path: '/reviews/1', route: '/reviews/:id', data: { '/reviews/1': full } })
}

test('a failed review shows why and never looks like a clean one', async () => {
  show({ status: 'failed' }, { error: 'Out of quota.' })
  expect(await screen.findByText('Out of quota.')).toBeTruthy()
  expect(screen.queryByText('No findings')).toBeNull()
})

test('a review that covered no files does not claim there are no findings', async () => {
  show({}, { filesReviewed: 0, filesSkipped: 1, skippedFiles: [{ reason: 'tooLarge', path: 'huge.sql' }] })
  expect(await screen.findByText('Some files were not reviewed')).toBeTruthy()
  expect(screen.getByText('Too large')).toBeTruthy()
  expect(screen.queryByText('No findings')).toBeNull()
})

test('a finding can be dismissed', async () => {
  const writes = show({}, { findings: [finding] })
  await userEvent.click(await screen.findByRole('button', { name: 'Dismiss' }))
  expect(writes).toEqual([{ method: 'PUT', path: '/findings/5/state', body: { state: 'dismissed' } }])
})

test('a reply that got no answer is shown and can be tried again', async () => {
  const writes = show({}, { findings: [{ ...finding, replyError: 'Out of quota.' }] })
  expect(await screen.findByText(/got no answer. Out of quota./)).toBeTruthy()
  await userEvent.click(screen.getByRole('button', { name: 'Answer again' }))
  expect(writes[0]).toMatchObject({ method: 'POST', path: '/findings/5/reply' })
})

test('people who may not run reviews get no buttons for it', async () => {
  show({}, { findings: [finding] }, member)
  expect(await screen.findByText('Null deref')).toBeTruthy()
  expect(screen.queryAllByRole('button')).toEqual([])
})

test('a running review can be cancelled but not started again', async () => {
  const writes = show({ status: 'running' })
  await userEvent.click(await screen.findByRole('button', { name: 'Cancel review' }))
  expect(writes[0]).toMatchObject({ method: 'POST', path: '/reviews/1/cancel' })
  expect(screen.queryByRole('button', { name: 'Review again' })).toBeNull()
})

test('findings without their text cannot be changed', async () => {
  show({}, { findings: [finding], textRemovedAt: '2026-12-25T00:00:00Z' })
  expect(await screen.findByText(/set to remove the text/)).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Dismiss' })).toBeNull()
})
