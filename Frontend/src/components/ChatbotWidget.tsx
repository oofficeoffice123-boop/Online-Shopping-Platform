import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../auth/apiClient'
import './ChatbotWidget.css'

type ChatTurn = {
  role: 'user' | 'assistant'
  content: string
}

type ChatProduct = {
  productId: number
  name: string
  category: string
  price: number
  inStock: boolean
}

type ChatMessage = ChatTurn & { id: string; sources?: ChatProduct[] }

type ChatResponse = {
  reply: string
  sources: ChatProduct[]
}

const welcomeMessage: ChatMessage = {
  id: 'welcome',
  role: 'assistant',
  content: 'Hello! I’m your Z Square shopping assistant. What can I help you with?',
}

export default function ChatbotWidget() {
  const [isOpen, setIsOpen] = useState(false)
  const [messages, setMessages] = useState<ChatMessage[]>([welcomeMessage])
  const [draft, setDraft] = useState('')
  const [isSending, setIsSending] = useState(false)
  const [error, setError] = useState('')
  const endOfMessages = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (isOpen) endOfMessages.current?.scrollIntoView({ behavior: 'smooth', block: 'end' })
  }, [isOpen, isSending, messages])

  async function sendMessage(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const content = draft.trim()
    if (!content || isSending) return

    const history = messages.slice(1).map(({ role, content: message }) => ({ role, content: message }))
    const userMessage: ChatMessage = {
      id: `${Date.now()}-${messages.length}`,
      role: 'user',
      content,
    }
    setMessages(current => [...current, userMessage])
    setDraft('')
    setError('')
    setIsSending(true)

    try {
      const { data } = await api.post<ChatResponse>('/api/chat', { message: content, history })
      setMessages(current => [...current, {
        id: `${Date.now()}-${current.length}`,
        role: 'assistant',
        content: data.reply,
        sources: data.sources ?? [],
      }])
    } catch {
      setError('I couldn’t connect just now. Please try again in a moment.')
    } finally {
      setIsSending(false)
    }
  }

  function startNewChat() {
    if (isSending) return
    setMessages([welcomeMessage])
    setDraft('')
    setError('')
  }

  return (
    <div className="chatbot">
      {isOpen && (
        <section className="chat-panel" role="dialog" aria-label="Z Square shopping assistant">
          <header className="chat-header">
            <div className="chat-avatar" aria-hidden="true">Z</div>
            <div className="chat-title">
              <strong>Shopping assistant</strong>
              <span>Here to help</span>
            </div>
            <button className="chat-new" type="button" onClick={startNewChat} disabled={isSending}>
              New chat
            </button>
            <button
              className="chat-close"
              type="button"
              aria-label="Close chat"
              onClick={() => setIsOpen(false)}
            >
              ×
            </button>
          </header>

          <div className="chat-messages" role="log" aria-live="polite" aria-relevant="additions">
            {messages.map(message => (
              <div className={`chat-row chat-row-${message.role}`} key={message.id}>
                <div className="chat-message-content">
                  <p className="chat-bubble">{message.content}</p>
                  {message.sources && message.sources.length > 0 && (
                    <div className="chat-sources" aria-label="Related products">
                      {message.sources.map(product => (
                        <Link className="chat-source" key={product.productId} to={`/products/${product.productId}`}>
                          <strong>{product.name}</strong>
                          <span>{product.category} · Rs. {product.price.toLocaleString('en-PK')}</span>
                          <span>{product.inStock ? 'In stock' : 'Currently out of stock'}</span>
                        </Link>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            ))}
            {isSending && (
              <div className="chat-row chat-row-assistant" aria-label="Assistant is typing">
                <p className="chat-bubble chat-typing"><span /><span /><span /></p>
              </div>
            )}
            {error && <p className="chat-error" role="alert">{error}</p>}
            <div ref={endOfMessages} />
          </div>

          <form className="chat-form" onSubmit={event => void sendMessage(event)}>
            <label className="sr-only" htmlFor="chat-message">Message the shopping assistant</label>
            <input
              id="chat-message"
              type="text"
              value={draft}
              onChange={event => setDraft(event.target.value)}
              placeholder="Ask me anything…"
              maxLength={1000}
              disabled={isSending}
              autoComplete="off"
            />
            <button type="submit" disabled={isSending || !draft.trim()} aria-label="Send message">
              Send
            </button>
          </form>
          <p className="chat-disclaimer">AI responses may be inaccurate. Check the Shop page for current products and prices.</p>
        </section>
      )}

      <button
        className={`chat-launcher${isOpen ? ' chat-launcher-open' : ''}`}
        type="button"
        aria-expanded={isOpen}
        aria-label={isOpen ? 'Close shopping assistant' : 'Open shopping assistant'}
        onClick={() => setIsOpen(open => !open)}
      >
        {isOpen ? 'Close' : <><span aria-hidden="true">✦</span> Chat with us</>}
      </button>
    </div>
  )
}
