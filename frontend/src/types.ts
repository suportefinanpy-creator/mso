export interface AuthSession {
  accessToken: string
  refreshToken: string
  expiresInSeconds: number
}

export interface RegisterResult {
  email: string
  verificationRequired: boolean
  emailSent: boolean
}

export interface AuthActionResult {
  message: string
}

export interface Profile {
  name: string
  email: string
  businessName: string
  plan: string
  billingCycle: string
  billingStatus: string
  billingPendingPlan: 'Plus' | 'Professional' | null
  billingCanRetry: boolean
  billingCurrentPeriodEnd: string | null
  billingCheckoutUrl: string | null
  emailConfirmed: boolean
  twoFactorEnabled: boolean
}

export interface Client {
  id: string
  name: string
  phone?: string | null
  email?: string | null
  notes?: string | null
  createdAt?: string
}

export interface Appointment {
  id: string
  clientId?: string | null
  title: string
  startsAt: string
  endsAt: string
  status: number | string
  notes?: string | null
}

export interface ChatResponse {
  reply: string
  history: unknown[]
}
