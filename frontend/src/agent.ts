import { agentRequest } from './api'
import type { DocumentView } from './gateway'

export interface ChoiceItem {
  id: string
  title: string
  subtitle?: string | null
}

export interface DraftView {
  draftId: number
  state: string
  document: DocumentView
}

export interface ConfirmBlock {
  tokenId: string
  expiresAt: string
  document: DocumentView
  requiresExplicit: boolean
}

export interface ToolError {
  code: string
  message: string
  retryable: boolean
}

export interface TurnBlock {
  type: 'text' | 'choices' | 'draft' | 'confirm' | 'error' | 'data'
  text?: string | null
  items?: ChoiceItem[] | null
  draft?: DraftView | null
  confirm?: ConfirmBlock | null
  error?: ToolError | null
  data?: unknown
}

export interface SessionCreate {
  sessionId: string
  clientId: number
  expiresAt: string
}

export interface MessageResponse {
  sessionId: string
  blocks: TurnBlock[]
  state: string
}

export interface TraceResponse {
  trace: string[]
}

export const createSession = () =>
  agentRequest<SessionCreate>('/api/agent/v1/sessions', { method: 'POST' })

export const sendMessage = (sessionId: string, text: string) =>
  agentRequest<MessageResponse>(
    `/api/agent/v1/sessions/${encodeURIComponent(sessionId)}/messages`,
    { method: 'POST', body: JSON.stringify({ text }) },
  )

export const trace = (sessionId: string) =>
  agentRequest<TraceResponse>(`/api/agent/v1/sessions/${encodeURIComponent(sessionId)}/trace`)
