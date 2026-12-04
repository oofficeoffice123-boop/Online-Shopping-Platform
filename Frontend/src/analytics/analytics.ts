import { apiBase } from '../auth/apiClient'
import type { Cart, CartLine } from '../pages/shoppingApi'
import type { ProductDetails } from '../pages/productApi'

type DeviceType = 'mobile' | 'tablet' | 'desktop' | 'unknown'
type AnalyticsItem = {
  item_id: string
  item_variant: string | null
  item_name: string
  item_category: string | null
  item_color: string | null
  item_size: string | null
  quantity: number
  price: number
}

type EventName = 'view_item' | 'add_to_cart' | 'remove_from_cart' | 'view_cart' | 'begin_checkout'

let fallbackSessionId: string | null = null

function createSessionId() {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 0x0f) | 0x40
  bytes[8] = (bytes[8] & 0x3f) | 0x80
  const hex = [...bytes].map(value => value.toString(16).padStart(2, '0')).join('')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}

export function getAnalyticsSessionId() {
  if (fallbackSessionId) return fallbackSessionId
  try {
    const stored = sessionStorage.getItem('z-square-analytics-session')
    if (stored) {
      fallbackSessionId = stored
      return stored
    }
    fallbackSessionId = createSessionId()
    sessionStorage.setItem('z-square-analytics-session', fallbackSessionId)
  } catch {
    fallbackSessionId = createSessionId()
  }
  return fallbackSessionId
}

export function getAnalyticsDeviceType(): DeviceType {
  if (typeof window === 'undefined') return 'unknown'
  if (window.matchMedia('(max-width: 600px)').matches) return 'mobile'
  if (window.matchMedia('(max-width: 1024px)').matches) return 'tablet'
  return 'desktop'
}

function sendEvent(
  eventName: EventName,
  data: {
    items: AnalyticsItem[]
    value: number
    productId?: number
    variantId?: number
    itemSource?: 'product_page' | 'recommendation' | 'other'
  },
) {
  const event = {
    eventName,
    sessionId: getAnalyticsSessionId(),
    deviceType: getAnalyticsDeviceType(),
    items: data.items,
    value: data.value,
    currency: 'PKR',
    itemSource: data.itemSource ?? null,
    productId: data.productId ?? null,
    variantId: data.variantId ?? null,
  }

  if (import.meta.env.VITE_ANALYTICS_DEBUG === 'true') {
    console.debug('[Z SQUARE analytics]', eventName, event)
    return
  }

  if (import.meta.env.DEV) console.debug('[Z SQUARE analytics] sending', eventName, event)

  void fetch(`${apiBase}/api/analytics/events`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(event),
    credentials: 'omit',
    keepalive: true,
  }).then(response => {
    if (!response.ok) console.warn(`[Z SQUARE analytics] ${eventName} was not accepted (${response.status}).`)
  }).catch(error => {
    console.warn(`[Z SQUARE analytics] ${eventName} could not be delivered.`, error)
  })
}

function cartItem(item: CartLine): AnalyticsItem {
  return {
    item_id: String(item.productId),
    item_variant: String(item.variantId),
    item_name: item.productName,
    item_category: item.categoryName,
    item_color: item.color,
    item_size: item.size,
    quantity: item.quantity,
    price: item.unitPrice,
  }
}

export function trackItemViewed(product: ProductDetails, variant?: ProductDetails['variants'][number]) {
  sendEvent('view_item', {
    productId: product.id,
    variantId: variant?.variantId,
    value: variant?.price ?? product.price,
    items: [{
      item_id: String(product.id),
      item_variant: variant ? String(variant.variantId) : null,
      item_name: product.name,
      item_category: product.categoryName,
      item_color: variant?.color ?? null,
      item_size: variant?.size ?? null,
      quantity: 1,
      price: variant?.price ?? product.price,
    }],
  })
}

export function trackItemAdded(
  product: ProductDetails,
  variant: ProductDetails['variants'][number],
  quantity = 1,
  itemSource: 'product_page' | 'recommendation' | 'other' = 'product_page',
) {
  const item: AnalyticsItem = {
    item_id: String(product.id),
    item_variant: String(variant.variantId),
    item_name: product.name,
    item_category: product.categoryName,
    item_color: variant.color,
    item_size: variant.size,
    quantity,
    price: variant.price,
  }
  sendEvent('add_to_cart', {
    productId: product.id,
    variantId: variant.variantId,
    itemSource,
    value: item.price * quantity,
    items: [item],
  })
}

export function trackItemRemoved(item: CartLine) {
  sendEvent('remove_from_cart', {
    productId: item.productId,
    variantId: item.variantId,
    value: item.lineTotal,
    items: [cartItem(item)],
  })
}

export function trackCartViewed(cart: Cart) {
  sendEvent('view_cart', { items: cart.items.map(cartItem), value: cart.subtotal })
}

export function trackCheckoutStarted(cart: Cart) {
  if (cart.items.length === 0) return
  sendEvent('begin_checkout', { items: cart.items.map(cartItem), value: cart.subtotal })
}
