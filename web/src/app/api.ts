export const desktop = location.protocol === 'tauri:' || location.hostname === 'tauri.localhost'
const api = import.meta.env.VITE_MUSX_API_URL || (desktop ? 'http://127.0.0.1:8081' : '/api')

function guestToken() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('')
}

let currentToken = guestToken()
let expire: (() => void) | undefined

export function getToken() {
  return currentToken
}

export function connectAccount(token: string, onExpired: () => void) {
  currentToken = token
  expire = onExpired
  return () => {
    currentToken = guestToken()
    expire = undefined
  }
}

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly code?: string) {
    super(message)
  }
}

export async function request(path: string, signal?: AbortSignal, method = 'GET', body?: object,
  token: string | null = currentToken, keepalive = false) {
  const response = await fetch(api + path, {
    method, signal, body: JSON.stringify(body), keepalive,
    headers: {
      ...(token && { Authorization: `Bearer ${token}` }),
      'Content-Type': 'application/json',
    },
  })
  if (!response.ok) {
    // Запоздалый ответ после смены аккаунта не должен завершать новый сеанс.
    if (response.status === 401 && token === currentToken) expire?.()
    const problem = await response.json().catch(() => null)
    if (problem?.title) throw new ApiError(problem.title, response.status, problem.code)
    throw new Error('Сервер MusX недоступен')
  }
  return response
}
