import { gatewayRequest, setToken } from './api'

export interface StatusView {
  id: number
  name: string
  iconName: string | null
  statusColor: string | null
}

export interface CounterpartyView {
  name: string | null
  unp: string | null
  account: string | null
  bank: string | null
  bic: string | null
}

export interface AttributeView {
  enumName: string
  value: string | null
}

export interface DocumentView {
  id: number
  docType: string
  status: StatusView
  isFavorite: boolean
  number: string | null
  date: string | null
  amount: string | null
  currency: string | null
  counterparty: CounterpartyView
  debitAccount: string | null
  purpose: string | null
  attributes: AttributeView[]
}

export interface AccountView {
  number: string
  currency: string
  balance: string
  isPrimary: boolean
}

export interface ClientView {
  id: number
  name: string
  unp: string
  branchBic: string
  branchName: string
  address: string
  accounts: string[]
}

export interface ClientSummaryView {
  id: number
  name: string
  unp: string
  type: string
}

export interface DashboardView {
  client: ClientView
  accounts: AccountView[]
  counterparties: CounterpartyView[]
  documents: DocumentView[]
}

export interface LoginResponse {
  accessToken: string
  clientId: number
  expiresAt: string
}

export interface ConfirmResponse {
  status: string
  documentId?: number | string
  auditId?: string
  error?: string
  message?: string
}

export interface DocumentQuery {
  statusId?: number
  isFavorite?: boolean
  search?: string
  dateFrom?: string
  dateTo?: string
  limit?: number
  offset?: number
}

export const DEFAULT_CLIENT_ID = 2000000020

export async function login(clientId: number): Promise<LoginResponse> {
  const result = await gatewayRequest<LoginResponse>(
    '/api/gateway/v1/auth/dev-login',
    { method: 'POST', body: JSON.stringify({ clientId }) },
    { auth: false },
  )
  setToken(result.accessToken)
  return result
}

export const clients = () =>
  gatewayRequest<ClientSummaryView[]>('/api/gateway/v1/cabinet/clients')

export const dashboard = () =>
  gatewayRequest<DashboardView>('/api/gateway/v1/cabinet/dashboard')

export function documents(query: DocumentQuery = {}) {
  const params = new URLSearchParams()
  if (query.statusId !== undefined) params.set('statusId', String(query.statusId))
  if (query.isFavorite !== undefined) params.set('isFavorite', String(query.isFavorite))
  if (query.search) params.set('search', query.search)
  if (query.dateFrom) params.set('dateFrom', query.dateFrom)
  if (query.dateTo) params.set('dateTo', query.dateTo)
  if (query.limit !== undefined) params.set('limit', String(query.limit))
  if (query.offset !== undefined) params.set('offset', String(query.offset))
  const suffix = params.toString() ? `?${params}` : ''
  return gatewayRequest<DocumentView[]>(`/api/gateway/v1/cabinet/documents${suffix}`)
}

export const document = (id: number) =>
  gatewayRequest<DocumentView>(`/api/gateway/v1/cabinet/documents/${id}`)

export function saveDocument(attributes: Record<string, string | null>, id?: number) {
  return id
    ? gatewayRequest<DocumentView>(`/api/gateway/v1/cabinet/documents/${id}`, {
        method: 'PATCH',
        body: JSON.stringify({ attributes }),
      })
    : gatewayRequest<DocumentView>('/api/gateway/v1/cabinet/documents', {
        method: 'POST',
        body: JSON.stringify({ attributes }),
      })
}

export const setFavorite = (id: number, isFavorite: boolean) =>
  gatewayRequest<DocumentView>(`/api/gateway/v1/cabinet/documents/${id}`, {
    method: 'PATCH',
    body: JSON.stringify({ isFavorite }),
  })

export type SignResult = DocumentView | { status: string; error?: string; message?: string }

export const signDocument = (id: number) =>
  gatewayRequest<SignResult>(`/api/gateway/v1/cabinet/documents/${id}/sign`, { method: 'POST' })

export const confirm = (tokenId: string, decision: 'approve' | 'decline') =>
  gatewayRequest<ConfirmResponse>(
    `/api/gateway/v1/confirmations/${encodeURIComponent(tokenId)}`,
    { method: 'POST', body: JSON.stringify({ decision }) },
  )

export const balance = (account: string) =>
  gatewayRequest<AccountView>(
    `/api/gateway/v1/cabinet/accounts/${encodeURIComponent(account)}/balance`,
  )
