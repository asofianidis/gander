import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type SubmitEvent, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { OwnerSelect } from '../components/OwnerSelect'
import { FindingCounts, ReviewBadges } from '../components/review'
import { useSession } from '../components/session'
import { Button, Dialog, EmptyState, ErrorNote, Field, Input, Loaded, PageHeader, Select, Toggle } from '../components/ui'
import { api, queries } from '../lib/api'
import { capitalize, formatAgo, formatCost, plural } from '../lib/format'
import { ownerOf } from '../lib/owners'

export function ReviewsPage() {
  const { canReview } = useSession()
  const [params, setParams] = useSearchParams()
  const [starting, setStarting] = useState(false)
  const get = (key: string) => params.get(key) ?? ''
  const page = Number(get('page') || 1)
  const reviews = useQuery(queries.reviews({
    owner: get('owner'), repositoryId: get('repository'), status: get('status'), risk: get('risk'), search: get('search'), page: get('page'),
  }))
  const repositories = useQuery(queries.repositories)

  const set = (key: string, value: string) =>
    setParams((p) => {
      if (value) p.set(key, value)
      else p.delete(key)
      if (key !== 'page') p.delete('page')
      if (key === 'owner') p.delete('repository')
      return p
    }, { replace: key === 'search' })
  const filtered = ['owner', 'repository', 'status', 'risk', 'search'].some(get)

  return (
    <>
      <PageHeader title="Reviews" actions={canReview && <Button variant="primary" onClick={() => setStarting(true)}>Review a pull request</Button>} />
      <div className="mb-4 flex flex-wrap gap-2">
        <Input type="search" aria-label="Search" placeholder="Title, author or number" className="!w-56" value={get('search')} onChange={(e) => set('search', e.target.value)} />
        <OwnerSelect repositories={repositories.data} value={get('owner')} onChange={(owner) => set('owner', owner)} />
        <Select aria-label="Repository" className="!w-auto max-w-56" value={get('repository')} onChange={(e) => set('repository', e.target.value)}>
          <option value="">All repositories</option>
          {repositories.data?.filter((r) => r.reviewCount > 0 && (!get('owner') || ownerOf(r) === get('owner'))).map((r) => <option key={r.id} value={r.id}>{r.fullName}</option>)}
        </Select>
        <Select aria-label="Status" className="!w-auto" value={get('status')} onChange={(e) => set('status', e.target.value)}>
          <option value="">Any status</option>
          <option value="queued">Queued</option>
          <option value="running">Reviewing</option>
          <option value="completed">Reviewed</option>
          <option value="failed">Failed</option>
          <option value="superseded">Replaced</option>
          <option value="cancelled">Cancelled</option>
          <option value="skipped">Over budget</option>
        </Select>
        <Select aria-label="Risk" className="!w-auto" value={get('risk')} onChange={(e) => set('risk', e.target.value)}>
          <option value="">Any risk</option>
          {['high', 'medium', 'low'].map((r) => <option key={r} value={r}>{capitalize(r)} risk</option>)}
        </Select>
      </div>

      <Loaded query={reviews}>
        {({ items, total, pageSize }) => (
          <>
            <div className="rounded-lg border border-line bg-surface">
              {items.length === 0 ? (
                filtered
                  ? <EmptyState title="No matching reviews" action={<Button onClick={() => setParams({})}>Clear filters</Button>} />
                  : <EmptyState title="No reviews yet">Reviews show up here when a pull request opens in a repository you turned on.</EmptyState>
              ) : (
                <ul className={`divide-y divide-line ${reviews.isPlaceholderData ? 'opacity-50' : ''}`}>
                  {items.map((r) => (
                    <li key={r.id}>
                      <Link to={`/reviews/${r.id}`} className="grid gap-x-6 gap-y-2 px-4 py-3 hover:bg-sunken md:grid-cols-[1fr_9rem_5rem_11rem] md:items-center">
                        <span className="min-w-0">
                          <span className="block truncate font-medium">{r.prTitle}</span>
                          <span className="block truncate text-muted">{r.repository} #{r.prNumber} by {r.prAuthor}, {formatAgo(r.queuedAt)}</span>
                        </span>
                        <span>{r.status === 'completed' && <FindingCounts counts={r.findings} />}</span>
                        <span className="hidden text-muted tabular-nums md:block">{formatCost(r.costUsd)}</span>
                        <span><ReviewBadges review={r} /></span>
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </div>
            <div className="mt-3 flex items-center justify-between text-muted">
              <span>{plural(total, 'review')}</span>
              {total > pageSize && (
                <span className="flex items-center gap-2">
                  <Button disabled={page <= 1} onClick={() => set('page', String(page - 1))}>Previous</Button>
                  Page {page} of {Math.ceil(total / pageSize)}
                  <Button disabled={page * pageSize >= total} onClick={() => set('page', String(page + 1))}>Next</Button>
                </span>
              )}
            </div>
          </>
        )}
      </Loaded>
      {starting && <StartReviewDialog onClose={() => setStarting(false)} />}
    </>
  )
}

/** Starts a review by hand. With a prompt, it is a dry run for trying that prompt out. */
export function StartReviewDialog({ promptId, onClose }: { promptId?: number; onClose: () => void }) {
  const navigate = useNavigate()
  const client = useQueryClient()
  const repositories = useQuery(queries.repositories)
  const [dryRun, setDryRun] = useState(true)
  const start = useMutation({
    mutationFn: (body: object) => api.post<{ id: number }>('/reviews', body),
    onSuccess: ({ id }) => {
      void client.invalidateQueries({ queryKey: ['reviews'] })
      void navigate(`/reviews/${id}`)
    },
  })
  const onSubmit = (e: SubmitEvent<HTMLFormElement>) => {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    start.mutate({ repositoryId: Number(form.get('repository')), prNumber: Number(form.get('number')), dryRun: promptId ? true : dryRun, promptId })
  }
  const usable = repositories.data?.filter((r) => r.accessible) ?? []

  return (
    <Dialog title={promptId ? 'Try on a pull request' : 'Review a pull request'} onClose={onClose}>
      <form onSubmit={onSubmit} className="space-y-4">
        <Field label="Repository">
          <Select name="repository" required defaultValue="">
            <option value="" disabled>Choose one</option>
            {usable.map((r) => <option key={r.id} value={r.id}>{r.fullName}</option>)}
          </Select>
        </Field>
        <Field label="Pull request number"><Input name="number" type="number" min={1} required /></Field>
        {promptId
          ? <p className="text-muted">This is a dry run. You see the result here and nothing is posted to GitHub.</p>
          : <Toggle label="Dry run" hint="Show the result here without posting to GitHub." checked={dryRun} onChange={setDryRun} />}
        <ErrorNote error={start.error} />
        <Button type="submit" variant="primary" pending={start.isPending} className="w-full">Start review</Button>
      </form>
    </Dialog>
  )
}
