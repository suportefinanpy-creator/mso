import { useEffect, useMemo, useState, type FormEvent, type InputHTMLAttributes, type ReactNode } from 'react'
import { accountApi, ApiError, apiRequest, appointmentApi, authApi, billingApi, chatApi, clearSession, clientApi, getSession, saveSession } from './api'
import { Icon, type IconName } from './icons'
import type { Appointment, AuthSession, Client, Profile } from './types'
import './App.css'

type Page = 'overview' | 'agenda' | 'clients' | 'assistant' | 'settings'
type ClientInput = Omit<Client, 'id' | 'createdAt'>
type AppointmentInput = Omit<Appointment, 'id' | 'status'>

const pageInfo: Record<Page, { title: string; description: string }> = {
  overview: { title: 'Visão geral', description: 'Um olhar simples sobre o seu negócio.' },
  agenda: { title: 'Agenda', description: 'Seus compromissos, organizados em um só lugar.' },
  clients: { title: 'Clientes', description: 'Cuide dos relacionamentos que fazem seu negócio crescer.' },
  assistant: { title: 'Assistente MSO', description: 'Uma ajuda inteligente para organizar sua rotina.' },
  settings: { title: 'Minha conta', description: 'Gerencie seus dados e preferências.' },
}

const navigation: { page: Page; label: string; icon: IconName }[] = [
  { page: 'overview', label: 'Visão geral', icon: 'dashboard' },
  { page: 'agenda', label: 'Agenda', icon: 'calendar' },
  { page: 'clients', label: 'Clientes', icon: 'clients' },
  { page: 'assistant', label: 'Assistente IA', icon: 'assistant' },
]

function initials(name: string): string {
  return name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase() ?? '')
    .join('')
}

function formatDate(date: Date, options: Intl.DateTimeFormatOptions): string {
  return new Intl.DateTimeFormat('pt-BR', options).format(date)
}

function localDateTimeValue(date: Date): string {
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000)
  return local.toISOString().slice(0, 16)
}

function statusLabel(status: Appointment['status']): string {
  if (status === 1 || status === 'Confirmed') return 'Confirmado'
  if (status === 2 || status === 'Cancelled') return 'Cancelado'
  return 'Pendente'
}

function showApiError(error: unknown): string {
  if (error instanceof Error) return error.message
  return 'Não foi possível concluir a solicitação. Tente novamente.'
}

function useCurrentTime(): Date {
  const [timestamp, setTimestamp] = useState(() => Date.now())

  useEffect(() => {
    const timer = window.setInterval(() => setTimestamp(Date.now()), 60_000)
    return () => window.clearInterval(timer)
  }, [])

  return new Date(timestamp)
}

function App() {
  const [session, setSession] = useState<AuthSession | null>(() => getSession())
  const [billingReturned] = useState(
    () => new URL(window.location.href).searchParams.get('billing') === 'return',
  )
  const now = useCurrentTime()
  const [page, setPage] = useState<Page>(() => billingReturned ? 'settings' : 'overview')
  const [profile, setProfile] = useState<Profile | null>(null)
  const [clients, setClients] = useState<Client[]>([])
  const [appointments, setAppointments] = useState<Appointment[]>([])
  const [loading, setLoading] = useState(Boolean(getSession()))
  const [error, setError] = useState('')
  const [authNotice, setAuthNotice] = useState('')
  const [toast, setToast] = useState(
    () => billingReturned
      ? 'Retorno do Mercado Pago recebido. A confirmação da assinatura pode levar alguns instantes.'
      : '',
  )
  const [darkMode, setDarkMode] = useState(() => localStorage.getItem('mso.contrast') === 'dark')
  const [mobileNavOpen, setMobileNavOpen] = useState(false)
  const [clientSearch, setClientSearch] = useState('')
  const [clientDialog, setClientDialog] = useState<Client | 'new' | null>(null)
  const [appointmentDialog, setAppointmentDialog] = useState<Appointment | 'new' | null>(null)
  const [chatHistory, setChatHistory] = useState<unknown[]>([])
  const [chatMessages, setChatMessages] = useState<{ role: 'assistant' | 'user'; content: string }[]>([
    { role: 'assistant', content: 'Olá! Quando estiver pronto, posso ajudar a organizar sua agenda e seus clientes.' },
  ])
  const [chatBusy, setChatBusy] = useState(false)

  useEffect(() => {
    if (!billingReturned) return
    const url = new URL(window.location.href)
    url.searchParams.delete('billing')
    window.history.replaceState({}, '', `${url.pathname}${url.search}${url.hash}`)
  }, [billingReturned])

  useEffect(() => {
    document.documentElement.dataset.theme = darkMode ? 'contrast' : 'light'
    localStorage.setItem('mso.contrast', darkMode ? 'dark' : 'light')
  }, [darkMode])

  useEffect(() => {
    if (!session) return

    let active = true
    Promise.all([accountApi.profile(), clientApi.list(), appointmentApi.list()])
      .then(([nextProfile, nextClients, nextAppointments]) => {
        if (!active) return
        setProfile(nextProfile)
        setClients(nextClients)
        setAppointments(nextAppointments)
      })
      .catch((reason: unknown) => {
        if (!active) return
        setError(showApiError(reason))
        if (reason instanceof ApiError && reason.status === 401) {
          clearSession()
          setSession(null)
        }
      })
      .finally(() => {
        if (active) setLoading(false)
      })

    return () => {
      active = false
    }
  }, [session])

  useEffect(() => {
    if (!toast) return
    const timeout = window.setTimeout(() => setToast(''), 3200)
    return () => window.clearTimeout(timeout)
  }, [toast])

  const upcomingAppointments = useMemo(
    () =>
      [...appointments]
        .filter((appointment) => statusLabel(appointment.status) !== 'Cancelado')
        .sort((a, b) => new Date(a.startsAt).getTime() - new Date(b.startsAt).getTime()),
    [appointments],
  )

  const filteredClients = useMemo(() => {
    const term = clientSearch.trim().toLocaleLowerCase('pt-BR')
    if (!term) return clients
    return clients.filter((client) =>
      [client.name, client.email, client.phone].some((value) => value?.toLocaleLowerCase('pt-BR').includes(term)),
    )
  }, [clientSearch, clients])

  async function reloadData() {
    const [nextProfile, nextClients, nextAppointments] = await Promise.all([
      accountApi.profile(),
      clientApi.list(),
      appointmentApi.list(),
    ])
    setProfile(nextProfile)
    setClients(nextClients)
    setAppointments(nextAppointments)
  }

  async function completeSignIn(nextSession: AuthSession) {
    saveSession(nextSession)
    setSession(nextSession)
    setProfile(null)
    setClients([])
    setAppointments([])
    setLoading(true)
    setPage('overview')
    setError('')
    setAuthNotice('')
  }

  function signOut(notice = '') {
    clearSession()
    setSession(null)
    setProfile(null)
    setClients([])
    setAppointments([])
    setLoading(false)
    setPage('overview')
    setError('')
    setAuthNotice(notice)
    setChatHistory([])
    setChatMessages([{ role: 'assistant', content: 'Olá! Quando estiver pronto, posso ajudar a organizar sua agenda e seus clientes.' }])
  }

  async function saveClient(input: ClientInput, current?: Client) {
    try {
      if (current) await clientApi.update(current.id, input)
      else await clientApi.create(input)
      await reloadData()
      setClientDialog(null)
      setToast(current ? 'Cliente atualizado.' : 'Cliente cadastrado.')
    } catch (reason) {
      throw new Error(showApiError(reason))
    }
  }

  async function deleteClient(client: Client) {
    if (!window.confirm(`Excluir o cadastro de ${client.name}? Esta ação não pode ser desfeita.`)) return
    try {
      await clientApi.remove(client.id)
      setClients((current) => current.filter((item) => item.id !== client.id))
      setToast('Cliente excluído.')
    } catch (reason) {
      setError(showApiError(reason))
    }
  }

  async function saveAppointment(input: AppointmentInput, current?: Appointment) {
    try {
      if (current) await appointmentApi.update(current.id, input)
      else await appointmentApi.create(input)
      await reloadData()
      setAppointmentDialog(null)
      setToast(current ? 'Compromisso atualizado.' : 'Compromisso agendado.')
    } catch (reason) {
      throw new Error(showApiError(reason))
    }
  }

  async function confirmAppointment(appointment: Appointment) {
    try {
      await appointmentApi.confirm(appointment.id)
      await reloadData()
      setToast('Horário confirmado.')
    } catch (reason) {
      setError(showApiError(reason))
    }
  }

  async function deleteAppointment(appointment: Appointment) {
    if (!window.confirm(`Excluir o compromisso “${appointment.title}”? Esta ação não pode ser desfeita.`)) return
    try {
      await appointmentApi.remove(appointment.id)
      setAppointments((current) => current.filter((item) => item.id !== appointment.id))
      setToast('Compromisso excluído.')
    } catch (reason) {
      setError(showApiError(reason))
    }
  }

  async function updateProfileName(name: string) {
    await accountApi.updateName(name)
    await reloadData()
    setToast('Seu nome foi atualizado.')
  }

  async function changePassword(currentPassword: string, newPassword: string) {
    await accountApi.changePassword(currentPassword, newPassword)
    signOut('Senha alterada. Entre novamente com a nova senha.')
  }

  async function eraseAccountData() {
    await accountApi.eraseData()
    await reloadData()
    setToast('Os dados do negócio foram apagados.')
  }

  async function deleteAccount(password: string) {
    await accountApi.deleteAccount(password)
    signOut('Conta excluída com sucesso.')
  }

  async function downloadAccountData() {
    setError('')
    try {
      const data = await apiRequest<unknown>('/api/account/export')
      const file = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' })
      const url = URL.createObjectURL(file)
      const link = document.createElement('a')
      link.href = url
      link.download = 'mso-exportacao.json'
      link.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 1000)
    } catch (reason) {
      setError(showApiError(reason))
    }
  }

  async function sendChatMessage(message: string) {
    const clean = message.trim()
    if (!clean || chatBusy) return
    setChatMessages((current) => [...current, { role: 'user', content: clean }])
    setChatBusy(true)
    try {
      const response = await chatApi.send(clean, chatHistory)
      setChatHistory(response.history)
      setChatMessages((current) => [...current, { role: 'assistant', content: response.reply }])
    } catch (reason) {
      setError(showApiError(reason))
    } finally {
      setChatBusy(false)
    }
  }

  if (!session) {
    return (
      <AuthScreen
        error={error}
        onClearError={() => setError('')}
        onSignIn={completeSignIn}
        onSignUp={(email, emailSent) => {
          setAuthNotice(emailSent
            ? `Cadastro iniciado. Enviamos um link de confirmação para ${email}.`
            : `Cadastro iniciado. Não foi possível enviar o e-mail agora. Solicite um novo link na tela de login.`)
        }}
        notice={authNotice}
      />
    )
  }

  if (loading && !profile) {
    return (
      <div className="loading-screen">
        <div className="brand-mark">M</div>
        <span className="spinner" />
        <p>Preparando seu espaço...</p>
      </div>
    )
  }

  const activeProfile = profile ?? {
    name: 'Minha conta',
    email: '',
    businessName: 'Meu negócio',
    plan: 'Free',
    billingCycle: 'Monthly',
    billingStatus: 'Inactive',
    billingPendingPlan: null,
    billingCanRetry: false,
    billingCurrentPeriodEnd: null,
    billingCheckoutUrl: null,
    emailConfirmed: false,
    twoFactorEnabled: false,
  }
  const title = pageInfo[page]

  return (
    <div className="app-shell">
      {mobileNavOpen && <button className="mobile-backdrop" aria-label="Fechar menu" onClick={() => setMobileNavOpen(false)} />}
      <aside className={`sidebar ${mobileNavOpen ? 'sidebar-open' : ''}`}>
        <div className="sidebar-brand">
          <div className="brand-mark">M</div>
          <div>
            <strong>MSO</strong>
            <span>Múltiplos Serviços Organizacionais</span>
          </div>
          <button className="icon-button sidebar-close" aria-label="Fechar menu" onClick={() => setMobileNavOpen(false)}>
            <Icon name="close" />
          </button>
        </div>

        <div className="workspace-switcher">
          <div className="workspace-icon"><Icon name="briefcase" /></div>
          <div className="workspace-copy">
            <span>SEU NEGÓCIO</span>
            <strong>{activeProfile.businessName}</strong>
          </div>
          <Icon name="chevron" className="workspace-chevron" />
        </div>

        <nav className="side-nav" aria-label="Navegação principal">
          <span className="nav-caption">MENU PRINCIPAL</span>
          {navigation.map((item) => (
            <button
              key={item.page}
              className={`nav-link ${page === item.page ? 'active' : ''}`}
              aria-label={item.page === 'assistant' ? 'Assistente IA' : undefined}
              onClick={() => {
                setPage(item.page)
                setMobileNavOpen(false)
              }}
            >
              <Icon name={item.icon} />
              <span>{item.label}</span>
              {item.page === 'assistant' && <span className="nav-badge">IA</span>}
            </button>
          ))}
          <span className="nav-caption nav-caption-spaced">PREFERÊNCIAS</span>
          <button
            className={`nav-link ${page === 'settings' ? 'active' : ''}`}
            onClick={() => {
              setPage('settings')
              setMobileNavOpen(false)
            }}
          >
            <Icon name="settings" />
            <span>Minha conta</span>
          </button>
        </nav>

        <div className="sidebar-spacer" />
        <div className="sidebar-plan">
          <div className="plan-icon"><Icon name="sparkle" /></div>
          <strong>Seu negócio, no seu ritmo.</strong>
          <p>Conheça os planos que acompanham seu crescimento.</p>
          <button onClick={() => setPage('settings')}>Ver planos <Icon name="arrow" /></button>
        </div>
        <div className="sidebar-user">
          <div className="avatar">{initials(activeProfile.name)}</div>
          <div className="sidebar-user-copy">
            <strong>{activeProfile.name}</strong>
            <span>{activeProfile.email}</span>
          </div>
          <button className="icon-button logout-button" title="Sair da conta" aria-label="Sair da conta" onClick={() => signOut()}>
            <Icon name="logout" />
          </button>
        </div>
      </aside>

      <main className="main-panel">
        <header className="topbar">
          <button className="icon-button mobile-menu-button" aria-label="Abrir menu" onClick={() => setMobileNavOpen(true)}>
            <Icon name="menu" />
          </button>
          <div className="breadcrumb"><span>MSO</span><Icon name="chevron" /><strong>{title.title}</strong></div>
          <div className="topbar-actions">
            <span className="topbar-date">{formatDate(now, { weekday: 'short', day: 'numeric', month: 'short' })}</span>
            <button className="theme-toggle" onClick={() => setDarkMode((value) => !value)} aria-label={darkMode ? 'Desativar contraste escuro' : 'Ativar contraste escuro'}>
              <Icon name={darkMode ? 'sun' : 'moon'} />
              <span>{darkMode ? 'Modo claro' : 'Contraste'}</span>
            </button>
            <button className="topbar-avatar" onClick={() => setPage('settings')} title="Abrir minha conta">{initials(activeProfile.name)}</button>
            <button className="button button-primary topbar-cta" aria-label="Agendar horário" onClick={() => setAppointmentDialog('new')}>
              <Icon name="plus" /> <span>Agendar horário</span>
            </button>
          </div>
        </header>

        <div className="page-content">
          {error && <div className="alert alert-error" role="alert"><span>{error}</span><button aria-label="Fechar aviso" onClick={() => setError('')}><Icon name="close" /></button></div>}
          <div className="page-heading">
            <div>
              <p className="eyebrow">{formatDate(now, { weekday: 'long', day: 'numeric', month: 'long' })}</p>
              <h1>{page === 'overview' ? `Olá, ${activeProfile.name.split(' ')[0]}!` : title.title}</h1>
              <p className="page-description">{page === 'overview' ? 'Que bom ter você por aqui. Vamos organizar o seu dia?' : title.description}</p>
            </div>
            {page === 'clients' && <button className="button button-primary" onClick={() => setClientDialog('new')}><Icon name="plus" /> Novo cliente</button>}
          </div>

          {page === 'overview' && (
            <OverviewPage
              clients={clients}
              appointments={upcomingAppointments}
              now={now}
              onOpenAgenda={() => setPage('agenda')}
              onNewAppointment={() => setAppointmentDialog('new')}
              onConfirm={confirmAppointment}
            />
          )}
          {page === 'agenda' && (
            <AgendaPage
              appointments={upcomingAppointments}
              clients={clients}
              now={now}
              onEdit={setAppointmentDialog}
              onConfirm={confirmAppointment}
              onDelete={deleteAppointment}
              onCreate={() => setAppointmentDialog('new')}
            />
          )}
          {page === 'clients' && (
            <ClientsPage
              clients={filteredClients}
              total={clients.length}
              search={clientSearch}
              onSearch={setClientSearch}
              onEdit={setClientDialog}
              onDelete={deleteClient}
              onCreate={() => setClientDialog('new')}
            />
          )}
          {page === 'assistant' && (
            <AssistantPage
              plan={activeProfile.plan}
              messages={chatMessages}
              busy={chatBusy}
              onSend={sendChatMessage}
              onViewPlans={() => setPage('settings')}
            />
          )}
          {page === 'settings' && (
            <SettingsPage
              key={activeProfile.name}
              profile={activeProfile}
              darkMode={darkMode}
              onToggleTheme={() => setDarkMode((value) => !value)}
              onSaveName={updateProfileName}
              onChangePassword={changePassword}
              onProfileChanged={reloadData}
              onExport={downloadAccountData}
              onEraseData={eraseAccountData}
              onDeleteAccount={deleteAccount}
            />
          )}
        </div>
        <footer className="page-footer"><span>MSO - Múltiplos Serviços Organizacionais</span><span>Seu negócio organizado, um dia de cada vez.</span></footer>
      </main>

      {clientDialog && (
        <ClientDialog
          client={clientDialog === 'new' ? undefined : clientDialog}
          onClose={() => setClientDialog(null)}
          onSave={saveClient}
        />
      )}
      {appointmentDialog && (
        <AppointmentDialog
          appointment={appointmentDialog === 'new' ? undefined : appointmentDialog}
          clients={clients}
          onClose={() => setAppointmentDialog(null)}
          onSave={saveAppointment}
        />
      )}
      {toast && <div className="toast" role="status"><span className="toast-check"><Icon name="check" /></span>{toast}</div>}
    </div>
  )
}

interface AuthScreenProps {
  error: string
  notice: string
  onClearError: () => void
  onSignIn: (session: AuthSession) => Promise<void>
  onSignUp: (email: string, emailSent: boolean) => void
}

function AuthScreen({ error, notice, onClearError, onSignIn, onSignUp }: AuthScreenProps) {
  const initialResetToken = new URLSearchParams(window.location.search).get('resetPassword') ?? ''
  const [mode, setMode] = useState<'login' | 'register' | 'forgot' | 'reset'>(
    initialResetToken ? 'reset' : 'login',
  )
  const [busy, setBusy] = useState(false)
  const [formError, setFormError] = useState('')
  const [actionNotice, setActionNotice] = useState('')
  const [actionToken, setActionToken] = useState(initialResetToken)
  const [legalDocument, setLegalDocument] = useState<'terms' | 'privacy' | null>(null)

  useEffect(() => {
    const query = new URLSearchParams(window.location.search)
    const verifyToken = query.get('verifyEmail')

    if (verifyToken) {
      authApi.verifyEmail(verifyToken)
        .then(() => {
          window.history.replaceState({}, '', window.location.pathname)
          setMode('login')
          setActionToken('')
          setFormError('')
          onClearError()
        })
        .catch((reason) => setFormError(showApiError(reason)))
    }
  }, [onClearError])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setFormError('')
    onClearError()
    const values = new FormData(event.currentTarget)
    try {
      if (mode === 'login') {
        let mfaCode: string | undefined
        if (values.get('mfaCode')) mfaCode = String(values.get('mfaCode'))
        let session: AuthSession
        try {
          session = await authApi.login(
            String(values.get('email')),
            String(values.get('password')),
            mfaCode,
          )
        } catch (reason) {
          if (reason instanceof ApiError && reason.status === 428 && !mfaCode) {
            const promptedCode = window.prompt('Digite o código de 6 dígitos do seu aplicativo autenticador:')
            if (!promptedCode) throw reason
            mfaCode = promptedCode
            session = await authApi.login(
              String(values.get('email')),
              String(values.get('password')),
              mfaCode,
            )
          } else {
            throw reason
          }
        }
        await onSignIn(session)
      } else if (mode === 'register') {
        if (values.get('acceptTerms') !== 'on') {
          setFormError('Para continuar, aceite os Termos e a Política de Privacidade.')
          return
        }
        const result = await authApi.register({
          businessName: String(values.get('businessName')).trim(),
          name: String(values.get('name')).trim(),
          email: String(values.get('email')).trim(),
          password: String(values.get('password')),
          acceptTerms: true,
        })
        onSignUp(result.email, result.emailSent)
        setMode('login')
      } else if (mode === 'forgot') {
        await authApi.requestPasswordReset(String(values.get('email')).trim())
        setActionNotice('Se existir uma conta confirmada para esse e-mail, enviamos instruções de redefinição.')
        setMode('login')
      } else if (mode === 'reset') {
        await authApi.resetPassword(actionToken, String(values.get('password')))
        window.history.replaceState({}, '', window.location.pathname)
        setActionToken('')
        setMode('login')
        setActionNotice('Senha redefinida. Entre novamente com a nova senha.')
      }
    } catch (reason) {
      setFormError(showApiError(reason))
    } finally {
      setBusy(false)
    }
  }

  const message = formError || error

  return (
    <div className="auth-page">
      <section className="auth-story">
        <div className="auth-brand"><div className="brand-mark brand-mark-light">M</div><strong>MSO</strong><span>- Múltiplos Serviços Organizacionais</span></div>
        <div className="auth-story-content">
          <span className="story-kicker"><span className="status-dot" /> SEU NEGÓCIO, MAIS LEVE</span>
          <h1>Mais tempo para<br />o que <em>faz você crescer.</em></h1>
          <p>Organize compromissos, acompanhe clientes e tenha clareza para cuidar do que importa no seu negócio.</p>
          <div className="story-preview">
            <div className="preview-top"><span>SEU DIA, EM BOAS MÃOS</span><span className="preview-live"><i /> AO VIVO</span></div>
            <div className="preview-calendar">
              <div><span>SEG</span><b>15</b></div><div><span>TER</span><b>16</b></div><div className="preview-day-active"><span>QUA</span><b>17</b></div><div><span>QUI</span><b>18</b></div><div><span>SEX</span><b>19</b></div>
            </div>
            <div className="preview-event"><span className="preview-event-line" /><div><strong>Reunião de alinhamento</strong><small>10:30 · Ana Martins</small></div><span className="preview-event-check"><Icon name="check" /></span></div>
          </div>
        </div>
        <div className="auth-story-footer"><span>ORGANIZAÇÃO COM PROPÓSITO.</span><span>© MSO 2026</span></div>
        <div className="story-orb story-orb-one" /><div className="story-orb story-orb-two" />
      </section>

      <section className="auth-form-side">
        <div className="auth-form-wrap">
          <div className="auth-mobile-brand"><div className="brand-mark">M</div><div><strong>MSO</strong><span>- Múltiplos Serviços Organizacionais</span></div></div>
          <div className="auth-heading">
            <span className="auth-welcome">
              {mode === 'login' ? 'BEM-VINDO DE VOLTA' : mode === 'register' ? 'COMECE POR AQUI' : mode === 'forgot' ? 'RECUPERE SUA CONTA' : 'NOVA SENHA'}
            </span>
            <h2>{mode === 'login' ? 'Entre no seu espaço.' : mode === 'register' ? 'Crie seu espaço.' : mode === 'forgot' ? 'Esqueceu sua senha?' : 'Defina sua nova senha.'}</h2>
            <p>{mode === 'login' ? 'Acesse sua conta e retome de onde parou.' : mode === 'register' ? 'Seu negócio mais organizado começa com um cadastro.' : mode === 'forgot' ? 'Enviaremos instruções para o seu e-mail confirmado.' : 'Escolha uma senha forte para proteger sua conta.'}</p>
          </div>
          {message && <div className="alert alert-error auth-error" role="alert">{message}</div>}
          {notice && <div className="alert alert-success" role="status">{notice}</div>}
          {actionNotice && <div className="alert alert-success" role="status">{actionNotice}</div>}
          <form className="auth-form" onSubmit={submit}>
            {mode === 'register' && (
              <>
                <FormField label="Nome do negócio" name="businessName" placeholder="Ex.: Ateliê Aurora" icon="briefcase" required maxLength={120} />
                <FormField label="Seu nome" name="name" placeholder="Como podemos chamar você?" icon="user" required maxLength={120} />
              </>
            )}
            {mode !== 'reset' && <FormField label="E-mail" name="email" placeholder="voce@seunegocio.com.br" icon="mail" type="email" required autoComplete="email" />}
            {mode !== 'forgot' && <FormField label={mode === 'reset' ? 'Nova senha' : 'Senha'} name="password" placeholder={mode === 'login' ? 'Digite sua senha' : 'Mínimo 10 caracteres, com letras e número'} icon="shield" type="password" required minLength={mode === 'register' || mode === 'reset' ? 10 : undefined} autoComplete={mode === 'login' ? 'current-password' : 'new-password'} />}
            {mode === 'register' && (
              <label className="terms-check">
                <input type="checkbox" name="acceptTerms" />
                <span>
                  Li e aceito os{' '}
                  <button type="button" onClick={() => setLegalDocument('terms')}>Termos de Uso</button>
                  {' '}e a{' '}
                  <button type="button" onClick={() => setLegalDocument('privacy')}>Política de Privacidade</button>.
                </span>
              </label>
            )}
            {mode === 'login' && (
              <p className="auth-form-meta">
                <button type="button" className="forgot-note" onClick={() => { setMode('forgot'); setFormError(''); setActionNotice('') }}>Esqueci minha senha</button>
              </p>
            )}
            <button className="button button-primary auth-submit" type="submit" disabled={busy}>
              {busy ? <><span className="button-spinner" /> Aguarde...</> : <>{mode === 'login' ? 'Entrar na minha conta' : mode === 'register' ? 'Criar minha conta' : mode === 'forgot' ? 'Enviar instruções' : 'Redefinir senha'} <Icon name="arrow" /></>}
            </button>
          </form>
          <div className="auth-divider"><span />ou<span /></div>
          <p className="auth-switch">
            {mode === 'login' ? 'Ainda não tem uma conta?' : 'Já tem uma conta ou lembrou da senha?'}
            <button
              onClick={() => {
                setMode(mode === 'login' ? 'register' : 'login')
                setFormError('')
                setActionNotice('')
                window.history.replaceState({}, '', window.location.pathname)
                onClearError()
              }}
            >
              {mode === 'login' ? 'Criar conta grátis' : 'Fazer login'}
            </button>
          </p>
          <div className="auth-security"><Icon name="shield" /><span>Seus dados são protegidos e usados somente para a gestão da sua conta.</span></div>
        </div>
        <div className="auth-mobile-footer">© MSO 2026 · Organização com propósito.</div>
      </section>
      {legalDocument && (
        <div className="legal-modal-backdrop" role="presentation" onMouseDown={() => setLegalDocument(null)}>
          <section
            className="legal-modal"
            role="dialog"
            aria-modal="true"
            aria-labelledby="legal-modal-title"
            onMouseDown={(event) => event.stopPropagation()}
          >
            <div className="legal-modal-header">
              <div>
                <span className="legal-draft-tag">RASCUNHO PARA REVISÃO JURÍDICA</span>
                <h2 id="legal-modal-title">{legalDocument === 'terms' ? 'Termos de Uso' : 'Política de Privacidade'}</h2>
              </div>
              <button type="button" className="icon-button" onClick={() => setLegalDocument(null)} aria-label="Fechar">×</button>
            </div>
            {legalDocument === 'terms' ? (
              <div className="legal-modal-content">
                <p>Este documento é um rascunho funcional do MSO e ainda não substitui análise jurídica profissional.</p>
                <h3>1. Acesso e responsabilidade</h3>
                <p>O titular da conta deve fornecer dados verdadeiros, proteger suas credenciais e usar o serviço de acordo com a legislação aplicável.</p>
                <h3>2. Uso permitido</h3>
                <p>O MSO permite organizar clientes, compromissos e dados comerciais. É proibido usar a plataforma para fraude, abuso, envio de malware ou atividade ilícita.</p>
                <h3>3. Dados e LGPD</h3>
                <p>O tratamento de dados pessoais está descrito na Política de Privacidade. A conta oferece exportação e exclusão dos dados nos recursos disponíveis.</p>
                <h3>4. Planos e cobrança</h3>
                <p>Os planos Plus e Professional foram apresentados em interface; cobrança e assinatura só serão consideradas efetivas após integração validada e aprovação dos serviços aplicáveis.</p>
                <h3>5. Responsabilidade e indisponibilidade</h3>
                <p>O usuário deve manter cópias dos dados considerados críticos. Manutenções, falhas de terceiros ou indisponibilidade podem afetar temporariamente o serviço.</p>
                <h3>6. Contato e dados oficiais</h3>
                <p>Razão social, CNPJ, endereço e canais oficiais serão inseridos após definição pelo responsável pelo negócio.</p>
              </div>
            ) : (
              <div className="legal-modal-content">
                <p>Este rascunho descreve as práticas previstas no MSO e deve ser revisado antes da publicação ou lançamento público.</p>
                <h3>Dados tratados</h3>
                <p>Conta: nome, e-mail, senha protegida por Argon2id, consentimento, plano e histórico básico de ações. Negócio: nome, clientes, compromissos e registros necessários à operação.</p>
                <h3>Finalidades e bases</h3>
                <p>Os dados são usados para autenticação, prestação do serviço, segurança, suporte, portabilidade e cumprimento de obrigações. A base legal específica deve ser validada juridicamente para cada operação.</p>
                <h3>Compartilhamento</h3>
                <p>Pode haver processamento por provedores de infraestrutura, e-mail e pagamento somente no escopo necessário e após contratos/configurações adequadas.</p>
                <h3>Direitos do titular</h3>
                <p>O MSO deve permitir confirmação, acesso/exportação, correção, exclusão e revogação aplicáveis. Os recursos disponíveis devem ser usados conforme a política definida.</p>
                <h3>Segurança e retenção</h3>
                <p>Senhas não são armazenadas em texto claro; sessões e tokens recebem expiração e revogação. Retenção, backup e prazo de exclusão precisam ser formalmente definidos.</p>
                <h3>Contato</h3>
                <p>E-mail do controlador, endereço oficial e procedimentos de atendimento ao titular devem ser informados antes da publicação.</p>
              </div>
            )}
            <div className="legal-modal-footer">
              <button type="button" className="button button-primary" onClick={() => setLegalDocument(null)}>Entendi</button>
            </div>
          </section>
        </div>
      )}
    </div>
  )
}

function FormField({
  label,
  icon,
  ...props
}: InputHTMLAttributes<HTMLInputElement> & { label: string; icon: IconName }) {
  return (
    <label className="form-field">
      <span className="field-label">{label}</span>
      <span className="input-shell"><Icon name={icon} /><input {...props} /></span>
    </label>
  )
}

interface OverviewPageProps {
  clients: Client[]
  appointments: Appointment[]
  now: Date
  onOpenAgenda: () => void
  onNewAppointment: () => void
  onConfirm: (appointment: Appointment) => void
}

function OverviewPage({ clients, appointments, now, onOpenAgenda, onNewAppointment, onConfirm }: OverviewPageProps) {
  const todayCount = appointments.filter((item) => new Date(item.startsAt).toDateString() === now.toDateString()).length
  const pendingCount = appointments.filter((item) => statusLabel(item.status) === 'Pendente').length
  const nextAppointments = appointments.filter((item) => new Date(item.startsAt).getTime() >= now.getTime()).slice(0, 4)

  return (
    <>
      <section className="welcome-banner">
        <div className="welcome-banner-copy">
          <span className="banner-kicker"><Icon name="sparkle" /> UM NOVO DIA, NOVAS POSSIBILIDADES</span>
          <h2>Organize com calma.<br /><span>Cresça com confiança.</span></h2>
          <p>Pequenos passos bem organizados fazem grandes negócios acontecerem.</p>
          <button className="button button-light" onClick={onNewAppointment}>Planejar meu dia <Icon name="arrow" /></button>
        </div>
        <div className="banner-illustration" aria-hidden="true">
          <div className="illustration-sun" />
          <div className="illustration-card"><div className="illustration-card-top"><span>MEU DIA</span><span>•••</span></div><div className="illustration-card-row"><i /><span /><b /></div><div className="illustration-card-row row-short"><i /><span /><b /></div><div className="illustration-card-row"><i /><span /><b /></div></div>
          <div className="illustration-orbit orbit-a" /><div className="illustration-orbit orbit-b" />
          <div className="illustration-spark spark-a">✳</div><div className="illustration-spark spark-b">✳</div>
        </div>
      </section>

      <section className="stats-grid" aria-label="Resumo do negócio">
        <StatCard label="Compromissos hoje" value={todayCount} note="na sua agenda" icon="calendar" tone="mint" />
        <StatCard label="Clientes ativos" value={clients.length} note="relacionamentos em dia" icon="clients" tone="lavender" />
        <StatCard label="A confirmar" value={pendingCount} note="horários pendentes" icon="clock" tone="peach" />
        <button className="stat-card stat-card-action" onClick={onNewAppointment}>
          <span className="stat-icon tone-blue"><Icon name="plus" /></span>
          <span className="stat-label">Um novo compromisso?</span>
          <span className="stat-action-copy">Adicione à sua agenda <Icon name="arrow" /></span>
        </button>
      </section>

      <section className="dashboard-columns">
        <div className="panel agenda-panel">
          <div className="panel-heading">
            <div><h2>Próximos compromissos</h2><p>O que vem por aí na sua agenda.</p></div>
            <button className="text-button" onClick={onOpenAgenda}>Ver agenda <Icon name="arrow" /></button>
          </div>
          {nextAppointments.length === 0 ? (
            <EmptyState icon="calendar" title="Sua agenda está livre" body="Que tal reservar um horário para o próximo compromisso?" action="Agendar horário" onAction={onNewAppointment} />
          ) : (
            <div className="appointment-list">
              {nextAppointments.map((item) => (
                <AppointmentRow key={item.id} appointment={item} compact onConfirm={onConfirm} />
              ))}
            </div>
          )}
        </div>
        <div className="panel side-note-panel">
          <div className="panel-heading"><div><h2>Seu espaço</h2><p>Um resumo do que você constrói.</p></div><span className="panel-soft-icon"><Icon name="sparkle" /></span></div>
          <div className="business-card">
            <div className="business-card-emblem"><Icon name="briefcase" /></div>
            <span>SEU NEGÓCIO</span>
            <strong>Um passo de cada vez.</strong>
            <p>Clientes e compromissos reunidos em um lugar feito para você.</p>
          </div>
          <div className="privacy-note"><Icon name="shield" /><span>Seus dados pertencem a você. Exporte ou gerencie suas informações nas configurações da conta.</span></div>
        </div>
      </section>
    </>
  )
}

function StatCard({ label, value, note, icon, tone }: { label: string; value: number; note: string; icon: IconName; tone: string }) {
  return (
    <div className="stat-card">
      <span className={`stat-icon tone-${tone}`}><Icon name={icon} /></span>
      <span className="stat-label">{label}</span>
      <span className="stat-value">{value}</span>
      <span className="stat-note">{note}</span>
    </div>
  )
}

interface AgendaPageProps {
  appointments: Appointment[]
  clients: Client[]
  now: Date
  onEdit: (appointment: Appointment) => void
  onConfirm: (appointment: Appointment) => void
  onDelete: (appointment: Appointment) => void
  onCreate: () => void
}

function AgendaPage({ appointments, clients, now, onEdit, onConfirm, onDelete, onCreate }: AgendaPageProps) {
  const clientById = useMemo(() => new Map(clients.map((client) => [client.id, client.name])), [clients])
  const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
  const visible = appointments.filter((item) => new Date(item.endsAt).getTime() >= startOfToday)

  return (
    <section className="panel full-panel">
      <div className="panel-heading agenda-toolbar">
        <div><h2>Todos os horários</h2><p>{visible.length} compromisso{visible.length === 1 ? '' : 's'} na sua agenda.</p></div>
        <button className="button button-primary" onClick={onCreate}><Icon name="plus" /> Novo horário</button>
      </div>
      {visible.length === 0 ? (
        <EmptyState icon="calendar" title="Nenhum compromisso por enquanto" body="Quando você agendar um horário, ele aparecerá aqui." action="Agendar horário" onAction={onCreate} />
      ) : (
        <div className="agenda-table">
          <div className="agenda-table-head"><span>COMPROMISSO</span><span>DATA E HORÁRIO</span><span>CLIENTE</span><span>STATUS</span><span>AÇÕES</span></div>
          {visible.map((appointment) => (
            <div className="agenda-table-row" key={appointment.id}>
              <div className="agenda-event-name"><span className="event-mark" /><strong>{appointment.title}</strong></div>
              <div className="agenda-time"><strong>{formatDate(new Date(appointment.startsAt), { day: '2-digit', month: 'short', year: 'numeric' })}</strong><span>{formatDate(new Date(appointment.startsAt), { hour: '2-digit', minute: '2-digit' })} – {formatDate(new Date(appointment.endsAt), { hour: '2-digit', minute: '2-digit' })}</span></div>
              <div className="agenda-client">{appointment.clientId ? clientById.get(appointment.clientId) ?? 'Cliente removido' : 'Não informado'}</div>
              <StatusBadge status={appointment.status} />
              <AppointmentActions appointment={appointment} onEdit={onEdit} onConfirm={onConfirm} onDelete={onDelete} />
            </div>
          ))}
        </div>
      )}
    </section>
  )
}

interface AppointmentRowProps {
  appointment: Appointment
  compact?: boolean
  onConfirm: (appointment: Appointment) => void
}

function AppointmentRow({ appointment, compact, onConfirm }: AppointmentRowProps) {
  return (
    <div className={`appointment-row ${compact ? 'appointment-row-compact' : ''}`}>
      <div className="appointment-time-block">
        <strong>{formatDate(new Date(appointment.startsAt), { hour: '2-digit', minute: '2-digit' })}</strong>
        <span>{formatDate(new Date(appointment.startsAt), { day: '2-digit', month: 'short' })}</span>
      </div>
      <span className="appointment-marker" />
      <div className="appointment-details">
        <strong>{appointment.title}</strong>
        <span>{formatDate(new Date(appointment.startsAt), { weekday: 'long' })} · {formatDate(new Date(appointment.endsAt), { hour: '2-digit', minute: '2-digit' })}</span>
      </div>
      <StatusBadge status={appointment.status} />
      {statusLabel(appointment.status) === 'Pendente' && (
        <button className="icon-button confirm-button" title="Confirmar horário" aria-label={`Confirmar ${appointment.title}`} onClick={() => onConfirm(appointment)}><Icon name="check" /></button>
      )}
    </div>
  )
}

function StatusBadge({ status }: { status: Appointment['status'] }) {
  const label = statusLabel(status)
  return <span className={`status-badge ${label === 'Confirmado' ? 'status-confirmed' : label === 'Cancelado' ? 'status-cancelled' : 'status-pending'}`}><i />{label}</span>
}

interface AppointmentActionsProps {
  appointment: Appointment
  onEdit: (appointment: Appointment) => void
  onConfirm: (appointment: Appointment) => void
  onDelete: (appointment: Appointment) => void
}

function AppointmentActions({ appointment, onEdit, onConfirm, onDelete }: AppointmentActionsProps) {
  return (
    <div className="row-actions">
      {statusLabel(appointment.status) === 'Pendente' && <button className="icon-button action-confirm" title="Confirmar" aria-label="Confirmar horário" onClick={() => onConfirm(appointment)}><Icon name="check" /></button>}
      <button className="icon-button" title="Editar" aria-label="Editar compromisso" onClick={() => onEdit(appointment)}><Icon name="edit" /></button>
      <button className="icon-button action-delete" title="Excluir" aria-label="Excluir compromisso" onClick={() => onDelete(appointment)}><Icon name="trash" /></button>
    </div>
  )
}

interface ClientsPageProps {
  clients: Client[]
  total: number
  search: string
  onSearch: (value: string) => void
  onEdit: (client: Client) => void
  onDelete: (client: Client) => void
  onCreate: () => void
}

function ClientsPage({ clients, total, search, onSearch, onEdit, onDelete, onCreate }: ClientsPageProps) {
  return (
    <section className="panel full-panel">
      <div className="panel-heading clients-toolbar">
        <div><h2>Seus clientes</h2><p>{total} cadastro{total === 1 ? '' : 's'} para acompanhar.</p></div>
        <div className="client-toolbar-actions">
          <label className="search-field"><Icon name="search" /><input value={search} onChange={(event) => onSearch(event.target.value)} placeholder="Buscar cliente" aria-label="Buscar cliente" /></label>
          <button className="button button-primary clients-mobile-add" onClick={onCreate}><Icon name="plus" /> Novo</button>
        </div>
      </div>
      {clients.length === 0 ? (
        <EmptyState icon="clients" title={search ? 'Nenhum cliente encontrado' : 'Sua lista começa aqui'} body={search ? 'Tente outra busca ou confira a grafia do nome.' : 'Cadastre seus clientes para ter contatos e compromissos em um só lugar.'} action={search ? undefined : 'Adicionar cliente'} onAction={search ? undefined : onCreate} />
      ) : (
        <>
          <div className="clients-table">
            <div className="clients-table-head"><span>CLIENTE</span><span>CONTATO</span><span>OBSERVAÇÕES</span><span>AÇÕES</span></div>
            {clients.map((client) => (
              <div className="clients-table-row" key={client.id}>
                <div className="client-identity"><div className={`client-avatar client-color-${client.name.charCodeAt(0) % 5}`}>{initials(client.name)}</div><div><strong>{client.name}</strong><span>Cliente MSO</span></div></div>
                <div className="client-contact">
                  {client.email && <span><Icon name="mail" />{client.email}</span>}
                  {client.phone && <span><Icon name="phone" />{client.phone}</span>}
                  {!client.email && !client.phone && <span className="muted-copy">Sem contato cadastrado</span>}
                </div>
                <div className="client-notes">{client.notes || <span className="muted-copy">—</span>}</div>
                <div className="row-actions">
                  <button className="icon-button" title="Editar" aria-label={`Editar ${client.name}`} onClick={() => onEdit(client)}><Icon name="edit" /></button>
                  <button className="icon-button action-delete" title="Excluir" aria-label={`Excluir ${client.name}`} onClick={() => onDelete(client)}><Icon name="trash" /></button>
                </div>
              </div>
            ))}
          </div>
          <div className="list-footer">Exibindo {clients.length} de {total} clientes</div>
        </>
      )}
    </section>
  )
}

interface AssistantPageProps {
  plan: string
  messages: { role: 'assistant' | 'user'; content: string }[]
  busy: boolean
  onSend: (message: string) => void
  onViewPlans: () => void
}

function AssistantPage({ plan, messages, busy, onSend, onViewPlans }: AssistantPageProps) {
  const [message, setMessage] = useState('')
  const available = ['plus', 'professional'].includes(plan.toLocaleLowerCase())

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!message.trim() || busy || !available) return
    onSend(message)
    setMessage('')
  }

  return (
    <section className="assistant-layout">
      <div className="panel assistant-panel">
        <div className="assistant-header">
          <div className="assistant-avatar"><Icon name="sparkle" /></div>
          <div><h2>Assistente MSO</h2><span><i /> Assistente de organização</span></div>
          <span className="assistant-beta">IA AVANÇADA</span>
        </div>
        {!available ? (
          <div className="assistant-locked">
            <div className="lock-illustration"><Icon name="assistant" /></div>
            <span className="eyebrow">UM APOIO A MAIS PARA VOCÊ</span>
            <h3>Sua rotina pode ficar ainda mais leve.</h3>
            <p>O assistente com IA pode ajudar a organizar clientes e compromissos. Está disponível nos planos Plus e Professional.</p>
            <button className="button button-primary" onClick={onViewPlans}>Conhecer os planos <Icon name="arrow" /></button>
            <span className="plan-note">Você está no plano {plan}.</span>
          </div>
        ) : (
          <>
            <div className="chat-messages" aria-live="polite">
              {messages.map((item, index) => (
                <div className={`chat-message chat-${item.role}`} key={`${item.role}-${index}`}>
                  {item.role === 'assistant' && <div className="chat-avatar"><Icon name="sparkle" /></div>}
                  <p>{item.content}</p>
                </div>
              ))}
              {busy && <div className="chat-message chat-assistant"><div className="chat-avatar"><Icon name="sparkle" /></div><p className="typing-indicator"><i /><i /><i /></p></div>}
            </div>
            <form className="chat-composer" onSubmit={submit}>
              <input value={message} onChange={(event) => setMessage(event.target.value)} placeholder="Ex.: Quais são meus compromissos amanhã?" aria-label="Mensagem para o assistente" />
              <button className="button button-primary" disabled={busy || !message.trim()} aria-label="Enviar mensagem"><Icon name="send" /></button>
            </form>
            <p className="chat-disclaimer"><Icon name="shield" /> Revise as informações antes de confirmar ações importantes.</p>
          </>
        )}
      </div>
      <aside className="assistant-side">
        <div className="panel assistant-tips">
          <span className="tips-icon"><Icon name="sparkle" /></span>
          <h3>O que posso fazer?</h3>
          <p>Ajude a organizar seu dia com pedidos simples e naturais.</p>
          <ul><li>Consultar seus compromissos</li><li>Encontrar clientes cadastrados</li><li>Agendar novos horários</li><li>Confirmar compromissos</li></ul>
        </div>
        <div className="assistant-safety"><Icon name="shield" /><div><strong>Você está no controle</strong><p>Ações de exclusão precisam de confirmação antes de serem executadas.</p></div></div>
      </aside>
    </section>
  )
}

interface SettingsPageProps {
  profile: Profile
  darkMode: boolean
  onToggleTheme: () => void
  onSaveName: (name: string) => Promise<void>
  onChangePassword: (currentPassword: string, newPassword: string) => Promise<void>
  onProfileChanged: () => Promise<void>
  onExport: () => Promise<void>
  onEraseData: () => Promise<void>
  onDeleteAccount: (password: string) => Promise<void>
}

function SettingsPage({
  profile,
  darkMode,
  onToggleTheme,
  onSaveName,
  onChangePassword,
  onProfileChanged,
  onExport,
  onEraseData,
  onDeleteAccount,
}: SettingsPageProps) {
  const [name, setName] = useState(profile.name)
  const [saving, setSaving] = useState(false)
  const [formError, setFormError] = useState('')
  const [saved, setSaved] = useState(false)
  const [dangerAction, setDangerAction] = useState<'erase' | 'delete' | null>(null)
  const [mfaEnrollment, setMfaEnrollment] = useState<{ secret: string; otpauthUri: string } | null>(null)
  const [mfaCode, setMfaCode] = useState('')
  const [mfaBusy, setMfaBusy] = useState(false)
  const [mfaMessage, setMfaMessage] = useState('')
  const [billingBusy, setBillingBusy] = useState(false)
  const [billingError, setBillingError] = useState('')
  const [billingMessage, setBillingMessage] = useState('')

  async function enrollMfa() {
    setMfaBusy(true)
    setMfaMessage('')
    setFormError('')
    try {
      setMfaEnrollment(await accountApi.mfaEnroll())
    } catch (reason) {
      setFormError(showApiError(reason))
    } finally {
      setMfaBusy(false)
    }
  }

  async function confirmMfa(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setMfaBusy(true)
    setMfaMessage('')
    setFormError('')
    try {
      await accountApi.mfaConfirm(mfaCode)
      setMfaEnrollment(null)
      setMfaCode('')
      setMfaMessage('Autenticação em duas etapas ativada.')
      await onProfileChanged()
    } catch (reason) {
      setFormError(showApiError(reason))
    } finally {
      setMfaBusy(false)
    }
  }

  async function disableMfa() {
    const password = window.prompt('Digite sua senha atual para desativar o MFA:')
    if (!password) return
    const code = window.prompt('Digite o código atual de 6 dígitos do aplicativo autenticador:')
    if (!code) return
    setMfaBusy(true)
    setMfaMessage('')
    setFormError('')
    try {
      await accountApi.mfaDisable(password, code)
      setMfaMessage('Autenticação em duas etapas desativada.')
      await onProfileChanged()
    } catch (reason) {
      setFormError(showApiError(reason))
    } finally {
      setMfaBusy(false)
    }
  }

  async function startCheckout(plan: 'Plus' | 'Professional', cycle: 'Monthly' | 'Annual') {
    setBillingBusy(true)
    setBillingError('')
    try {
      const result = await billingApi.createSubscription(plan, cycle)
      window.location.assign(result.initPoint)
    } catch (reason) {
      setBillingError(showApiError(reason))
    } finally {
      setBillingBusy(false)
    }
  }

  function retryCheckout() {
    if (!profile.billingPendingPlan) return
    void startCheckout(
      profile.billingPendingPlan,
      profile.billingCycle === 'Annual' ? 'Annual' : 'Monthly',
    )
  }

  function resumeCheckout() {
    if (profile.billingCheckoutUrl)
      window.location.assign(profile.billingCheckoutUrl)
  }

  async function cancelSubscription() {
    if (!window.confirm('Deseja cancelar sua assinatura? O acesso aos recursos pagos será encerrado após a confirmação do Mercado Pago.')) return
    setBillingBusy(true)
    setBillingError('')
    setBillingMessage('')
    try {
      await billingApi.cancelSubscription()
      await onProfileChanged()
      setBillingMessage('Assinatura cancelada. Seu plano foi atualizado.')
    } catch (reason) {
      setBillingError(showApiError(reason))
    } finally {
      setBillingBusy(false)
    }
  }

  async function refreshBillingStatus() {
    setBillingBusy(true)
    setBillingError('')
    try {
      await onProfileChanged()
      setBillingMessage('Status da assinatura atualizado.')
    } catch (reason) {
      setBillingError(showApiError(reason))
    } finally {
      setBillingBusy(false)
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSaving(true)
    setFormError('')
    setSaved(false)
    try {
      await onSaveName(name.trim())
      setSaved(true)
    } catch (reason) {
      setFormError(showApiError(reason))
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className="settings-layout">
      <div className="settings-main">
        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="sparkle" /></span><div><h2>Assinatura e pagamentos</h2><p>Consulte o status e gerencie sua assinatura.</p></div></div></div>
          <div className="billing-management">
            <div>
              <strong>{profile.plan === 'Free' ? 'Plano gratuito' : `MSO ${profile.plan}`}</strong>
              <span>
                Status: {billingStatusLabel(profile.billingStatus)}
                {profile.billingStatus === 'Active' && ` · cobrança ${profile.billingCycle === 'Annual' ? 'anual' : 'mensal'}`}
              </span>
              {profile.billingCurrentPeriodEnd && profile.billingStatus === 'Active' && (
                <span>Próxima cobrança: {formatDate(new Date(profile.billingCurrentPeriodEnd), { day: '2-digit', month: 'long', year: 'numeric' })}</span>
              )}
              {profile.billingStatus === 'Pending' && (
                <span>
                  {profile.billingCheckoutUrl
                    ? 'Finalize a contratação no Mercado Pago para ativar os recursos pagos.'
                    : 'Aguardando a confirmação do primeiro pagamento pelo Mercado Pago.'}
                </span>
              )}
              {profile.billingStatus === 'PastDue' && <span>O Mercado Pago informou uma cobrança não aprovada. Regularize ou cancele a assinatura.</span>}
            </div>
            <div className="billing-management-actions">
              <button type="button" className="button button-secondary" disabled={billingBusy} onClick={() => void refreshBillingStatus()}>
                {billingBusy ? 'Atualizando...' : 'Atualizar status'}
              </button>
              {profile.billingStatus === 'Pending' && profile.billingCheckoutUrl && (
                <button type="button" className="button button-primary" disabled={billingBusy} onClick={resumeCheckout}>
                  Continuar checkout
                </button>
              )}
              {profile.billingStatus === 'Pending' && profile.billingCanRetry && profile.billingPendingPlan && (
                <button type="button" className="button button-primary" disabled={billingBusy} onClick={retryCheckout}>
                  Tentar checkout novamente
                </button>
              )}
              {['Active', 'Pending', 'PastDue'].includes(profile.billingStatus) && (
                <button type="button" className="button button-danger" disabled={billingBusy} onClick={() => void cancelSubscription()}>
                  Cancelar assinatura
                </button>
              )}
            </div>
          </div>
          {billingMessage && <p className="form-success">{billingMessage}</p>}
          {billingError && <p className="form-error">{billingError}</p>}
        </section>

        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="user" /></span><div><h2>Dados do perfil</h2><p>Informações da pessoa responsável pela conta.</p></div></div></div>
          <div className="profile-summary"><div className="profile-avatar">{initials(profile.name)}</div><div><strong>{profile.name}</strong><span>{profile.email}</span></div><button type="button" className="button button-secondary profile-photo-button" disabled title="O envio de foto ainda não está disponível">Alterar foto <Icon name="edit" /></button></div>
          <form className="profile-edit-form" onSubmit={submit}>
            <label className="form-field"><span className="field-label">Nome</span><input className="plain-input" value={name} onChange={(event) => setName(event.target.value)} required minLength={2} maxLength={120} /></label>
            <label className="form-field"><span className="field-label">E-mail</span><input className="plain-input input-readonly" value={profile.email} readOnly /><span className="field-hint">O e-mail de acesso não pode ser alterado por aqui.</span></label>
            {formError && <p className="form-error">{formError}</p>}
            {saved && <p className="form-success">Nome atualizado com sucesso.</p>}
            <div className="form-footer"><span>As alterações são salvas no seu perfil.</span><button className="button button-primary" disabled={saving}>{saving ? 'Salvando...' : 'Salvar alterações'}</button></div>
          </form>
        </section>

        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="moon" /></span><div><h2>Aparência</h2><p>Escolha como o MSO aparece para você.</p></div></div></div>
          <div className="setting-row"><div><strong>Contraste escuro</strong><span>Um tema escuro de alto contraste para a interface.</span></div><button className={`switch ${darkMode ? 'switch-on' : ''}`} role="switch" aria-checked={darkMode} aria-label="Ativar contraste escuro" onClick={onToggleTheme}><i /></button></div>
        </section>

        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="shield" /></span><div><h2>Privacidade e dados</h2><p>Acesse uma cópia dos dados da sua empresa.</p></div></div></div>
          <div className="privacy-setting-row"><div><strong>Exportar meus dados</strong><span>Baixe os clientes e compromissos cadastrados.</span></div><button className="button button-secondary" onClick={() => void onExport()}><Icon name="arrow" /> Exportar dados</button></div>
        </section>

        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="shield" /></span><div><h2>Autenticação em duas etapas</h2><p>Proteja o acesso além da senha.</p></div></div></div>
          {profile.emailConfirmed ? (
            profile.twoFactorEnabled ? (
              <div className="privacy-setting-row">
                <div><strong>MFA TOTP ativo</strong><span>O login exige um código do aplicativo autenticador.</span></div>
                <button type="button" className="button button-secondary" onClick={() => void disableMfa()} disabled={mfaBusy}>Desativar MFA</button>
              </div>
            ) : (
              <div className="mfa-setting">
                <div className="privacy-setting-row">
                  <div><strong>MFA TOTP desativado</strong><span>Adicione uma etapa extra ao entrar.</span></div>
                  <button type="button" className="button button-secondary" onClick={() => void enrollMfa()} disabled={mfaBusy}>Configurar MFA</button>
                </div>
                {mfaEnrollment && (
                  <form className="mfa-confirm-form" onSubmit={confirmMfa}>
                    <p>Cadastre o segredo abaixo no aplicativo autenticador e informe o primeiro código de 6 dígitos.</p>
                    <div className="mfa-secret"><code>{mfaEnrollment.secret}</code></div>
                    <label className="form-field">
                      <span className="field-label">Código do aplicativo</span>
                      <input className="plain-input" value={mfaCode} onChange={(event) => setMfaCode(event.target.value.replace(/\D/g, '').slice(0, 6))} inputMode="numeric" pattern="[0-9]{6}" required />
                    </label>
                    <button className="button button-primary" type="submit" disabled={mfaBusy || mfaCode.length !== 6}>Confirmar e ativar</button>
                  </form>
                )}
              </div>
            )
          ) : (
            <div className="privacy-setting-row"><div><strong>Confirmação necessária</strong><span>Confirme o e-mail antes de ativar MFA.</span></div></div>
          )}
          {mfaMessage && <p className="form-success">{mfaMessage}</p>}
        </section>

        <section className="panel settings-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon"><Icon name="shield" /></span><div><h2>Segurança da conta</h2><p>Altere sua senha de acesso.</p></div></div></div>
          <PasswordChangeForm businessName={profile.businessName} onChange={onChangePassword} />
        </section>

        <section className="panel settings-card danger-card">
          <div className="settings-section-heading"><div><span className="settings-section-icon danger-section-icon"><Icon name="trash" /></span><div><h2>Ações irreversíveis</h2><p>Apague dados ou exclua permanentemente sua conta.</p></div></div></div>
          <div className="danger-row"><div><strong>Apagar dados do negócio</strong><span>Remove todos os clientes e compromissos, mas mantém sua conta.</span></div><button className="button button-danger" onClick={() => setDangerAction('erase')}>Apagar dados</button></div>
          <div className="danger-row"><div><strong>Excluir minha conta</strong><span>Remove permanentemente sua conta e os dados associados.</span></div><button className="button button-danger" onClick={() => setDangerAction('delete')}>Excluir conta</button></div>
        </section>
      </div>

      <aside className="settings-side">
        <div className="plan-current-card">
          <div className="plan-current-top"><span>PLANO ATUAL</span><span className="plan-pill">{profile.plan}</span></div>
          <div className="plan-current-icon"><Icon name="sparkle" /></div>
          <h2>Seu negócio, do seu jeito.</h2>
          <p>Seu plano atual dá acesso às ferramentas essenciais para começar.</p>
          <div className="plan-feature"><Icon name="check" /> Cadastro de clientes</div>
          <div className="plan-feature"><Icon name="check" /> Agenda de compromissos</div>
          <div className="plan-feature"><Icon name="check" /> Exportação dos seus dados</div>
        </div>
        <div className="plan-option-card"><span className="plan-option-tag">MAIS POSSIBILIDADES</span><h3>MSO Plus</h3><div className="plan-price">R$ 99<span>/ mês ou R$ 99/ano</span></div><p>Inclui acesso ao assistente com IA avançada.</p><div className="plan-actions"><button className="button button-secondary" type="button" disabled={billingBusy || ['Active', 'Pending', 'PastDue'].includes(profile.billingStatus)} onClick={() => void startCheckout('Plus', 'Monthly')}>Assinar mensal</button><button className="button button-primary" type="button" disabled={billingBusy || ['Active', 'Pending', 'PastDue'].includes(profile.billingStatus)} onClick={() => void startCheckout('Plus', 'Annual')}>Assinar anual</button></div></div>
        <div className="plan-option-card plan-option-pro"><span className="plan-option-tag">PARA IR MAIS LONGE</span><h3>MSO Professional</h3><div className="plan-price">R$ 150<span>/ mês ou R$ 150/ano</span></div><p>Assistente com IA avançada para sua rotina.</p><div className="plan-actions"><button className="button button-secondary" type="button" disabled={billingBusy || ['Active', 'Pending', 'PastDue'].includes(profile.billingStatus)} onClick={() => void startCheckout('Professional', 'Monthly')}>Assinar mensal</button><button className="button button-primary" type="button" disabled={billingBusy || ['Active', 'Pending', 'PastDue'].includes(profile.billingStatus)} onClick={() => void startCheckout('Professional', 'Annual')}>Assinar anual</button></div></div>
        <p className="annual-note">Os valores anuais são R$ 99 no Plus e R$ 150 no Professional.</p>
      </aside>
      {dangerAction && (
        <DangerActionDialog
          action={dangerAction}
          onClose={() => setDangerAction(null)}
          onConfirm={async (password) => {
            if (dangerAction === 'erase') await onEraseData()
            else await onDeleteAccount(password)
          }}
        />
      )}
    </div>
  )
}

function billingStatusLabel(status: string): string {
  switch (status) {
    case 'Pending': return 'Aguardando pagamento'
    case 'Active': return 'Ativa'
    case 'Cancelled': return 'Cancelada'
    case 'PastDue': return 'Pagamento pendente'
    default: return 'Inativa'
  }
}

function PasswordChangeForm({ businessName, onChange }: { businessName: string; onChange: (currentPassword: string, newPassword: string) => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    const currentPassword = String(values.get('currentPassword'))
    const newPassword = String(values.get('newPassword'))
    const confirmPassword = String(values.get('confirmPassword'))
    if (newPassword !== confirmPassword) {
      setError('As senhas novas não coincidem.')
      return
    }
    if (newPassword.length < 10 || !/[A-Z]/.test(newPassword) || !/[a-z]/.test(newPassword) || !/\d/.test(newPassword)) {
      setError('Use pelo menos 10 caracteres, incluindo maiúscula, minúscula e número.')
      return
    }
    if (newPassword.toLocaleLowerCase() === businessName.toLocaleLowerCase()) {
      setError('A senha não pode ser igual ao nome do negócio.')
      return
    }

    setBusy(true)
    setError('')
    try {
      await onChange(currentPassword, newPassword)
    } catch (reason) {
      setError(showApiError(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="password-change-form" onSubmit={submit}>
      <label className="form-field"><span className="field-label">Senha atual</span><input className="plain-input" type="password" name="currentPassword" autoComplete="current-password" required /></label>
      <div className="modal-form-grid"><label className="form-field"><span className="field-label">Nova senha</span><input className="plain-input" type="password" name="newPassword" autoComplete="new-password" minLength={10} required /></label><label className="form-field"><span className="field-label">Confirmar senha</span><input className="plain-input" type="password" name="confirmPassword" autoComplete="new-password" minLength={10} required /></label></div>
      <p className="field-hint">Mínimo de 10 caracteres, com letra maiúscula, minúscula e número.</p>
      {error && <p className="form-error">{error}</p>}
      <div className="form-footer"><span>Você precisará entrar novamente após a alteração.</span><button className="button button-secondary" disabled={busy}>{busy ? 'Atualizando...' : 'Alterar senha'}</button></div>
    </form>
  )
}

function DangerActionDialog({ action, onClose, onConfirm }: { action: 'erase' | 'delete'; onClose: () => void; onConfirm: (password: string) => Promise<void> }) {
  const [phrase, setPhrase] = useState('')
  const [password, setPassword] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const word = action === 'erase' ? 'APAGAR' : 'EXCLUIR'

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      await onConfirm(password)
      onClose()
    } catch (reason) {
      setError(showApiError(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal title={action === 'erase' ? 'Apagar dados do negócio?' : 'Excluir sua conta?'} description={action === 'erase' ? 'Clientes e compromissos serão removidos permanentemente.' : 'Sua conta e todos os dados associados serão removidos permanentemente.'} onClose={onClose}>
      <form className="modal-form" onSubmit={submit}>
        {action === 'delete' && <label className="form-field"><span className="field-label">Confirme sua senha</span><input className="plain-input" type="password" value={password} onChange={(event) => setPassword(event.target.value)} autoComplete="current-password" required /></label>}
        <label className="form-field"><span className="field-label">Digite <strong>{word}</strong> para confirmar</span><input className="plain-input" value={phrase} onChange={(event) => setPhrase(event.target.value)} autoComplete="off" required /></label>
        {error && <p className="form-error">{error}</p>}
        <div className="modal-actions"><button type="button" className="button button-secondary" onClick={onClose}>Cancelar</button><button className="button button-danger" disabled={busy || phrase !== word || (action === 'delete' && !password)}>{busy ? 'Processando...' : action === 'erase' ? 'Apagar dados' : 'Excluir conta'}</button></div>
      </form>
    </Modal>
  )
}

function EmptyState({ icon, title, body, action, onAction }: { icon: IconName; title: string; body: string; action?: string; onAction?: () => void }) {
  return (
    <div className="empty-state">
      <div className="empty-state-icon"><Icon name={icon} /></div>
      <h3>{title}</h3>
      <p>{body}</p>
      {action && onAction && <button className="button button-secondary" onClick={onAction}><Icon name="plus" />{action}</button>}
    </div>
  )
}

function ClientDialog({ client, onClose, onSave }: { client?: Client; onClose: () => void; onSave: (input: ClientInput, current?: Client) => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    try {
      await onSave({
        name: String(values.get('name')).trim(),
        email: String(values.get('email')).trim() || null,
        phone: String(values.get('phone')).trim() || null,
        notes: String(values.get('notes')).trim() || null,
      }, client)
    } catch (reason) {
      setError(showApiError(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal title={client ? 'Editar cliente' : 'Novo cliente'} description="Mantenha os dados importantes sempre à mão." onClose={onClose}>
      <form className="modal-form" onSubmit={submit}>
        <FormField label="Nome completo" name="name" placeholder="Nome do cliente" icon="user" required maxLength={120} defaultValue={client?.name} />
        <div className="modal-form-grid"><FormField label="E-mail" name="email" placeholder="cliente@email.com" icon="mail" type="email" defaultValue={client?.email ?? ''} /><FormField label="Telefone" name="phone" placeholder="(00) 00000-0000" icon="phone" type="tel" defaultValue={client?.phone ?? ''} /></div>
        <label className="form-field"><span className="field-label">Observações <span className="optional-label">OPCIONAL</span></span><textarea className="plain-input notes-input" name="notes" placeholder="Detalhes importantes sobre este cliente..." maxLength={1000} defaultValue={client?.notes ?? ''} /></label>
        {error && <p className="form-error">{error}</p>}
        <div className="modal-actions"><button type="button" className="button button-secondary" onClick={onClose}>Cancelar</button><button className="button button-primary" disabled={busy}>{busy ? 'Salvando...' : client ? 'Salvar alterações' : 'Cadastrar cliente'}</button></div>
      </form>
    </Modal>
  )
}

function AppointmentDialog({ appointment, clients, onClose, onSave }: { appointment?: Appointment; clients: Client[]; onClose: () => void; onSave: (input: AppointmentInput, current?: Appointment) => Promise<void> }) {
  const [defaultTimes] = useState(() => {
    const start = new Date()
    start.setMinutes(0, 0, 0)
    start.setHours(start.getHours() + 1)
    return {
      start: localDateTimeValue(start),
      end: localDateTimeValue(new Date(start.getTime() + 60 * 60 * 1000)),
    }
  })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    const startsAt = new Date(String(values.get('startsAt')))
    const endsAt = new Date(String(values.get('endsAt')))
    if (Number.isNaN(startsAt.getTime()) || Number.isNaN(endsAt.getTime()) || endsAt <= startsAt) {
      setError('O horário de término precisa ser depois do horário de início.')
      return
    }
    setBusy(true)
    setError('')
    try {
      await onSave({
        title: String(values.get('title')).trim(),
        clientId: String(values.get('clientId')) || null,
        startsAt: startsAt.toISOString(),
        endsAt: endsAt.toISOString(),
        notes: String(values.get('notes')).trim() || null,
      }, appointment)
    } catch (reason) {
      setError(showApiError(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal title={appointment ? 'Editar compromisso' : 'Novo compromisso'} description="Escolha os detalhes para organizar seu horário." onClose={onClose}>
      <form className="modal-form" onSubmit={submit}>
        <label className="form-field"><span className="field-label">Título</span><input className="plain-input" name="title" placeholder="Ex.: Reunião com cliente" required maxLength={200} defaultValue={appointment?.title ?? ''} /></label>
        <label className="form-field"><span className="field-label">Cliente <span className="optional-label">OPCIONAL</span></span><select className="plain-input" name="clientId" defaultValue={appointment?.clientId ?? ''}><option value="">Sem cliente vinculado</option>{clients.map((client) => <option key={client.id} value={client.id}>{client.name}</option>)}</select></label>
        <div className="modal-form-grid"><label className="form-field"><span className="field-label">Início</span><input className="plain-input" type="datetime-local" name="startsAt" required defaultValue={appointment ? localDateTimeValue(new Date(appointment.startsAt)) : defaultTimes.start} /></label><label className="form-field"><span className="field-label">Término</span><input className="plain-input" type="datetime-local" name="endsAt" required defaultValue={appointment ? localDateTimeValue(new Date(appointment.endsAt)) : defaultTimes.end} /></label></div>
        <label className="form-field"><span className="field-label">Observações <span className="optional-label">OPCIONAL</span></span><textarea className="plain-input notes-input" name="notes" placeholder="Uma informação para lembrar..." maxLength={1000} defaultValue={appointment?.notes ?? ''} /></label>
        {error && <p className="form-error">{error}</p>}
        <div className="modal-actions"><button type="button" className="button button-secondary" onClick={onClose}>Cancelar</button><button className="button button-primary" disabled={busy}>{busy ? 'Salvando...' : appointment ? 'Salvar alterações' : 'Agendar horário'}</button></div>
      </form>
    </Modal>
  )
}

function Modal({ title, description, onClose, children }: { title: string; description: string; onClose: () => void; children: ReactNode }) {
  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape') onClose()
    }
    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [onClose])

  return (
    <div className="modal-backdrop" onMouseDown={(event) => { if (event.target === event.currentTarget) onClose() }}>
      <section className="modal-card" role="dialog" aria-modal="true" aria-labelledby="modal-title">
        <div className="modal-heading"><div><h2 id="modal-title">{title}</h2><p>{description}</p></div><button className="icon-button" aria-label="Fechar" onClick={onClose}><Icon name="close" /></button></div>
        {children}
      </section>
    </div>
  )
}

export default App
