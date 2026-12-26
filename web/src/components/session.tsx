import { createContext, use } from 'react'
import type { User } from '../lib/types'

export const SessionContext = createContext<User | null>(null)

export function useSession() {
  const user = use(SessionContext)
  if (!user) throw new Error('useSession needs a signed-in user')
  return { user, isAdmin: user.role === 'admin', canReview: user.canReview }
}
