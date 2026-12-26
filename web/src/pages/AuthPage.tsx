import { useMutation, useQueryClient } from '@tanstack/react-query'
import type { ReactNode, SubmitEvent } from 'react'
import { useSearchParams } from 'react-router'
import { Logo } from '../components/Logo'
import { Button, ErrorNote, Field, Input } from '../components/ui'
import { api } from '../lib/api'

function useAuthForm(path: string) {
  const client = useQueryClient()
  const mutation = useMutation({
    mutationFn: (values: Record<string, FormDataEntryValue>) => api.post(path, values),
    onSuccess: () => client.invalidateQueries({ queryKey: ['auth'] }),
  })
  const onSubmit = (e: SubmitEvent<HTMLFormElement>) => {
    e.preventDefault()
    mutation.mutate(Object.fromEntries(new FormData(e.currentTarget)))
  }
  return { mutation, onSubmit }
}

function AuthLayout({ title, intro, children }: { title: string; intro?: string; children: ReactNode }) {
  return (
    <main className="mx-auto flex min-h-dvh max-w-sm flex-col justify-center px-4 py-10">
      <Logo />
      <h1 className="mt-8 text-xl font-semibold">{title}</h1>
      {intro && <p className="mt-1 text-muted">{intro}</p>}
      <div className="mt-6">{children}</div>
    </main>
  )
}

export function LoginPage({ singleSignOn, passwords }: { singleSignOn: string | null; passwords: boolean }) {
  const [params] = useSearchParams()
  const { mutation, onSubmit } = useAuthForm('/auth/login')
  return (
    <AuthLayout title="Sign in">
      {passwords ? (
        <form onSubmit={onSubmit} className="space-y-4">
          <Field label="Email"><Input name="email" type="email" autoComplete="username" required autoFocus /></Field>
          <Field label="Password"><Input name="password" type="password" autoComplete="current-password" required /></Field>
          <ErrorNote error={mutation.error ?? params.get('error')} />
          <Button type="submit" variant="primary" pending={mutation.isPending} className="w-full">Sign in</Button>
        </form>
      ) : (
        <ErrorNote error={params.get('error')} />
      )}
      {singleSignOn && (
        <a href="/api/auth/oidc" className="mt-4 flex h-9 items-center justify-center rounded-md border border-line-strong bg-surface font-medium hover:bg-sunken">
          Continue with {singleSignOn}
        </a>
      )}
    </AuthLayout>
  )
}

export function SetupPage({ tokenRequired }: { tokenRequired: boolean }) {
  const { mutation, onSubmit } = useAuthForm('/auth/setup')
  return (
    <AuthLayout title="Create the admin account" intro="This is the first start of this instance. You can add teammates later.">
      <form onSubmit={onSubmit} className="space-y-4">
        <Field label="Name"><Input name="name" autoComplete="name" required autoFocus /></Field>
        <Field label="Email"><Input name="email" type="email" autoComplete="username" required /></Field>
        <Field label="Password" hint="At least 10 characters.">
          <Input name="password" type="password" autoComplete="new-password" minLength={10} required />
        </Field>
        {tokenRequired && (
          <Field label="Setup token" hint="The value of GANDER_SETUPTOKEN on the server.">
            <Input name="setupToken" type="password" autoComplete="off" required />
          </Field>
        )}
        <ErrorNote error={mutation.error} />
        <Button type="submit" variant="primary" pending={mutation.isPending} className="w-full">Create account</Button>
      </form>
    </AuthLayout>
  )
}
