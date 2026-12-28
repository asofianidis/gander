import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Trash2 } from 'lucide-react'
import { type SubmitEvent, useEffect, useRef, useState } from 'react'
import { useLocation } from 'react-router'
import { useSession } from '../components/session'
import { Badge, Button, ButtonLink, Card, Dialog, ErrorNote, Field, Input, Loaded, PageHeader, Select, Toggle } from '../components/ui'
import { api, queries } from '../lib/api'
import { formatCost } from '../lib/format'
import { ownerOf, ownersOf } from '../lib/owners'
import type { AlertSettings, ModelPrice, Role, Settings, User } from '../lib/types'

export function SettingsPage() {
  const { isAdmin } = useSession()
  const passwords = usePasswords()
  const settings = useQuery(queries.settings)
  const prices = useQuery(queries.prices)
  const alerts = useQuery(queries.alerts)
  return (
    <>
      <PageHeader title="Settings" actions={isAdmin && <ButtonLink to="/settings/activity">Activity</ButtonLink>} />
      <div className="max-w-3xl space-y-5">
        <Team />
        <Loaded query={settings}>{(s) => <Polling settings={s} />}</Loaded>
        <Loaded query={settings}>{(s) => <Budget settings={s} />}</Loaded>
        <Loaded query={alerts}>{(a) => <Alerts alerts={a} />}</Loaded>
        <Loaded query={prices}>{(p) => <Prices prices={p} />}</Loaded>
        <Loaded query={settings}>{(s) => <Retention settings={s} />}</Loaded>
        {passwords && <Password />}
      </div>
    </>
  )
}

/** False when people can only sign in through the provider. */
const usePasswords = () => useQuery(queries.auth).data?.passwords ?? true

const formValues = (e: SubmitEvent<HTMLFormElement>) => {
  e.preventDefault()
  return Object.fromEntries(new FormData(e.currentTarget))
}

function Team() {
  const { user: me, isAdmin } = useSession()
  const client = useQueryClient()
  const users = useQuery(queries.users)
  const passwords = usePasswords()
  const [adding, setAdding] = useState(false)
  const [editing, setEditing] = useState<User | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: ['users'] })
  const add = useMutation({ mutationFn: (body: object) => api.post('/users', body), onSuccess: () => { setAdding(false); return refresh() } })
  const remove = useMutation({ mutationFn: (id: number) => api.delete(`/users/${id}`), onSuccess: refresh })

  return (
    <Card title="Team" description="Admins can change everything. Members can look, and run reviews if you allow it." actions={isAdmin && !adding && <Button onClick={() => setAdding(true)}>Add person</Button>}>
      <ErrorNote error={remove.error} />
      <Loaded query={users}>
        {(items) => (
          <ul className="divide-y divide-line">
            {items.map((u) => (
              <li key={u.id} className="flex items-center gap-3 py-2.5">
                <span className="min-w-0 flex-1"><span className="block truncate font-medium">{u.name}</span><span className="block truncate text-muted">{u.email}</span></span>
                <Badge>{u.role === 'admin' ? 'Admin' : 'Member'}</Badge>
                {isAdmin && u.id !== me.id && <Button variant="ghost" aria-label={`Edit ${u.name}`} onClick={() => setEditing(u)}>Edit</Button>}
                {isAdmin && u.id !== me.id && (
                  <button type="button" aria-label={`Remove ${u.name}`} className="rounded-md p-2 text-muted hover:bg-sunken hover:text-bad" onClick={() => confirm(`Remove ${u.name}?`) && remove.mutate(u.id)}>
                    <Trash2 className="size-4" aria-hidden />
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
      </Loaded>
      {adding && (
        <form className="mt-4 space-y-4 border-t border-line pt-4" onSubmit={(e) => add.mutate(formValues(e))}>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Name"><Input name="name" required autoFocus /></Field>
            <Field label="Email"><Input name="email" type="email" required /></Field>
            {passwords && (
              <Field label="Password" hint="At least 10 characters. Share it with them, and they can change it here.">
                <Input name="password" type="password" autoComplete="new-password" minLength={10} required />
              </Field>
            )}
            <Field label="Role"><Select name="role" defaultValue="member"><option value="member">Member</option><option value="admin">Admin</option></Select></Field>
          </div>
          <ErrorNote error={add.error} />
          <div className="flex gap-2"><Button type="submit" variant="primary" pending={add.isPending}>Add person</Button><Button variant="ghost" onClick={() => setAdding(false)}>Cancel</Button></div>
        </form>
      )}
      {editing && <EditPerson user={editing} onClose={() => setEditing(null)} />}
    </Card>
  )
}

function EditPerson({ user, onClose }: { user: User; onClose: () => void }) {
  const client = useQueryClient()
  const repositories = useQuery(queries.repositories)
  const passwords = usePasswords()
  const [role, setRole] = useState<Role>(user.role)
  const [canReview, setCanReview] = useState(user.canReview)
  const [ids, setIds] = useState(user.repositoryIds)
  const save = useMutation({
    mutationFn: () => api.put(`/users/${user.id}`, { role, canReview, repositoryIds: role === 'admin' ? null : ids }),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ['users'] })
      onClose()
    },
  })
  const reset = useMutation({ mutationFn: (body: object) => api.post(`/users/${user.id}/password`, body) })
  const pick = (changed: number[], on: boolean) => setIds((current) => {
    const others = (current ?? []).filter((x) => !changed.includes(x))
    return on ? [...others, ...changed] : others
  })

  return (
    <Dialog title={user.name} onClose={onClose}>
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Field label="Role" hint="Changing it signs them out.">
          <Select value={role} onChange={(e) => setRole(e.target.value as Role)}><option value="member">Member</option><option value="admin">Admin</option></Select>
        </Field>
        {role === 'member' && (
          <>
            <Toggle label="Can run reviews" hint="Start and cancel reviews, and mark findings as fixed or dismissed." checked={canReview} onChange={setCanReview} />
            <Toggle label="Can see every repository" checked={ids === null} onChange={(all) => setIds(all ? null : [])} />
            {ids !== null && (
              <Loaded query={repositories}>
                {(all) => (
                  <fieldset className="max-h-48 space-y-1 overflow-y-auto rounded-md border border-line p-2">
                    <legend className="sr-only">Repositories they can see</legend>
                    {ownersOf(all).map((owner, _, owners) => {
                      const owned = all.filter((r) => ownerOf(r) === owner)
                      return (
                        <div key={owner} className="space-y-1">
                          {owners.length > 1 && (
                            <label className="flex cursor-pointer items-center gap-2 rounded px-1 py-0.5 font-medium hover:bg-sunken">
                              <input type="checkbox" className="accent-ink" checked={owned.every((r) => ids.includes(r.id))} onChange={(e) => pick(owned.map((r) => r.id), e.target.checked)} />
                              <span className="truncate">Everything in {owner} now</span>
                            </label>
                          )}
                          {owned.map((r) => (
                            <label key={r.id} className={`flex cursor-pointer items-center gap-2 rounded px-1 py-0.5 hover:bg-sunken ${owners.length > 1 ? 'ml-5' : ''}`}>
                              <input type="checkbox" className="accent-ink" checked={ids.includes(r.id)} onChange={(e) => pick([r.id], e.target.checked)} />
                              <span className="truncate">{r.fullName}</span>
                            </label>
                          ))}
                        </div>
                      )
                    })}
                  </fieldset>
                )}
              </Loaded>
            )}
          </>
        )}
        <ErrorNote error={save.error} />
        <Button type="submit" variant="primary" pending={save.isPending}>Save</Button>
      </form>
      {passwords && (
        <form className="mt-5 space-y-4 border-t border-line pt-5" onSubmit={(e) => { const form = e.currentTarget; reset.mutate(formValues(e), { onSuccess: () => form.reset() }) }}>
          <Field label="New password" hint="At least 10 characters. This signs them out, so share it with them."><Input name="password" type="password" autoComplete="new-password" minLength={10} required /></Field>
          <ErrorNote error={reset.error} />
          <div className="flex items-center gap-3"><Button type="submit" pending={reset.isPending}>Reset password</Button>{reset.isSuccess && <span role="status" className="text-good">Password reset.</span>}</div>
        </form>
      )}
    </Dialog>
  )
}

function Polling({ settings }: { settings: Settings }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const [form, setForm] = useState(settings)
  const save = useMutation({ mutationFn: () => api.put('/settings', { ...settings, pollingEnabled: form.pollingEnabled, pollIntervalMinutes: form.pollIntervalMinutes }), onSuccess: () => client.invalidateQueries({ queryKey: ['settings'] }) })
  const set = (patch: Partial<Settings>) => {
    save.reset()
    setForm({ ...form, ...patch })
  }
  return (
    <Card title="Checking for pull requests">
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Toggle label="Check on a schedule" hint="Needed when GitHub cannot reach this instance. Otherwise GitHub sends events as they happen, and Gander looks for missed ones every hour." checked={form.pollingEnabled} disabled={!isAdmin} onChange={(pollingEnabled) => set({ pollingEnabled })} />
        {form.pollingEnabled && (
          <Field label="Minutes between checks">
            <Input type="number" min={1} max={1440} required disabled={!isAdmin} className="!w-28" value={form.pollIntervalMinutes} onChange={(e) => set({ pollIntervalMinutes: e.target.valueAsNumber })} />
          </Field>
        )}
        <ErrorNote error={save.error} />
        {isAdmin && <Button type="submit" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save'}</Button>}
      </form>
    </Card>
  )
}

function Budget({ settings }: { settings: Settings }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const [limit, setLimit] = useState(settings.monthlyBudgetUsd?.toString() ?? '')
  const save = useMutation({
    mutationFn: () => api.put('/settings', { ...settings, monthlyBudgetUsd: limit === '' ? null : Number(limit) }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['settings'] }),
  })
  return (
    <Card title="Monthly budget" description={`Reviews stop when estimated spend reaches this amount, and start again on the first of the month (UTC). Spent so far this month: ${formatCost(settings.spentThisMonthUsd)}.`}>
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Field label="Limit in US dollars" hint="Leave empty for no limit. Models without a price below do not count towards it, and reviews already waiting for a reply can go slightly over.">
          <Input type="number" min={0.01} step="any" disabled={!isAdmin} className="!w-28" value={limit} onChange={(e) => { save.reset(); setLimit(e.target.value) }} />
        </Field>
        <ErrorNote error={save.error} />
        {isAdmin && <Button type="submit" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save'}</Button>}
      </form>
    </Card>
  )
}

function Alerts({ alerts }: { alerts: AlertSettings }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const [form, setForm] = useState(alerts)
  const [url, setUrl] = useState('')
  const refresh = () => client.invalidateQueries({ queryKey: ['alerts'] })
  const test = useMutation({ mutationFn: () => api.post('/alerts/test', {}), onSettled: refresh })
  const save = useMutation({ mutationFn: () => api.put('/alerts', { ...form, url }), onSuccess: () => { setUrl(''); return refresh() } })
  const set = (patch: Partial<AlertSettings>) => {
    save.reset()
    test.reset()
    setForm({ ...form, ...patch })
  }
  const saved = alerts.service !== null && form.service === alerts.service
  return (
    <Card title="Alerts" description="Post to a channel when something needs attention. Messages include repository names, pull request titles and finding titles.">
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); test.reset(); save.mutate() }}>
        <Field label="Send to">
          <Select disabled={!isAdmin} className="!w-48" value={form.service ?? ''} onChange={(e) => set({ service: (e.target.value || null) as AlertSettings['service'] })}>
            <option value="">Nowhere</option>
            <option value="slack">Slack</option>
            <option value="teams">Microsoft Teams</option>
          </Select>
        </Field>
        {form.service && (
          <>
            {isAdmin && (
              <Field
                label="Webhook address"
                hint={form.service === 'slack' ? 'Create an app at api.slack.com/apps and add an incoming webhook to it.' : 'In the Teams channel, open Workflows and add the one that posts to a channel when a webhook request is received.'}
              >
                <Input type="url" pattern="https://.*" title="An address that starts with https://" autoComplete="off" required={!saved} placeholder={saved ? 'Saved. Leave empty to keep it.' : 'https://'} value={url} onChange={(e) => { save.reset(); setUrl(e.target.value) }} />
              </Field>
            )}
            <Toggle label="Critical findings" checked={form.onCritical} disabled={!isAdmin} onChange={(onCritical) => set({ onCritical })} />
            <Toggle label="Failed reviews" hint="Sent once while the reason stays the same." checked={form.onFailure} disabled={!isAdmin} onChange={(onFailure) => set({ onFailure })} />
            <Toggle label="Budget" hint="At 80% and when it runs out." checked={form.onBudget} disabled={!isAdmin} onChange={(onBudget) => set({ onBudget })} />
          </>
        )}
        <ErrorNote error={save.error ?? test.error ?? (saved && alerts.error ? `The last message was not delivered. ${alerts.error}` : null)} />
        {isAdmin && (
          <div className="flex items-center gap-3">
            <Button type="submit" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save'}</Button>
            {saved && <Button variant="ghost" pending={test.isPending} onClick={() => test.mutate()}>Send a test</Button>}
            {test.isSuccess && <span role="status" className="text-good">Sent.</span>}
          </div>
        )}
      </form>
    </Card>
  )
}

function Prices({ prices }: { prices: ModelPrice[] }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const { hash } = useLocation()
  const ref = useRef<HTMLDivElement>(null)
  const [rows, setRows] = useState(prices)
  useEffect(() => {
    if (hash === '#prices') ref.current?.scrollIntoView()
  }, [hash])
  const save = useMutation({ mutationFn: () => api.put('/model-prices', rows), onSuccess: () => client.invalidateQueries({ queryKey: ['prices'] }) })
  const change = (next: ModelPrice[]) => {
    save.reset()
    setRows(next)
  }
  const patch = (index: number, value: Partial<ModelPrice>) => change(rows.map((r, i) => (i === index ? { ...r, ...value } : r)))

  return (
    <div ref={ref} className="scroll-mt-6">
      <Card title="Model prices" description="US dollars per million tokens, used to estimate spend on new reviews. Anthropic list prices are filled in. Add the models you use from other providers with the id shown on a review.">
        <form onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
          <div className="space-y-2">
            <div className="hidden grid-cols-[1fr_5.5rem_5.5rem_2rem] gap-2 text-muted sm:grid"><span>Model id</span><span>Input</span><span>Output</span></div>
            {rows.map((row, i) => (
              <div key={i} className="grid grid-cols-[1fr_1fr_2rem] items-center gap-2 max-sm:pb-3 sm:grid-cols-[1fr_5.5rem_5.5rem_2rem]">
                <Input aria-label="Model id" required disabled={!isAdmin} className="font-mono text-[13px] max-sm:col-span-3" value={row.model} onChange={(e) => patch(i, { model: e.target.value })} />
                <Input aria-label={`Input price for ${row.model}`} type="number" min={0} step="any" required disabled={!isAdmin} value={Number.isNaN(row.inputPerMillion) ? '' : row.inputPerMillion} onChange={(e) => patch(i, { inputPerMillion: e.target.valueAsNumber })} />
                <Input aria-label={`Output price for ${row.model}`} type="number" min={0} step="any" required disabled={!isAdmin} value={Number.isNaN(row.outputPerMillion) ? '' : row.outputPerMillion} onChange={(e) => patch(i, { outputPerMillion: e.target.valueAsNumber })} />
                {isAdmin && <button type="button" aria-label={`Remove ${row.model}`} className="rounded-md p-2 text-muted hover:bg-sunken hover:text-bad" onClick={() => change(rows.filter((_, j) => j !== i))}><Trash2 className="size-4" aria-hidden /></button>}
              </div>
            ))}
          </div>
          <div className="mt-3 empty:hidden"><ErrorNote error={save.error} /></div>
          {isAdmin && (
            <div className="mt-4 flex gap-2">
              <Button type="submit" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save prices'}</Button>
              <Button variant="ghost" onClick={() => change([...rows, { model: '', inputPerMillion: NaN, outputPerMillion: NaN }])}>Add model</Button>
            </div>
          )}
        </form>
      </Card>
    </div>
  )
}

function Retention({ settings }: { settings: Settings }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const [days, setDays] = useState(settings.retentionDays)
  const save = useMutation({ mutationFn: () => api.put('/settings', { ...settings, retentionDays: days }), onSuccess: () => client.invalidateQueries({ queryKey: ['settings'] }) })
  const options = [...new Set([30, 90, 180, 365, ...(settings.retentionDays ? [settings.retentionDays] : [])])].sort((a, b) => a - b)
  return (
    <Card title="Old reviews" description="Finding text and summaries can quote code. Removing them keeps the numbers on the dashboard, pull request titles, file paths and the comments on GitHub.">
      <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Field label="Remove the text of reviews" hint="Counted from the last review of the pull request. This cannot be undone, and applies within an hour of saving.">
          <Select disabled={!isAdmin} className="!w-48" value={days ?? ''} onChange={(e) => { save.reset(); setDays(e.target.value ? Number(e.target.value) : null) }}>
            <option value="">Never</option>
            {options.map((d) => <option key={d} value={d}>After {d} days</option>)}
          </Select>
        </Field>
        <ErrorNote error={save.error} />
        {isAdmin && <Button type="submit" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save'}</Button>}
      </form>
    </Card>
  )
}

function Password() {
  const save = useMutation({ mutationFn: (body: object) => api.post('/auth/password', body) })
  return (
    <Card title="Your password" description="Changing it signs you out everywhere else.">
      <form className="space-y-4" onSubmit={(e) => { const form = e.currentTarget; save.mutate(formValues(e), { onSuccess: () => form.reset() }) }}>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Current password"><Input name="currentPassword" type="password" autoComplete="current-password" required /></Field>
          <Field label="New password"><Input name="newPassword" type="password" autoComplete="new-password" minLength={10} required /></Field>
        </div>
        <ErrorNote error={save.error} />
        <div className="flex items-center gap-3"><Button type="submit" pending={save.isPending}>Change password</Button>{save.isSuccess && <span role="status" className="text-good">Password changed.</span>}</div>
      </form>
    </Card>
  )
}
