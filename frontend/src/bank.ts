import clients from './fixtures/clients.json'
import balances from './fixtures/balances.json'
import counterparties from './fixtures/counterparties.json'
import documents from './fixtures/documents.json'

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

// Each organization has its own set of demo documents in this browser.
export function demoBank(clientId: number) {
  const data = fixtureDashboard(clientId)
  const prefix = `tit.demo.v1.${clientId}.`
  const records = new Map(data.documents.map(item => [item.id, item]))
  for (let index = 0; index < localStorage.length; index++) {
    const key = localStorage.key(index)
    if (!key?.startsWith(prefix)) continue
    const raw = JSON.parse(localStorage.getItem(key)!) as BankDocument
    records.set(raw.id, asDocument(raw, data.accounts))
  }

  function store(raw: BankDocument) {
    localStorage.setItem(prefix + raw.id, JSON.stringify(raw))
    const item = asDocument(raw, data.accounts)
    records.set(raw.id, item)
    return item
  }
  function editable(id: number) {
    const existing = localStorage.getItem(prefix + id)
    const item = existing ? asDocument(JSON.parse(existing), data.accounts) : records.get(id)
    if (!item || ![17000, 17010].includes(item.statusId)) throw new Error('Документ уже недоступен для редактирования')
    return item
  }
  return {
    ...data,
    documents: [...records.values()].sort((a, b) => b.id - a.id),
    save(id: number | undefined, attributes: Attribute[], ready: boolean) {
      const previous = id === undefined ? undefined : editable(id)
      const date = previous?.date ?? new Intl.DateTimeFormat('ru-RU').format(new Date())
      // A random 48-bit ID keeps drafts created in different tabs independent.
      const random = crypto.getRandomValues(new Uint32Array(2))
      const documentId = id ?? random[0] * 65536 + (random[1] & 65535)
      return store({ id: documentId, attributes: [...attributes, { enumName: fields.date, value: date }],
        status: { id: ready ? 17010 : 17000 }, isFavorite: previous?.favorite ?? false })
    },
    sign(id: number) {
      const item = editable(id)
      if (item.statusId !== 17010) throw new Error('Сначала подготовьте документ к подписанию')
      return store({ id, attributes: item.attributes, status: { id: 17020 }, isFavorite: item.favorite })
    },
    favorite(id: number, value: boolean) {
      const item = editable(id)
      return store({ id, attributes: item.attributes, status: { id: item.statusId }, isFavorite: value })
    },
  }
}
