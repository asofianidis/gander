import { AlertCircle, Check, CircleSlash, Clock, FlaskConical, Loader2 } from 'lucide-react'
import { capitalize } from '../lib/format'
import { severities, type ReviewItem, type ReviewStatus, type Severity } from '../lib/types'
import { Badge } from './ui'

export function SeverityMark({ severity, children }: { severity: Severity; children?: React.ReactNode }) {
  return (
    <span className="inline-flex items-center gap-1.5 whitespace-nowrap">
      <span className="size-2.5 rounded-sm" style={{ background: `var(--sev-${severity})` }} aria-hidden />
      {children ?? capitalize(severity)}
    </span>
  )
}

export function FindingCounts({ counts }: { counts: Record<Severity, number> }) {
  const present = severities.filter((s) => counts[s] > 0)
  if (!present.length) return <span className="text-muted">No findings</span>
  return (
    <span className="flex gap-3">
      {present.map((s) => (
        <span key={s} title={`${counts[s]} ${s}`}>
          <SeverityMark severity={s}>
            {counts[s]}
            <span className="sr-only"> {s}</span>
          </SeverityMark>
        </span>
      ))}
    </span>
  )
}

const statuses: Record<ReviewStatus, { label: string; icon: typeof Check; tone: 'neutral' | 'good' | 'bad'; spin?: boolean }> = {
  queued: { label: 'Queued', icon: Clock, tone: 'neutral' },
  running: { label: 'Reviewing', icon: Loader2, tone: 'neutral', spin: true },
  completed: { label: 'Reviewed', icon: Check, tone: 'good' },
  failed: { label: 'Failed', icon: AlertCircle, tone: 'bad' },
  cancelled: { label: 'Cancelled', icon: CircleSlash, tone: 'neutral' },
  skipped: { label: 'Over budget', icon: CircleSlash, tone: 'bad' },
  superseded: { label: 'Replaced', icon: CircleSlash, tone: 'neutral' },
}

export function ReviewBadges({ review }: { review: Pick<ReviewItem, 'status' | 'dryRun'> }) {
  const { label, icon: Icon, tone, spin } = statuses[review.status]
  return (
    <span className="inline-flex gap-1.5">
      <Badge tone={tone}><Icon className={`size-3 ${spin ? 'animate-spin' : ''}`} aria-hidden />{label}</Badge>
      {review.dryRun && <Badge><FlaskConical className="size-3" aria-hidden />Dry run</Badge>}
    </span>
  )
}
