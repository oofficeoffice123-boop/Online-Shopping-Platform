import { useCallback, useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import {
  askOrderSupport,
  getOrderSupport,
  requestOrderCancellation,
  type OrderSupportSnapshot
} from '../pages/shoppingApi'
import './OrderSupportPanel.css'

type Props = {
  orderId: number
  onOrderStatusChange: (status: string) => void
}

function formatPakistanDate(value: string) {
  const withZone = /(?:Z|[+-]\d{2}:\d{2})$/.test(value) ? value : `${value}+05:00`
  return new Date(withZone).toLocaleString('en-PK', { timeZone: 'Asia/Karachi' })
}

export default function OrderSupportPanel({ orderId, onOrderStatusChange }: Props) {
  const [snapshot, setSnapshot] = useState<OrderSupportSnapshot | null>(null)
  const [question, setQuestion] = useState('')
  const [answer, setAnswer] = useState('')
  const [reason, setReason] = useState('')
  const [showRequestForm, setShowRequestForm] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const lastRequestStatus = useRef<string | null>(null)

  const applySnapshot = useCallback((next: OrderSupportSnapshot) => {
    const previousStatus = lastRequestStatus.current
    const nextStatus = next.latestCancellationRequest?.status ?? null
    if (previousStatus === 'Pending' && nextStatus && nextStatus !== 'Pending') {
      setNotice(nextStatus === 'Approved'
        ? 'Your cancellation request was approved. The order has been cancelled.'
        : 'Your cancellation request was rejected. See the manager response below.')
    }
    lastRequestStatus.current = nextStatus
    setSnapshot(next)
    onOrderStatusChange(next.orderStatus)
  }, [onOrderStatusChange])

  useEffect(() => {
    let active = true
    setSnapshot(null)
    setQuestion('')
    setAnswer('')
    setReason('')
    setShowRequestForm(false)
    setNotice('')
    setError('')
    lastRequestStatus.current = null
    getOrderSupport(orderId)
      .then(result => {
        if (active) {
          setError('')
          applySnapshot(result)
        }
      })
      .catch(() => { if (active) setError('Order support details could not be loaded.') })
    return () => { active = false }
  }, [applySnapshot, orderId])

  useEffect(() => {
    if (snapshot?.latestCancellationRequest?.status !== 'Pending') return
    let active = true
    const interval = window.setInterval(() => {
      getOrderSupport(orderId)
        .then(result => { if (active) applySnapshot(result) })
        .catch(() => { if (active) setError('Order support updates could not be refreshed. Please reload this order.') })
    }, 15000)
    return () => {
      active = false
      window.clearInterval(interval)
    }
  }, [applySnapshot, orderId, snapshot?.latestCancellationRequest?.status])

  async function submitQuestion(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!question.trim()) return
    setBusy(true)
    setError('')
    try {
      const result = await askOrderSupport(orderId, question.trim())
      setAnswer(result.reply)
      applySnapshot(result.order)
    } catch {
      setError('Your question could not be answered. Please try again.')
    } finally {
      setBusy(false)
    }
  }

  async function submitCancellationRequest(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      const submitted = await requestOrderCancellation(orderId, reason.trim())
      setReason('')
      setShowRequestForm(false)
      if (snapshot) {
        applySnapshot({
          ...snapshot,
          canRequestCancellation: false,
          latestCancellationRequest: submitted
        })
      }
      setNotice('Your cancellation request was submitted. The order will not be cancelled unless a manager approves it.')
      try {
        const next = await getOrderSupport(orderId)
        applySnapshot(next)
      } catch {
        setError('Your cancellation request was submitted, but its latest status could not be refreshed.')
      }
    } catch (problem) {
      const response = (problem as { response?: { data?: { title?: string } } }).response?.data
      setError(response?.title ?? 'Your cancellation request could not be submitted. Refresh the order and try again.')
    } finally {
      setBusy(false)
    }
  }

  return <section className="order-support" aria-labelledby="order-support-title">
    <div className="order-support-heading">
      <p className="eyebrow">ORDER HELP</p>
      <h2 id="order-support-title">Order support</h2>
      <p>Ask about this order’s current status or request a cancellation review.</p>
    </div>
    {error && <p className="order-support-error" role="alert">{error}</p>}
    {notice && <p className="order-support-notice" role="status">{notice}</p>}
    {snapshot?.latestCancellationRequest && <div className={`order-support-request request-${snapshot.latestCancellationRequest.status.toLowerCase()}`} role="status">
      <strong>Cancellation request {snapshot.latestCancellationRequest.status}</strong>
      {snapshot.latestCancellationRequest.status === 'Pending' && <p>A manager must approve it before the order is cancelled. Your order remains {snapshot.orderStatus} while it is under review.</p>}
      {snapshot.latestCancellationRequest.customerReason && <p>Your reason: {snapshot.latestCancellationRequest.customerReason}</p>}
      {snapshot.latestCancellationRequest.reviewedAt && <p>Reviewed {formatPakistanDate(snapshot.latestCancellationRequest.reviewedAt)}</p>}
      {snapshot.latestCancellationRequest.managerResponse && <p>Manager response: {snapshot.latestCancellationRequest.managerResponse}</p>}
    </div>}
    <div className="order-support-quick-questions">
      <button type="button" className="link-button" disabled={busy} onClick={() => setQuestion('Where is my order?')}>Where is my order?</button>
      <button type="button" className="link-button" disabled={busy} onClick={() => setQuestion('Can I cancel this order?')}>Can I cancel it?</button>
    </div>
    <form className="order-support-question" onSubmit={event => void submitQuestion(event)}>
      <label htmlFor={`order-question-${orderId}`}>Ask a question about order #{orderId}</label>
      <div>
        <input id={`order-question-${orderId}`} value={question} maxLength={1000} onChange={event => setQuestion(event.target.value)} placeholder="Where’s my order?" />
        <button className="browse-cta" type="submit" disabled={busy || !question.trim()}>{busy ? 'Checking…' : 'Ask'}</button>
      </div>
    </form>
    {answer && <p className="order-support-answer" role="status">{answer}</p>}
    {snapshot?.canRequestCancellation && !showRequestForm && <button className="order-support-request-button" type="button" onClick={() => setShowRequestForm(true)}>Request cancellation review</button>}
    {showRequestForm && <form className="order-support-cancel-form" onSubmit={event => void submitCancellationRequest(event)}>
      <p>This submits a request for manager review. Your order will not be cancelled immediately.</p>
      <label htmlFor={`cancellation-reason-${orderId}`}>Reason (optional)</label>
      <textarea id={`cancellation-reason-${orderId}`} value={reason} maxLength={500} onChange={event => setReason(event.target.value)} rows={3} />
      <div>
        <button className="browse-cta" type="submit" disabled={busy}>{busy ? 'Submitting…' : 'Submit request'}</button>
        <button className="link-button" type="button" disabled={busy} onClick={() => setShowRequestForm(false)}>Keep order</button>
      </div>
    </form>}
  </section>
}
