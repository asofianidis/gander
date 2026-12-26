import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ExternalLink, ThumbsDown, ThumbsUp } from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router'
import { Prose } from '../components/Prose'
import { FindingCounts, ReviewBadges, SeverityMark } from '../components/review'
import { useSession } from '../components/session'
import { Badge, Button, Card, ErrorNote, Loaded, PageHeader } from '../components/ui'
import { api, queries } from '../lib/api'
import { capitalize, formatAgo, formatCost, formatDuration, formatNumber, plural, secondsBetween } from '../lib/format'
import type { Finding, FindingState, ReviewDetail, SkipReason } from '../lib/types'

const triggers = { opened: 'Pull request opened', push: 'New commits', command: '/gander review comment', manual: 'Started by hand' }

export function ReviewPage() {
  const id = Number(useParams().id)
  const query = useQuery(queries.review(id))
  return <Loaded query={query}>{(detail) => <Detail key={id} detail={detail} />}</Loaded>
}

function Detail({ detail }: { detail: ReviewDetail }) {
  const { review, findings } = detail
  const { canReview } = useSession()
  const navigate = useNavigate()
  const client = useQueryClient()
  const rerun = useMutation({
    mutationFn: () => api.post<{ id: number }>('/reviews', {
      repositoryId: review.repositoryId, prNumber: review.prNumber, dryRun: review.dryRun, promptId: review.dryRun ? detail.promptId : null,
    }),
    onSuccess: ({ id }) => {
      void client.invalidateQueries({ queryKey: ['reviews'] })
      void navigate(`/reviews/${id}`)
    },
  })
  const cancel = useMutation({
    mutationFn: () => api.post(`/reviews/${review.id}/cancel`),
    onSettled: () => client.invalidateQueries({ queryKey: ['reviews'] }),
  })
  const active = review.status === 'queued' || review.status === 'running'

  return (
    <>
      <PageHeader
        title={review.prTitle}
        description={`${review.repository} #${review.prNumber} by ${review.prAuthor}, ${formatAgo(review.queuedAt)}`}
        actions={
          <>
            {canReview && !active && <Button pending={rerun.isPending} onClick={() => rerun.mutate()}>Review again</Button>}
            {canReview && active && <Button pending={cancel.isPending} onClick={() => cancel.mutate()}>Cancel review</Button>}
            <a href={review.prUrl} target="_blank" rel="noreferrer" className="inline-flex h-9 items-center gap-2 rounded-md border border-line-strong bg-surface px-3.5 font-medium hover:bg-sunken">
              View on GitHub <ExternalLink className="size-3.5" aria-hidden />
            </a>
          </>
        }
      />
      <div className="mb-4 empty:hidden"><ErrorNote error={rerun.error ?? cancel.error} /></div>

      <div className="grid items-start gap-5 lg:grid-cols-[1fr_17rem]">
        <div className="min-w-0 space-y-5">
          {detail.error && !detail.nextAttemptAt && <ErrorNote error={detail.error} />}
          {detail.paused && <Card title="Paused"><p className="text-muted">New commits on this pull request are not reviewed. Comment <code className="font-mono">/gander resume</code> on GitHub to start again.</p></Card>}
          {detail.fallbackReason && <Card title="Using the backup AI provider"><p className="text-muted">{detail.fallbackReason}</p></Card>}
          {detail.warning && <Card title="Check the repository's settings"><p className="text-muted">{detail.warning}</p></Card>}
          {detail.nextAttemptAt
            ? <Card title="Waiting to try again"><p className="text-muted">Attempt {detail.attempts} failed. Trying again at {new Date(detail.nextAttemptAt).toLocaleTimeString()}. {detail.error}</p></Card>
            : active && <Card title={review.status === 'queued' ? 'Waiting to start' : 'Reviewing'}><p className="text-muted">This page updates when the review is done.</p></Card>}
          {review.status === 'superseded' && <Card title="Replaced"><p className="text-muted">The pull request changed or closed before this review was posted.</p></Card>}
          {detail.textRemovedAt && <Card title="Text removed"><p className="text-muted">Gander is set to remove the text of old reviews. Comments on GitHub are still there.</p></Card>}
          {detail.summary && <Card title="Summary"><Prose>{detail.summary}</Prose></Card>}
          {findings.length > 0 && <h2 className="pt-1 font-semibold">{plural(findings.length, 'finding')}</h2>}
          {findings.map((f) => <FindingCard key={f.id} finding={f} canEdit={!review.dryRun && !detail.textRemovedAt} />)}
          {review.status === 'completed' && findings.length === 0 && detail.filesReviewed > 0 && <Card title={detail.earlierFindings.length > 0 ? 'No new findings' : 'No findings'}><p className="text-muted">Nothing met this repository's severity threshold.</p></Card>}
          {detail.earlierFindings.length > 0 && (
            <>
              <h2 className="pt-1 font-semibold">Still open from earlier reviews</h2>
              {detail.earlierFindings.map((f) => <FindingCard key={f.id} finding={f} />)}
            </>
          )}
          {detail.droppedFindings.length > 0 && (
            <Card title="Left out after a second look" description="The model raised these, then showed they were wrong. They were not posted.">
              <ul className="list-disc space-y-1.5 pl-5 text-muted">{detail.droppedFindings.map((d, i) => <li key={i} className="break-words">{d}</li>)}</ul>
            </Card>
          )}
          {detail.skippedFiles.length > 0 && <SkippedFiles files={detail.skippedFiles} />}
        </div>

        <aside className="space-y-5">
          <Card>
            <dl className="space-y-3">
              <Fact label="Status"><ReviewBadges review={review} /></Fact>
              <Fact label="Risk">{review.risk ? capitalize(review.risk) : '–'}</Fact>
              <Fact label="Trigger">{triggers[review.trigger]}{detail.requestedBy && ` by ${detail.requestedBy}`}</Fact>
              <Fact label="Commit"><code className="font-mono">{review.headSha.slice(0, 7)}</code></Fact>
              <Fact label="Changes">{`+${formatNumber(detail.additions)} −${formatNumber(detail.deletions)}`}</Fact>
              <Fact label="Files">{`${detail.filesReviewed} reviewed${detail.filesSkipped ? `, ${detail.filesSkipped} skipped` : ''}`}</Fact>
              <Fact label="Model"><span className="break-all">{review.model ?? '–'}</span></Fact>
              <Fact label="Prompt">{detail.promptName ? <Link className="text-link hover:underline" to={`/prompts/${detail.promptId}`}>{detail.promptName} v{detail.promptVersion}</Link> : '–'}</Fact>
              <Fact label="Time">{formatDuration(secondsBetween(review.startedAt, review.completedAt))}</Fact>
              <Fact label="Tokens">{`${formatNumber(detail.inputTokens)} in, ${formatNumber(detail.outputTokens)} out`}</Fact>
              <Fact label="Cost">{review.costUsd === null && detail.inputTokens > 0 ? <Link to="/settings#prices" className="text-link hover:underline">Set a price</Link> : formatCost(review.costUsd)}</Fact>
            </dl>
          </Card>
          {detail.otherReviews.length > 0 && (
            <Card title="Other reviews of this PR">
              <ul className="-mx-2 -my-1">
                {detail.otherReviews.map((r) => (
                  <li key={r.id}>
                    <Link to={`/reviews/${r.id}`} className="block space-y-1.5 rounded-md px-2 py-2 hover:bg-sunken">
                      <span className="flex justify-between gap-2"><code className="font-mono">{r.headSha.slice(0, 7)}</code><span className="text-muted">{formatAgo(r.queuedAt)}</span></span>
                      <span className="flex flex-wrap items-center justify-between gap-2"><ReviewBadges review={r} />{r.status === 'completed' && <FindingCounts counts={r.findings} />}</span>
                    </Link>
                  </li>
                ))}
              </ul>
            </Card>
          )}
        </aside>
      </div>
    </>
  )
}

const skipReasons: Record<SkipReason, string> = {
  tooLarge: 'Too large',
  overLimit: 'Over the size limit for one review',
  failed: 'The model did not answer',
  budget: 'The monthly budget ran out',
  noText: 'Binary or renamed',
  ignored: 'Ignored',
}

function SkippedFiles({ files }: { files: ReviewDetail['skippedFiles'] }) {
  const missed = files.some((f) => f.reason !== 'ignored' && f.reason !== 'noText')
  return (
    <Card title={missed ? 'Some files were not reviewed' : 'Skipped files'}>
      <ul className="space-y-1.5">
        {files.map((f) => (
          <li key={f.path} className="flex flex-wrap justify-between gap-x-4">
            <code className="min-w-0 font-mono text-xs break-all">{f.path}</code>
            <span className="text-muted">{skipReasons[f.reason]}</span>
          </li>
        ))}
      </ul>
    </Card>
  )
}

const Fact = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <div className="grid grid-cols-[4.5rem_1fr] gap-3">
    <dt className="text-muted">{label}</dt>
    <dd className="min-w-0">{children}</dd>
  </div>
)

function FindingCard({ finding: f, canEdit = true }: { finding: Finding; canEdit?: boolean }) {
  const { canReview } = useSession()
  const client = useQueryClient()
  const setState = useMutation({
    mutationFn: (state: FindingState) => api.put(`/findings/${f.id}/state`, { state }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['reviews'] }),
  })
  const retry = useMutation({
    mutationFn: () => api.post(`/findings/${f.id}/reply`),
    onSuccess: () => client.invalidateQueries({ queryKey: ['reviews'] }),
  })
  const lines = f.line === null ? '' : f.startLine ? `:${f.startLine}-${f.line}` : `:${f.line}`
  return (
    <Card>
      <div className="mb-2 flex flex-wrap items-center gap-x-3 gap-y-1.5">
        <SeverityMark severity={f.severity} />
        <Badge>{capitalize(f.category)}</Badge>
        {f.state === 'fixed' && <Badge tone="good">Fixed{f.fixedInSha && ` in ${f.fixedInSha.slice(0, 7)}`}</Badge>}
        {f.state === 'dismissed' && <Badge>Dismissed</Badge>}
        <code className="min-w-0 font-mono text-xs break-all text-muted">{f.path}{lines}</code>
      </div>
      <h3 className="mb-2 text-base font-semibold">{f.title}</h3>
      <Prose>{f.body}</Prose>
      {f.suggestion !== null && (
        <div className="mt-4">
          <p className="mb-1.5 text-muted">Suggested change</p>
          <pre className="overflow-x-auto rounded-md bg-sunken p-3 font-mono text-[13px]">{f.suggestion || '(remove these lines)'}</pre>
        </div>
      )}
      {(f.commentUrl || f.thumbsUp + f.thumbsDown > 0) && (
        <div className="mt-4 flex items-center gap-4 text-muted">
          {f.commentUrl && <a href={f.commentUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 text-link hover:underline">Comment on GitHub <ExternalLink className="size-3" aria-hidden /></a>}
          {f.thumbsUp > 0 && <span className="inline-flex items-center gap-1"><ThumbsUp className="size-3.5" aria-label="Thumbs up" />{f.thumbsUp}</span>}
          {f.thumbsDown > 0 && <span className="inline-flex items-center gap-1"><ThumbsDown className="size-3.5" aria-label="Thumbs down" />{f.thumbsDown}</span>}
        </div>
      )}
      {f.replyError && (
        <div className="mt-4 space-y-2">
          <ErrorNote error={retry.error ?? `Somebody replied on GitHub and got no answer. ${f.replyError}`} />
          {canReview && <Button pending={retry.isPending} onClick={() => retry.mutate()}>Answer again</Button>}
        </div>
      )}
      {canReview && canEdit && (
        <div className="mt-4 flex flex-wrap items-center gap-2">
          {f.state === 'open' ? (
            <>
              <Button pending={setState.isPending} onClick={() => setState.mutate('fixed')}>Mark as fixed</Button>
              <Button pending={setState.isPending} onClick={() => setState.mutate('dismissed')}>Dismiss</Button>
            </>
          ) : (
            <Button pending={setState.isPending} onClick={() => setState.mutate('open')}>Reopen</Button>
          )}
          <ErrorNote error={setState.error} />
        </div>
      )}
    </Card>
  )
}
