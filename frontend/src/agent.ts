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
  /** Debit account balance vs this payment, computed by the gateway: ok | tight | insufficient | unavailable. */
  balance?: { status: string; text: string; formula?: string | null } | null
}

export interface ToolError {
  code: string
  message: string
  retryable: boolean
}

export interface ExplanationStep {
  number: number
  action: string
  result: string
  /** ok | empty | error | clarification | confirmation | refused */
  status: string
  source?: string | null
}

export interface ExplanationFact {
  text: string
  source: string
}

export interface ExplanationAssumption {
  text: string
  fragile: boolean
  warning?: string | null
}

export interface ExplanationGap {
  /** no_data | api_error | ambiguous | incomplete | refused | limit */
  kind: string
  what: string
  impact: string
  suggestion?: string | null
}

export interface ExplanationConfirmation {
  status: string
  text: string
  auditRef?: string | null
}

export interface Explanation {
  request: string
  summary: string
  steps: ExplanationStep[]
  facts: ExplanationFact[]
  calculations: string[]
  assumptions: ExplanationAssumption[]
  gaps: ExplanationGap[]
  conclusion?: string | null
  basis: string
  confirmation?: ExplanationConfirmation | null
}

export interface TurnBlock {
  type: 'text' | 'choices' | 'draft' | 'confirm' | 'error' | 'data' | 'explain'
  text?: string | null
  items?: ChoiceItem[] | null
  draft?: DraftView | null
  confirm?: ConfirmBlock | null
  error?: ToolError | null
  data?: unknown
  explanation?: Explanation | null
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
    `/api/agent/v1/sessions/${encodeURIComponent(sessionId)}/messages?view=customer`,
    { method: 'POST', body: JSON.stringify({ text }) },
  )

export const trace = (sessionId: string) =>
  agentRequest<TraceResponse>(`/api/agent/v1/sessions/${encodeURIComponent(sessionId)}/trace`)

export interface ExplainResponse {
  sessionId: string
  explanation: Explanation
}

export const explain = (sessionId: string) =>
  agentRequest<ExplainResponse>(`/api/agent/v1/sessions/${encodeURIComponent(sessionId)}/explain?view=customer`)

export interface KnowledgeReply {
  text: string
  sources: { title: string; url: string; version: string; text: string }[]
  mode: 'generated' | 'extractive' | 'clarify' | 'unknown'
  suggestions: string[]
}

export const askKnowledge = (question: string, mobile: boolean) =>
  agentRequest<KnowledgeReply>('/api/agent/v1/knowledge', {
    method: 'POST', body: JSON.stringify({ question, device: mobile ? 'mobile' : 'desktop' }),
  })
