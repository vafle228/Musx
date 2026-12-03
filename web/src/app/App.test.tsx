import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, test } from 'vitest'
import { App } from './App'

afterEach(cleanup)

test('explains why wave playback is unavailable', () => {
  render(<App />)
  fireEvent.click(screen.getByRole('button', { name: 'Своя волна' }))
  expect(screen.getByRole('status').textContent).toMatch(/после подключения музыкального источника/)
})

test('accepts a manual track query and clears old feedback when the query changes', () => {
  render(<App />)
  const input = screen.getByRole('searchbox', { name: 'Трек или микс' })
  const search = screen.getByRole<HTMLButtonElement>('button', { name: 'Найти' })
  expect(search.disabled).toBe(true)
  fireEvent.change(input, { target: { value: '  Ночной микс  ' } })
  fireEvent.click(search)
  expect(screen.getByText(/Поиск «Ночной микс»/).textContent).toMatch(/после подключения YouTube/)
  fireEvent.change(input, { target: { value: '  ' } })
  expect(search.disabled).toBe(true)
  expect(screen.queryByText(/Поиск «Ночной микс»/)).toBeNull()
})
