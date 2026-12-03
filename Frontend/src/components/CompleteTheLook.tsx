import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { assetUrl, formatPrice, getRecommendations, type ProductRecommendation } from '../pages/productApi'
import './CompleteTheLook.css'

type Props = {
  productIds: number[]
  excludedProductIds: number[]
}

function idKey(ids: number[]) {
  return [...new Set(ids.filter(id => Number.isInteger(id) && id > 0))].sort((a, b) => a - b).join(',')
}

export default function CompleteTheLook({ productIds, excludedProductIds }: Props) {
  const sourceKey = idKey(productIds)
  const excludedKey = idKey(excludedProductIds)
  const [items, setItems] = useState<ProductRecommendation[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')

  useEffect(() => {
    if (!sourceKey) {
      setItems([])
      setLoading(false)
      return
    }

    const controller = new AbortController()
    setLoading(true)
    setError('')
    getRecommendations(
      sourceKey.split(',').map(Number),
      excludedKey ? excludedKey.split(',').map(Number) : [],
      6,
      controller.signal
    ).then(setItems)
      .catch(() => {
        if (!controller.signal.aborted) setError('Complementary products could not be loaded. Please try again later.')
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false)
      })
    return () => controller.abort()
  }, [sourceKey, excludedKey])

  if (!loading && !error && items.length === 0) return null

  return <section className="complete-look" aria-label="Complete the look">
    <div className="complete-look-heading">
      <p className="eyebrow">OPTIONAL PAIRINGS</p>
      <h2>Complete the look</h2>
      <p>Complementary pieces selected from the current catalog.</p>
    </div>
    {loading ? <p className="complete-look-message">Finding in-stock pieces…</p>
      : error ? <p className="complete-look-error" role="status">{error}</p>
        : <div className="complete-look-grid">
          {items.map(item => <article className="complete-look-card" key={item.productId}>
            <Link to={`/products/${item.productId}`} className="complete-look-image" aria-label={`View ${item.name}`}>
              {item.imageUrl
                ? <img src={assetUrl(item.imageUrl) ?? ''} alt={item.name} loading="lazy" />
                : <span aria-hidden="true">Z</span>}
            </Link>
            <div className="complete-look-copy">
              <p>{item.categoryName}</p>
              <h3><Link to={`/products/${item.productId}`}>{item.name}</Link></h3>
              <strong>{formatPrice(item.price)}</strong>
              <span className={item.inStock ? 'complete-look-stock' : 'complete-look-unavailable'}>
                {item.inStock ? 'In stock' : 'Currently unavailable'}
              </span>
              {item.availableColors.length > 0 && <small>Available colors: {item.availableColors.join(', ')}</small>}
              <Link className="complete-look-view" to={`/products/${item.productId}`}>View item <span aria-hidden="true">→</span></Link>
            </div>
          </article>)}
        </div>}
  </section>
}
