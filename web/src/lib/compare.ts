import type { ComparedReview, ComparisonDetail } from './types'

export interface SideTotals {
  findings: number
  onlyHere: number
  costUsd: number | null
  averageSeconds: number | null
  failed: number
}

/** Adds up one side of a comparison. The cost is unknown as soon as one review's cost is. */
export function totals(comparison: ComparisonDetail, side: 'a' | 'b'): SideTotals {
  const reviews = comparison.pulls.map((p) => p[side]).filter((r) => r.status === 'completed')
  const findings = reviews.flatMap((r) => r.findings)
  const seconds = reviews.flatMap((r) => (r.seconds === null ? [] : [r.seconds]))
  return {
    findings: findings.length,
    onlyHere: findings.filter((f) => !f.shared).length,
    costUsd: reviews.reduce<number | null>((sum, r) => (sum === null || r.costUsd === null ? null : sum + r.costUsd), 0),
    averageSeconds: seconds.length ? seconds.reduce((x, y) => x + y, 0) / seconds.length : null,
    failed: comparison.pulls.filter((p) => ['failed', 'skipped', 'cancelled'].includes(p[side].status)).length,
  }
}

export const isUnfinished = (r: ComparedReview) => r.status === 'queued' || r.status === 'running'

/** Reads "12, #15 18" as pull request numbers, or null if something in it is not one. */
export function parseNumbers(text: string): number[] | null {
  const parts = text.split(/[\s,]+/).filter(Boolean).map((p) => Number(p.replace(/^#/, '')))
  return parts.length > 0 && parts.every((n) => Number.isInteger(n) && n > 0) ? [...new Set(parts)] : null
}
