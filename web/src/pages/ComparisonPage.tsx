import { useQuery } from '@tanstack/react-query'
import { ExternalLink } from 'lucide-react'
import { useParams } from 'react-router'
import { Prose } from '../components/Prose'
import { ReviewBadges, SeverityMark } from '../components/review'
import { Badge, Card, ErrorNote, Loaded, PageHeader, Table } from '../components/ui'
import { queries } from '../lib/api'
import { isUnfinished, totals } from '../lib/compare'
import { formatAgo, formatCost, formatDuration, plural } from '../lib/format'
import type { ComparedReview, ComparisonDetail } from '../lib/types'

export function ComparisonPage() {
  const query = useQuery(queries.comparison(Number(useParams().id)))
  return <Loaded query={query}>{(c) => <Detail comparison={c} />}</Loaded>
}

function Detail({ comparison: c }: { comparison: ComparisonDetail }) {
  const sides = [{ key: 'A', setup: c.a, totals: totals(c, 'a') }, { key: 'B', setup: c.b, totals: totals(c, 'b') }]
  const waiting = c.pulls.flatMap((p) => [p.a, p.b]).filter(isUnfinished).length
  return (
    <>
      <PageHeader title="Comparison" description={`${c.repository}, ${plural(c.pulls.length, 'pull request')}, ${formatAgo(c.createdAt)}`} />
      <div className="space-y-5">
        <Card title="Totals" description={waiting > 0 ? `${plural(waiting, 'review')} to go. This page updates by itself.` : 'More findings are not always better. Read what only one side found before you decide.'}>
          <Table head={['', 'Prompt', 'Model', 'Findings', 'Only here', 'Avg time', 'Spend']}>
            {sides.map(({ key, setup, totals: t }) => (
              <tr key={key}>
                <td className="font-semibold">{key}</td>
                <td>{setup.prompt ?? 'Deleted prompt'}{setup.promptVersion !== null && <span className="text-muted"> v{setup.promptVersion}</span>}</td>
                <td className="break-all">{setup.model}</td>
                <td>{t.findings}{t.failed > 0 && <span className="text-bad"> ({t.failed} failed)</span>}</td>
                <td>{t.onlyHere}</td>
                <td className="whitespace-nowrap">{formatDuration(t.averageSeconds)}</td>
                <td>{formatCost(t.costUsd)}</td>
              </tr>
            ))}
          </Table>
        </Card>
        {c.pulls.map((p) => (
          <Card
            key={p.prNumber}
            title={`#${p.prNumber} ${p.prTitle}`}
            actions={<a href={p.prUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 text-link hover:underline">View on GitHub <ExternalLink className="size-3" aria-hidden /></a>}
          >
            <div className="grid gap-6 md:grid-cols-2">
              <Column title="A" review={p.a} />
              <Column title="B" review={p.b} />
            </div>
          </Card>
        ))}
      </div>
    </>
  )
}

function Column({ title, review }: { title: string; review: ComparedReview }) {
  return (
    <section className="min-w-0" aria-label={title}>
      <h3 className="mb-3 flex items-center gap-2 font-semibold">{title}{review.status !== 'completed' && <ReviewBadges review={{ status: review.status, dryRun: false }} />}</h3>
      <ErrorNote error={review.error} />
      {review.status === 'completed' && review.findings.length === 0 && <p className="text-muted">No findings</p>}
      <ul className="space-y-2">
        {review.findings.map((f, i) => (
          <li key={i}>
            <details className="rounded-md border border-line px-3 py-2">
              <summary className="cursor-pointer">
                <SeverityMark severity={f.severity} /> <span className="font-medium">{f.title}</span> {!f.shared && <Badge>Only {title}</Badge>}
                <code className="block font-mono text-xs break-all text-muted">{f.path}{f.line !== null && `:${f.line}`}</code>
              </summary>
              <div className="mt-2 border-t border-line pt-2"><Prose>{f.body}</Prose></div>
            </details>
          </li>
        ))}
      </ul>
    </section>
  )
}
