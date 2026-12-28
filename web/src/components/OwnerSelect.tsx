import { ownersOf } from '../lib/owners'
import type { Repository } from '../lib/types'
import { Select } from './ui'

/** Narrows a page down to one organization. Hidden when there is nothing to choose between. */
export function OwnerSelect({ repositories, value, onChange }: { repositories: Repository[] | undefined; value: string; onChange: (owner: string) => void }) {
  const owners = ownersOf(repositories ?? [])
  if (owners.length < 2 && !value) return null
  return (
    <Select aria-label="Organization" className="!w-auto max-w-56" value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">All organizations</option>
      {owners.map((o) => <option key={o} value={o}>{o}</option>)}
    </Select>
  )
}
