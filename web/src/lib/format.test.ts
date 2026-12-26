import { expect, test } from 'vitest'
import { change, formatAgo, formatCost, formatDay, formatDuration, formatNumber, helpfulRate } from './format'

test('costs distinguish unknown, free and tiny', () => {
  expect([null, 0, 0.004, 1.5, 12_345].map(formatCost)).toEqual(['–', '$0', '<$0.01', '$1.50', '$12.3K'])
})

test('durations never show 60 seconds', () => {
  expect([null, 59.4, 59.6, 125].map(formatDuration)).toEqual(['–', '59s', '1m 0s', '2m 5s'])
})

test('numbers go compact at ten thousand', () => {
  expect([1284, 12_900].map(formatNumber)).toEqual(['1,284', '12.9K'])
})

test('relative times', () => {
  const now = Date.parse('2026-12-25T12:00:00Z')
  expect(formatAgo('2026-12-25T11:59:40Z', now)).toBe('just now')
  expect(formatAgo('2026-12-25T09:00:00Z', now)).toBe('3h ago')
  expect(formatAgo('2026-12-20T12:00:00Z', now)).toBe('5d ago')
})

test('days do not shift with the time zone', () => {
  expect(formatDay('2026-12-01')).toBe('Dec 1')
})

test('ratios without a base are blank', () => {
  expect(change(5, 0)).toBeNull()
  expect(change(15, 10)).toBe(0.5)
  expect(helpfulRate(0, 0)).toBe('–')
  expect(helpfulRate(3, 1)).toBe('75%')
})
