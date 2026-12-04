import { useCallback, useEffect, useRef, useState } from 'react'
import { api } from '../auth/apiClient'
import { money } from './shoppingApi'
import { Feedback } from '../components/ui/Feedback'

type FunnelStage = {
  eventName: string
  label: string
  sessions: number
  events: number
  conversionRate: number | null
  dropOffCount: number
  dropOffRate: number | null
}

type FunnelReportData = {
  startDate: string
  endDate: string
  deviceType: string | null
  stages: FunnelStage[]
  orderCount: number
  revenue: number
}

function dateValue(date: Date) {
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`
}

function percent(value: number | null) {
  return value === null ? '—' : `${value.toFixed(1)}%`
}

export default function FunnelReport() {
  const today = new Date()
  const firstDay = new Date()
  firstDay.setDate(firstDay.getDate() - 29)
  const [startDate, setStartDate] = useState(dateValue(firstDay))
  const [endDate, setEndDate] = useState(dateValue(today))
  const [deviceType, setDeviceType] = useState('all')
  const [report, setReport] = useState<FunnelReportData | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const [lastUpdated, setLastUpdated] = useState<Date | null>(null)
  const requestInFlight = useRef(false)

  const refreshReport = useCallback(async (showLoading = true) => {
    if (requestInFlight.current) return
    requestInFlight.current = true
    if (showLoading) setLoading(true)
    setError('')
    try {
      const response = await api.get<FunnelReportData>('/api/manage/funnel', {
        params: { startDate, endDate, deviceType },
      })
      setReport(response.data)
      setLastUpdated(new Date())
    } catch {
      setError('Checkout funnel data could not be loaded.')
    } finally {
      requestInFlight.current = false
      if (showLoading) setLoading(false)
    }
  }, [startDate, endDate, deviceType])

  useEffect(() => {
    void refreshReport()
    const intervalId = window.setInterval(() => void refreshReport(false), 30_000)
    const refreshWhenVisible = () => {
      if (document.visibilityState === 'visible') void refreshReport(false)
    }
    document.addEventListener('visibilitychange', refreshWhenVisible)
    return () => {
      window.clearInterval(intervalId)
      document.removeEventListener('visibilitychange', refreshWhenVisible)
    }
  }, [refreshReport])

  const productViews = report?.stages[0]?.sessions ?? 0
  const purchases = report?.stages[4]?.sessions ?? 0
  const overallConversion = productViews === 0 ? null : purchases * 100 / productViews
  const hasActivity = Boolean(report && (report.stages.some(stage => stage.sessions > 0) || report.orderCount > 0))
  const maxSessions = Math.max(1, ...(report?.stages.map(stage => stage.sessions) ?? []))

  return <section className="dashboard-panel funnel-panel" aria-labelledby="funnel-title">
    <div className="panel-heading funnel-heading">
      <div><p className="panel-kicker">PURCHASE JOURNEY</p><h2 id="funnel-title">Checkout funnel</h2>
      </div>
      <div className="funnel-filters">
        <label>From<input type="date" value={startDate} max={endDate} onChange={event => setStartDate(event.target.value)} /></label>
        <label>To<input type="date" value={endDate} min={startDate} max={dateValue(today)} onChange={event => setEndDate(event.target.value)} /></label>
        <label>Device<select value={deviceType} onChange={event => setDeviceType(event.target.value)}>
          <option value="all">All devices</option><option value="mobile">Mobile</option><option value="tablet">Tablet</option><option value="desktop">Desktop</option>
        </select></label>
        {lastUpdated && <span className="funnel-updated" aria-live="polite">Updated {lastUpdated.toLocaleTimeString()}</span>}
        <button type="button" className="workspace-quiet-button" disabled={loading} onClick={() => void refreshReport()}>
          {loading ? 'Refreshing…' : 'Refresh'}
        </button>
      </div>
    </div>

    {error && <Feedback className="workspace-alert">{error}</Feedback>}
    {loading ? <div className="chart-empty">Loading funnel data…</div>
      : error ? null
        : !hasActivity ? <div className="funnel-empty">
        <strong>No funnel data for this range yet.</strong>
        <span>Events will appear after shoppers view products and continue through checkout.</span>
      </div>
        : report && <>
          <div className="funnel-metrics">
            <article><span>Overall view-to-purchase</span><strong>{percent(overallConversion)}</strong><small>Product-view sessions to purchase sessions</small></article>
            <article><span>Non-cancelled orders</span><strong>{report.orderCount.toLocaleString()}</strong><small>Persisted orders created in this range</small></article>
            <article><span>Order revenue</span><strong>{money(report.revenue)}</strong><small>Backend order totals, excluding cancelled orders</small></article>
          </div>
          <ol className="funnel-stages">
            {report.stages.map((stage, index) => <li key={stage.eventName}>
              <div className="funnel-stage-heading"><strong>{stage.label}</strong><b>{stage.sessions.toLocaleString()} <span>sessions</span></b></div>
              <div className="funnel-stage-track"><span style={{ width: `${stage.sessions / maxSessions * 100}%` }} /></div>
              <div className="funnel-stage-stats">
                <span>{index === 0 ? 'Entry stage' : `${percent(stage.conversionRate)} conversion from previous stage`}</span>
                <span>{stage.events.toLocaleString()} tracked {stage.events === 1 ? 'event' : 'events'}</span>
                {index > 0 && <span>{stage.dropOffCount.toLocaleString()} dropped · {percent(stage.dropOffRate)}</span>}
              </div>
            </li>)}
          </ol>
          <p className="funnel-data-note">
            Session counts are distinct anonymous browser sessions, so several product views by one shopper count as one session; tracked event totals show each recorded action. Data refreshes automatically every 30 seconds. Revenue and order count use backend-confirmed, non-cancelled orders; older orders cannot be backfilled into the funnel because their browser events were not recorded. No customer-level activity or personal data is shown.
          </p>
        </>}
  </section>
}
