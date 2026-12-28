import type { Repository } from './types'

/** The organization or person a repository belongs to. */
export const ownerOf = (repository: Pick<Repository, 'fullName'>) => repository.fullName.split('/')[0]

export const ownersOf = (repositories: Pick<Repository, 'fullName'>[]) =>
  [...new Set(repositories.map(ownerOf))].toSorted((a, b) => a.localeCompare(b))
