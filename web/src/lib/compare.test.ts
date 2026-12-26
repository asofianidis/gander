import { expect, test } from 'vitest'
import { parseNumbers, totals } from './compare'
import type { ComparedReview, ComparisonDetail } from './types'

const review = (patch: Partial<ComparedReview>): ComparedReview => ({
  id: 1, status: 'completed', error: null, risk: null, costUsd: 1, seconds: 10, inputTokens: 0, outputTokens: 0, findings: [], ...patch,
})
const finding = (shared: boolean) => ({ path: 'a', line: 1, severity: 'major' as const, category: 'bug', title: 't', body: 'b', shared })

test('totals leave out failed reviews and unknown costs', () => {
  const pull = { prNumber: 1, prTitle: 't', prUrl: 'u' }
  const comparison = {
    pulls: [
      { ...pull, a: review({ findings: [finding(true), finding(false)] }), b: review({ costUsd: null, seconds: 20 }) },
      { ...pull, a: review({ status: 'failed', findings: [], costUsd: 5 }), b: review({ seconds: 40 }) },
    ],
  } as unknown as ComparisonDetail
  expect(totals(comparison, 'a')).toEqual({ findings: 2, onlyHere: 1, costUsd: 1, averageSeconds: 10, failed: 1 })
  expect(totals(comparison, 'b')).toEqual({ findings: 0, onlyHere: 0, costUsd: null, averageSeconds: 30, failed: 0 })
})

test('pull request numbers can be written loosely', () => {
  expect(parseNumbers(' 12, #15 18,12 ')).toEqual([12, 15, 18])
  expect(parseNumbers('12, x')).toBeNull()
  expect(parseNumbers('')).toBeNull()
})
