import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type SubmitEvent, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useSession } from '../components/session'
import { Badge, Button, ButtonLink, Card, ErrorNote, Field, Input, Loaded, PageHeader, Select, Textarea } from '../components/ui'
import { api, queries } from '../lib/api'
import { plural } from '../lib/format'
import type { GitHubStatus } from '../lib/types'

export function GitHubPage() {
  const [params] = useSearchParams()
  const github = useQuery(queries.github)
  return (
    <>
      <PageHeader title="GitHub" />
      <div className="max-w-2xl space-y-5">
        <ErrorNote error={params.get('error')} />
        <Loaded query={github}>{(status) => (status.app ? <Connected status={status} /> : <Connect />)}</Loaded>
      </div>
    </>
  )
}

function Connect() {
  const { isAdmin } = useSession()
  const [owner, setOwner] = useState('personal')
  const [manual, setManual] = useState(false)
  const create = useMutation({
    mutationFn: (body: { publicUrl: string; organization: string | null }) => api.post<{ action: string; manifest: object }>('/github/manifest', body),
    onSuccess: ({ action, manifest }) => {
      // GitHub only accepts the manifest as a form post from the browser.
      const form = document.createElement('form')
      form.method = 'post'
      form.action = action
      const input = document.createElement('input')
      input.type = 'hidden'
      input.name = 'manifest'
      input.value = JSON.stringify(manifest)
      form.append(input)
      document.body.append(form)
      form.submit()
    },
  })
  const onSubmit = (e: SubmitEvent<HTMLFormElement>) => {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    create.mutate({ publicUrl: String(form.get('publicUrl')), organization: owner === 'organization' ? String(form.get('organization')) : null })
  }

  if (!isAdmin) return <Card title="Not connected"><p className="text-muted">Ask an admin to connect GitHub.</p></Card>
  return (
    <>
      <Card title="Connect GitHub" description="This creates a private GitHub App that you own. It can read code, comment on pull requests and report checks, only in the repositories you choose.">
        <form onSubmit={onSubmit} className="space-y-5">
          <Field label="Where should the app live?">
            <Select value={owner} onChange={(e) => setOwner(e.target.value)}>
              <option value="personal">My personal account</option>
              <option value="organization">An organization</option>
            </Select>
          </Field>
          {owner === 'organization' && <Field label="Organization name" hint="As it appears in github.com/name. You need to be an owner."><Input name="organization" required /></Field>}
          <Field label="URL of this instance" hint="GitHub sends pull request events here. If GitHub cannot reach it, such as on localhost or a private network, Gander checks for new pull requests every few minutes instead.">
            <Input name="publicUrl" type="url" required defaultValue={window.location.origin} />
          </Field>
          <ErrorNote error={create.error} />
          <Button type="submit" variant="primary" pending={create.isPending || create.isSuccess}>Continue on GitHub</Button>
        </form>
      </Card>
      {manual ? <ManualForm /> : <Button variant="ghost" onClick={() => setManual(true)}>Use an app I already created</Button>}
    </>
  )
}

function ManualForm() {
  const client = useQueryClient()
  const connect = useMutation({
    mutationFn: (body: object) => api.post('/github/app', body),
    onSettled: () => Promise.all([client.invalidateQueries({ queryKey: ['github'] }), client.invalidateQueries({ queryKey: ['repositories'] })]),
  })
  const onSubmit = (e: SubmitEvent<HTMLFormElement>) => {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    connect.mutate({ appId: Number(form.get('appId')), privateKey: form.get('privateKey'), webhookSecret: form.get('webhookSecret') || null })
  }
  return (
    <Card title="Use an existing app" description={`Give it read access to contents and issues, and write access to pull requests and checks. For instant reviews, point its webhook at ${window.location.origin}/api/webhooks/github and subscribe to pull request, pull request review comment, issue comment and repository events.`}>
      <form onSubmit={onSubmit} className="space-y-5">
        <Field label="App ID"><Input name="appId" type="number" required /></Field>
        <Field label="Private key"><Textarea name="privateKey" rows={5} required placeholder="-----BEGIN RSA PRIVATE KEY-----" /></Field>
        <Field label="Webhook secret" hint="Leave blank if the app has no webhook, then turn on polling in Settings."><Input name="webhookSecret" type="password" autoComplete="off" /></Field>
        <ErrorNote error={connect.error} />
        <Button type="submit" variant="primary" pending={connect.isPending}>Connect</Button>
      </form>
    </Card>
  )
}

function Connected({ status }: { status: GitHubStatus }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const app = status.app!
  const missing = [...new Set(status.installations.flatMap((i) => i.missingAccess.split('\n').filter(Boolean)))]
  const disconnect = useMutation({ mutationFn: () => api.delete('/github/app'), onSuccess: () => client.invalidateQueries() })
  return (
    <>
      <Card
        title={app.name}
        description={`Owned by ${app.ownerLogin}. ${app.webhookActive ? 'GitHub notifies this instance about new pull requests.' : 'This instance checks for new pull requests on a schedule.'}`}
        actions={<a href={app.htmlUrl} target="_blank" rel="noreferrer" className="text-link hover:underline">View app</a>}
      >
        <ErrorNote error={disconnect.error} />
        {isAdmin && (
          <Button variant="danger" pending={disconnect.isPending} onClick={() => confirm('Disconnect GitHub? Reviews stop, and your settings and history are kept. The app itself stays on GitHub until you delete it there.') && disconnect.mutate()}>
            Disconnect
          </Button>
        )}
      </Card>
      {missing.length > 0 && (
        <Card title="Update the app's access" description="This app was created before some features existed. Reviews work without this, but those features stay off.">
          <ol className="list-decimal space-y-1.5 pl-5">
            <li>Open the app's settings on GitHub and go to Permissions &amp; events.</li>
            <li>Turn on {missing.map((m, i) => <span key={m}>{i > 0 && ' and '}<strong className="font-medium">{m}</strong></span>)}, then save.</li>
            <li>Accept the change where the app is installed. GitHub also emails the owners about it.</li>
            <li>Come back and press Sync on the <Link to="/repositories" className="text-link hover:underline">repositories page</Link>.</li>
          </ol>
        </Card>
      )}
      <Card
        title="Installed on"
        actions={isAdmin && <a href={app.installUrl} className="inline-flex h-9 items-center rounded-md bg-ink px-3.5 font-medium text-surface hover:opacity-85">{status.installations.length ? 'Change access' : 'Install the app'}</a>}
      >
        {status.installations.length === 0 ? (
          <p className="text-muted">Install the app to choose which repositories it can see.</p>
        ) : (
          <>
            <ul className="divide-y divide-line">
              {status.installations.map((i) => (
                <li key={i.id} className="flex items-center gap-3 py-3 first:pt-0">
                  {i.avatarUrl && <img src={i.avatarUrl} alt="" className="size-8 rounded-md" />}
                  <span className="flex-1"><span className="block font-medium">{i.accountLogin}</span><span className="text-muted">{plural(i.repositoryCount, 'repo')}</span></span>
                  {i.suspended && <Badge tone="bad">Suspended</Badge>}
                </li>
              ))}
            </ul>
            <ButtonLink to="/repositories" className="mt-3">Choose repositories to review</ButtonLink>
          </>
        )}
      </Card>
    </>
  )
}
