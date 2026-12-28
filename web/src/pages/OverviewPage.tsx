import { useQuery } from '@tanstack/react-query'
import { Check, ChevronRight } from 'lucide-react'
import { Link, useSearchParams } from 'react-router'
import { DailyBars, RankedBars } from '../components/charts'
import { OwnerSelect } from '../components/OwnerSelect'
import { useSession } from '../components/session'
import { Card, Loaded, PageHeader, Select, Table } from '../components/ui'
import { queries } from '../lib/api'
import { capitalize, change, formatAgo, formatCost, formatDuration, formatNumber, helpfulRate, percent, plural } from '../lib/format'
import { ownerOf } from '../lib/owners'
import { severities } from '../lib/types'

export function OverviewPage() {
  const [params, setParams] = useSearchParams()
  const days = params.get('days') ?? '30'
  const owner = params.get('owner') ?? ''
  const repositoryId = params.get('repository') ?? ''
  const { isAdmin } = useSession()
  const analytics = useQuery(queries.analytics({ days, owner, repositoryId }))
  const repositories = useQuery(queries.repositories)

  const set = (key: string, value: string) =>
    setParams((p) => {
      if (value) p.set(key, value)
      else p.delete(key)
      if (key === 'owner') p.delete('repository')
      return p
    })

  return (
    <>
      <PageHeader title="Overview" />
      {isAdmin && <SetupChecklist />}
      <div className="mb-5 flex flex-wrap gap-2">
        <Select aria-label="Period" className="!w-auto" value={days} onChange={(e) => set('days', e.target.value)}>
          <option value="7">Last 7 days</option>
          <option value="30">Last 30 days</option>
          <option value="90">Last 90 days</option>
          <option value="365">Last year</option>
        </Select>
        <OwnerSelect repositories={repositories.data} value={owner} onChange={(value) => set('owner', value)} />
        <Select aria-label="Repository" className="!w-auto max-w-64" value={repositoryId} onChange={(e) => set('repository', e.target.value)}>
          <option value="">All repositories</option>
          {repositories.data?.filter((r) => (r.reviewCount > 0 || r.settings.enabled) && (!owner || ownerOf(r) === owner)).map((r) => <option key={r.id} value={r.id}>{r.fullName}</option>)}
        </Select>
      </div>

      <Loaded query={analytics}>
        {({ current, previous, daily, categories, repositories, models, prompts, risk, mergedWithFindings }) => (
          <div className={`space-y-5 transition-opacity ${analytics.isPlaceholderData ? 'opacity-50' : ''}`}>
            <dl className="grid grid-cols-2 gap-px overflow-hidden rounded-lg border border-line bg-line md:grid-cols-3 xl:grid-cols-6">
              <Stat label="Reviews" value={formatNumber(current.reviews)} delta={change(current.reviews, previous.reviews)} note={current.failed > 0 ? `${current.failed} failed` : undefined} />
              <Stat label="Pull requests" value={formatNumber(current.pullRequests)} delta={change(current.pullRequests, previous.pullRequests)} />
              <Stat label="Findings" value={formatNumber(current.findings)} note={current.findings > 0 ? `${percent(current.fixed, current.findings)} fixed` : undefined} />
              <Stat label="Average time" value={formatDuration(current.averageSeconds)} />
              <Stat
                label="Estimated spend"
                value={formatCost(current.costUsd)}
                delta={change(current.costUsd, previous.costUsd)}
                note={current.unpricedReviews > 0 ? <Link to="/settings#prices" className="underline">{plural(current.unpricedReviews, 'review')} without a price</Link> : undefined}
              />
              <Stat label="Rated helpful" value={helpfulRate(current.thumbsUp, current.thumbsDown)} note={`${plural(current.thumbsUp + current.thumbsDown, 'reaction')}`} />
            </dl>

            {mergedWithFindings.length > 0 && (
              <Card title="Merged with open findings" description="Pull requests that went in while a critical or major finding was not fixed or dismissed. Up to 20, newest first.">
                <Table head={['Pull request', 'Critical', 'Major', 'Merged']}>
                  {mergedWithFindings.map((m) => (
                    <tr key={m.reviewId}>
                      <td><Link to={`/reviews/${m.reviewId}`} className="font-medium hover:underline">{m.title}</Link><span className="block text-muted">{m.repository} #{m.prNumber}</span></td>
                      <td>{m.critical}</td>
                      <td>{m.major}</td>
                      <td className="whitespace-nowrap">{formatAgo(m.mergedAt)}</td>
                    </tr>
                  ))}
                </Table>
              </Card>
            )}

            <div className="grid gap-5 lg:grid-cols-2">
              <DailyBars title="Reviews per day" data={daily} format={formatNumber} series={[{ key: 'reviews', label: 'Reviews', color: 'var(--series)' }]} />
              <DailyBars
                title="Findings per day"
                data={daily}
                format={formatNumber}
                series={severities.map((s) => ({ key: s, label: capitalize(s), color: `var(--sev-${s})` }))}
              />
              <DailyBars title="Spend per day" data={daily} format={formatCost} series={[{ key: 'costUsd', label: 'Spend', color: 'var(--series)' }]} />
              <div className="grid gap-5 sm:grid-cols-2">
                <RankedBars title="Findings by category" rows={categories.map((c) => ({ label: capitalize(c.category), value: c.count }))} />
                <RankedBars title="Reviews by risk" rows={current.reviews ? (['high', 'medium', 'low'] as const).map((r) => ({ label: capitalize(r), value: risk[r] })) : []} />
              </div>
            </div>

            {current.reviews > 0 && (
              <>
                <Card title="Repositories">
                  <Table head={['Repository', 'Reviews', 'Pull requests', 'Findings', 'Spend']}>
                    {repositories.map((r) => (
                      <tr key={r.id}>
                        <td><Link to={`/reviews?repository=${r.id}`} className="font-medium hover:underline">{r.name}</Link></td>
                        <td>{r.reviews}</td>
                        <td>{r.pullRequests}</td>
                        <td>{r.findings}</td>
                        <td>{formatCost(r.costUsd)}</td>
                      </tr>
                    ))}
                  </Table>
                </Card>
                <Card title="Models">
                  <Table head={['Model', 'Reviews', 'Findings each', 'Avg time', 'Spend', 'Fixed', 'Helpful']}>
                    {models.map((m) => (
                      <tr key={m.model}>
                        <td className="font-medium whitespace-nowrap">{m.model}</td>
                        <td>{m.reviews}</td>
                        <td>{m.findingsPerReview.toFixed(1)}</td>
                        <td className="whitespace-nowrap">{formatDuration(m.averageSeconds)}</td>
                        <td>{formatCost(m.costUsd)}</td>
                        <td>{percent(m.fixed, m.findings)}</td>
                        <td>{helpfulRate(m.thumbsUp, m.thumbsDown)}</td>
                      </tr>
                    ))}
                  </Table>
                </Card>
                <Card title="Prompts">
                  <Table head={['Prompt', 'Reviews', 'Findings each', 'Fixed', 'Helpful']}>
                    {prompts.map((p) => (
                      <tr key={`${p.promptId}-${p.version}`}>
                        <td className="font-medium">
                          {p.promptId ? <Link to={`/prompts/${p.promptId}`} className="hover:underline">{p.name}</Link> : p.name}
                          {p.version && <span className="font-normal text-muted"> v{p.version}</span>}
                        </td>
                        <td>{p.reviews}</td>
                        <td>{p.findingsPerReview.toFixed(1)}</td>
                        <td>{percent(p.fixed, p.findings)}</td>
                        <td>{helpfulRate(p.thumbsUp, p.thumbsDown)}</td>
                      </tr>
                    ))}
                  </Table>
                </Card>
              </>
            )}
          </div>
        )}
      </Loaded>
    </>
  )
}

function Stat({ label, value, delta, note }: { label: string; value: string; delta?: number | null; note?: React.ReactNode }) {
  return (
    <div className="bg-surface p-4">
      <dt className="text-muted">{label}</dt>
      <dd>
        <span className="mt-1 block text-2xl font-semibold">{value}</span>
        <span className="mt-0.5 block text-xs text-muted">
          {note ?? (delta != null && `${delta > 0 ? '+' : ''}${Math.round(delta * 100)}% vs previous period`)}
        </span>
      </dd>
    </div>
  )
}

/** Walks a new instance through setup, and disappears when everything is in place. */
function SetupChecklist() {
  const github = useQuery(queries.github)
  const providers = useQuery(queries.providers)
  const repositories = useQuery(queries.repositories)
  if (!github.data || !providers.data || !repositories.data) return null

  const steps = [
    { done: github.data.apps.length > 0, label: 'Connect GitHub', hint: 'Create a GitHub App owned by you or your organization.', to: '/github' },
    { done: github.data.apps.some((a) => a.installations.length > 0), label: 'Install the app', hint: 'Choose which repositories it can see.', to: '/github' },
    { done: providers.data.length > 0, label: 'Add an AI provider', hint: 'Use an Anthropic, OpenAI or AWS Bedrock account.', to: '/providers' },
    { done: repositories.data.some((r) => r.settings.enabled && r.accessible), label: 'Turn on a repository', hint: 'New pull requests there get reviewed.', to: '/repositories' },
  ]
  const next = steps.findIndex((s) => !s.done)
  if (next === -1) return null

  return (
    <Card title="Finish setting up" className="mb-6">
      <ol className="-mx-2">
        {steps.map((step, i) => (
          <li key={step.label}>
            <Link to={step.to} className="flex items-center gap-3 rounded-md px-2 py-2 hover:bg-sunken">
              <span className={`flex size-6 shrink-0 items-center justify-center rounded-full border text-xs ${step.done ? 'border-transparent bg-ink text-surface' : 'border-line-strong text-muted'}`}>
                {step.done ? <Check className="size-3.5" aria-label="Done" /> : i + 1}
              </span>
              <span className="min-w-0 flex-1">
                <span className={step.done ? 'text-muted' : 'font-medium'}>{step.label}</span>
                {i === next && <span className="block text-muted">{step.hint}</span>}
              </span>
              {!step.done && <ChevronRight className="size-4 text-muted" aria-hidden />}
            </Link>
          </li>
        ))}
      </ol>
    </Card>
  )
}
