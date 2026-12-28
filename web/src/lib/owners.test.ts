import { expect, test } from 'vitest'
import { ownersOf } from './owners'

test('each owner is listed once, in order', () => {
  expect(ownersOf([{ fullName: 'globex/api' }, { fullName: 'acme/web' }, { fullName: 'globex/web' }])).toEqual(['acme', 'globex'])
  expect(ownersOf([])).toEqual([])
})
