import { useState } from 'react'
import type { ModelInfo } from '../lib/types'
import { Input } from './ui'

/** A searchable model list. Any id can also be typed, since catalogs do not list everything an account can call. */
export function ModelPicker({ models, value, onChange, disabled, placeholder, name = 'model-choice' }: {
  models: ModelInfo[] | undefined
  value: string
  onChange: (id: string) => void
  disabled?: boolean
  placeholder?: string
  /** Keeps the choices apart when a page has more than one picker. */
  name?: string
}) {
  const [search, setSearch] = useState('')
  const term = search.toLowerCase()
  const matches = models?.filter((m) => `${m.group} ${m.name} ${m.id}`.toLowerCase().includes(term)) ?? []
  const groups = Map.groupBy(matches, (m) => m.group)

  return (
    <div>
      <Input aria-label="Model id" className="font-mono text-[13px]" value={value} onChange={(e) => onChange(e.target.value)} disabled={disabled} placeholder={placeholder ?? 'Model id'} />
      {models && !disabled && (
        <div className="mt-2 rounded-md border border-line">
          <div className="border-b border-line p-2">
            <Input type="search" aria-label="Search models" placeholder={`Search ${models.length} models`} value={search} onChange={(e) => setSearch(e.target.value)} />
          </div>
          <div className="max-h-64 overflow-y-auto p-1">
            {matches.length === 0 && <p className="p-3 text-muted">No models match.</p>}
            {[...groups].map(([group, items]) => (
              <fieldset key={group}>
                <legend className="px-2 pt-2 pb-1 text-xs text-muted">{group}</legend>
                {items.map((m) => (
                  <label key={m.id} className="flex cursor-pointer items-start gap-2.5 rounded px-2 py-1.5 hover:bg-sunken has-checked:bg-sunken">
                    <input type="radio" name={name} className="mt-0.5 accent-ink" checked={value === m.id} onChange={() => onChange(m.id)} />
                    <span className="min-w-0">
                      <span className="block">{m.name}</span>
                      {m.name !== m.id && <span className="block font-mono text-xs break-all text-muted">{m.id}</span>}
                    </span>
                  </label>
                ))}
              </fieldset>
            ))}
          </div>
        </div>
      )}
    </div>
  )
}
