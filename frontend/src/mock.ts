import type { Account, DocumentItem } from './bank'

export const money = (value: number) => new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)
export function getAgentReply(query: string, documents: DocumentItem[], account?: Account) {
  const text = query.toLowerCase()
  if (/подпис|документ/.test(text)) {
    const count = documents.filter(item => item.statusId === 17010).length
    return { text: `Документов на подпись: ${count}. Откройте список, чтобы проверить получателей и суммы.`, action: 'documents' }
  }
  if (/выписк|операци|поступлен|списан/.test(text) && account) {
    const count = documents.filter(item => item.statusId === 17041 && item.account === account.number).length
    return { text: `По счёту «${account.title}» исполнено операций: ${count}. Их можно выгрузить в CSV.`, action: 'statement' }
  }
  if (/плат[её]ж|перевод/.test(text)) return { text: 'Откройте форму платежа и проверьте реквизиты перед отправкой на подпись.', action: 'payment' }
  if (/остат|баланс|сч[её]т/.test(text) && account) return { text: `На счёте «${account.title}» доступно ${money(account.balance)} ${account.currency}.` }
  return { text: 'Могу показать остаток, найти документы на подпись, открыть выписку или помочь создать платёж.' }
}
