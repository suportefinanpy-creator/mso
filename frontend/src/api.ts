import type { Appointment, AuthActionResult, AuthSession, ChatResponse, Client, Profile, RegisterResult } from './types'

function asOrigin(value: string | undefined): string {
  if (!value) return ''
  return (value.startsWith('http') ? value : `https://${value}`).replace(/\/$/, '')
}

const API_ORIGIN = asOrigin(import.meta.env.VITE_API_URL)
const AI_API_ORIGIN = asOrigin(import.meta.env.VITE_AI_API_URL)
const SESSION_KEY = 'mso.session'
let refreshInProgress: Promise<AuthSession> | null = null

export class ApiError extends Error {
  readonly status: number

  constructor(message: string, status: number) {
    super(message)
    this.status = status
    this.name = 'ApiError'
  }
}

export function getSession(): AuthSession | null {
  try {
    const raw = sessionStorage.getItem(SESSION_KEY)
    if (!raw) return null

    const value: unknown = JSON.parse(raw)
    if (
      typeof value === 'object' &&
      value !== null &&
      'accessToken' in value &&
      'refreshToken' in value &&
      typeof value.accessToken === 'string' &&
      typeof value.refreshToken === 'string' &&
      'expiresInSeconds' in value &&
      typeof value.expiresInSeconds === 'number'
    ) {
      return value as AuthSession
    }
  } catch {
    sessionStorage.removeItem(SESSION_KEY)
  }

  return null
}

export function saveSession(session: AuthSession): void {
  sessionStorage.setItem(SESSION_KEY, JSON.stringify(session))
}

export function clearSession(): void {
  sessionStorage.removeItem(SESSION_KEY)
}

async function errorMessage(response: Response): Promise<string> {
  const text = await response.text()
  if (!text) return `A solicitação falhou (${response.status}).`

  try {
    const body: unknown = JSON.parse(text)
    if (typeof body === 'object' && body !== null) {
      const problem = body as Record<string, unknown>
      for (const key of ['detail', 'error', 'title']) {
        if (typeof problem[key] === 'string') return problem[key]
      }
    }
  } catch {
    return text
  }

  return text
}

async function send<T>(path: string, init: RequestInit = {}, token?: string): Promise<T> {
  const headers = new Headers(init.headers)
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json')

  const response = await fetch(`${API_ORIGIN}${path}`, { ...init, headers })
  if (!response.ok) throw new ApiError(await errorMessage(response), response.status)
  if (response.status === 204) return undefined as T
  return (await response.json()) as T
}

export async function apiRequest<T>(path: string, init: RequestInit = {}): Promise<T> {
  let session = getSession()
  let response = await authorizedSend(path, init, session?.accessToken)

  if (response.status === 401 && session) {
    const latestSession = getSession()
    if (latestSession && latestSession.accessToken !== session.accessToken) {
      session = latestSession
      response = await authorizedSend(path, init, session.accessToken)
    }
  }

  if (response.status === 401 && session?.refreshToken && path !== '/api/auth/refresh') {
    let refreshed: AuthSession
    try {
      refreshInProgress ??= send<AuthSession>('/api/auth/refresh', {
          method: 'POST',
          body: JSON.stringify({ refreshToken: session.refreshToken }),
        })
          .then((value) => {
            saveSession(value)
            return value
          })
          .finally(() => {
            refreshInProgress = null
          })
      refreshed = await refreshInProgress
    } catch {
      clearSession()
      throw new ApiError('Sua sessão expirou. Entre novamente.', 401)
    }
    session = refreshed
    response = await authorizedSend(path, init, session.accessToken)
  }

  if (!response.ok) throw new ApiError(await errorMessage(response), response.status)
  if (response.status === 204) return undefined as T
  return (await response.json()) as T
}

async function authorizedSend(path: string, init: RequestInit, token?: string): Promise<Response> {
  const headers = new Headers(init.headers)
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json')
  return fetch(resolveUrl(path), { ...init, headers })
}

function resolveUrl(path: string): string {
  if (/^https?:\/\//i.test(path)) return path
  return `${API_ORIGIN}${path}`
}

export const authApi = {
  login: (email: string, password: string, mfaCode?: string) =>
    send<AuthSession>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ email, password, mfaCode }),
    }),
  register: (input: {
    businessName: string
    name: string
    email: string
    password: string
    acceptTerms: boolean
  }) =>
    send<RegisterResult>('/api/auth/register', {
      method: 'POST',
      body: JSON.stringify(input),
    }),
  verifyEmail: (token: string) =>
    send<void>('/api/auth/verify-email', {
      method: 'POST',
      body: JSON.stringify({ token }),
    }),
  resendVerification: (email: string) =>
    send<AuthActionResult>('/api/auth/resend-verification', {
      method: 'POST',
      body: JSON.stringify({ email }),
    }),
  requestPasswordReset: (email: string) =>
    send<AuthActionResult>('/api/auth/forgot-password', {
      method: 'POST',
      body: JSON.stringify({ email }),
    }),
  resetPassword: (token: string, newPassword: string) =>
    send<void>('/api/auth/reset-password', {
      method: 'POST',
      body: JSON.stringify({ token, newPassword }),
    }),
}

export const accountApi = {
  profile: () => apiRequest<Profile>('/api/account/profile'),
  mfaEnroll: () =>
    apiRequest<{ secret: string; otpauthUri: string }>('/api/account/mfa/enroll', { method: 'POST' }),
  mfaConfirm: (code: string) =>
    apiRequest<void>('/api/account/mfa/confirm', {
      method: 'POST',
      body: JSON.stringify({ code }),
    }),
  mfaDisable: (password: string, code: string) =>
    apiRequest<void>('/api/account/mfa/disable', {
      method: 'POST',
      body: JSON.stringify({ password, code }),
    }),
  updateName: (name: string) =>
    apiRequest<void>('/api/account/profile', {
      method: 'PATCH',
      body: JSON.stringify({ name }),
    }),
  changePassword: (currentPassword: string, newPassword: string) =>
    apiRequest<void>('/api/account/change-password', {
      method: 'POST',
      body: JSON.stringify({ currentPassword, newPassword }),
    }),
  eraseData: () => apiRequest<void>('/api/account/data', { method: 'DELETE' }),
  deleteAccount: (password: string) =>
    apiRequest<void>('/api/account/delete', {
      method: 'POST',
      body: JSON.stringify({ password }),
    }),
}

export const billingApi = {
  createSubscription: (plan: 'Plus' | 'Professional', cycle: 'Monthly' | 'Annual') =>
    apiRequest<{ initPoint: string; status: string }>('/api/billing/subscription', {
      method: 'POST',
      body: JSON.stringify({ plan, cycle }),
    }),
  cancelSubscription: () => apiRequest<void>('/api/billing/cancel', { method: 'POST' }),
}

export const clientApi = {
  list: () => apiRequest<Client[]>('/api/clients/'),
  create: (client: Omit<Client, 'id' | 'createdAt'>) =>
    apiRequest<Client>('/api/clients/', { method: 'POST', body: JSON.stringify(client) }),
  update: (id: string, client: Omit<Client, 'id' | 'createdAt'>) =>
    apiRequest<Client>(`/api/clients/${id}`, { method: 'PUT', body: JSON.stringify(client) }),
  remove: (id: string) => apiRequest<void>(`/api/clients/${id}`, { method: 'DELETE' }),
}

export const appointmentApi = {
  list: () => apiRequest<Appointment[]>('/api/appointments/'),
  create: (appointment: Omit<Appointment, 'id' | 'status'>) =>
    apiRequest<Appointment>('/api/appointments/', {
      method: 'POST',
      body: JSON.stringify(appointment),
    }),
  update: (id: string, appointment: Omit<Appointment, 'id' | 'status'>) =>
    apiRequest<Appointment>(`/api/appointments/${id}`, {
      method: 'PUT',
      body: JSON.stringify(appointment),
    }),
  confirm: (id: string) => apiRequest<Appointment>(`/api/appointments/${id}/confirm`, { method: 'POST' }),
  remove: (id: string) => apiRequest<void>(`/api/appointments/${id}`, { method: 'DELETE' }),
}

export const chatApi = {
  send: (message: string, history: unknown[]) =>
    apiRequest<ChatResponse>(AI_API_ORIGIN ? `${AI_API_ORIGIN}/chat` : '/chat', {
      method: 'POST',
      body: JSON.stringify({ message, history }),
    }),
}
