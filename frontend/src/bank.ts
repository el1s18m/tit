import clients from '../../src/Tit.BankMock/Fixtures/clients.json'
import balances from '../../src/Tit.BankMock/Fixtures/balances.json'
import counterparties from '../../src/Tit.BankMock/Fixtures/counterparties.json'
import documents from '../../src/Tit.BankMock/Fixtures/documents.json'

export const organizations = clients
export const statuses: Record<number, string> = {
  17000: 'Черновик', 17010: 'На подпись', 17020: 'Принят банком', 17030: 'Отклонён', 17041: 'Исполнен',
}
export const fields = {
  name: 'COMMON_COLUMNS_CONTRAGENT',
  purpose: 'PAYMENT_PURPOSE',
  amount: 'COMMON_COLUMNS_AMOUNT',
  date: 'COMMON_COLUMNS_DOC_DATE',
  number: 'COMMON_COLUMNS_DOC_NUMBER',
  debit: 'COMMON_COLUMNS_CUSTOMER_ACCOUNT',
  credit: 'COMMON_COLUMNS_CONTRAGENT_ACCOUNT',
  unp: 'COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER',
  bic: 'COMMON_COLUMNS_CONTRAGENT_BANK_BIC',
  currency: 'COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE',
} as const

export interface Account { title: string; number: string; currency: string; balance: number }
export interface Counterparty { name: string; unp: string; account: string; bank: string; bic: string }
interface Profile { Id: number; name: string; unp: string; accounts: string[]; lawAddress: { address: string }; branch: { bic: string | null; nameBic: string } }
export interface Attribute { enumName: string; value: string | null }
export interface BankDocument { id: number; attributes: Attribute[]; status: { id: number }; isFavorite: boolean }
export interface DocumentItem {
  id: number; name: string; purpose: string; amount: number; currency: string; date: string;
  status: string; statusId: number; favorite: boolean; account: string; attributes: Attribute[];
}

export function asDocument(doc: BankDocument, accounts: Account[]): DocumentItem {
  const values = Object.fromEntries(doc.attributes.map(({ enumName, value }) => [enumName, value]))
  const account = values[fields.debit] || ''
  return {
    id: doc.id, name: values[fields.name] || 'Новый платёж', purpose: values[fields.purpose] || 'Назначение не указано',
    amount: -(Number(values[fields.amount]) || 0), currency: accounts.find(item => item.number === account)?.currency || 'BYN',
    date: values[fields.date] || '—', status: statuses[doc.status.id] || 'Неизвестный статус',
    statusId: doc.status.id, favorite: doc.isFavorite, account, attributes: doc.attributes,
  }
}

export function fixtureDashboard(id: number) {
  const client = clients.find(item => item.id === id)
  if (!client) throw new Error('Организация отсутствует в фикстурах')
  const accounts = client.accounts.map((number, index) => {
    const balance = balances.find(item => item.accountNumber === number)
    return { title: index ? 'Расчётный счёт' : 'Основной счёт', number, currency: 'BYN', balance: Number(balance?.amount ?? 0) }
  })
  return {
    client, accounts, counterparties: counterparties.filter(item => item.clientId === id),
    documents: documents.filter(item => item.clientId === id).map(item => asDocument({
      id: item.id, status: { id: item.status }, isFavorite: false,
      attributes: Object.entries({
        [fields.name]: item.counterparty, [fields.purpose]: item.purpose, [fields.amount]: item.amount,
        [fields.date]: item.docDate, [fields.number]: item.docNumber, [fields.debit]: item.debitAccount,
        [fields.credit]: item.account, [fields.unp]: item.unp, [fields.bic]: item.bic,
      }).map(([enumName, value]) => ({ enumName, value })),
    }, accounts)).reverse(),
  }
}

export function bankClient(id: number) {
  const base = `/api/v1/clients/${id}`
  const postId = 1100000025
  let token: { value: string; expires: number } | undefined

  async function json<T>(path: string, init?: RequestInit): Promise<T> {
    const response = await fetch(path, { ...init, signal: AbortSignal.timeout(7000) })
    if (!response.ok) {
      const error = await response.json().catch(() => null)
      throw new Error(error?.message ?? `Банк вернул HTTP ${response.status}`)
    }
    return response.json()
  }
  async function request<T>(path: string, method = 'GET', body?: unknown, key?: string) {
    if (!token || token.expires <= Date.now()) {
      const result = await json<{ accessToken: string; expiresIn: number }>(`/_dev/token?clientId=${id}&postId=${postId}`, { method: 'POST' })
      token = { value: result.accessToken, expires: Date.now() + (result.expiresIn - 15) * 1000 }
    }
    return json<T>(path, {
      method,
      headers: {
        Authorization: `Bearer ${token.value}`,
        ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
        ...(key ? { 'X-Idempotency-Key': key } : {}),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  }
  async function listDocuments() {
    const all: BankDocument[] = []
    for (let offset = 0; ; offset += 100) {
      const page = await request<BankDocument[]>(`${base}/documents?limit=100&offset=${offset}`)
      all.push(...page)
      if (page.length < 100) return all.reverse()
    }
  }
  return {
    async dashboard() {
      const profile = await request<Profile>(base)
      const [docs, payees, accountList] = await Promise.all([
        listDocuments(), request<Counterparty[]>(`${base}/counterparties`),
        Promise.all(profile.accounts.map(async (number, index) => {
          const data = await request<{ currency: { alphaCode: string }; balance: string }>(`/api/v1/accounts/${encodeURIComponent(number)}/balance`)
          return { title: index ? 'Расчётный счёт' : 'Основной счёт', number, currency: data.currency.alphaCode, balance: Number(data.balance) }
        })),
      ])
      return { client: profile, accounts: accountList, counterparties: payees, documents: docs.map(doc => asDocument(doc, accountList)) }
    },
    create: (key: string) => request<{ id: number }>(`${base}/documents`, 'POST', {
      docType: 'PAYDOCBY', serviceType: 'INTERNET_CLIENT', customerCreatorId: id,
    }, key),
    patch: (documentId: number, attributes: Attribute[], isFavorite?: boolean) =>
      request<BankDocument>(`${base}/documents/${documentId}`, 'PATCH', { attributes, isFavorite }),
    sign: (documentId: number, key: string) => request<BankDocument>(`${base}/documents/${documentId}/sign`, 'POST', {
      signerId: id, postClientSignerId: postId, signType: 'MOBILE_ECP', signature: 'ZGVtby1zaWduYXR1cmU=',
    }, key),
  }
}

export function idempotencyKey() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('')
}
