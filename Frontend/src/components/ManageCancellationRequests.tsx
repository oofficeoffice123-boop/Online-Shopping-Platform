import { useCallback, useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { api } from '../auth/apiClient'
import { money } from '../pages/shoppingApi'
import './ManageCancellationRequests.css'

type RequestItem = { productName: string; size: string; color: string; quantity: number; unitPrice: number }
type CancellationReview = {
  requestId: number
  orderId: number
  requestStatus: string
  requestedAt: string
  customerReason: string | null
  orderDate: string
  orderStatus: string
  totalAmount: number
  customerId: number
  customerName: string
  customerEmail: string
  items: RequestItem[]
  reviewedAt: string | null
  managerResponse: string | null
}
type RequestPage = { items: CancellationReview[]; page: number; pageSize: number; totalCount: number; totalPages: number }
type Decision = { request: CancellationReview; action: 'approve' | 'reject' }

function formatDate(value: string) {
  const withZone = /(?:Z|[+-]\d{2}:\d{2})$/.test(value) ? value : `${value}+05:00`
  return new Date(withZone).toLocaleString('en-PK', { timeZone: 'Asia/Karachi' })
}

function errorMessage(error: unknown) {
  const data = (error as { response?: { data?: { title?: string; detail?: string } } }).response?.data
  return data?.detail ?? data?.title ?? 'Cancellation requests could not be loaded. Please try again.'
}

export default function ManageCancellationRequests() {
  const [status, setStatus] = useState('Pending')
  const [page, setPage] = useState<RequestPage | null>(null)
  const [pageNumber, setPageNumber] = useState(1)
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [decision, setDecision] = useState<Decision | null>(null)
  const [managerResponse, setManagerResponse] = useState('')
  const [confirmed, setConfirmed] = useState(false)

  const load = useCallback(async () => {
    setLoading(true)
    setError('')
    try {
      const result = await api.get<RequestPage>('/api/manage/cancellation-requests', {
        params: { status, page: pageNumber, pageSize: 10 }
      })
      setPage(result.data)
    } catch (problem) {
      setError(errorMessage(problem))
    } finally {
      setLoading(false)
    }
  }, [pageNumber, status])

  useEffect(() => { void load() }, [load])

  function openDecision(request: CancellationReview, action: Decision['action']) {
    setDecision({ request, action })
    setManagerResponse('')
    setConfirmed(false)
    setError('')
  }

  async function submitDecision(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!decision || !managerResponse.trim() || (decision.action === 'approve' && !confirmed)) return
    setBusy(true)
    setError('')
    try {
      const { request, action } = decision
      await api.post(`/api/manage/cancellation-requests/${request.requestId}/${action}`, {
        confirm: action === 'approve',
        managerResponse: managerResponse.trim()
      })
      setNotice(action === 'approve'
        ? `Order #${request.orderId} was cancelled after approval.`
        : `Cancellation request for order #${request.orderId} was rejected.`)
      setDecision(null)
      await load()
    } catch (problem) {
      setError(errorMessage(problem))
    } finally {
      setBusy(false)
    }
  }

  return <section className="dashboard-panel cancellation-review-panel" aria-labelledby="cancellation-review-title">
    <div className="panel-heading">
      <div><p className="panel-kicker">CUSTOMER REQUESTS</p><h2 id="cancellation-review-title">Cancellation review</h2><p className="panel-subtitle">Approval cancels the order only if it is still Pending.</p></div>
      <label className="cancellation-filter">Show
        <select value={status} onChange={event => { setStatus(event.target.value); setPageNumber(1) }}>
          <option value="Pending">Pending</option><option value="Approved">Approved</option><option value="Rejected">Rejected</option><option value="All">All</option>
        </select>
      </label>
    </div>
    {notice && <p className="workspace-notice" role="status">{notice}</p>}
    {error && <p className="workspace-alert" role="alert">{error}</p>}
    {loading ? <div className="panel-empty">Loading cancellation requests…</div>
      : !page?.items.length ? <div className="panel-empty">No {status.toLowerCase()} cancellation requests.</div>
        : <div className="cancellation-request-list">{page.items.map(request => <article className="cancellation-request-card" key={request.requestId}>
          <header><div><p className="panel-kicker">REQUEST #{request.requestId} · ORDER #{request.orderId}</p><h3>{request.customerName}</h3><span>{request.customerEmail}</span></div><span className={`cancellation-request-status status-${request.requestStatus.toLowerCase()}`}>{request.requestStatus}</span></header>
          <div className="cancellation-order-meta"><span>Order status <strong>{request.orderStatus}</strong></span><span>Placed {formatDate(request.orderDate)}</span><strong>{money(request.totalAmount)}</strong></div>
          <ul className="cancellation-items">{request.items.map((item, index) => <li key={`${item.productName}-${item.size}-${item.color}-${index}`}><span>{item.productName} · {item.color} · {item.size} × {item.quantity}</span><strong>{money(item.unitPrice * item.quantity)}</strong></li>)}</ul>
          <p className="cancellation-customer-reason"><strong>Customer reason:</strong> {request.customerReason || 'No reason provided.'}</p>
          {request.reviewedAt && <p className="cancellation-manager-response"><strong>Reviewed {formatDate(request.reviewedAt)}:</strong> {request.managerResponse}</p>}
          {request.requestStatus === 'Pending' && <div className="cancellation-actions">
            <button type="button" className="workspace-primary-button" disabled={busy} onClick={() => openDecision(request, 'approve')}>Review approval</button>
            <button type="button" className="workspace-secondary-button" disabled={busy} onClick={() => openDecision(request, 'reject')}>Reject request</button>
          </div>}
        </article>)}</div>}
    {page && page.totalPages > 1 && <nav className="cancellation-pagination" aria-label="Cancellation request pages">
      <button type="button" disabled={pageNumber <= 1 || loading} onClick={() => setPageNumber(value => value - 1)}>Previous</button>
      <span>Page {pageNumber} of {page.totalPages}</span>
      <button type="button" disabled={pageNumber >= page.totalPages || loading} onClick={() => setPageNumber(value => value + 1)}>Next</button>
    </nav>}
    {decision && <div className="cancellation-dialog-backdrop">
      <form className="cancellation-dialog" role="dialog" aria-modal="true" aria-labelledby="cancellation-dialog-title" onSubmit={event => void submitDecision(event)}>
        <p className="panel-kicker">ORDER #{decision.request.orderId}</p>
        <h3 id="cancellation-dialog-title">{decision.action === 'approve' ? 'Approve cancellation?' : 'Reject cancellation?'}</h3>
        {decision.action === 'approve' && <>
          <p>Approval will cancel the order and restore its items to inventory. This is only allowed while the order remains Pending.</p>
          <label className="cancellation-confirm"><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)} /> I confirm this cancellation approval.</label>
        </>}
        {decision.action === 'reject' && <p>The order will remain unchanged. Your response will be shown to the customer.</p>}
        <label htmlFor="cancellation-manager-response">Response to customer</label>
        <textarea id="cancellation-manager-response" value={managerResponse} maxLength={500} required rows={3} onChange={event => setManagerResponse(event.target.value)} />
        <div className="cancellation-dialog-actions">
          <button type="button" className="workspace-secondary-button" disabled={busy} onClick={() => setDecision(null)}>Go back</button>
          <button type="submit" className="workspace-primary-button" disabled={busy || !managerResponse.trim() || (decision.action === 'approve' && !confirmed)}>
            {busy ? 'Saving…' : decision.action === 'approve' ? 'Confirm approval' : 'Confirm rejection'}
          </button>
        </div>
      </form>
    </div>}
  </section>
}
