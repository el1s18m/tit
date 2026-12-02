const GATEWAY_URL = normalize(import.meta.env.VITE_GATEWAY_URL, 'http://localhost:5021')
const AGENT_URL = normalize(import.meta.env.VITE_AGENT_URL, 'http://localhost:5000')

function normalize(value: string | undefined, fallback: string): string {
  return (value && value.trim() ? value : fallback).replace(/\/+$/, '')
}

export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly code?: string,
    readonly retryable = false,
  ) {
    super(message)
    this.name = 'ApiError'
  }
}

let token: string | null = null
let reauth: (() => Promise<void>) | null = null

export function setToken(value: string | null) {
  token = value
}

export function setReauth(handler: (() => Promise<void>) | null) {
  reauth = handler
}

interface RequestOptions {
  auth?: boolean
  retry?: boolean
}

/**
 * One fetch layer for both services: bearer header, error envelope and a single
 * dev-login retry on 401. Network failures surface as retryable ApiError.
 */
export async function request<T>(
  service: 'gateway' | 'agent',
  path: string,
  init: RequestInit = {},
  options: RequestOptions = {},
): Promise<T> {
  const { auth = true, retry = true } = options
  const headers = new Headers(init.headers)
  if (auth && token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json')

  let response: Response
  try {
    response = await fetch(baseUrl(service) + path, { ...init, headers })
  } catch {
    throw new ApiError(0, 'Сервис недоступен. Проверьте, что бэкенд запущен.', 'NETWORK', true)
  }

  if (response.status === 401 && auth && retry && reauth) {
    await reauth()
    return request<T>(service, path, init, { auth, retry: false })
  }

  const text = await response.text()
  const body = text ? safeJson(text) : null

  if (!response.ok) {
    // Errors come either as { error: "text" } or as { status, error: { code, message } }.
    const nested = body?.error && typeof body.error === 'object' ? body.error : null
    throw new ApiError(
      response.status,
      body?.message ?? nested?.message ?? (typeof body?.error === 'string' ? body.error : null) ?? `Запрос не выполнен (${response.status})`,
      nested?.code ?? body?.status ?? (typeof body?.error === 'string' ? body.error : undefined),
      nested?.retryable ?? body?.retryable ?? response.status >= 500,
    )
  }

  return body as T
}

export const gatewayRequest = <T>(path: string, init?: RequestInit, options?: RequestOptions) =>
  request<T>('gateway', path, init, options)

export const agentRequest = <T>(path: string, init?: RequestInit, options?: RequestOptions) =>
  request<T>('agent', path, init, options)

function baseUrl(service: 'gateway' | 'agent'): string {
  return service === 'gateway' ? GATEWAY_URL : AGENT_URL
}

function safeJson(value: string): any {
  try {
    return JSON.parse(value)
  } catch {
    return { error: value }
  }
}
