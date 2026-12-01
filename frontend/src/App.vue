<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { Activity, BookOpen, Clock, Info, LockKeyhole, Mail, Menu, MessageCircle, SquarePlus, UserRound, ArrowDownLeft, ArrowUpRight, Bell, Building2, Check, ChevronDown, ChevronRight, CircleHelp, Copy, CreditCard, Download, FileText, House, LayoutGrid, ListFilter, Plus, Search, Send, Sparkles, Star, Wallet, X } from 'lucide-vue-next'
import { getAgentReply, money } from './mock'
import { asDocument, bankClient, fields, fixtureDashboard, idempotencyKey, organizations, type Account, type Counterparty, type DocumentItem } from './bank'
import { useChatBubble } from './useChatBubble'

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
const infoTitle = computed(() => infoGroups.flatMap(group => group.items).find(item => item.action === modal.value)?.label ?? 'Поддержка')
const infoLinks: Record<string, string> = { rates: 'https://www.sber-bank.by/currency-rates', branches: 'https://www.sber-bank.by/offices', news: 'https://www.sber-bank.by/news' }

const initial = fixtureDashboard(organizations[0]!.id)
const clientId = ref(initial.client.id)
const client = ref<{ name: string; unp: string; lawAddress: { address: string }; branch: { bic: string | null; nameBic: string } }>(initial.client)
const documents = ref<DocumentItem[]>(initial.documents)
const accounts = ref<Account[]>(initial.accounts)
const counterparties = ref<Counterparty[]>(initial.counterparties)
const online = ref(false)
const loading = ref(false)
const saving = ref(false)
const formError = ref('')
const connectionError = ref('')
const menuOpen = ref(false)
let api = bankClient(clientId.value)
const page = ref('home')
const filter = ref('Все')
const accountIndex = ref(0)
const account = computed(() => accounts.value[accountIndex.value] ?? { title: 'Счёт отсутствует', number: '', currency: 'BYN', balance: 0 })
const pending = computed(() => documents.value.filter(d => d.statusId === 17010).length)
async function loadBank(id = clientId.value) {
  const active = bankClient(id)
  api = active
  clientId.value = id
  online.value = false
  loading.value = true
  connectionError.value = ''
  const fixture = fixtureDashboard(id)
  client.value = fixture.client
  accounts.value = fixture.accounts
  counterparties.value = fixture.counterparties
  documents.value = fixture.documents
  accountIndex.value = 0
  try {
    const result = await active.dashboard()
    if (api !== active) return
    client.value = result.client
    accounts.value = result.accounts
    counterparties.value = result.counterparties
    documents.value = result.documents
    online.value = true
  } catch {
    if (api === active) connectionError.value = 'API недоступен. Показаны данные из main.'
  } finally {
    if (api === active) loading.value = false
  }
}
onMounted(() => { void loadBank() })
const org = computed(() => client.value.name.replace(/^Индивидуальный предприниматель /, 'ИП '))
const search = ref('')
const modal = ref('')
const dialog = ref<HTMLDialogElement>()
const selected = ref<DocumentItem>()
const service = ref('')
const companyQuery = ref('')
const companyResult = ref<Counterparty[]>([])
const companySearched = ref(false)
function findCompany() {
  const name = companyQuery.value.trim().toLowerCase()
  if (!name) return
  companyResult.value = counterparties.value.filter(item => item.name.toLowerCase().includes(name) || item.unp === name)
  companySearched.value = true
}
const toast = ref('')
const noticeRead = ref(false)
const blocked = ref(false)
function emptyForm() { return { name: '', amount: '', purpose: '', unp: '', iban: '', bic: '', number: '' } }
const form = ref(emptyForm())
const payeeIndex = ref('')
const paymentAccount = ref('')
let editingId: number | undefined
let paymentKey: string
const signKeys = new Map<number, string>()
const { button: bubbleButton, style: bubbleStyle, moving: bubbleMoving, start: bubbleStart, move: bubbleMove, finish: bubbleFinish, click: bubbleClick } = useChatBubble(openChat)
const query = ref('')
const busy = ref(false)
const chatOpen = ref(false)
const chatLog = ref<HTMLElement>()
const chatInput = ref<HTMLInputElement>()
const messages = ref<{ role: 'agent' | 'user'; text: string; action?: string }[]>([])
const suggestions = ['Какие документы на подпись?', 'Покажи остаток по счёту', 'Подготовь платёж']
let toastTimer: ReturnType<typeof setTimeout>

const rows = computed(() => documents.value.filter(d => {
  if (page.value === 'home' && d.account !== account.value.number) return false
  if (filter.value === 'Поступления' && (d.amount <= 0 || d.status !== 'Исполнен')) return false
  if (filter.value === 'Списания' && (d.amount >= 0 || d.status !== 'Исполнен')) return false
  if (filter.value === 'Избранное' && !d.favorite) return false
  if (['Исполнен', 'На подпись', 'Черновик', 'Отклонён', 'Принят банком'].includes(filter.value) && d.status !== filter.value) return false
  return (d.name + ' ' + d.purpose).toLowerCase().includes(search.value.trim().toLowerCase())
}))
const heading = computed(() => navigation.find(item => item.id === page.value)?.title ?? 'Обзор')
function navigate(id: string, tab = 'Все') {
  if (id === 'create') return createPayment()
  menuOpen.value = false
  page.value = id
  filter.value = tab
  search.value = ''
  window.scrollTo(0, 0)
}
function notify(text: string) {
  toast.value = text
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => { toast.value = '' }, 3400)
}
async function openModal(id: string) {
  formError.value = ''
  modal.value = id
  await nextTick()
  if (!dialog.value?.open) dialog.value?.showModal()
}
function closeModal() { dialog.value?.close() }
function dismissModal() { if (!saving.value) closeModal() }
function openDocument(item: DocumentItem) {
  selected.value = item
  void openModal('document')
}
function createPayment(item?: DocumentItem) {
  menuOpen.value = false
  form.value = emptyForm()
  payeeIndex.value = ''
  paymentAccount.value = (account.value.currency === 'BYN' ? account.value : accounts.value.find(item => item.currency === 'BYN'))?.number ?? ''
  editingId = item?.id
  paymentKey = idempotencyKey()
  if (item) {
    const attrs = Object.fromEntries(item.attributes.map(attr => [attr.enumName, attr.value]))
    form.value = {
      name: attrs[fields.name] || '', purpose: attrs[fields.purpose] || '', amount: attrs[fields.amount] || '',
      unp: attrs[fields.unp] || '', iban: attrs[fields.credit] || '', bic: attrs[fields.bic] || '', number: attrs[fields.number] || '',
    }
    paymentAccount.value = item.account || paymentAccount.value
  }
  void openModal('payment')
}
function selectPayee() {
  const payee = counterparties.value[Number(payeeIndex.value)]
  if (payeeIndex.value === '' || !payee) return
  Object.assign(form.value, { name: payee.name, unp: payee.unp, iban: payee.account, bic: payee.bic })
}
function upsert(raw: Parameters<typeof asDocument>[0]) {
  const document = asDocument(raw, accounts.value)
  documents.value = [document, ...documents.value.filter(item => item.id !== document.id)].sort((a, b) => b.id - a.id)
  return document
}

async function savePayment(ready: boolean) {
  if (!online.value || saving.value) return
  if (!paymentAccount.value) {
    formError.value = 'Для платежа нужен расчётный счёт в BYN.'
    return
  }
  const { name, purpose, unp, iban, bic, number, amount } = form.value
  const normalizedAmount = String(amount).trim().replace(',', '.')
  if (normalizedAmount && (!/^\d{1,9}(\.\d{1,2})?$/.test(normalizedAmount) || Number(normalizedAmount) <= 0)) {
    formError.value = 'Укажите положительную сумму с точностью до двух знаков.'
    return
  }
  if (ready && ![name, purpose, unp, iban, bic, number, paymentAccount.value, normalizedAmount].every(value => value.trim())) {
    formError.value = 'Заполните все реквизиты для подписания платежа.'
    return
  }
  const attributes = Object.entries({
    [fields.name]: name.trim(), [fields.purpose]: purpose.trim(), [fields.amount]: normalizedAmount,
    [fields.unp]: unp.trim(), [fields.credit]: iban.replace(/\s/g, '').toUpperCase(), [fields.bic]: bic.trim().toUpperCase(),
    [fields.number]: ready ? number.trim() : '', [fields.debit]: paymentAccount.value,
  }).map(([enumName, value]) => ({ enumName, value: value || null }))
  saving.value = true
  formError.value = ''
  try {
    if (editingId === undefined) editingId = (await api.create(paymentKey)).id
    const item = upsert(await api.patch(editingId, attributes))
    closeModal()
    navigate('documents', item.status)
    notify(item.statusId === 17010 ? 'Платёж готов к подписанию' : 'Черновик сохранён')
  } catch (error) {
    formError.value = error instanceof Error ? error.message : 'Не удалось сохранить платёж'
  } finally { saving.value = false }
}
async function signDocument(item: DocumentItem) {
  if (!online.value || saving.value) return
  saving.value = true
  formError.value = ''
  const key = signKeys.get(item.id) ?? idempotencyKey()
  signKeys.set(item.id, key)
  try {
    upsert(await api.sign(item.id, key))
    signKeys.delete(item.id)
    closeModal()
    notify('Демо-подпись принята банком')
  } catch (error) {
    formError.value = error instanceof Error ? error.message : 'Не удалось подписать документ'
  } finally { saving.value = false }
}
async function toggleFavorite(item: DocumentItem) {
  if (!online.value || saving.value || !isEditable(item)) return
  saving.value = true
  try {
    const purpose = item.attributes.find(attr => attr.enumName === fields.purpose)
    upsert(await api.patch(item.id, [purpose ?? { enumName: fields.purpose, value: null }], !item.favorite))
  } catch (error) {
    notify(error instanceof Error ? error.message : 'Не удалось обновить избранное')
  } finally { saving.value = false }
}
function isEditable(item: DocumentItem) { return item.statusId === 17000 || item.statusId === 17010 }
function openInfo(action: string) {
  if (action === 'chat') return openChat()
  if (action === 'history') return navigate('documents')
  void openModal(action)
}
async function copyAccount() {
  try {
    await navigator.clipboard.writeText(account.value.number)
    notify('Номер счёта скопирован')
  } catch { notify('Номер можно скопировать из окна реквизитов') }
}
function downloadStatement() {
  const escaped = (value: string) => '"' + (/^[=+@\-\t\r]/.test(value) ? "'" : '') + value.replaceAll('"', '""') + '"'
  const lines = documents.value.filter(d => d.statusId === 17041 && d.account === account.value.number)
    .map(d => [d.date, escaped(d.name), escaped(d.purpose), d.amount.toFixed(2), d.currency].join(';'))
  const url = URL.createObjectURL(new Blob(['\uFEFFДата;Контрагент;Назначение;Сумма;Валюта\r\n', lines.join('\r\n')], { type: 'text/csv;charset=utf-8;' }))
  const link = document.createElement('a')
  link.href = url
  link.download = `statement-${account.value.currency}.csv`
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
  notify('Выписка подготовлена')
}
async function openChat() {
  chatOpen.value = true
  await nextTick()
  chatInput.value?.focus()
}
async function sendMessage(text = query.value) {
  const question = text.trim()
  if (!question || busy.value) return
  query.value = ''
  messages.value.push({ role: 'user', text: question })
  busy.value = true
  await openChat()
  messages.value.push({ role: 'agent', ...getAgentReply(question, documents.value, account.value) })
  busy.value = false
  await nextTick()
  chatLog.value?.scrollTo(0, chatLog.value.scrollHeight)
}
const actionTitles: Record<string, string> = { documents: 'К документам на подпись', payment: 'Создать платёж', statement: 'Скачать выписку' }
function agentAction(action: string) {
  chatOpen.value = false
  if (action === 'documents') navigate('documents', 'На подпись')
  if (action === 'payment') createPayment()
  if (action === 'statement') downloadStatement()
}
function openService(title: string) {
  service.value = title
  companyQuery.value = ''
  companySearched.value = false
  void openModal(title === 'Бизнес-карты' ? 'card' : 'service')
}
</script>

<template>
  <div class="shell">
    <aside class="sidebar">
      <button class="brand" @click="navigate('home')"><span class="logo"><Activity :size="23" /></span><span>Пульс<span class="brand-accent">Бизнеса</span><small>Демо СДБО</small></span></button>
      <nav aria-label="Разделы кабинета">
        <button v-for="item in navigation" :key="item.id" :class="{ active: page === item.id }" :aria-current="page === item.id ? 'page' : undefined" @click="navigate(item.id)"><component :is="item.icon" :size="19" />{{ item.title }}</button>
      </nav>
      <div class="sidebar-bottom">
        <button @click="openModal('help')"><CircleHelp :size="19" /> Поддержка</button>
        <div class="demo"><i></i> Тестовая среда</div>
      </div>
    </aside>
    <div class="workspace">
      <header class="topbar">
        <button class="mobile-logo logo" aria-label="Меню" :aria-expanded="menuOpen" aria-controls="mobile-menu" @click="menuOpen = !menuOpen"><component :is="menuOpen ? X : Menu" :size="22" /></button>
        <span class="breadcrumb">Рабочий кабинет <ChevronRight :size="14" /> <b>{{ heading }}</b></span>
        <div class="top-actions">
          <button class="icon-button notification" aria-label="Уведомления" @click="noticeRead = true; openModal('notifications')"><Bell :size="19" /><i v-if="!noticeRead"></i></button>
          <button class="identity" :disabled="saving" @click="openModal('organization')"><span class="avatar">{{ org.slice(0, 2).toUpperCase() }}</span><span>{{ org }}<small>Организация</small></span><ChevronDown :size="15" /></button>
        </div>
      </header>
      <div v-if="menuOpen" class="menu-backdrop" @click.self="menuOpen = false" @keydown.esc="menuOpen = false">
        <nav id="mobile-menu" aria-label="Меню кабинета">
          <button v-for="item in navigation" :key="item.id" @click="navigate(item.id)"><component :is="item.icon" :size="18" />{{ item.title }}</button>
        </nav>
      </div>
      <main>
        <div v-if="loading || connectionError" class="connection" role="status"><span>{{ loading ? 'Подключение к банковскому моку…' : connectionError }}</span><button v-if="connectionError" class="secondary" @click="loadBank()">Повторить</button></div>
        <div class="page-heading">
          <div><h1>{{ page === 'home' ? 'Обзор бизнеса' : page === 'documents' ? 'Статусы документов' : page === 'products' ? 'Продукты и сервисы' : page === 'info' ? 'Инфо' : 'Платежи' }}</h1><p>{{ page === 'home' ? 'Счета, операции и задачи вашего бизнеса' : page === 'documents' ? 'Проверяйте и подписывайте платёжные документы' : page === 'products' ? 'Банковские продукты и инструменты для бизнеса' : page === 'info' ? 'Управление кабинетом и связь с банком' : 'Создавайте платежи и отслеживайте операции' }}</p></div>
          <button v-if="['home', 'payments', 'documents'].includes(page)" class="primary new-payment" @click="createPayment()"><Plus :size="19" /> Новый платёж</button>
        </div>
        <template v-if="page === 'home'">
          <div class="overview-grid">
            <section class="account">
              <div class="account-header"><span><Wallet :size="18" /> Расчётный счёт</span><label class="account-select"><select v-model.number="accountIndex" aria-label="Выбрать счёт" @change="filter = 'Все'"><option v-for="(item, index) in accounts" :key="item.number" :value="index">{{ item.currency }} · {{ item.number.slice(-4) }}</option></select><ChevronDown :size="15" /></label></div>
              <div class="balance"><p>Доступный остаток</p><strong>{{ money(account.balance) }} <small>{{ account.currency }}</small></strong><button class="number" @click="copyAccount">{{ account.number }} <Copy :size="14" /></button></div>
              <div class="account-actions"><button @click="openModal('details')"><Building2 :size="17" /> Реквизиты</button><button @click="downloadStatement"><Download :size="17" /> Выписка</button><button @click="openService('Бизнес-карты')"><CreditCard :size="17" /> Карты</button></div>
            </section>
            <section class="assistant-card">
              <div class="orbit-art" aria-hidden="true"><i></i><i></i><i></i><Sparkles :size="48" :stroke-width="1.25" /></div>
              <div class="agent-mark"><Sparkles :size="21" /></div>
              <h2>ИИ-помощник</h2><p>Найдёт нужную операцию, покажет остаток или поможет создать платёж.</p>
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
          <div class="filters" aria-label="Фильтр"><ListFilter :size="17" /><button v-for="tab in (page === 'documents' ? ['Все', 'На подпись', 'Исполнен', 'Черновик', 'Принят банком', 'Отклонён', 'Избранное'] : ['Все', 'Поступления', 'Списания'])" :key="tab" :class="{ chosen: filter === tab }" :aria-pressed="filter === tab" @click="filter = tab">{{ tab }}</button></div>
          <div v-if="rows.length" class="rows">
            <div class="table-head"><span>Контрагент</span><span>Дата</span><span>Статус</span><span>Сумма</span><span></span></div>
            <div v-for="item in rows" :key="item.id" class="operation">
              <button class="row-main" @click="openDocument(item)"><span class="party"><span class="transaction-icon" :class="{ incoming: item.amount > 0 }"><component :is="item.amount > 0 ? ArrowDownLeft : ArrowUpRight" :size="18" /></span><span><b>{{ item.name }}</b><small>{{ item.purpose }}</small></span></span><span class="date">{{ item.date }}</span><span class="status" :class="{ success: item.status === 'Исполнен', waiting: item.status === 'На подпись' }">{{ item.status }}</span><b class="amount" :class="{ credit: item.amount > 0 }">{{ item.amount > 0 ? '+' : item.amount < 0 ? '−' : '' }}{{ money(Math.abs(item.amount)) }} <small>{{ item.currency }}</small></b></button>
              <button v-if="page === 'documents' && isEditable(item)" class="star" :disabled="!online || saving" :class="{ starred: item.favorite }" :aria-label="item.favorite ? 'Убрать из избранного' : 'Добавить в избранное'" :aria-pressed="!!item.favorite" @click="toggleFavorite(item)"><Star :size="17" /></button><ChevronRight v-else class="row-chevron" :size="16" aria-hidden="true" />
            </div>
          </div>
          <p v-else class="empty">Операции по выбранному фильтру отсутствуют.</p>
        </section>

        <section v-else-if="page === 'products'" class="services" aria-label="Каталог продуктов">
          <button v-for="item in services" :key="item.title" @click="openService(item.title)"><span class="quick-icon"><component :is="item.icon" :size="23" /></span><b>{{ item.title }}</b><span>{{ item.text }}</span><ChevronRight :size="18" /></button>
        </section>
        <div v-else class="info-page">
          <button class="info-banner" @click="openModal('guide')"><BookOpen :size="27" /><span><b>Возможности кабинета</b><small>Как работать со счетами и документами</small></span><ChevronRight :size="20" /></button>
          <section v-for="group in infoGroups" :key="group.title" class="info-group">
            <h2>{{ group.title }}</h2>
            <button v-for="item in group.items" :key="item.action" @click="openInfo(item.action)"><component :is="item.icon" :size="21" /><span>{{ item.label }}</span><ChevronRight :size="16" /></button>
          </section>
        </div>
        <footer>Пульс Бизнеса <span>Демо на тестовых данных</span></footer>
      </main>
    </div>

    <nav class="mobile-nav" aria-label="Нижняя навигация">
      <button v-for="item in mobileNavigation" :key="item.id" :class="{ active: page === item.id }" :aria-current="page === item.id ? 'page' : undefined" @click="navigate(item.id)"><component :is="item.icon" :size="20" />{{ item.title }}</button>
    </nav>
    <button v-if="!chatOpen" ref="bubbleButton" class="floating-agent" :class="{ moving: bubbleMoving }" :style="bubbleStyle" aria-label="Открыть ИИ-помощника" @click="bubbleClick" @pointerdown="bubbleStart" @pointermove="bubbleMove" @pointerup="bubbleFinish" @pointercancel="bubbleFinish" @lostpointercapture="bubbleFinish"><MessageCircle :size="23" /></button>
    <section v-if="chatOpen" class="chat" aria-label="Чат с ИИ-помощником" @keydown.esc="chatOpen = false">
      <header><span class="agent-mark"><Sparkles :size="21" /></span><div><b>ИИ-помощник</b><small>Ответы на тестовых данных</small></div><button class="icon-button" aria-label="Закрыть чат" @click="chatOpen = false"><X :size="21" /></button></header>
      <div ref="chatLog" class="chat-log" role="log"><p class="message agent">Здравствуйте! Могу показать остаток по счёту, найти документы на подпись или помочь с платежом.</p><div v-if="!messages.length" class="suggestions"><button v-for="prompt in suggestions" :key="prompt" @click="sendMessage(prompt)">{{ prompt }}</button></div><div v-for="(message, index) in messages" :key="index" class="message" :class="message.role">{{ message.text }}<button v-if="message.action" @click="agentAction(message.action)">{{ actionTitles[message.action] }} <ChevronRight :size="15" /></button></div><p v-if="busy" class="message agent">Готовлю ответ…</p></div>
      <form class="chat-form" @submit.prevent="sendMessage()"><input ref="chatInput" v-model="query" placeholder="Задайте вопрос" aria-label="Сообщение" maxlength="500"><button class="primary" aria-label="Отправить сообщение" :disabled="busy || !query.trim()"><Send :size="18" /></button></form>
    </section>

    <dialog ref="dialog" aria-labelledby="modal-heading" @click.self="dismissModal" @cancel.prevent="dismissModal">
      <div class="dialog-body">
        <button class="icon-button close" aria-label="Закрыть окно" :disabled="saving" @click="dismissModal"><X :size="21" /></button>
        <template v-if="modal === 'payment'">
          <h2 id="modal-heading">{{ editingId ? 'Редактировать платёж' : 'Новый платёж' }}</h2>
          <p>Платёжное поручение в BYN</p>
          <form class="payment-form" @submit.prevent="savePayment(true)">
            <fieldset :disabled="saving">
              <label>Счёт списания<select v-model="paymentAccount"><option v-for="item in accounts.filter(item => item.currency === 'BYN')" :key="item.number" :value="item.number">{{ item.number }}</option></select></label>
              <label>Получатель из справочника<select v-model="payeeIndex" @change="selectPayee"><option value="">Ввести вручную</option><option v-for="(payee, index) in counterparties" :key="payee.account" :value="String(index)">{{ payee.name }} · {{ payee.unp }}</option></select></label>
              <label>Наименование получателя<input v-model="form.name" maxlength="120"></label>
              <div class="form-pair"><label>УНП<input v-model="form.unp" maxlength="20"></label><label>БИК<input v-model="form.bic" maxlength="11"></label></div>
              <label>IBAN получателя<input v-model="form.iban" maxlength="34"></label>
              <div class="form-pair"><label>Номер документа<input v-model="form.number" maxlength="30"></label><label>Сумма в BYN<input v-model="form.amount" inputmode="decimal" maxlength="12" placeholder="0,00"></label></div>
              <label>Назначение платежа<textarea v-model="form.purpose" maxlength="240" rows="2"></textarea></label>
              <div class="dialog-actions"><button type="button" class="secondary" :disabled="!online" @click="savePayment(false)">В черновики</button><button class="primary" :disabled="!online">На подпись</button></div>
            </fieldset>
            <div v-if="!online">
              <p role="status">{{ loading ? 'Подключаемся к банковскому моку. Поля можно заполнить сейчас.' : 'Поля можно заполнить. Для сохранения запустите банковский мок и повторите подключение.' }}</p>
              <button v-if="!loading" type="button" class="secondary" @click="loadBank()">Повторить подключение</button>
            </div>
            <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>
          </form>
        </template>
        <template v-else-if="modal === 'document' && selected">
          <h2 id="modal-heading">{{ selected.name }}</h2><p>{{ selected.purpose }}</p><dl><dt>Сумма</dt><dd>{{ money(Math.abs(selected.amount)) }} {{ selected.currency }}</dd><dt>Дата</dt><dd>{{ selected.date }}</dd><dt>Статус</dt><dd>{{ selected.status }}</dd></dl>
          <div v-if="isEditable(selected)" class="dialog-actions">
            <button class="secondary" :disabled="saving" @click="createPayment(selected)">Редактировать</button>
            <button v-if="selected.statusId === 17010" class="primary" :disabled="saving || !online" @click="signDocument(selected)">Подписать и отправить</button>
          </div>
          <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>
        </template>
        <template v-else-if="modal === 'details'"><h2 id="modal-heading">Реквизиты счёта</h2><dl><dt>Организация</dt><dd>{{ org }}</dd><dt>Счёт</dt><dd>{{ account.number }}</dd><dt>Валюта</dt><dd>{{ account.currency }}</dd></dl><button class="primary" @click="copyAccount"><Copy :size="16" /> Скопировать номер</button></template>
        <template v-else-if="modal === 'organization'"><h2 id="modal-heading">Выберите организацию</h2><div class="org-options"><button v-for="entry in organizations" :key="entry.id" class="secondary" @click="closeModal(); loadBank(entry.id)">{{ entry.name }} <Check v-if="clientId === entry.id" :size="17" /></button></div></template>
        <template v-else-if="modal === 'card'"><h2 id="modal-heading">Бизнес-карта</h2><div class="bank-card"><CreditCard :size="27" /><strong>•••• 9851</strong><span>Демо-карта · BYN</span></div><p>{{ blocked ? 'Карта заблокирована' : 'Карта активна' }}</p><button class="primary" @click="blocked = !blocked; notify(blocked ? 'Демо-карта заблокирована' : 'Демо-карта разблокирована')">{{ blocked ? 'Разблокировать' : 'Заблокировать' }}</button></template>
        <template v-else-if="modal === 'service'"><h2 id="modal-heading">{{ service }}</h2><p>{{ services.find(item => item.title === service)?.text }}</p><form v-if="service === 'Проверка контрагента'" class="payment-form" @submit.prevent="findCompany"><label>Наименование или УНП<input v-model="companyQuery" required placeholder="Например, ООО Альфа"></label><button class="primary">Найти в справочнике</button><div v-if="companySearched" role="status"><p v-if="!companyResult.length">Совпадений в справочнике нет.</p><p v-for="company in companyResult" :key="company.account">{{ company.name }} · УНП {{ company.unp }}<br>{{ company.bank }} · {{ company.bic }}</p></div></form><p v-else>Подключение этой услуги недоступно в банковском моке.</p></template>
        <template v-else-if="modal === 'notifications'"><h2 id="modal-heading">Уведомления</h2><p>{{ pending ? 'Есть документы, которые ждут подписи.' : 'Новых уведомлений нет.' }}</p><button v-if="pending" class="primary" @click="closeModal(); navigate('documents', 'На подпись')">Открыть документы</button></template>
        <template v-else-if="modal === 'profile'"><h2 id="modal-heading">Профиль организации</h2><dl><dt>Организация</dt><dd>{{ client.name }}</dd><dt>УНП</dt><dd>{{ client.unp }}</dd><dt>Адрес</dt><dd>{{ client.lawAddress.address }}</dd><dt>Банк</dt><dd>{{ client.branch.nameBic }}</dd></dl></template>
        <template v-else-if="modal === 'guide'"><h2 id="modal-heading">Работа с кабинетом</h2><p>На главной выберите счёт и скачайте выписку. В разделе «Документы» можно открыть платёж и подписать его, когда заполнены реквизиты.</p><button class="primary" @click="closeModal(); openChat()">Спросить помощника</button></template>
        <template v-else-if="modal === 'about'"><h2 id="modal-heading">О приложении</h2><p>Пульс Бизнеса — демонстрационный кабинет, подключённый к банковскому моку TIT. Помощник отвечает на основе данных выбранной организации.</p></template>
        <template v-else-if="modal === 'contacts'"><h2 id="modal-heading">Контакты</h2><p>{{ client.branch.nameBic }} · {{ client.branch.bic }}</p><a class="secondary" href="https://www.sber-bank.by/" target="_blank" rel="noopener noreferrer">Сайт банка</a></template>
        <template v-else-if="modal === 'help'"><h2 id="modal-heading">Поддержка</h2><p>ИИ-помощник подскажет, где посмотреть остаток, выписку или документы.</p><button class="primary" @click="closeModal(); openChat()">Открыть чат</button></template>
        <template v-else><h2 id="modal-heading">{{ infoTitle }}</h2><p>Этот раздел пока недоступен в демо-кабинете.</p><a v-if="infoLinks[modal]" class="secondary" :href="infoLinks[modal]" target="_blank" rel="noopener noreferrer">Открыть на сайте банка</a></template>
      </div>
    </dialog>
    <div v-if="toast" class="toast" role="status"><Check :size="17" />{{ toast }}</div>
  </div>
</template>
