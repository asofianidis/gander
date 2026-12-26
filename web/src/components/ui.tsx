import { AlertCircle, Loader2, X } from 'lucide-react'
import { type ComponentProps, type ReactNode, useEffect, useId, useRef } from 'react'
import { Link } from 'react-router'

const cx = (...parts: (string | false | undefined)[]) => parts.filter(Boolean).join(' ')

const buttonStyles = {
  primary: 'bg-ink text-surface hover:opacity-85',
  secondary: 'border border-line-strong bg-surface hover:bg-sunken',
  ghost: 'hover:bg-sunken',
  danger: 'border border-line-strong bg-surface text-bad hover:bg-bad-wash',
}
const buttonBase =
  'inline-flex h-9 shrink-0 items-center justify-center gap-2 rounded-md px-3.5 font-medium whitespace-nowrap transition-[background-color,opacity] disabled:opacity-50'

type ButtonProps = ComponentProps<'button'> & { variant?: keyof typeof buttonStyles; pending?: boolean }

export function Button({ variant = 'secondary', pending, className, children, disabled, ...props }: ButtonProps) {
  return (
    <button type="button" className={cx(buttonBase, buttonStyles[variant], className)} disabled={disabled || pending} {...props}>
      {pending && <Loader2 className="size-4 animate-spin" aria-hidden />}
      {children}
    </button>
  )
}

export function ButtonLink({ variant = 'secondary', className, ...props }: ComponentProps<typeof Link> & { variant?: keyof typeof buttonStyles }) {
  return <Link className={cx(buttonBase, buttonStyles[variant], className as string)} {...props} />
}

export function PageHeader({ title, description, actions }: { title: ReactNode; description?: ReactNode; actions?: ReactNode }) {
  return (
    <header className="mb-6 flex flex-wrap items-start justify-between gap-4">
      <div className="min-w-0">
        <h1 className="text-xl font-semibold text-balance">{title}</h1>
        {description && <p className="mt-1 max-w-prose text-muted">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </header>
  )
}

export function Card({ title, description, actions, children, className }: {
  title?: ReactNode
  description?: ReactNode
  actions?: ReactNode
  children?: ReactNode
  className?: string
}) {
  return (
    <section className={cx('min-w-0 rounded-lg border border-line bg-surface p-5', className)}>
      {(title || actions) && (
        <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
          <div className="min-w-0">
            <h2 className="font-semibold">{title}</h2>
            {description && <p className="mt-0.5 max-w-prose text-muted">{description}</p>}
          </div>
          {actions}
        </div>
      )}
      {children}
    </section>
  )
}

const control =
  'w-full rounded-md border border-line-strong bg-surface px-3 text-ink placeholder:text-muted disabled:bg-sunken disabled:text-muted'

export const Input = ({ className, ...props }: ComponentProps<'input'>) => <input className={cx(control, 'h-9', className)} {...props} />
export const Select = ({ className, ...props }: ComponentProps<'select'>) => <select className={cx(control, 'h-9', className)} {...props} />
export const Textarea = ({ className, ...props }: ComponentProps<'textarea'>) => (
  <textarea className={cx(control, 'py-2 font-mono text-[13px] leading-relaxed', className)} {...props} />
)

export function Field({ label, hint, children }: { label: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <label className="block">
      <span className="mb-1.5 block font-medium">{label}</span>
      {children}
      {hint && <span className="mt-1.5 block text-muted">{hint}</span>}
    </label>
  )
}

export function Toggle({ label, hint, checked, onChange, disabled, hideLabel }: {
  label: string
  hint?: string
  checked: boolean
  onChange: (checked: boolean) => void
  disabled?: boolean
  hideLabel?: boolean
}) {
  return (
    <label className={cx('flex items-start gap-3', !disabled && 'cursor-pointer')}>
      <input type="checkbox" role="switch" className="peer sr-only" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <span
        aria-hidden
        className="mt-px h-5 w-9 shrink-0 rounded-full bg-line-strong p-0.5 transition-colors peer-checked:bg-ink peer-focus-visible:outline-2 peer-focus-visible:outline-offset-2 peer-focus-visible:outline-link peer-disabled:opacity-50 peer-checked:[&>span]:translate-x-4"
      >
        <span className="block size-4 rounded-full bg-surface transition-transform" />
      </span>
      <span className={hideLabel ? 'sr-only' : undefined}>
        <span className="font-medium">{label}</span>
        {hint && <span className="block text-muted">{hint}</span>}
      </span>
    </label>
  )
}

export function ErrorNote({ error }: { error: unknown }) {
  if (!error) return null
  return (
    <p role="alert" className="flex items-start gap-2 rounded-md bg-bad-wash px-3 py-2 text-bad">
      <AlertCircle className="mt-0.5 size-4 shrink-0" aria-hidden />
      <span className="min-w-0 break-words">{error instanceof Error ? error.message : String(error)}</span>
    </p>
  )
}

export function EmptyState({ title, children, action }: { title: string; children?: ReactNode; action?: ReactNode }) {
  return (
    <div className="flex flex-col items-center gap-2 px-6 py-12 text-center">
      <p className="font-semibold">{title}</p>
      {children && <p className="max-w-sm text-muted">{children}</p>}
      {action && <div className="mt-3">{action}</div>}
    </div>
  )
}

/** Shows loading and failure for a query, and its children once there is data. */
export function Loaded<T>({ query, children }: { query: { data?: T; error: unknown; refetch: () => unknown }; children: (data: T) => ReactNode }) {
  if (query.data !== undefined) return children(query.data)
  if (query.error)
    return (
      <div className="flex flex-col items-start gap-3">
        <ErrorNote error={query.error} />
        <Button onClick={() => query.refetch()}>Try again</Button>
      </div>
    )
  return (
    <div className="flex justify-center py-16 text-muted" role="status">
      <Loader2 className="size-5 animate-spin" aria-hidden />
      <span className="sr-only">Loading</span>
    </div>
  )
}

export function Dialog({ title, onClose, children }: { title: string; onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null)
  const id = useId()
  useEffect(() => ref.current?.showModal(), [])
  return (
    <dialog
      ref={ref}
      aria-labelledby={id}
      onClose={onClose}
      onClick={(e) => e.target === e.currentTarget && onClose()}
      className="m-auto w-full max-w-md rounded-lg border border-line bg-surface p-0 text-ink backdrop:bg-black/50"
    >
      <div className="p-5">
        <div className="mb-4 flex items-center justify-between">
          <h2 id={id} className="font-semibold">{title}</h2>
          <button type="button" onClick={onClose} aria-label="Close" className="-m-1.5 rounded-md p-1.5 text-muted hover:bg-sunken">
            <X className="size-4" aria-hidden />
          </button>
        </div>
        {children}
      </div>
    </dialog>
  )
}

export function Badge({ children, tone = 'neutral' }: { children: ReactNode; tone?: 'neutral' | 'bad' | 'good' }) {
  const tones = { neutral: 'text-muted', bad: 'text-bad', good: 'text-good' }
  return <span className={cx('inline-flex items-center gap-1 rounded border border-line px-1.5 py-px text-xs font-medium whitespace-nowrap', tones[tone])}>{children}</span>
}

export function Table({ head, children, className }: { head: ReactNode[]; children: ReactNode; className?: string }) {
  return (
    <div className={cx('overflow-x-auto', className)}>
      <table className="w-full border-collapse text-left [&_td]:border-t [&_td]:border-line [&_td]:py-2.5 [&_td]:pr-4 [&_td]:align-middle [&_th]:pr-4 [&_th]:pb-2 [&_th]:font-normal [&_th]:whitespace-nowrap [&_th]:text-muted">
        <thead>
          <tr>{head.map((h, i) => <th key={i} scope="col">{h}</th>)}</tr>
        </thead>
        <tbody className="tabular-nums">{children}</tbody>
      </table>
    </div>
  )
}
