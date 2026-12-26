import { type ReactNode, useState } from 'react'
import { Bar, BarChart, CartesianGrid, Rectangle, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { formatDay } from '../lib/format'
import { Card, Table } from './ui'

export interface Series<T> {
  key: keyof T & string
  label: string
  color: string
}

/** A chart card that can switch to the same numbers as a table. */
function ChartCard({ title, legend, table, children }: { title: string; legend?: ReactNode; table: ReactNode; children: ReactNode }) {
  const [asTable, setAsTable] = useState(false)
  return (
    <Card
      title={title}
      actions={
        <button type="button" onClick={() => setAsTable(!asTable)} className="text-muted underline-offset-2 hover:text-ink hover:underline">
          {asTable ? 'Show chart' : 'Show table'}
        </button>
      }
    >
      {asTable ? <div className="max-h-64 overflow-y-auto">{table}</div> : <>{legend}{children}</>}
    </Card>
  )
}

export function DailyBars<T extends { date: string }>({ title, data, series, format }: {
  title: string
  data: T[]
  series: Series<T>[]
  format: (n: number) => string
}) {
  const value = (row: T, key: string) => row[key as keyof T] as number
  return (
    <ChartCard
      title={title}
      legend={
        series.length > 1 && (
          <ul className="mb-3 flex flex-wrap gap-x-4 gap-y-1 text-muted">
            {series.map((s) => (
              <li key={s.key} className="flex items-center gap-1.5">
                <span className="size-2.5 rounded-sm" style={{ background: s.color }} aria-hidden />
                {s.label}
              </li>
            ))}
          </ul>
        )
      }
      table={
        <Table head={['Day', ...series.map((s) => s.label)]}>
          {data.toReversed().map((row) => (
            <tr key={row.date}>
              <td>{formatDay(row.date)}</td>
              {series.map((s) => <td key={s.key}>{format(value(row, s.key))}</td>)}
            </tr>
          ))}
        </Table>
      }
    >
      <div className="h-56">
        <ResponsiveContainer width="100%" height="100%">
          <BarChart data={data} margin={{ top: 4, right: 0, bottom: 0, left: 0 }} barCategoryGap={2}>
            <CartesianGrid vertical={false} stroke="var(--line)" />
            <XAxis dataKey="date" tickFormatter={formatDay} tick={{ fill: 'var(--muted)', fontSize: 12 }} tickLine={false} axisLine={{ stroke: 'var(--line-strong)' }} minTickGap={32} />
            <YAxis width={44} tickFormatter={format} allowDecimals={title.includes('Spend')} tick={{ fill: 'var(--muted)', fontSize: 12 }} tickLine={false} axisLine={false} />
            <Tooltip
              isAnimationActive={false}
              cursor={{ fill: 'var(--sunken)' }}
              content={({ active, payload, label }) =>
                active && payload?.length ? (
                  <div className="rounded-md border border-line bg-surface px-3 py-2 shadow-lg">
                    <p className="mb-1 text-muted">{formatDay(String(label))}</p>
                    {series.map((s) => (
                      <p key={s.key} className="flex items-center gap-2">
                        <span className="h-0.5 w-3" style={{ background: s.color }} aria-hidden />
                        <span className="font-semibold">{format(value(payload[0].payload as T, s.key))}</span>
                        <span className="text-muted">{s.label}</span>
                      </p>
                    ))}
                  </div>
                ) : null
              }
            />
            {series.map((s, index) => (
              <Bar
                key={s.key}
                dataKey={(row: T) => row[s.key]}
                stackId="day"
                maxBarSize={24}
                isAnimationActive={false}
                shape={(props: unknown) => <Segment {...(props as SegmentProps<T>)} fill={s.color} above={series.slice(index + 1).map((x) => x.key)} />}
              />
            ))}
          </BarChart>
        </ResponsiveContainer>
      </div>
    </ChartCard>
  )
}

interface SegmentProps<T> {
  x: number
  y: number
  width: number
  height: number
  payload: T
}

/** Rounds only the top of a stack, and leaves a 2px gap between the segments inside it. */
function Segment<T>({ x, y, width, height, payload, fill, above }: SegmentProps<T> & { fill: string; above: (keyof T)[] }) {
  if (!height) return null
  const isTop = above.every((key) => !payload[key])
  const gap = isTop || height <= 3 ? 0 : 2
  const radius = isTop ? Math.min(4, height, width / 2) : 0
  return <Rectangle x={x} y={y + gap} width={width} height={height - gap} fill={fill} radius={[radius, radius, 0, 0]} />
}

/** Ranked horizontal bars. Every value is labeled, so it needs no axis, tooltip or table. */
export function RankedBars({ title, rows }: { title: string; rows: { label: string; value: number }[] }) {
  const max = Math.max(...rows.map((r) => r.value), 1)
  return (
    <Card title={title}>
      {rows.length === 0 ? (
        <p className="text-muted">Nothing found in this period.</p>
      ) : (
        <dl className="grid grid-cols-[auto_1fr] items-center gap-x-4 gap-y-3">
          {rows.map((row) => (
            <div key={row.label} className="contents">
              <dt className="text-muted">{row.label}</dt>
              <dd className="flex items-center gap-2">
                <span className="h-4 min-w-0.5 rounded-r bg-series" style={{ width: `calc((100% - 3rem) * ${row.value / max})` }} aria-hidden />
                <span className="tabular-nums">{row.value}</span>
              </dd>
            </div>
          ))}
        </dl>
      )}
    </Card>
  )
}
