import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../auth/apiClient'
import { assetUrl, formatPrice, getBrowseFilters, getCategories, getProducts, getRecommendations, type BrowseCategory, type BrowseFilters, type ProductCard, type ProductRecommendation } from './productApi'
import './StylistPage.css'

type SmartSearchResponse = {
  products: { items: ProductCard[] }
  interpretedFilters: { category: string | null; keyword: string | null }
  fallback: boolean
}

type ProductVariant = { size: string; color: string; price: number }
type OutfitCandidate = { product: ProductCard; variant: ProductVariant; score: number; styleCues: string[] }

type OutfitPiece = {
  productId: number
  name: string
  category: string
  imageUrl: string | null
  price: number
  color: string
  size: string
  role: 'Main piece' | 'Pairing'
}

type StyledLook = {
  title: string
  explanation: string
  pieces: OutfitPiece[]
  total: number
  budget: number
}

type OccasionProfile = {
  categories: string[]
  searchType: string
  searchTerms: string[]
  preferredStyles: string[]
  avoidStyles: string[]
  colorPalette: string[]
  mainPriceShare: number
}

const occasions = ['Wedding guest', 'Eid or festive gathering', 'Formal dinner', 'Brunch', 'Everyday wear', 'Family gathering']
const occasionProfiles: Record<string, OccasionProfile> = {
  'Wedding guest': {
    categories: ['Kurtas and Kameez', 'Dresses', 'Shirts and Tops'],
    searchType: 'kameez',
    searchTerms: ['embroidered', 'silk', 'formal'],
    preferredStyles: ['embroidered', 'raw silk', 'jacquard', 'velvet', 'chiffon', 'organza', 'formal', 'festive'],
    avoidStyles: ['t-shirt', 'sweatshirt', 'basic'],
    colorPalette: ['maroon', 'red', 'pink', 'purple', 'green', 'gold', 'mustard', 'navy', 'multi'],
    mainPriceShare: 0.42,
  },
  'Eid or festive gathering': {
    categories: ['Kurtas and Kameez', 'Dresses', 'Shirts and Tops'],
    searchType: 'kameez',
    searchTerms: ['festive', 'embroidered', 'printed'],
    preferredStyles: ['embroidered', 'silk', 'jacquard', 'printed', 'festive', 'lawn', 'traditional'],
    avoidStyles: ['t-shirt', 'sweatshirt'],
    colorPalette: ['green', 'gold', 'mustard', 'pink', 'maroon', 'purple', 'multi', 'yellow'],
    mainPriceShare: 0.4,
  },
  'Formal dinner': {
    categories: ['Dresses', 'Kurtas and Kameez', 'Shirts and Tops'],
    searchType: 'dress',
    searchTerms: ['formal', 'elegant', 'silk'],
    preferredStyles: ['embroidered', 'raw silk', 'crepe', 'velvet', 'jacquard', 'formal', 'evening'],
    avoidStyles: ['lawn', 'cambric', 'jersey', 't-shirt'],
    colorPalette: ['black', 'navy', 'maroon', 'purple', 'red', 'teal', 'olive'],
    mainPriceShare: 0.45,
  },
  Brunch: {
    categories: ['Shirts and Tops', 'Dresses', 'Kurtas and Kameez'],
    searchType: 'shirt',
    searchTerms: ['printed', 'light', 'brunch'],
    preferredStyles: ['printed', 'floral', 'lawn', 'cotton', 'crepe', 'light', 'pastel', 'viscose'],
    avoidStyles: ['velvet', 'heavy', 'raw silk'],
    colorPalette: ['pink', 'white', 'off white', 'beige', 'blue', 'coral', 'green', 'yellow', 'lilac'],
    mainPriceShare: 0.3,
  },
  'Everyday wear': {
    categories: ['Kurtas and Kameez', 'Shirts and Tops', 'Dresses'],
    searchType: 'kurta',
    searchTerms: ['casual', 'printed', 'cotton'],
    preferredStyles: ['printed', 'lawn', 'cambric', 'cotton', 'casual', 'simple', 'dyed', 'jersey'],
    avoidStyles: ['embroidered', 'raw silk', 'jacquard', 'velvet', 'formal'],
    colorPalette: ['blue', 'white', 'off white', 'beige', 'green', 'grey', 'pink', 'brown'],
    mainPriceShare: 0.26,
  },
  'Family gathering': {
    categories: ['Kurtas and Kameez', 'Dresses', 'Shirts and Tops'],
    searchType: 'kameez',
    searchTerms: ['family', 'printed', 'embroidered'],
    preferredStyles: ['printed', 'embroidered', 'cotton', 'lawn', 'silk', 'jacquard'],
    avoidStyles: ['t-shirt', 'sweatshirt'],
    colorPalette: ['green', 'blue', 'pink', 'maroon', 'beige', 'white', 'purple'],
    mainPriceShare: 0.36,
  },
}

const ignoredStyleWords = new Set(['and', 'for', 'the', 'with', 'wear', 'style', 'look', 'outfit', 'please'])
const neutralColors = ['black', 'white', 'off white', 'beige', 'brown', 'grey', 'gray', 'cream', 'ivory', 'gold']

function normalized(value: string) {
  return value.toLocaleLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim()
}

function words(value: string) {
  return normalized(value).split(/\s+/).filter(word => word.length > 2 && !ignoredStyleWords.has(word))
}

function colorScore(color: string, profile: OccasionProfile, preferredColor: string, anchorColor = '') {
  const candidate = normalized(color)
  let score = 0
  if (preferredColor && candidate === normalized(preferredColor)) score += 8
  if (anchorColor && candidate === normalized(anchorColor)) score += 5
  if (profile.colorPalette.some(item => candidate.includes(normalized(item)))) score += 3
  if (neutralColors.some(item => candidate.includes(normalized(item)))) score += 1
  return score
}

function chooseMainVariant(
  variants: ProductVariant[],
  size: string,
  color: string,
  profile: OccasionProfile,
): ProductVariant | undefined {
  return variants
    .filter(variant => !size || normalized(variant.size) === normalized(size))
    .filter(variant => !color || normalized(variant.color) === normalized(color))
    .sort((left, right) =>
      colorScore(right.color, profile, color) - colorScore(left.color, profile, color) ||
      left.price - right.price)[0]
}

function scoreCandidate(
  product: ProductCard,
  variant: ProductVariant,
  profile: OccasionProfile,
  styleNotes: string,
  interpretedKeyword: string,
  interpretedCategory: string | null,
  budget: number,
) {
  const categoryIndex = profile.categories.indexOf(product.categoryName)
  if (categoryIndex < 0) return { score: Number.NEGATIVE_INFINITY, styleCues: [] as string[] }

  const text = normalized(`${product.name} ${product.description ?? ''}`)
  const styleCues = profile.preferredStyles.filter(cue => text.includes(normalized(cue)))
  const avoidedCues = profile.avoidStyles.filter(cue => text.includes(normalized(cue)))
  const userWords = [...new Set(words(styleNotes))]
  const aiWords = [...new Set(words(interpretedKeyword))]
  const userMatches = userWords.filter(word => text.includes(word))
  const aiMatches = aiWords.filter(word => text.includes(word))
  const paletteScore = colorScore(variant.color, profile, '', '')
  const priceShare = variant.price / budget
  const priceScore = 4 - Math.abs(priceShare - profile.mainPriceShare) * 10
  const aiCategoryScore = interpretedCategory === product.categoryName ? 3 : 0

  return {
    score: (profile.categories.length - categoryIndex) * 9 +
      styleCues.length * 3 +
      avoidedCues.length * -4 +
      userMatches.length * 2 +
      aiMatches.length * 1.5 +
      paletteScore +
      priceScore +
      aiCategoryScore,
    styleCues,
  }
}

function toOutfitPiece(
  product: ProductCard | ProductRecommendation,
  category: string,
  imageUrl: string | null,
  variant: ProductVariant,
  role: OutfitPiece['role'],
): OutfitPiece {
  return {
    productId: product.productId,
    name: product.name,
    category,
    imageUrl,
    price: variant.price,
    color: variant.color,
    size: variant.size,
    role,
  }
}

function choosePairingVariant(
  variants: ProductVariant[],
  size: string,
  preferredColor: string,
  anchorColor: string,
  profile: OccasionProfile,
) {
  return variants
    .filter(variant => !size || normalized(variant.size) === normalized(size) || normalized(variant.size) === 'one size')
    .sort((left, right) =>
      colorScore(right.color, profile, preferredColor, anchorColor) -
        colorScore(left.color, profile, preferredColor, anchorColor) ||
      left.price - right.price)[0]
}

export default function StylistPage() {
  const [filters, setFilters] = useState<BrowseFilters | null>(null)
  const [categories, setCategories] = useState<BrowseCategory[]>([])
  const [occasion, setOccasion] = useState(occasions[0])
  const [styleNotes, setStyleNotes] = useState('')
  const [budget, setBudget] = useState('15000')
  const [color, setColor] = useState('')
  const [size, setSize] = useState('')
  const [looks, setLooks] = useState<StyledLook[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const controllerRef = useRef<AbortController | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    Promise.all([getBrowseFilters(controller.signal), getCategories(controller.signal)])
      .then(([filterOptions, categoryList]) => {
        setFilters(filterOptions)
        setCategories(categoryList)
      })
      .catch(() => {
        if (!controller.signal.aborted) setError('Style filters could not be loaded. Please refresh and try again.')
      })
    return () => {
      controller.abort()
      controllerRef.current?.abort()
    }
  }, [])

  async function createLook(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const maxBudget = Number(budget)
    if (!Number.isFinite(maxBudget) || maxBudget < 1000 || maxBudget > 1_000_000) {
      setError('Enter a total outfit budget between PKR 1,000 and PKR 1,000,000.')
      return
    }

    controllerRef.current?.abort()
    const controller = new AbortController()
    controllerRef.current = controller
    setLoading(true)
    setError('')
    setLooks([])

    try {
      const profile = occasionProfiles[occasion]
      const searchContext = [
        occasion,
        profile.searchTerms.join(' '),
        color && `color ${color}`,
        size && `size ${size}`,
        profile.searchType,
        'in stock',
      ].filter(Boolean).join(' ')
      const noteLength = Math.max(0, 199 - searchContext.length)
      const query = [searchContext, styleNotes.trim().slice(0, noteLength)].filter(Boolean).join(' ')
      const categoryMatches = categories.filter(category => profile.categories.includes(category.name))
      if (categoryMatches.length === 0) {
        setError('No suitable clothing categories are available right now.')
        return
      }

      const searchParamsForCategory = (categoryId: number) => {
        const params = new URLSearchParams({
          categoryId: String(categoryId),
          page: '1',
          pageSize: '48',
          sort: 'topRated',
          inStockOnly: 'true',
          maxPrice: String(maxBudget),
        })
        if (color) params.set('color', color)
        if (size) params.set('size', size)
        return params
      }
      const [smartSearch, ...categoryPages] = await Promise.all([
        api.post<SmartSearchResponse>('/api/search/smart', { query }, { signal: controller.signal }).then(({ data }) => data),
        ...categoryMatches.map(category => getProducts(searchParamsForCategory(category.categoryId), controller.signal)),
      ])
      const productsById = new Map<number, ProductCard>()
      for (const product of [...smartSearch.products.items, ...categoryPages.flatMap(page => page.items)]) {
        if (profile.categories.includes(product.categoryName) && product.inStock)
          productsById.set(product.productId, product)
      }

      const candidates = [...productsById.values()]
        .map(product => {
          const variants = product.availableVariants ?? []
          const variant = chooseMainVariant(variants, size, color, profile)
          if (!variant || variant.price > maxBudget) return null
          const ranked = scoreCandidate(
            product,
            variant,
            profile,
            styleNotes,
            smartSearch.fallback ? '' : smartSearch.interpretedFilters.keyword ?? '',
            smartSearch.fallback ? null : smartSearch.interpretedFilters.category,
            maxBudget,
          )
          return { product, variant, ...ranked }
        })
        .filter((candidate): candidate is OutfitCandidate => candidate !== null)
        .sort((left, right) => right.score - left.score || left.product.productId - right.product.productId)

      const anchors: OutfitCandidate[] = []
      for (const candidate of candidates) {
        if (anchors.some(anchor => anchor.product.productId === candidate.product.productId)) continue
        anchors.push(candidate)
        if (anchors.length === 2) break
      }
      if (anchors.length === 0) {
        setError('No in-stock main pieces match your occasion, size, color, and budget. Try changing a preference.')
        return
      }

      const anchorIds = anchors.map(anchor => anchor.product.productId)
      const outfitResults = await Promise.all(anchors.map(async (anchor, index) => {
        const recommendations = await getRecommendations(
          [anchor.product.productId],
          anchorIds,
          12,
          controller.signal,
        )
        const categoryOrder = normalized(anchor.product.categoryName) === 'dresses'
          ? ['dupattas and shawls', 'bottoms']
          : ['bottoms', 'dupattas and shawls']
        const pieces: OutfitPiece[] = [toOutfitPiece(
          anchor.product,
          anchor.product.categoryName,
          anchor.product.primaryImageUrl,
          anchor.variant,
          'Main piece',
        )]
        let total = anchor.variant.price
        const usedCategories = new Set([normalized(anchor.product.categoryName)])
        const viablePairings = recommendations
          .filter(product => product.inStock)
          .map(product => {
            const variant = choosePairingVariant(
              product.availableVariants ?? [],
              size,
              color,
              anchor.variant.color,
              profile,
            )
            return variant && total + variant.price <= maxBudget ? { product, variant } : null
          })
          .filter((item): item is { product: ProductRecommendation; variant: ProductVariant } => item !== null)

        for (const categoryName of categoryOrder) {
          const pairing = viablePairings
            .filter(item => normalized(item.product.categoryName) === categoryName && !usedCategories.has(categoryName))
            .sort((left, right) =>
              colorScore(right.variant.color, profile, color, anchor.variant.color) -
                colorScore(left.variant.color, profile, color, anchor.variant.color) ||
              left.variant.price - right.variant.price)[0]
          if (!pairing || total + pairing.variant.price > maxBudget) continue
          pieces.push(toOutfitPiece(
            pairing.product,
            pairing.product.categoryName,
            pairing.product.imageUrl,
            pairing.variant,
            'Pairing',
          ))
          total += pairing.variant.price
          usedCategories.add(categoryName)
        }

        const matchedCues = anchor.styleCues.slice(0, 2)
        const styleDescription = matchedCues.length ? `${matchedCues.join(' and ')} details` : `${anchor.variant.color} color`
        return {
          title: `Look ${index + 1}`,
          explanation: `Chosen for ${occasion.toLowerCase()} with ${styleDescription}; ${pieces.length > 1 ? 'the pairings' : 'the main piece'} match available variants and fit your total budget.`,
          pieces,
          total,
          budget: maxBudget,
        } satisfies StyledLook
      }))
      setLooks(outfitResults)
    } catch {
      if (!controller.signal.aborted)
        setError('The stylist could not build looks from the live catalog just now. Please try again.')
    } finally {
      if (!controller.signal.aborted) setLoading(false)
    }
  }

  return <main className="browse-shell stylist-shell">
    <section className="stylist-hero">
      <p className="eyebrow">YOUR PERSONAL STYLE EDIT</p>
      <h1>Get dressed for<br /><em>the moment.</em></h1>
      <p>Tell our AI stylist where you’re going. It interprets your style notes, then pairs real in-stock pieces to your size, color, and total budget.</p>
    </section>

    <section className="stylist-workspace" aria-labelledby="stylist-form-title">
      <div className="stylist-form-heading">
        <p className="eyebrow">A LOOK THAT FEELS LIKE YOU</p>
        <h2 id="stylist-form-title">What are you dressing for?</h2>
      </div>
      <form className="stylist-form" onSubmit={event => void createLook(event)}>
        <label>Occasion
          <select value={occasion} onChange={event => setOccasion(event.target.value)}>
            {occasions.map(item => <option key={item}>{item}</option>)}
          </select>
        </label>
        <label>Style notes <span>optional</span>
          <input value={styleNotes} maxLength={120} onChange={event => setStyleNotes(event.target.value)} placeholder="e.g. elegant, relaxed, bright" />
        </label>
        <label>Total outfit budget (PKR)
          <input type="number" min="1000" max="1000000" step="500" required value={budget} onChange={event => setBudget(event.target.value)} />
        </label>
        <label>Preferred color <span>optional</span>
          <select value={color} onChange={event => setColor(event.target.value)} disabled={!filters}>
            <option value="">Any color</option>
            {(filters?.colors ?? []).map(item => <option key={item}>{item}</option>)}
          </select>
        </label>
        <label>Size <span>optional</span>
          <select value={size} onChange={event => setSize(event.target.value)} disabled={!filters}>
            <option value="">Any size</option>
            {(filters?.sizes ?? []).map(item => <option key={item}>{item}</option>)}
          </select>
        </label>
        <button className="browse-cta stylist-submit" type="submit" disabled={loading || !filters || categories.length === 0}>
          {loading ? 'Styling your looks…' : 'Create my looks'}
        </button>
      </form>
      {error && <p className="stylist-error" role="alert">{error}</p>}
    </section>

    {looks.length > 0 && <section className="stylist-results" aria-live="polite">
      <div className="stylist-form-heading">
        <p className="eyebrow">YOUR CURATED LOOKS</p>
        <h2>Made for {occasion.toLowerCase()}</h2>
      </div>
      <div className="stylist-look-grid">
        {looks.map(look => <article className="stylist-look" key={look.title}>
          <header className="stylist-result-heading">
            <h3>{look.title}</h3>
            <div className="stylist-total"><span>{look.pieces.length} {look.pieces.length === 1 ? 'piece' : 'pieces'}</span><strong>{formatPrice(look.total)}</strong><small>of {formatPrice(look.budget)} budget</small></div>
          </header>
          <p className="stylist-explanation">{look.explanation}</p>
          <div className="stylist-pieces">
            {look.pieces.map(piece => <article className="stylist-piece" key={piece.productId}>
              <Link className="stylist-piece-image" to={`/products/${piece.productId}`} aria-label={`View ${piece.name}`}>
                {piece.imageUrl ? <img src={assetUrl(piece.imageUrl) ?? ''} alt={piece.name} loading="lazy" /> : <span aria-hidden="true">Z</span>}
              </Link>
              <div className="stylist-piece-copy">
                <p className="eyebrow">{piece.role} · {piece.category}</p>
                <h4><Link to={`/products/${piece.productId}`}>{piece.name}</Link></h4>
                <strong>{formatPrice(piece.price)}</strong>
                <span>{piece.color}{piece.size ? ` · ${piece.size}` : ''} · In stock</span>
                <Link className="stylist-view-link" to={`/products/${piece.productId}`}>Choose this piece <span aria-hidden="true">→</span></Link>
              </div>
            </article>)}
          </div>
        </article>)}
      </div>
      <p className="stylist-note">Options are scored differently for each occasion and use live catalog stock and variant prices. Every piece is optional; nothing is added to your bag automatically.</p>
    </section>}
  </main>
}
