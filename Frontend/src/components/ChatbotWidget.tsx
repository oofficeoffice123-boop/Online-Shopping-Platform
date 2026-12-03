import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../auth/apiClient'
import { assetUrl, formatPrice } from '../pages/productApi'
import './ChatbotWidget.css'

type ChatTurn = {
  role: 'user' | 'assistant'
  content: string
}

type ChatProduct = {
  productId: number
  name: string
  category: string
  description: string | null
  price: number
  originalPrice: number | null
  discountPercent: number | null
  primaryImageUrl: string | null
  availableColors: string[]
  availableSizes: string[]
  inStock: boolean
  averageRating: number | null
  reviewCount: number
}

type ChatMessage = ChatTurn & { id: string; createdAt?: number; sources?: ChatProduct[] }

type ChatResponse = {
  reply: string
  sources: ChatProduct[]
}

const welcomeMessage: ChatMessage = {
  id: 'welcome',
  role: 'assistant',
  content: 'Hello! I am your Z Square shopping assistant. What can I help you with?',
}

function ChatProductCard({ product }: { product: ChatProduct }) {
  const [imageFailed, setImageFailed] = useState(false)
  const image = assetUrl(product.primaryImageUrl)

  return <article className="chat-source">
    <div className="chat-source-image">
      {image && !imageFailed ? <img src={image} alt={product.name} loading="lazy" onError={() => setImageFailed(true)} /> : <span>Image unavailable</span>}
    </div>
    <div className="chat-source-details">
      <span className="chat-source-category">{product.category}</span>
      <strong>{product.name}</strong>
      <span className="chat-source-price">{product.originalPrice && product.originalPrice > product.price ? <><del>{formatPrice(product.originalPrice)}</del> {formatPrice(product.price)}</> : formatPrice(product.price)}</span>
      {product.availableColors.length > 0 && <span>Colors: {product.availableColors.slice(0, 3).join(', ')}</span>}
      {product.availableSizes.length > 0 && <span className="chat-size-list" aria-label={`Available sizes: ${product.availableSizes.join(', ')}`}>{product.availableSizes.map(size => <span className="chat-size" key={size}>{size}</span>)}</span>}
      <span className={`chat-stock ${product.inStock ? 'chat-stock-in' : 'chat-stock-out'}`}>{product.inStock ? 'In stock' : 'Out of stock'}</span>
      <Link className="chat-product-link" to={`/products/${product.productId}`}>View product</Link>
    </div>
  </article>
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

  async function sendContent(content: string, retry = false) {
    content = content.trim()
    if (!content || isSending) return

    const priorMessages = messages.slice(1, retry ? -1 : undefined)
    const history = priorMessages.map(({ role, content: message }) => ({ role, content: message }))
    const userMessage: ChatMessage = {
      id: `${Date.now()}-${messages.length}`,
      createdAt: Date.now(),
      role: 'user',
      content,
    }
    if (!retry) setMessages(current => [...current, userMessage])
    setDraft('')
    setError('')
    setIsSending(true)

    try {
      const { data } = await api.post<ChatResponse>('/api/chat', { message: content, history })
      setMessages(current => [...current, {
        id: `${Date.now()}-${current.length}`,
        createdAt: Date.now(),
        role: 'assistant',
        content: data.reply,
        sources: data.sources ?? [],
      }])
    } catch {
      setError('I could not connect just now. Please try again in a moment.')
    } finally {
      setIsSending(false)
    }
  }

  function sendMessage(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    void sendContent(draft)
  }

  function retryLastMessage() {
    const previous = [...messages].reverse().find(message => message.role === 'user')
    if (previous) void sendContent(previous.content, true)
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
              Close
            </button>
          </header>

          <div className="chat-messages" role="log" aria-live="polite" aria-relevant="additions">
            {messages.map(message => (
              <div className={`chat-row chat-row-${message.role}`} key={message.id}>
                <div className="chat-message-content">
                  <p className="chat-bubble">{message.role === 'assistant' && message.sources?.length ? `Here are ${message.sources.length} matching products.` : message.content}</p>
                  {message.createdAt && <time className="chat-timestamp" dateTime={new Date(message.createdAt).toISOString()}>{new Date(message.createdAt).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}</time>}
                  {message.sources && message.sources.length > 0 && (
                    <div className="chat-sources" aria-label="Related products">
                      {message.sources.map(product => (
                        <ChatProductCard key={product.productId} product={product} />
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
            {error && <div className="chat-error" role="alert"><p>{error}</p><button type="button" disabled={isSending} onClick={retryLastMessage}>Try again</button></div>}
            <div ref={endOfMessages} />
          </div>

          {messages.length === 1 && <div className="chat-quick-replies" aria-label="Suggested questions">{['In-stock kurtas', 'Under PKR 5,000', 'New arrivals'].map(prompt => <button type="button" key={prompt} onClick={() => setDraft(prompt)}>{prompt}</button>)}</div>}
          <form className="chat-form" onSubmit={sendMessage}>
            <label className="sr-only" htmlFor="chat-message">Message the shopping assistant</label>
            <textarea
              id="chat-message"
              rows={1}
              value={draft}
              onChange={event => setDraft(event.target.value)}
              onKeyDown={event => { if (event.key === 'Enter' && !event.shiftKey) { event.preventDefault(); event.currentTarget.form?.requestSubmit() } }}
              placeholder="Ask me anything..."
              maxLength={1000}
              disabled={isSending}
              autoComplete="off"
            />
            <button type="submit" disabled={isSending || !draft.trim()} aria-label="Send message">
              Send
            </button>
          </form>
          <p className="chat-disclaimer">AI suggestions can be inaccurate. Check product details before ordering.</p>
        </section>
      )}

      <button
        className={`chat-launcher${isOpen ? ' chat-launcher-open' : ''}`}
        type="button"
        aria-expanded={isOpen}
        aria-label={isOpen ? 'Close shopping assistant' : 'Open shopping assistant'}
        onClick={() => setIsOpen(open => !open)}
      >
        {isOpen ? 'Close' : <>Chat with us</>}
      </button>
    </div>
  )
}
