import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Button, EmptyState, Loaded, PageHeader } from '../components/ui'
import { queries } from '../lib/api'
import { formatAgo } from '../lib/format'

export function ActivityPage() {
  const [page, setPage] = useState(1)
  const audit = useQuery(queries.audit(page))
  return (
    <>
      <PageHeader title="Activity" description="What people changed in Gander over the last year. Changes made on GitHub are not listed." />
      <Loaded query={audit}>
        {({ items, total, pageSize }) => (
          <>
            <ul className="divide-y divide-line rounded-lg border border-line bg-surface">
              {items.length === 0 && <li><EmptyState title="Nothing yet" /></li>}
              {items.map((a) => (
                <li key={a.id} className="flex flex-wrap items-baseline justify-between gap-x-4 px-4 py-3">
                  <span className="min-w-0"><span className="block break-words">{a.what}</span><span className="block truncate text-muted">{a.who}</span></span>
                  <time dateTime={a.at} title={new Date(a.at).toLocaleString()} className="text-muted">{formatAgo(a.at)}</time>
                </li>
              ))}
            </ul>
            {total > pageSize && (
              <div className="mt-4 flex gap-2">
                <Button disabled={page === 1} onClick={() => setPage(page - 1)}>Newer</Button>
                <Button disabled={page * pageSize >= total} onClick={() => setPage(page + 1)}>Older</Button>
              </div>
            )}
          </>
        )}
      </Loaded>
    </>
  )
}
