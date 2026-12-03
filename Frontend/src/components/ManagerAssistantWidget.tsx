import { useEffect, useRef, useState, type FormEvent } from 'react'
import { api } from '../auth/apiClient'
import './ManagerAssistantWidget.css'

type InventoryItem = {
  variantId: number
  productId: number
  productName: string
  productCode: string
  category: string
  sku: string
  size: string
  color: string
  stockQty: number
  price: number
}

type ProductItem = {
  productId: number
  productCode: string
  name: string
  category: string
  price: number
  isActive: boolean
  variantCount: number
  totalUnits: number
}

type OrderItem = {
  orderId: number
  orderDate: string
  status: string
  totalAmount: number
  itemCount: number
}

type OrderDetail = OrderItem & {
  items: { productName: string; quantity: number; unitPrice: number; lineTotal: number }[]
}

type SalesSummary = {
  period: string
  revenue: number
  unitsSold: number
  orders: number
}

type PendingAction = {
  type: 'setStock' | 'restock' | 'setPrice' | 'setProductActive'
  summary: string
  variantId: number | null
  productId: number | null
  sku: string | null
  rowVersion: string | null
  currentStock: number | null
  setStock: number | null
  stockDelta: number | null
  priceOverride: number | null
  isActive: boolean | null
}

type AssistantResponse = {
  reply: string
  inventory: InventoryItem[] | null
  inventorySummary: { variantCount: number; totalUnits: number; lowStockCount: number; outOfStockCount: number } | null
  products: ProductItem[] | null
  orders: OrderItem[] | null
  order: OrderDetail | null
  sales: SalesSummary | null
  pendingAction: PendingAction | null
}

type Message = {
  id: string
  role: 'user' | 'assistant'
  content: string
  data?: AssistantResponse
}

const welcomeMessage: Message = {
  id: 'manager-welcome',
  role: 'assistant',
  content: 'I can look up stock, products, orders, and sales. I can also prepare inventory and catalog changes for your confirmation.',
}

const suggestions = [
  'Show low stock',
  'Sales this month',
  'Show pending orders',
  'Stock for SKU-123',
]

function price(value: number) {
  return `PKR ${value.toLocaleString('en-PK')}`
}

function AssistantData({ data, onConfirm, onCancel, busy }: {
  data: AssistantResponse
  onConfirm: () => void
  onCancel: () => void
  busy: boolean
}) {
  return <>
    {data.inventorySummary && (
      <div className="manager-assistant-summary">
        <span><strong>{data.inventorySummary.totalUnits.toLocaleString()}</strong> units on hand</span>
        <span><strong>{data.inventorySummary.lowStockCount.toLocaleString()}</strong> low stock</span>
        <span><strong>{data.inventorySummary.outOfStockCount.toLocaleString()}</strong> out</span>
      </div>
    )}
    {data.inventory?.map(item => (
      <article className="manager-assistant-card" key={`variant-${item.variantId}`}>
        <strong>{item.productName}</strong>
        <span>{item.productCode} · {item.category}</span>
        <span>SKU {item.sku} · {item.size} · {item.color}</span>
        <span><b>{item.stockQty.toLocaleString()}</b> on hand · {price(item.price)}</span>
      </article>
    ))}
    {data.products?.map(item => (
      <article className="manager-assistant-card" key={`product-${item.productId}`}>
        <strong>{item.name}</strong>
        <span>{item.productCode} · {item.category} · {item.isActive ? 'Active' : 'Inactive'}</span>
        <span>{price(item.price)} base price · {item.variantCount} variants · {item.totalUnits.toLocaleString()} units</span>
      </article>
    ))}
    {data.orders?.map(item => (
      <article className="manager-assistant-card manager-assistant-order" key={`order-${item.orderId}`}>
        <strong>Order #{item.orderId} · {item.status}</strong>
        <span>{new Date(item.orderDate).toLocaleString()} · {item.itemCount} items · {price(item.totalAmount)}</span>
      </article>
    ))}
    {data.order && (
      <article className="manager-assistant-card">
        <strong>Order #{data.order.orderId} · {data.order.status}</strong>
        <span>{new Date(data.order.orderDate).toLocaleString()} · {price(data.order.totalAmount)}</span>
        {data.order.items.map((item, index) => (
          <span key={`${item.productName}-${index}`}>{item.productName} × {item.quantity} · {price(item.lineTotal)}</span>
        ))}
      </article>
    )}
    {data.sales && (
      <article className="manager-assistant-card manager-assistant-sales">
        <strong>Sales · {data.sales.period}</strong>
        <span>Revenue: {price(data.sales.revenue)}</span>
        <span>{data.sales.unitsSold.toLocaleString()} units · {data.sales.orders.toLocaleString()} orders</span>
      </article>
    )}
    {data.pendingAction && (
      <div className="manager-assistant-confirm">
        <strong>Confirm change</strong>
        <span>{data.pendingAction.summary}</span>
        <div>
          <button type="button" onClick={onCancel} disabled={busy}>Cancel</button>
          <button type="button" onClick={onConfirm} disabled={busy}>{busy ? 'Applying…' : 'Confirm'}</button>
        </div>
      </div>
    )}
  </>
}

export default function ManagerAssistantWidget() {
  const [isOpen, setIsOpen] = useState(false)
  const [messages, setMessages] = useState<Message[]>([welcomeMessage])
  const [draft, setDraft] = useState('')
  const [isSending, setIsSending] = useState(false)
  const [busyActionId, setBusyActionId] = useState<string | null>(null)
  const [error, setError] = useState('')
  const endOfMessages = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (isOpen) endOfMessages.current?.scrollIntoView({ behavior: 'smooth', block: 'end' })
  }, [isOpen, isSending, messages])

  async function sendMessage(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const content = draft.trim()
    if (!content || isSending) return

    setMessages(current => [...current, {
      id: `${Date.now()}-user`,
      role: 'user',
      content,
    }])
    setDraft('')
    setError('')
    setIsSending(true)
    try {
      const { data } = await api.post<AssistantResponse>('/api/manage/assistant', { message: content })
      setMessages(current => [...current, {
        id: `${Date.now()}-assistant`,
        role: 'assistant',
        content: data.reply,
        data,
      }])
    } catch {
      setError('The manager assistant could not complete that request. Check your connection and try again.')
    } finally {
      setIsSending(false)
    }
  }

  async function confirmAction(message: Message) {
    const action = message.data?.pendingAction
    if (!action || busyActionId) return
    setBusyActionId(message.id)
    setError('')
    try {
      if (action.type === 'setStock' && action.variantId !== null && action.rowVersion && action.setStock !== null) {
        await api.patch(`/api/manage/variants/${action.variantId}/stock`, {
          set: action.setStock,
          rowVersion: action.rowVersion,
        })
      } else if (action.type === 'restock' && action.sku && action.stockDelta !== null) {
        await api.post('/api/manage/restock/bulk', {
          items: [{ sku: action.sku, quantity: action.stockDelta }],
        })
      } else if (action.type === 'setPrice' && action.variantId !== null && action.rowVersion &&
        action.currentStock !== null && action.priceOverride !== null) {
        await api.put(`/api/manage/variants/${action.variantId}`, {
          priceOverride: action.priceOverride,
          stockQty: action.currentStock,
          rowVersion: action.rowVersion,
        })
      } else if (action.type === 'setProductActive' && action.productId !== null && action.isActive !== null) {
        await api.patch(`/api/manage/products/${action.productId}/active`, { isActive: action.isActive })
      } else {
        throw new Error('The prepared change is incomplete.')
      }

      setMessages(current => current.map(item => item.id === message.id
        ? { ...item, content: 'Confirmed and applied. You can ask me to look up the updated value.', data: { ...item.data!, pendingAction: null } }
        : item))
    } catch {
      setError('The change was not applied. The item may have changed; refresh its current value and prepare it again.')
    } finally {
      setBusyActionId(null)
    }
  }

  function cancelAction(message: Message) {
    setMessages(current => current.map(item => item.id === message.id
      ? { ...item, content: 'No changes were made.', data: { ...item.data!, pendingAction: null } }
      : item))
  }

  function startNewChat() {
    if (isSending || busyActionId) return
    setMessages([welcomeMessage])
    setDraft('')
    setError('')
  }

  return (
    <div className="manager-assistant">
      {isOpen && (
        <section className="manager-assistant-panel" role="dialog" aria-label="Manager operations assistant">
          <header className="manager-assistant-header">
            <div className="manager-assistant-avatar" aria-hidden="true">Z</div>
            <div><strong>Manager assistant</strong><span>Inventory · orders · sales</span></div>
            <button type="button" onClick={startNewChat} disabled={isSending || Boolean(busyActionId)}>New chat</button>
            <button type="button" className="manager-assistant-close" aria-label="Close assistant" onClick={() => setIsOpen(false)}>×</button>
          </header>
          <div className="manager-assistant-messages" role="log" aria-live="polite" aria-relevant="additions">
            {messages.map(message => (
              <div className={`manager-assistant-row manager-assistant-row-${message.role}`} key={message.id}>
                <div className="manager-assistant-content">
                  <p className="manager-assistant-bubble">{message.content}</p>
                  {message.data && (
                    <AssistantData
                      data={message.data}
                      onConfirm={() => void confirmAction(message)}
                      onCancel={() => cancelAction(message)}
                      busy={busyActionId === message.id}
                    />
                  )}
                </div>
              </div>
            ))}
            {messages.length === 1 && <div className="manager-assistant-suggestions">
              {suggestions.map(suggestion => (
                <button type="button" key={suggestion} onClick={() => setDraft(suggestion)}>{suggestion}</button>
              ))}
            </div>}
            {isSending && <p className="manager-assistant-bubble manager-assistant-typing" role="status">Checking manager data…</p>}
            {error && <p className="manager-assistant-error" role="alert">{error}</p>}
            <div ref={endOfMessages} />
          </div>
          <form className="manager-assistant-form" onSubmit={event => void sendMessage(event)}>
            <label className="sr-only" htmlFor="manager-assistant-message">Message the manager assistant</label>
            <input
              id="manager-assistant-message"
              value={draft}
              onChange={event => setDraft(event.target.value)}
              placeholder="Ask about stock, orders, or sales…"
              maxLength={500}
              disabled={isSending || Boolean(busyActionId)}
              autoComplete="off"
            />
            <button type="submit" disabled={isSending || !draft.trim()}>Send</button>
          </form>
          <p className="manager-assistant-disclaimer">Internal manager data stays within the application. Changes require confirmation.</p>
        </section>
      )}
      <button
        className={`manager-assistant-launcher${isOpen ? ' is-open' : ''}`}
        type="button"
        aria-expanded={isOpen}
        aria-label={isOpen ? 'Close manager assistant' : 'Open manager assistant'}
        onClick={() => setIsOpen(open => !open)}
      >
        {isOpen ? 'Close' : <><span aria-hidden="true">✦</span> Manager assistant</>}
      </button>
    </div>
  )
}
