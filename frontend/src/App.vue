<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { Activity, BookOpen, Clock, Info, LockKeyhole, Mail, Menu, MessageCircle, SquarePlus, UserRound, ArrowUpRight, Bell, Building2, Check, ChevronDown, ChevronRight, CircleHelp, Copy, CreditCard, Download, FileText, House, LayoutGrid, ListFilter, Plus, Search, Send, Sparkles, Star, Wallet, X } from 'lucide-vue-next'
import { ApiError, setReauth } from './api'
import * as gateway from './gateway'
import type { AccountView, ClientSummaryView, ClientView, CounterpartyView, DocumentView } from './gateway'
import * as agent from './agent'
import type { ChoiceItem, ConfirmBlock, Explanation, TurnBlock } from './agent'
import MarkdownMessage from './MarkdownMessage.vue'
import ExplanationCard from './ExplanationCard.vue'
import { amountOf, money } from './format'
import { useChatBubble } from './useChatBubble'

const fields = {
  name: 'COMMON_COLUMNS_CONTRAGENT',
  purpose: 'PAYMENT_PURPOSE',
  amount: 'COMMON_COLUMNS_AMOUNT',
  unp: 'COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER',
  credit: 'COMMON_COLUMNS_CONTRAGENT_ACCOUNT',
  bic: 'COMMON_COLUMNS_CONTRAGENT_BANK_BIC',
  bank: 'CONTRAGENT_BANK_NAME',
  number: 'COMMON_COLUMNS_DOC_NUMBER',
  debit: 'COMMON_COLUMNS_CUSTOMER_ACCOUNT',
}

const navigation = [
  { id: 'home', title: 'Главная', icon: House },
  { id: 'payments', title: 'Платежи', icon: ArrowUpRight },
  { id: 'documents', title: 'Документы', icon: FileText },
  { id: 'products', title: 'Продукты', icon: LayoutGrid },
  { id: 'info', title: 'Инфо', icon: Info },
]
const services = [
  { title: 'Бизнес-карты', text: 'Управляйте картами и расходами сотрудников', icon: CreditCard },
  { title: 'Зарплатный проект', text: 'Выплаты сотрудникам на банковские карты', icon: Wallet },
  { title: 'Проверка контрагента', text: 'Проверьте компанию перед первым платежом', icon: Search },
  { title: 'Эквайринг', text: 'Принимайте оплату в магазине и онлайн', icon: Building2 },
  { title: 'Пакеты услуг', text: 'Подберите тариф для расчётного счёта', icon: LayoutGrid },
  { title: 'Депозиты', text: 'Разместите свободные средства бизнеса', icon: Activity },
]
const mobileNavigation = [
  navigation[0]!, navigation[2]!, { id: 'create', title: 'Создать', icon: SquarePlus }, navigation[3]!, navigation[4]!,
]
const infoGroups = [
  { title: 'Управление', items: [{ label: 'Профиль организации', icon: UserRound, action: 'profile' }, { label: 'Уведомления', icon: Bell, action: 'notifications' }, { label: 'Пароли и безопасность', icon: LockKeyhole, action: 'security' }, { label: 'Журнал действий', icon: BookOpen, action: 'history' }] },
  { title: 'Обратная связь', items: [{ label: 'Написать в чат', icon: MessageCircle, action: 'chat' }, { label: 'Переписка с банком', icon: Mail, action: 'mail' }, { label: 'Шаблоны писем', icon: FileText, action: 'templates' }, { label: 'Контакты', icon: UserRound, action: 'contacts' }, { label: 'Оценить приложение', icon: Star, action: 'rating' }] },
  { title: 'Рахунак', items: [{ label: 'Курсы валют', icon: Activity, action: 'rates' }, { label: 'Отделения на карте', icon: Building2, action: 'branches' }, { label: 'Новости', icon: BookOpen, action: 'news' }, { label: 'Реквизиты', icon: Wallet, action: 'details' }, { label: 'Банковский день', icon: Clock, action: 'hours' }, { label: 'Политика обработки ПД', icon: LockKeyhole, action: 'privacy' }, { label: 'О приложении', icon: Info, action: 'about' }] },
]
const infoLinks: Record<string, string> = { rates: 'https://www.sber-bank.by/currency-rates', branches: 'https://www.sber-bank.by/offices', news: 'https://www.sber-bank.by/news' }

const clients = ref<ClientSummaryView[]>([])
const clientId = ref(gateway.DEFAULT_CLIENT_ID)
const client = ref<ClientView | null>(null)
const documents = ref<DocumentView[]>([])
const accounts = ref<AccountView[]>([])
const counterparties = ref<CounterpartyView[]>([])
const loading = ref(true)
const loadError = ref('')
const saving = ref(false)
const formError = ref('')

const page = ref('home')
const filter = ref('Все')
const search = ref('')
const accountIndex = ref(0)
const menuOpen = ref(false)
const modal = ref('')
const dialog = ref<HTMLDialogElement>()
const selected = ref<DocumentView | null>(null)
const service = ref('')
const companyQuery = ref('')
const companyResult = ref<CounterpartyView[]>([])
const companySearched = ref(false)
const toast = ref('')
const noticeRead = ref(false)
const blocked = ref(false)

const documentFilters = [
  { label: 'Все' },
  { label: 'На подпись', statusId: 17010 },
  { label: 'Черновик', statusId: 17000 },
  { label: 'Исполнен', statusId: 17041 },
  { label: 'Принят банком', statusId: 17020 },
  { label: 'Отклонён', statusId: 17030 },
  { label: 'Избранное', favorite: true },
]

interface Row {
  id: number
  statusId: number
  status: string
  favorite: boolean
  amount: number
  currency: string
  name: string
  purpose: string
  date: string
  account: string
  number: string
  raw: DocumentView
}

const org = computed(() => (client.value?.name ?? 'Организация').replace(/^Индивидуальный предприниматель /, 'ИП '))
const account = computed(() => {
  const raw = accounts.value[accountIndex.value]
  return {
    title: raw ? (raw.currency === 'BYN' ? 'Расчётный счёт' : `Счёт в ${raw.currency}`) : 'Счёт отсутствует',
    number: raw?.number ?? '',
    currency: raw?.currency ?? 'BYN',
    balance: amountOf(raw?.balance),
  }
})
const pending = computed(() => documents.value.filter(d => d.status.id === 17010).length)
const heading = computed(() => navigation.find(item => item.id === page.value)?.title ?? 'Обзор')
const infoTitle = computed(() => infoGroups.flatMap(group => group.items).find(item => item.action === modal.value)?.label ?? 'Поддержка')

function toRow(document: DocumentView): Row {
  return {
    id: document.id,
    statusId: document.status.id,
    status: document.status.name,
    favorite: document.isFavorite,
    amount: amountOf(document.amount),
    currency: document.currency ?? 'BYN',
    name: document.counterparty.name ?? document.number ?? 'Платёжный документ',
    purpose: document.purpose ?? '',
    date: document.date ?? '',
    account: document.debitAccount ?? '',
    number: document.number ?? '',
    raw: document,
  }
}

const rows = computed(() => {
  const active = documentFilters.find(entry => entry.label === filter.value) ?? documentFilters[0]!
  const text = search.value.trim().toLowerCase()
  return documents.value
    .filter(document => {
      if (active.statusId !== undefined && document.status.id !== active.statusId) return false
      if (active.favorite && !document.isFavorite) return false
      if (page.value === 'home' && account.value.number && document.debitAccount !== account.value.number) return false
      return true
    })
    .map(toRow)
    .filter(row => (row.name + ' ' + row.purpose).toLowerCase().includes(text))
})

const themeHues = [185, 205, 230, 258, 280, 320, 348, 18, 38, 145]
const themeHue = ref(185)
function applyTheme(hue: number) {
  themeHue.value = hue
  document.documentElement.style.setProperty('--hue', String(hue))
  localStorage.setItem('theme-hue', String(hue))
}
function shuffleTheme(event: MouseEvent) {
  const target = event.target as HTMLElement
  if (target.closest('button, select, a, label, input')) return
  const options = themeHues.filter(hue => hue !== themeHue.value)
  applyTheme(options[Math.floor(Math.random() * options.length)]!)
}

function describe(error: unknown): string {
  if (error instanceof ApiError) return error.message
  if (error instanceof Error) return error.message
  return 'Неизвестная ошибка'
}

async function loadAll(id = clientId.value) {
  loading.value = true
  loadError.value = ''
  try {
    await gateway.login(id)
    clientId.value = id
    const [list, data] = await Promise.all([gateway.clients(), gateway.dashboard()])
    clients.value = list
    client.value = data.client
    accounts.value = data.accounts
    counterparties.value = data.counterparties
    documents.value = data.documents
    accountIndex.value = 0
    filter.value = 'Все'
    search.value = ''
    messages.value = []
    sessionId.value = null
    decided.value = {}
  } catch (error) {
    loadError.value = describe(error)
  } finally {
    loading.value = false
  }
}

async function refreshDocuments() {
  try {
    documents.value = await gateway.documents({ limit: 100 })
  } catch (error) {
    notify(describe(error))
  }
}

onMounted(async () => {
  const stored = Number(localStorage.getItem('theme-hue'))
  applyTheme(themeHues.includes(stored) ? stored : 185)
  setReauth(async () => { await gateway.login(clientId.value) })
  await loadAll()
})

async function switchClient(id: number) {
  if (id === clientId.value) return closeModal()
  closeModal()
  await loadAll(id)
  navigate('home')
}

function notify(text: string) {
  toast.value = text
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => { toast.value = '' }, 3400)
}
let toastTimer: ReturnType<typeof setTimeout>

async function openModal(id: string) {
  formError.value = ''
  modal.value = id
  await nextTick()
  if (!dialog.value?.open) dialog.value?.showModal()
}
function closeModal() { dialog.value?.close() }
function dismissModal() { if (!saving.value) closeModal() }
function openDocument(row: Row) {
  selected.value = row.raw
  void openModal('document')
}
function navigate(id: string, tab = 'Все') {
  if (id === 'create') return createPayment()
  menuOpen.value = false
  page.value = id
  filter.value = tab
  search.value = ''
  window.scrollTo(0, 0)
}

function emptyForm() { return { name: '', amount: '', purpose: '', unp: '', iban: '', bic: '', number: '' } }
const form = ref(emptyForm())
const payeeIndex = ref('')
const paymentAccount = ref('')
let editingId: number | undefined

function createPayment(item?: DocumentView) {
  menuOpen.value = false
  form.value = emptyForm()
  payeeIndex.value = ''
  const bynAccount = accounts.value.find(entry => entry.currency === 'BYN')
  paymentAccount.value = bynAccount?.number ?? ''
  editingId = item?.id
  if (item) {
    const attrs = Object.fromEntries(item.attributes.map(attr => [attr.enumName, attr.value]))
    form.value = {
      name: attrs[fields.name] || '', purpose: attrs[fields.purpose] || '', amount: attrs[fields.amount] || '',
      unp: attrs[fields.unp] || '', iban: attrs[fields.credit] || '', bic: attrs[fields.bic] || '', number: attrs[fields.number] || '',
    }
    paymentAccount.value = item.debitAccount || paymentAccount.value
  }
  void openModal('payment')
}
function selectPayee() {
  const payee = counterparties.value[Number(payeeIndex.value)]
  if (payeeIndex.value === '' || !payee) return
  Object.assign(form.value, { name: payee.name ?? '', unp: payee.unp ?? '', iban: payee.account ?? '', bic: payee.bic ?? '' })
}

const requiredAttributes: [string, string][] = [
  [fields.name, 'получатель'],
  [fields.unp, 'УНП'],
  [fields.credit, 'IBAN получателя'],
  [fields.bic, 'БИК'],
  [fields.number, 'номер документа'],
  [fields.amount, 'сумма'],
  [fields.purpose, 'назначение'],
  [fields.debit, 'счёт списания'],
]

function missingAttributes(document: DocumentView): string {
  const values = Object.fromEntries(document.attributes.map(attr => [attr.enumName, attr.value]))
  return requiredAttributes.filter(([name]) => !values[name]?.trim()).map(([, label]) => label).join(', ')
}

async function savePayment(ready: boolean) {
  if (saving.value) return
  if (!paymentAccount.value) {
    formError.value = 'Для платежа нужен расчётный счёт в BYN.'
    return
  }
  const { name, purpose, unp, iban, bic, number, amount } = form.value
  const normalizedAmount = String(amount).trim().replace(',', '.').replace(/\s/g, '')
  if (normalizedAmount && (!/^\d{1,9}(\.\d{1,2})?$/.test(normalizedAmount) || Number(normalizedAmount) <= 0)) {
    formError.value = 'Укажите положительную сумму с точностью до двух знаков.'
    return
  }
  if (ready && ![name, purpose, unp, iban, bic, number, paymentAccount.value, normalizedAmount].every(value => value.trim())) {
    formError.value = 'Заполните все реквизиты для подписания платежа.'
    return
  }
  const attributes: Record<string, string | null> = {
    [fields.name]: name.trim(), [fields.purpose]: purpose.trim(), [fields.amount]: normalizedAmount,
    [fields.unp]: unp.trim(), [fields.credit]: iban.replace(/\s/g, '').toUpperCase(), [fields.bic]: bic.trim().toUpperCase(),
    [fields.number]: number.trim(), [fields.debit]: paymentAccount.value,
  }
  saving.value = true
  formError.value = ''
  try {
    const saved = await gateway.saveDocument(attributes, editingId)
    await refreshDocuments()
    if (saved.status.id === 17010) {
      closeModal()
      notify('Платёж готов к подписанию')
      navigate('documents', 'На подпись')
    } else if (ready) {
      const missing = missingAttributes(saved)
      formError.value = missing
        ? `Банк оставил документ в черновике. Не хватает: ${missing}.`
        : 'Банк оставил документ в черновике: проверьте реквизиты.'
    } else {
      closeModal()
      notify('Черновик сохранён')
      navigate('documents', 'Черновик')
    }
  } catch (error) {
    formError.value = describe(error)
  } finally {
    saving.value = false
  }
}

async function signDocument(item: DocumentView) {
  if (saving.value) return
  saving.value = true
  formError.value = ''
  try {
    const result = await gateway.signDocument(item.id)
    await refreshDocuments()
    if (!('id' in result)) {
      notify('Банк не подтвердил результат подписи. Статус уточняется — не повторяйте подпись.')
    } else {
      closeModal()
      notify('Платёж подписан банком')
    }
  } catch (error) {
    formError.value = describe(error)
  } finally {
    saving.value = false
  }
}

async function toggleFavorite(item: DocumentView) {
  if (saving.value) return
  saving.value = true
  try {
    await gateway.setFavorite(item.id, !item.isFavorite)
    await refreshDocuments()
  } catch (error) {
    notify(describe(error))
  } finally {
    saving.value = false
  }
}

function isEditable(item: DocumentView) { return item.status.id === 17000 || item.status.id === 17010 }

function findCompany() {
  const query = companyQuery.value.trim().toLowerCase()
  if (!query) return
  companyResult.value = counterparties.value.filter(item => (item.name ?? '').toLowerCase().includes(query) || item.unp === query)
  companySearched.value = true
}

function openInfo(action: string) {
  if (action === 'chat') return openChat()
  if (action === 'history') return navigate('documents')
  void openModal(action)
}
async function copyAccount() {
  const number = account.value.number
  if (!number) return

  try {
    if (navigator.clipboard) {
      await navigator.clipboard.writeText(number)
    } else {
      // The Clipboard API is unavailable when the cabinet is opened over LAN HTTP.
      const field = document.createElement('textarea')
      field.value = number
      field.readOnly = true
      field.style.cssText = 'position:fixed;opacity:0'
      const focus = document.activeElement
      const container = dialog.value?.open ? dialog.value : document.body
      container.append(field)
      try {
        field.select()
        if (!document.execCommand('copy')) throw new Error('Clipboard copy was blocked')
      } finally {
        field.remove()
        if (focus instanceof HTMLElement) focus.focus()
      }
    }
    notify('Номер счёта скопирован')
  } catch { notify('Номер можно скопировать из окна реквизитов') }
}
function downloadStatement() {
  const escaped = (value: string) => '"' + (/^[=+@\-\t\r]/.test(value) ? "'" : '') + value.replaceAll('"', '""') + '"'
  const lines = documents.value
    .filter(document => document.status.id === 17041 && document.debitAccount === account.value.number)
    .map(document => [document.date ?? '', escaped(document.counterparty.name ?? ''), escaped(document.purpose ?? ''), amountOf(document.amount).toFixed(2), document.currency ?? 'BYN'].join(';'))
  const url = URL.createObjectURL(new Blob(['\uFEFFДата;Контрагент;Назначение;Сумма;Валюта\r\n', lines.join('\r\n')], { type: 'text/csv;charset=utf-8;' }))
  const link = document.createElement('a')
  link.href = url
  link.download = `statement-${account.value.currency}.csv`
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
  notify('Выписка подготовлена')
}

function openService(title: string) {
  service.value = title
  companyQuery.value = ''
  companySearched.value = false
  void openModal(title === 'Бизнес-карты' ? 'card' : 'service')
}

// --- Chat ---------------------------------------------------------------

interface ChatMessage {
  id: number
  role: 'user' | 'agent' | 'explain'
  text?: string
  blocks?: TurnBlock[]
  knowledge?: agent.KnowledgeReply
  explanation?: Explanation
  error?: boolean
}

const helpMode = ref(false)
const helpQuestions = ['Как подписать платёж?', 'Как скачать выписку?', 'Какие документы нужны для эквайринга?']
const query = ref('')
const busy = ref(false)
const chatOpen = ref(false)
const chatLog = ref<HTMLElement>()
const chatInput = ref<HTMLInputElement>()
const messages = ref<ChatMessage[]>([])
const sessionId = ref<string | null>(null)
const decided = ref<Record<string, { status: string; auditId?: string }>>({})
const decisionText: Record<string, string> = {
  SIGNED: 'Вы подтвердили — платёж подписан и передан в банк',
  DECLINED: 'Вы отклонили — платёж не отправлен',
  EXPIRED: 'Срок подтверждения истёк — платёж не отправлен',
  UNKNOWN: 'Банк не подтвердил результат — статус уточняется, не повторяйте подпись',
  ALREADY_PROCESSED: 'Решение по этому подтверждению уже принято',
  HASH_MISMATCH: 'Реквизиты изменились после показа — подпись отменена, запросите подтверждение заново',
  FAILED: 'Банк отказал в подписи — платёж не исполнен',
}
const now = ref(Date.now())
setInterval(() => { now.value = Date.now() }, 15000)

function expired(confirm: ConfirmBlock) {
  return new Date(confirm.expiresAt).getTime() <= now.value
}

function clock(iso: string) {
  return new Date(iso).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })
}
const suggestions = ['Какие документы на подпись?', 'Покажи остаток по счёту', 'Подготовь платёж']
let messageSeq = 0
const { button: bubbleButton, style: bubbleStyle, moving: bubbleMoving, start: bubbleStart, move: bubbleMove, finish: bubbleFinish, click: bubbleClick } = useChatBubble(openChat)

async function openChat() {
  chatOpen.value = true
  await nextTick()
  chatInput.value?.focus()
}

async function scrollChat() {
  await nextTick()
  chatLog.value?.scrollTo(0, chatLog.value.scrollHeight)
}

async function ensureSession(): Promise<string | null> {
  if (sessionId.value) return sessionId.value
  try {
    const session = await agent.createSession()
    sessionId.value = session.sessionId
    return session.sessionId
  } catch (error) {
    messages.value.push({ id: ++messageSeq, role: 'agent', text: describe(error), error: true })
    return null
  }
}

async function sendAgentMessage(text = query.value, help = helpMode.value) {
  const question = text.trim()
  if (!question || busy.value) return
  query.value = ''
  messages.value.push({ id: ++messageSeq, role: 'user', text: question })
  busy.value = true
  await openChat()
  await scrollChat()
  const guideQuestion = /^(?:как (?:мне |можно )?(?:подписать|создать|скачать|открыть|добавить|найти|получить выписку)|где (?:находится |найти )?кнопка|какие документы (?:нужны|необходимы)|что нужно для)/iu.test(question)
  if (help || guideQuestion) {
    try {
      const knowledge = await agent.askKnowledge(question, matchMedia('(max-width: 850px)').matches)
      messages.value.push({ id: ++messageSeq, role: 'agent', text: knowledge.text, knowledge })
    } catch (error) {
      messages.value.push({ id: ++messageSeq, role: 'agent', text: describe(error), error: true })
    } finally {
      busy.value = false
      await scrollChat()
    }
    return
  }
  const id = await ensureSession()
  if (!id) {
    busy.value = false
    await scrollChat()
    return
  }
  try {
    const response = await agent.sendMessage(id, question)
    sessionId.value = response.sessionId || id
    messages.value.push({ id: ++messageSeq, role: 'agent', blocks: response.blocks })
    void refreshDocuments()
  } catch (error) {
    messages.value.push({ id: ++messageSeq, role: 'agent', text: describe(error), error: true })
  } finally {
    busy.value = false
    await scrollChat()
  }
}

async function showExplanation() {
  if (!sessionId.value || busy.value) return
  busy.value = true
  try {
    const response = await agent.explain(sessionId.value)
    messages.value.push({ id: ++messageSeq, role: 'explain', explanation: response.explanation })
  } catch {
    messages.value.push({ id: ++messageSeq, role: 'agent', text: 'Сейчас не удалось получить пояснение. Попробуйте ещё раз.', error: true })
  } finally {
    busy.value = false
    await scrollChat()
  }
}

async function choose(item: ChoiceItem) {
  if (item.id.startsWith('documents.')) {
    await refreshDocuments()
    chatOpen.value = false
    navigate('documents')
    return
  }
  await sendAgentMessage(item.title)
}

async function decide(confirm: ConfirmBlock | null | undefined, decision: 'approve' | 'decline') {
  if (!confirm || busy.value) return
  if (expired(confirm)) {
    decided.value = { ...decided.value, [confirm.tokenId]: { status: 'EXPIRED' } }
    return
  }
  busy.value = true
  try {
    const result = await gateway.confirm(confirm.tokenId, decision)
    decided.value = { ...decided.value, [confirm.tokenId]: { status: result.status, auditId: result.auditId } }
    await refreshDocuments()
  } catch (error) {
    if (error instanceof ApiError && [409, 410].includes(error.status) && error.code) {
      decided.value = { ...decided.value, [confirm.tokenId]: { status: error.code } }
    }
    notify(describe(error))
  } finally {
    busy.value = false
    await scrollChat()
  }
}
</script>

<template>
  <div class="shell">
    <aside class="sidebar">
      <button class="brand" @click="navigate('home')"><span class="logo"><Activity :size="23" /></span><span>Пульс<span class="brand-accent">Бизнеса</span><small>Кабинет</small></span></button>
      <nav aria-label="Разделы кабинета">
        <button v-for="item in navigation" :key="item.id" :class="{ active: page === item.id }" :aria-current="page === item.id ? 'page' : undefined" @click="navigate(item.id)"><component :is="item.icon" :size="19" />{{ item.title }}</button>
      </nav>
      <div class="sidebar-bottom">
        <button @click="openModal('help')"><CircleHelp :size="19" /> Поддержка</button>
        <div class="demo"><i></i> Тестовый банк</div>
      </div>
    </aside>
    <div class="workspace">
      <header class="topbar">
        <button class="mobile-logo logo" aria-label="Меню" :aria-expanded="menuOpen" aria-controls="mobile-menu" @click="menuOpen = !menuOpen"><component :is="menuOpen ? X : Menu" :size="22" /></button>
        <span class="breadcrumb">Рабочий кабинет <ChevronRight :size="14" /> <b>{{ heading }}</b></span>
        <div class="top-actions">
          <button class="icon-button notification" aria-label="Уведомления" @click="noticeRead = true; openModal('notifications')"><Bell :size="19" /><i v-if="!noticeRead && pending"></i></button>
          <button class="identity" :disabled="saving" @click="openModal('organization')"><span class="avatar">{{ org.slice(0, 2).toUpperCase() }}</span><span>{{ org }}<small>Организация</small></span><ChevronDown :size="15" /></button>
        </div>
      </header>
      <div v-if="menuOpen" class="menu-backdrop" @click.self="menuOpen = false" @keydown.esc="menuOpen = false">
        <nav id="mobile-menu" aria-label="Меню кабинета">
          <button v-for="item in navigation" :key="item.id" @click="navigate(item.id)"><component :is="item.icon" :size="18" />{{ item.title }}</button>
        </nav>
      </div>
      <main>
        <div v-if="loading" class="loading-overlay" role="status">Загружаем данные кабинета…</div>
        <div v-else-if="loadError" class="load-error" role="alert">
          <p>{{ loadError }}</p>
          <button class="primary" @click="loadAll()">Повторить</button>
        </div>

        <template v-if="!loading && !loadError">
          <div class="page-heading">
            <div><h1>{{ page === 'home' ? 'Обзор бизнеса' : page === 'documents' ? 'Статусы документов' : page === 'products' ? 'Продукты и сервисы' : page === 'info' ? 'Инфо' : 'Платежи' }}</h1><p>{{ page === 'home' ? 'Счета, операции и задачи вашего бизнеса' : page === 'documents' ? 'Проверяйте и подписывайте платёжные документы' : page === 'products' ? 'Банковские продукты и инструменты для бизнеса' : page === 'info' ? 'Управление кабинетом и связь с банком' : 'Создавайте платежи и отслеживайте операции' }}</p></div>
            <button v-if="['home', 'payments', 'documents'].includes(page)" class="primary new-payment" @click="createPayment()"><Plus :size="19" /> Новый платёж</button>
          </div>
          <template v-if="page === 'home'">
            <div class="overview-grid">
              <section class="account" title="Нажмите на пустое место, чтобы сменить цвет" @click="shuffleTheme">
                <div class="account-header"><span><Wallet :size="18" /> Расчётный счёт</span><label class="account-select"><select v-model.number="accountIndex" aria-label="Выбрать счёт" @change="filter = 'Все'"><option v-for="(item, index) in accounts" :key="item.number" :value="index">{{ item.currency }} · {{ item.number.slice(-4) }}</option></select><ChevronDown :size="15" /></label></div>
                <div class="balance"><p>Доступный остаток</p><strong>{{ money(account.balance) }} <small>{{ account.currency }}</small></strong><button class="number" @click="copyAccount">{{ account.number }} <Copy :size="14" /></button></div>
                <div class="account-actions"><button @click="openModal('details')"><Building2 :size="17" /> Реквизиты</button><button @click="downloadStatement"><Download :size="17" /> Выписка</button><button @click="openService('Бизнес-карты')"><CreditCard :size="17" /> Карты</button></div>
              </section>
              <section class="assistant-card" title="Нажмите на пустое место, чтобы сменить цвет" @click="shuffleTheme">
                <div class="orbit-art" aria-hidden="true"><i></i><i></i><i></i><Sparkles :size="48" :stroke-width="1.25" /></div>
                <div class="agent-mark"><Sparkles :size="21" /></div>
                <h2>ИИ-помощник</h2><p>Найдёт нужную операцию, покажет остаток или поможет создать платёж через шлюз банка.</p>
                <button class="agent-button" @click="openChat">Открыть чат <ChevronRight :size="17" /></button>
              </section>
            </div>
            <div class="quick-actions">
              <button @click="navigate('documents', 'На подпись')"><span class="quick-icon"><FileText :size="20" /></span><span><b>На подпись</b><small>Документы ждут проверки</small></span><span class="count">{{ pending }}</span><ChevronRight :size="17" /></button>
              <button @click="navigate('products')"><span class="quick-icon purple"><LayoutGrid :size="20" /></span><span><b>Продукты и сервисы</b><small>Карты, эквайринг и другие услуги</small></span><ChevronRight :size="17" /></button>
            </div>
          </template>

          <section v-if="['home', 'payments', 'documents'].includes(page)" class="activity">
            <div class="activity-title"><div><h2>{{ page === 'documents' ? 'Документы' : page === 'payments' ? 'Платёжные операции' : 'Операции по счёту' }}</h2><p>{{ page === 'home' ? account.title : 'История за всё время' }}</p></div>
              <button v-if="page === 'home'" class="secondary" @click="navigate('payments')">Все операции <ChevronRight :size="16" /></button>
              <label v-else class="search"><Search :size="17" /><input v-model="search" placeholder="Поиск по операциям" aria-label="Поиск по операциям"></label>
            </div>
            <div class="filters" aria-label="Фильтр"><ListFilter :size="17" /><button v-for="tab in documentFilters" :key="tab.label" :class="{ chosen: filter === tab.label }" :aria-pressed="filter === tab.label" @click="filter = tab.label">{{ tab.label }}</button></div>
            <div v-if="rows.length" class="rows">
              <div class="table-head"><span>Контрагент</span><span>Дата</span><span>Статус</span><span>Сумма</span><span></span></div>
              <div v-for="item in rows" :key="item.id" class="operation">
                <button class="row-main" @click="openDocument(item)"><span class="party"><span class="transaction-icon"><ArrowUpRight :size="18" /></span><span><b>{{ item.name }}</b><small>{{ item.purpose }}</small></span></span><span class="date">{{ item.date }}</span><span class="status" :class="{ success: item.statusId === 17041, waiting: item.statusId === 17010 }">{{ item.status }}</span><b class="amount">{{ money(item.amount) }} <small>{{ item.currency }}</small></b></button>
                <button v-if="page === 'documents'" class="star" :disabled="saving" :class="{ starred: item.favorite }" :aria-label="item.favorite ? 'Убрать из избранного' : 'Добавить в избранное'" :aria-pressed="item.favorite" @click="toggleFavorite(item.raw)"><Star :size="17" /></button><ChevronRight v-else class="row-chevron" :size="16" aria-hidden="true" />
              </div>
            </div>
            <p v-else class="empty">Операции по выбранному фильтру отсутствуют.</p>
          </section>
        </template>

        <section v-if="page === 'products'" class="services" aria-label="Каталог продуктов">
          <button v-for="item in services" :key="item.title" @click="openService(item.title)"><span class="quick-icon"><component :is="item.icon" :size="23" /></span><b>{{ item.title }}</b><span>{{ item.text }}</span><ChevronRight :size="18" /></button>
        </section>
        <div v-if="page === 'info'" class="info-page">
          <button class="info-banner" @click="openModal('guide')"><BookOpen :size="27" /><span><b>Возможности кабинета</b><small>Как работать со счетами и документами</small></span><ChevronRight :size="20" /></button>
          <section v-for="group in infoGroups" :key="group.title" class="info-group">
            <h2>{{ group.title }}</h2>
            <button v-for="item in group.items" :key="item.action" @click="openInfo(item.action)"><component :is="item.icon" :size="21" /><span>{{ item.label }}</span><ChevronRight :size="16" /></button>
          </section>
        </div>
        <footer>Пульс Бизнеса <span>Данные из тестового банка через шлюз</span></footer>
      </main>
    </div>

    <nav class="mobile-nav" aria-label="Нижняя навигация">
      <button v-for="item in mobileNavigation" :key="item.id" :class="{ active: page === item.id }" :aria-current="page === item.id ? 'page' : undefined" @click="navigate(item.id)"><component :is="item.icon" :size="20" />{{ item.title }}</button>
    </nav>
    <button v-if="!chatOpen" ref="bubbleButton" class="floating-agent" :class="{ moving: bubbleMoving }" :style="bubbleStyle" aria-label="Открыть ИИ-помощника" @click="bubbleClick" @pointerdown="bubbleStart" @pointermove="bubbleMove" @pointerup="bubbleFinish" @pointercancel="bubbleFinish" @lostpointercapture="bubbleFinish"><MessageCircle :size="23" /></button>
    <section v-if="chatOpen" class="chat" aria-label="Чат с ИИ-помощником" @keydown.esc="chatOpen = false">
      <header><span class="agent-mark"><Sparkles :size="21" /></span><div><b>ИИ-помощник</b><small>Работает через шлюз банка</small></div><button class="icon-button" aria-label="Закрыть чат" @click="chatOpen = false"><X :size="21" /></button></header>
      <div class="knowledge-tabs" aria-label="Режим чата"><button :aria-pressed="!helpMode" :disabled="busy" @click="helpMode = false">Помощник</button><button :aria-pressed="helpMode" :disabled="busy" @click="helpMode = true">Справка</button></div>
      <div ref="chatLog" class="chat-log" role="log">
        <p v-if="helpMode" class="message agent">Спросите, где найти кнопку или какие документы нужны. Ответ сопровождается источниками.</p><p v-else class="message agent">Здравствуйте! Могу показать остаток по счёту, найти документы на подпись или помочь с платежом.</p>
        <div v-if="!messages.length" class="suggestions"><button v-for="prompt in (helpMode ? helpQuestions : suggestions)" :key="prompt" @click="sendAgentMessage(prompt)">{{ prompt }}</button></div>
        <div v-for="message in messages" :key="message.id" class="message" :class="[message.role, { failed: message.error }]">
          <ExplanationCard v-if="message.role === 'explain' && message.explanation" :explanation="message.explanation" />
          <template v-else>
            <MarkdownMessage v-if="message.role === 'agent' && message.text && !message.error" :text="message.text" />
            <p v-else-if="message.text" class="message-text">{{ message.text }}</p>
            <template v-if="message.knowledge">
              <details v-if="message.knowledge.sources.length" class="knowledge-sources">
                <summary>Источники ({{ message.knowledge.sources.length }})</summary>
                <div v-for="source in message.knowledge.sources" :key="source.title">
                  <a :href="source.url" target="_blank" rel="noopener noreferrer">{{ source.title }} · {{ source.version }}</a>
                  <p>{{ source.text }}</p>
                </div>
              </details>
              <button v-for="option in message.knowledge.suggestions" :key="option" :disabled="busy" @click="sendAgentMessage(option, true)">{{ option }}</button>
            </template>
            <template v-if="message.blocks">
              <template v-for="(block, index) in message.blocks" :key="index">
                <MarkdownMessage v-if="block.type === 'text' && block.text" :text="block.text" />
                <div v-else-if="block.type === 'choices'" class="choices">
                  <button v-for="item in block.items ?? []" :key="item.id" @click="choose(item)"><b>{{ item.title }}</b><small v-if="item.subtitle">{{ item.subtitle }}</small></button>
                </div>
                <div v-else-if="block.type === 'draft' && block.draft" class="draft-card">
                  <b>Черновик №{{ block.draft.document.id }}</b>
                  <dl>
                    <dt>Сумма</dt><dd>{{ money(amountOf(block.draft.document.amount)) }} {{ block.draft.document.currency }}</dd>
                    <dt>Получатель</dt><dd>{{ block.draft.document.counterparty.name }}</dd>
                    <dt>Назначение</dt><dd>{{ block.draft.document.purpose }}</dd>
                    <dt>Статус</dt><dd>{{ block.draft.document.status.name }}</dd>
                  </dl>
                </div>
                <ExplanationCard v-else-if="block.type === 'explain' && block.explanation" :explanation="block.explanation" />
                <div v-else-if="block.type === 'confirm' && block.confirm" class="confirm-card">
                  <b>Подтверждение платежа</b>
                  <p class="confirm-note">Проверьте реквизиты перед подписанием.</p>
                  <dl>
                    <dt>Сумма</dt><dd>{{ money(amountOf(block.confirm.document.amount)) }} {{ block.confirm.document.currency }}</dd>
                    <dt>Получатель</dt><dd>{{ block.confirm.document.counterparty.name }}</dd>
                    <dt>УНП</dt><dd>{{ block.confirm.document.counterparty.unp }}</dd>
                    <dt>Счёт получателя</dt><dd>{{ block.confirm.document.counterparty.account }}</dd>
                    <dt>Банк</dt><dd>{{ block.confirm.document.counterparty.bank }} · {{ block.confirm.document.counterparty.bic }}</dd>
                    <dt>Назначение</dt><dd>{{ block.confirm.document.purpose }}</dd>
                    <dt>Счёт списания</dt><dd>{{ block.confirm.document.debitAccount }}</dd>
                  </dl>
                  <p v-if="block.confirm.balance" class="confirm-balance" :class="`balance-${block.confirm.balance.status}`" role="note">{{ block.confirm.balance.status === 'ok' ? '' : '⚠ ' }}{{ block.confirm.balance.text }}</p>
                  <p v-if="decided[block.confirm.tokenId]" class="decided" role="status">
                    {{ decisionText[decided[block.confirm.tokenId]!.status] ?? decided[block.confirm.tokenId]!.status }}
                    <small v-if="decided[block.confirm.tokenId]!.auditId">Журнал аудита, событие {{ decided[block.confirm.tokenId]!.auditId }}</small>
                  </p>
                  <p v-else-if="expired(block.confirm)" class="decided expired" role="status">Срок подтверждения истёк — платёж не отправлен. Попросите помощника запросить подтверждение заново.</p>
                  <p v-if="!decided[block.confirm.tokenId] && !expired(block.confirm)" class="confirm-expiry">Решение нужно принять до {{ clock(block.confirm.expiresAt) }}.</p>
                  <div v-if="!decided[block.confirm.tokenId] && !expired(block.confirm)" class="dialog-actions">
                    <button class="secondary" :disabled="busy" @click="decide(block.confirm, 'decline')">Отклонить</button>
                    <button class="primary" :disabled="busy" @click="decide(block.confirm, 'approve')">Подписать</button>
                  </div>
                </div>
                <p v-else-if="block.type === 'error'" class="block-error" role="alert">{{ block.error?.message }}</p>
              </template>
            </template>
          </template>
        </div>
        <p v-if="busy" class="message agent">Готовлю ответ…</p>
      </div>
      <div v-if="sessionId && !helpMode" class="chat-tools"><button class="secondary" :disabled="busy" @click="showExplanation">Почему так?</button></div>
      <form class="chat-form" @submit.prevent="sendAgentMessage()"><input ref="chatInput" v-model="query" placeholder="Задайте вопрос" aria-label="Сообщение" maxlength="500"><button class="primary" aria-label="Отправить сообщение" :disabled="busy || !query.trim()"><Send :size="18" /></button></form>
    </section>

    <dialog ref="dialog" aria-labelledby="modal-heading" @click.self="dismissModal" @cancel.prevent="dismissModal">
      <div class="dialog-body">
        <button class="icon-button close" aria-label="Закрыть окно" :disabled="saving" @click="dismissModal"><X :size="21" /></button>
        <template v-if="modal === 'payment'">
          <h2 id="modal-heading">{{ editingId ? 'Редактировать платёж' : 'Новый платёж' }}</h2>
          <p>Платёж в BYN · сохраняется в банке через шлюз</p>
          <form class="payment-form" @submit.prevent="savePayment(true)">
            <fieldset :disabled="saving">
              <label>Счёт списания<select v-model="paymentAccount"><option v-for="item in accounts.filter(item => item.currency === 'BYN')" :key="item.number" :value="item.number">{{ item.number }}</option></select></label>
              <label>Получатель из справочника<select v-model="payeeIndex" @change="selectPayee"><option value="">Ввести вручную</option><option v-for="(payee, index) in counterparties" :key="payee.account ?? index" :value="String(index)">{{ payee.name }} · {{ payee.unp }}</option></select></label>
              <label>Наименование получателя<input v-model="form.name" maxlength="120"></label>
              <div class="form-pair"><label>УНП<input v-model="form.unp" maxlength="20"></label><label>БИК<input v-model="form.bic" maxlength="11"></label></div>
              <label>IBAN получателя<input v-model="form.iban" maxlength="34"></label>
              <div class="form-pair"><label>Номер документа<input v-model="form.number" maxlength="30"></label><label>Сумма в BYN<input v-model="form.amount" inputmode="decimal" maxlength="12" placeholder="0,00"></label></div>
              <label>Назначение платежа<textarea v-model="form.purpose" maxlength="240" rows="2"></textarea></label>
              <div class="dialog-actions"><button type="button" class="secondary" @click="savePayment(false)">В черновики</button><button class="primary">На подпись</button></div>
            </fieldset>
            <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>
          </form>
        </template>
        <template v-else-if="modal === 'document' && selected">
          <h2 id="modal-heading">{{ selected.counterparty.name ?? selected.number }}</h2><p>{{ selected.purpose }}</p><dl><dt>Сумма</dt><dd>{{ money(amountOf(selected.amount)) }} {{ selected.currency }}</dd><dt>Дата</dt><dd>{{ selected.date }}</dd><dt>Статус</dt><dd>{{ selected.status.name }}</dd><dt>УНП</dt><dd>{{ selected.counterparty.unp }}</dd><dt>Счёт получателя</dt><dd>{{ selected.counterparty.account }}</dd><dt>Банк</dt><dd>{{ selected.counterparty.bank }} · {{ selected.counterparty.bic }}</dd><dt>Счёт списания</dt><dd>{{ selected.debitAccount }}</dd></dl>
          <div v-if="isEditable(selected)" class="dialog-actions">
            <button class="secondary" :disabled="saving" @click="createPayment(selected)">Редактировать</button>
            <button v-if="selected.status.id === 17010" class="primary" :disabled="saving" @click="signDocument(selected)">Подписать платёж</button>
          </div>
          <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>
        </template>
        <template v-else-if="modal === 'details'"><h2 id="modal-heading">Реквизиты счёта</h2><dl><dt>Организация</dt><dd>{{ org }}</dd><dt>Счёт</dt><dd>{{ account.number }}</dd><dt>Валюта</dt><dd>{{ account.currency }}</dd></dl><button class="primary" @click="copyAccount"><Copy :size="16" /> Скопировать номер</button></template>
        <template v-else-if="modal === 'organization'"><h2 id="modal-heading">Выберите организацию</h2><div class="org-options"><button v-for="entry in clients" :key="entry.id" class="secondary" :disabled="saving" @click="switchClient(entry.id)">{{ entry.name }} <Check v-if="clientId === entry.id" :size="17" /></button></div></template>
        <template v-else-if="modal === 'card'"><h2 id="modal-heading">Бизнес-карта</h2><div class="bank-card"><CreditCard :size="27" /><strong>•••• 9851</strong><span>Тестовая карта · BYN</span></div><p>{{ blocked ? 'Карта заблокирована' : 'Карта активна' }}</p><button class="primary" @click="blocked = !blocked; notify(blocked ? 'Карта заблокирована' : 'Карта разблокирована')">{{ blocked ? 'Разблокировать' : 'Заблокировать' }}</button></template>
        <template v-else-if="modal === 'service'"><h2 id="modal-heading">{{ service }}</h2><p>{{ services.find(item => item.title === service)?.text }}</p><form v-if="service === 'Проверка контрагента'" class="payment-form" @submit.prevent="findCompany"><label>Наименование или УНП<input v-model="companyQuery" required placeholder="Например, ООО Альфа"></label><button class="primary">Найти в справочнике</button><div v-if="companySearched" role="status"><p v-if="!companyResult.length">Совпадений в справочнике нет.</p><p v-for="(company, index) in companyResult" :key="index">{{ company.name }} · УНП {{ company.unp }}<br>{{ company.bank }} · {{ company.bic }}</p></div></form><p v-else>Подключение этой услуги недоступно в тестовом кабинете.</p></template>
        <template v-else-if="modal === 'notifications'"><h2 id="modal-heading">Уведомления</h2><p>{{ pending ? 'Есть документы, которые ждут подписи.' : 'Новых уведомлений нет.' }}</p><button v-if="pending" class="primary" @click="closeModal(); navigate('documents', 'На подпись')">Открыть документы</button></template>
        <template v-else-if="modal === 'profile'"><h2 id="modal-heading">Профиль организации</h2><dl><dt>Организация</dt><dd>{{ client?.name }}</dd><dt>УНП</dt><dd>{{ client?.unp }}</dd><dt>Адрес</dt><dd>{{ client?.address }}</dd><dt>Банк</dt><dd>{{ client?.branchName }}</dd></dl></template>
        <template v-else-if="modal === 'guide'"><h2 id="modal-heading">Работа с кабинетом</h2><p>На главной выберите счёт и скачайте выписку. В разделе «Документы» можно открыть платёж и подписать его, когда заполнены реквизиты.</p><button class="primary" @click="closeModal(); openChat()">Спросить помощника</button><button class="secondary" @click="closeModal(); helpMode = true; openChat()">База знаний</button></template>
        <template v-else-if="modal === 'about'"><h2 id="modal-heading">О приложении</h2><p>Пульс Бизнеса — кабинет на тестовом банке. Данные и состояние живут на бэкенде, браузер общается только со шлюзом.</p></template>
        <template v-else-if="modal === 'contacts'"><h2 id="modal-heading">Контакты</h2><p>{{ client?.branchName }} · {{ client?.branchBic }}</p><a class="secondary" href="https://www.sber-bank.by/" target="_blank" rel="noopener noreferrer">Сайт банка</a></template>
        <template v-else-if="modal === 'help'"><h2 id="modal-heading">Поддержка</h2><p>ИИ-помощник подскажет, где посмотреть остаток, выписку или документы.</p><button class="primary" @click="closeModal(); openChat()">Открыть чат</button></template>
        <template v-else><h2 id="modal-heading">{{ infoTitle }}</h2><p>Этот раздел пока недоступен в тестовом кабинете.</p><a v-if="infoLinks[modal]" class="secondary" :href="infoLinks[modal]" target="_blank" rel="noopener noreferrer">Открыть на сайте банка</a></template>
      </div>
    </dialog>
    <div v-if="toast" class="toast" role="status"><Check :size="17" />{{ toast }}</div>
  </div>
</template>
